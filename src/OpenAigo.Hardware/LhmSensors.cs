// LhmSensors —— 基于开源 LibreHardwareMonitorLib 的内置硬件传感器采集器。
// 完全独立，不依赖官方 AIGO 安装目录或 BYMonitor64.dll，可读取 CPU/GPU 温度、频率、功耗、占用、
// 主板风扇/水泵转速与硬盘温度，且不与 HWiNFO 驱动互斥。

using System;
using System.Collections.Generic;
using System.Globalization;
using OpenAigo.Core;
using LibreHardwareMonitor.Hardware;

namespace OpenAigo.Hardware
{
    public static class LhmSensors
    {
        private static readonly object Sync = new object();
        private static Computer _computer;
        private static volatile bool _initStarted;
        private static volatile bool _opened;
        private static volatile bool _shutdown;
        private static DateTime _lastInitFailUtc = DateTime.MinValue;
        private static bool _loggedFirst;
        private static DateTime _lastStorageUpdateUtc = DateTime.MinValue;
        private static DateTime _lastBoardUpdateUtc = DateTime.MinValue;
        private const double StorageUpdateIntervalSeconds = 5.0;
        private const double BackgroundBoardIntervalSeconds = 2.0;

        /// <summary>托盘后台模式：主窗口不可见时将主板/水冷控制器轮询降频至 2 秒（CPU/主 GPU 仍保持 1 秒）。</summary>
        public static volatile bool BackgroundMode;

        /// <summary>外部日志钩子（由 OpenAigo.App 接入 editor.log）；(level, message)。</summary>
        public static Action<string, string> Logger;

        private static void UpdateHardwareTree(IHardware hardware)
        {
            hardware.Update();
            foreach (IHardware sub in hardware.SubHardware) UpdateHardwareTree(sub);
        }

        private static void EmitLog(string level, string msg)
        {
            Action<string, string> fn = Logger;
            if (fn != null)
            {
                try { fn(level, msg); } catch (Exception) { }
            }
        }

        /// <summary>后台异步启动内置传感器引擎，不阻塞状态概览的首屏快速指标。</summary>
        public static void StartInit()
        {
            if (_shutdown || _initStarted) return;
            lock (Sync)
            {
                if (_shutdown || _initStarted) return;
                if (_lastInitFailUtc != DateTime.MinValue
                    && (DateTime.UtcNow - _lastInitFailUtc).TotalSeconds < 15.0)
                    return;
                _initStarted = true;
            }
            System.Threading.Thread t = new System.Threading.Thread(delegate ()
            {
                System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
                Computer c = null;
                try
                {
                    // 异步后台启动：启用 CPU/GPU/主板/存储/水冷控制器，跳过重复采集的 Network/Memory。
                    c = new Computer
                    {
                        IsCpuEnabled = true,
                        IsGpuEnabled = true,
                        IsMotherboardEnabled = true,
                        IsStorageEnabled = true,
                        IsControllerEnabled = true,
                        IsNetworkEnabled = false,
                        IsMemoryEnabled = false
                    };
                    c.Open();
                    sw.Stop();
                    bool closeImmediately = false;
                    lock (Sync)
                    {
                        if (_shutdown)
                        {
                            closeImmediately = true;
                        }
                        else
                        {
                            _computer = c;
                            _opened = true;
                        }
                    }
                    if (closeImmediately)
                    {
                        try { c.Close(); } catch (Exception) { }
                        return;
                    }
                    EmitLog("info", "内置 LibreHardwareMonitor 传感器引擎已启动 (hardware=" + c.Hardware.Count
                        + ", " + sw.ElapsedMilliseconds + " ms)");
                    AppDomain.CurrentDomain.ProcessExit += delegate { Shutdown(); };
                }
                catch (Exception ex)
                {
                    sw.Stop();
                    if (c != null) { try { c.Close(); } catch (Exception) { } }
                    lock (Sync)
                    {
                        _opened = false;
                        _initStarted = false;
                        _lastInitFailUtc = DateTime.UtcNow;
                    }
                    EmitLog("warn", "内置 LibreHardwareMonitor 启动失败（15秒后重试）: " + ex.Message);
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        public static void Shutdown()
        {
            lock (Sync)
            {
                _shutdown = true;
                if (_computer != null)
                {
                    try { _computer.Close(); } catch (Exception) { }
                    _computer = null;
                }
                _opened = false;
            }
        }

        public static bool TryReadSnapshot(out HwSnapshot snap)
        {
            snap = new HwSnapshot();
            if (!_opened)
            {
                StartInit();
                return false;
            }
            lock (Sync)
            {
                if (!_opened || _computer == null) return false;

                double cpuTempP1 = double.NaN;
                double cpuTempMax = double.NaN;
                double cpuTempAny = double.NaN;
                double cpuClockSum = 0;
                int cpuClockCount = 0;
                double gpuPowerPreferred = double.NaN;
                double gpuPowerFallback = double.NaN;
                double diskTempComposite = double.NaN;
                double diskTempFallback = double.NaN;

                try
                {
                    // 多显卡机器（如 Ryzen 核显 + NVIDIA/AMD 独显）先选出主独显，跳过副卡 Update() 减少无用驱动 IOCTL；
                    // 硬盘温度变化极慢，降频至 5 秒刷新一次 SMART IOCTL（其余拍直接读已缓存传感器值，永不返回 NaN）。
                    IHardware primaryGpu = PickPrimaryGpu(_computer.Hardware);
                    if (primaryGpu != null && !string.IsNullOrWhiteSpace(primaryGpu.Name))
                        snap.GpuName = primaryGpu.Name.Trim();

                    DateTime nowUtc = DateTime.UtcNow;
                    bool updateStorage = _lastStorageUpdateUtc == DateTime.MinValue
                        || (nowUtc - _lastStorageUpdateUtc).TotalSeconds >= StorageUpdateIntervalSeconds;
                    if (updateStorage) _lastStorageUpdateUtc = nowUtc;
                    bool updateBoard = !BackgroundMode
                        || _lastBoardUpdateUtc == DateTime.MinValue
                        || (nowUtc - _lastBoardUpdateUtc).TotalSeconds >= BackgroundBoardIntervalSeconds;
                    if (updateBoard) _lastBoardUpdateUtc = nowUtc;

                    foreach (IHardware hw in _computer.Hardware)
                    {
                        if (IsGpuHardware(hw.HardwareType) && hw != primaryGpu) continue;
                        bool isBoardHw = hw.HardwareType == HardwareType.Motherboard
                            || hw.HardwareType == HardwareType.SuperIO
                            || hw.HardwareType == HardwareType.EmbeddedController
                            || hw.HardwareType == HardwareType.Cooler;
                        bool shouldUpdate = (hw.HardwareType != HardwareType.Storage || updateStorage)
                            && (!isBoardHw || updateBoard);
                        // 单硬件节点异常隔离：USB 移动盘/控制器热拔插失败绝不连带清空 CPU/GPU/风扇全部读数。
                        try
                        {
                            if (shouldUpdate)
                                UpdateHardwareTree(hw);
                            CollectHardwareCore(hw, snap, ref cpuTempP1, ref cpuTempMax, ref cpuTempAny,
                                ref cpuClockSum, ref cpuClockCount,
                                ref gpuPowerPreferred, ref gpuPowerFallback,
                                ref diskTempComposite, ref diskTempFallback);
                        }
                        catch (Exception) { }
                    }

                    snap.CpuTemp = !double.IsNaN(cpuTempP1) ? cpuTempP1
                        : !double.IsNaN(cpuTempMax) ? cpuTempMax
                        : cpuTempAny;
                    if (double.IsNaN(snap.CpuClock) && cpuClockCount > 0)
                        snap.CpuClock = cpuClockSum / cpuClockCount;
                    snap.GpuPower = !double.IsNaN(gpuPowerPreferred) ? gpuPowerPreferred : gpuPowerFallback;
                    snap.DiskTemp = !double.IsNaN(diskTempComposite) ? diskTempComposite : diskTempFallback;

                    if (!_loggedFirst)
                    {
                        _loggedFirst = true;
                        EmitLog("info", string.Format(CultureInfo.InvariantCulture,
                            "内置传感器首轮采样: cpuTemp={0}, cpuClk={1}, gpu={2}, gpuTemp={3}, gpuClk={4}, gpuFan={5}, fans={6}, diskTemp={7}",
                            double.IsNaN(snap.CpuTemp) ? "NaN" : snap.CpuTemp.ToString("0.0", CultureInfo.InvariantCulture),
                            double.IsNaN(snap.CpuClock) ? "NaN" : snap.CpuClock.ToString("0", CultureInfo.InvariantCulture),
                            string.IsNullOrEmpty(snap.GpuName) ? "-" : snap.GpuName,
                            double.IsNaN(snap.GpuTemp) ? "NaN" : snap.GpuTemp.ToString("0.0", CultureInfo.InvariantCulture),
                            double.IsNaN(snap.GpuClock) ? "NaN" : snap.GpuClock.ToString("0", CultureInfo.InvariantCulture),
                            snap.GpuFanRpm.ToString("0", CultureInfo.InvariantCulture),
                            snap.Fans.Count,
                            double.IsNaN(snap.DiskTemp) ? "NaN" : snap.DiskTemp.ToString("0.0", CultureInfo.InvariantCulture)));
                    }
                    return true;
                }
                catch (Exception ex)
                {
                    EmitLog("warn", "内置传感器采样异常: " + ex.Message);
                    return false;
                }
            }
        }

        private static bool IsGpuHardware(HardwareType ht)
        {
            return ht == HardwareType.GpuNvidia || ht == HardwareType.GpuAmd || ht == HardwareType.GpuIntel;
        }

        /// <summary>
        /// 判断 GPU 硬件优先级，优先选独立显卡，跳过集成核显（如 AMD Radeon(TM) Graphics / Intel UHD）。
        /// </summary>
        public static int GpuPriority(HardwareType ht, string name)
        {
            if (!IsGpuHardware(ht)) return -1;
            string n = name ?? "";
            bool discreteAmdVega =
                n.IndexOf("RX Vega", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("Radeon VII", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("Vega Frontier", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("Pro Vega", StringComparison.OrdinalIgnoreCase) >= 0;
            bool integrated =
                n.Equals("AMD Radeon(TM) Graphics", StringComparison.OrdinalIgnoreCase)
                || n.Equals("AMD Radeon Graphics", StringComparison.OrdinalIgnoreCase)
                || n.IndexOf("Radeon(TM) Graphics", StringComparison.OrdinalIgnoreCase) >= 0
                || (!discreteAmdVega && n.IndexOf("Vega", StringComparison.OrdinalIgnoreCase) >= 0)
                || n.IndexOf("Intel(R) UHD", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("Intel(R) HD", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("Intel(R) Iris", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("Intel(R) Graphics", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("Microsoft Basic", StringComparison.OrdinalIgnoreCase) >= 0;
            if (integrated) return 10;
            if (ht == HardwareType.GpuNvidia) return 100;
            if (ht == HardwareType.GpuAmd) return 90;
            if (ht == HardwareType.GpuIntel) return 80;
            return 50;
        }

        private static IHardware PickPrimaryGpu(IList<IHardware> list)
        {
            IHardware best = null;
            int bestScore = -1;
            foreach (IHardware hw in list)
            {
                if (!IsGpuHardware(hw.HardwareType)) continue;
                int score = GpuPriority(hw.HardwareType, hw.Name);
                // 同优先级时优先有风扇/功耗读数的独立卡
                foreach (ISensor s in hw.Sensors)
                {
                    if (s.SensorType == SensorType.Fan && s.Value.HasValue) { score += 2; break; }
                }
                if (score > bestScore)
                {
                    bestScore = score;
                    best = hw;
                }
            }
            return best;
        }

        private static void CollectHardwareCore(IHardware hw, HwSnapshot snap,
            ref double cpuTempP1, ref double cpuTempMax, ref double cpuTempAny,
            ref double cpuClockSum, ref int cpuClockCount,
            ref double gpuPowerPreferred, ref double gpuPowerFallback,
            ref double diskTempComposite, ref double diskTempFallback)
        {
            HardwareType ht = hw.HardwareType;
            bool isCpu = ht == HardwareType.Cpu;
            bool isGpu = ht == HardwareType.GpuNvidia || ht == HardwareType.GpuAmd || ht == HardwareType.GpuIntel;
            bool isBoard = ht == HardwareType.Motherboard || ht == HardwareType.SuperIO
                || ht == HardwareType.EmbeddedController || ht == HardwareType.Cooler;
            bool isStorage = ht == HardwareType.Storage;

            foreach (ISensor s in hw.Sensors)
            {
                if (!s.Value.HasValue) continue;
                double val = s.Value.Value;
                if (double.IsNaN(val) || double.IsInfinity(val)) continue;
                string name = s.Name ?? "";

                if (s.SensorType == SensorType.Temperature && val > 0 && val < 140)
                {
                    if (isCpu)
                    {
                        if (name.IndexOf("Tctl", StringComparison.OrdinalIgnoreCase) >= 0
                            || name.IndexOf("Package", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            if (double.IsNaN(cpuTempP1)) cpuTempP1 = val;
                        }
                        else if (name.IndexOf("Core Max", StringComparison.OrdinalIgnoreCase) >= 0
                            || name.IndexOf("Core Average", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            if (double.IsNaN(cpuTempMax)) cpuTempMax = val;
                        }
                        else if (double.IsNaN(cpuTempAny))
                        {
                            cpuTempAny = val;
                        }
                    }
                    else if (isGpu)
                    {
                        if (name.IndexOf("Hot Spot", StringComparison.OrdinalIgnoreCase) >= 0)
                            snap.GpuHotSpotTemp = val;
                        else if (name.IndexOf("GPU Core", StringComparison.OrdinalIgnoreCase) >= 0
                            || name.Equals("GPU Temperature", StringComparison.OrdinalIgnoreCase))
                            snap.GpuTemp = val;
                        else if (double.IsNaN(snap.GpuTemp))
                            snap.GpuTemp = val;
                    }
                    else if (isStorage)
                    {
                        if (double.IsNaN(diskTempComposite)
                            && (name.IndexOf("Composite", StringComparison.OrdinalIgnoreCase) >= 0
                                || name.Equals("Temperature", StringComparison.OrdinalIgnoreCase)))
                            diskTempComposite = val;
                        else if (double.IsNaN(diskTempFallback))
                            diskTempFallback = val;
                    }
                    else if (isBoard)
                    {
                        if (double.IsNaN(cpuTempAny) && name.IndexOf("CPU", StringComparison.OrdinalIgnoreCase) >= 0)
                            cpuTempAny = val;
                        else if (snap.BoardTemp < 0
                            && (name.IndexOf("Motherboard", StringComparison.OrdinalIgnoreCase) >= 0
                                || name.IndexOf("System", StringComparison.OrdinalIgnoreCase) >= 0
                                || name.Equals("Temperature #1", StringComparison.OrdinalIgnoreCase)))
                            snap.BoardTemp = val;
                        else if (double.IsNaN(snap.MemTemp)
                            && (name.IndexOf("DIMM", StringComparison.OrdinalIgnoreCase) >= 0
                                || name.IndexOf("Memory", StringComparison.OrdinalIgnoreCase) >= 0))
                            snap.MemTemp = val;
                    }
                }
                else if (s.SensorType == SensorType.Fan && val >= 0)
                {
                    bool isPump = name.IndexOf("Pump", StringComparison.OrdinalIgnoreCase) >= 0
                        || name.IndexOf("AIO", StringComparison.OrdinalIgnoreCase) >= 0;
                    snap.Fans.Add(new FanReading
                    {
                        OnBoard = isGpu ? 0 : 1,
                        Type = isPump ? 3 : 0,
                        Name = string.IsNullOrEmpty(name) ? hw.Name : name,
                        Value = val
                    });
                    if (isGpu && val > snap.GpuFanRpm) snap.GpuFanRpm = val;
                }
                else if (s.SensorType == SensorType.Power && val >= 0)
                {
                    if (isCpu && double.IsNaN(snap.CpuPower)
                        && (name.IndexOf("Package", StringComparison.OrdinalIgnoreCase) >= 0
                            || name.IndexOf("PPT", StringComparison.OrdinalIgnoreCase) >= 0))
                        snap.CpuPower = val;
                    else if (isGpu)
                    {
                        if (double.IsNaN(gpuPowerPreferred)
                            && (name.IndexOf("Total", StringComparison.OrdinalIgnoreCase) >= 0
                                || name.IndexOf("Package", StringComparison.OrdinalIgnoreCase) >= 0
                                || name.IndexOf("Board", StringComparison.OrdinalIgnoreCase) >= 0
                                || name.Equals("GPU Power", StringComparison.OrdinalIgnoreCase)))
                            gpuPowerPreferred = val;
                        else if (double.IsNaN(gpuPowerFallback))
                            gpuPowerFallback = val;
                    }
                }
                else if (s.SensorType == SensorType.Clock && val > 0)
                {
                    if (isCpu)
                    {
                        // 排除 Bus Speed 与 AMD Ryzen 的 Core #N (Effective) 有效时钟，
                        // 否则把空载 ~50MHz 的有效时钟一起取平均会把主频拉低一半。
                        if (name.IndexOf("Core #", StringComparison.OrdinalIgnoreCase) >= 0
                            && name.IndexOf("Bus", StringComparison.OrdinalIgnoreCase) < 0
                            && name.IndexOf("Effective", StringComparison.OrdinalIgnoreCase) < 0)
                        {
                            cpuClockSum += val;
                            cpuClockCount++;
                        }
                    }
                    else if (isGpu && name.IndexOf("GPU Core", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        snap.GpuClock = val;
                    }
                }
                else if (s.SensorType == SensorType.Voltage && val > 0 && val < 5)
                {
                    if (isCpu && double.IsNaN(snap.CpuVoltage)
                        && (name.IndexOf("Core", StringComparison.OrdinalIgnoreCase) >= 0
                            || name.IndexOf("Vcore", StringComparison.OrdinalIgnoreCase) >= 0
                            || name.IndexOf("VID", StringComparison.OrdinalIgnoreCase) >= 0))
                        snap.CpuVoltage = val;
                    else if (isGpu && double.IsNaN(snap.GpuVoltage)
                        && name.IndexOf("GPU Core", StringComparison.OrdinalIgnoreCase) >= 0)
                        snap.GpuVoltage = val;
                }
                else if (s.SensorType == SensorType.Load && val >= 0)
                {
                    if (isCpu && name.Equals("CPU Total", StringComparison.OrdinalIgnoreCase))
                        snap.CpuUsage = val;
                    else if (isGpu && name.Equals("GPU Core", StringComparison.OrdinalIgnoreCase))
                        snap.GpuUsage = val;
                    else if (isStorage && double.IsNaN(snap.DiskActivity)
                        && name.IndexOf("Total Activity", StringComparison.OrdinalIgnoreCase) >= 0)
                        snap.DiskActivity = val;
                }
                else if (s.SensorType == SensorType.Throughput && isStorage && val >= 0)
                {
                    if (name.IndexOf("Read Rate", StringComparison.OrdinalIgnoreCase) >= 0)
                        snap.DiskReadKbps = double.IsNaN(snap.DiskReadKbps) ? val / 1024.0 : snap.DiskReadKbps + val / 1024.0;
                    else if (name.IndexOf("Write Rate", StringComparison.OrdinalIgnoreCase) >= 0)
                        snap.DiskWriteKbps = double.IsNaN(snap.DiskWriteKbps) ? val / 1024.0 : snap.DiskWriteKbps + val / 1024.0;
                }
            }

            foreach (IHardware sub in hw.SubHardware)
            {
                CollectHardwareCore(sub, snap, ref cpuTempP1, ref cpuTempMax, ref cpuTempAny,
                    ref cpuClockSum, ref cpuClockCount,
                    ref gpuPowerPreferred, ref gpuPowerFallback,
                    ref diskTempComposite, ref diskTempFallback);
            }
        }
    }
}

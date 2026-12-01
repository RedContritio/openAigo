// 采样：把活的机器指标喂给主题渲染器。
//
// 数据源按“在这台机器上不提权也能用”来挑：
//   CPU 型号 / 核心频率      WMI Win32_Processor
//   CPU 占用率               PerformanceCounter "Processor Information" / "% Processor Utility"
//   CPU 频率                 "% Processor Performance" × MaxClockSpeed
//   CPU 温度                 MSAcpi_ThermalZoneTemperature（多数台式机没有这个 → -1）
//   GPU 型号/温度/占用/...    nvidia-smi --query-gpu（型号回落到 WMI）
//
// 采样在后台线程上每秒跑一趟；渲染循环只读最新快照，所以一次慢的 WMI 或 nvidia-smi 调用
// 永远不会卡住一帧。

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Management;
using System.Threading;

using OpenAigo.Core;
namespace OpenAigo.Hardware
{
    public sealed class Sensors : IDisposable
    {
        private readonly Metrics _metrics;
        private readonly Thread _thread;
        private readonly object _stateLock = new object();
        private readonly object _perfLock = new object();
        private bool _started;
        private bool _disposed;
        private volatile bool _stop;

        private PerformanceCounter _cpuUtility;
        private PerformanceCounter _cpuPerformance;
        private string _cpuName = "";
        private double _maxClock;
        private bool _wmiReady;
        private DateTime _lastWmi = DateTime.MinValue;
        private DateTime _lastStorage = DateTime.MinValue;
        private DateTime _lastNetAt = DateTime.MinValue;
        private DateTime _lastNicEnumUtc = DateTime.MinValue;
        private DateTime _lastNvidiaFailUtc = DateTime.MinValue;
        private System.Net.NetworkInformation.NetworkInterface[] _cachedNics;
        private readonly Dictionary<string, (long Rx, long Tx)> _lastNicBytes =
            new Dictionary<string, (long, long)>(StringComparer.OrdinalIgnoreCase);
        private bool _hwCpuTempValid;
        private int _lhmCpuHits;
        private bool _hwNetFallbackLogged;
        private string _nvidiaSmi;
        public string LastError = "";

        /// <summary>每完成一轮采样后通知调用方（如首屏立刻刷新，不等下一个 1 秒定时器）。</summary>
        public event Action Sampled;

        public Sensors(Metrics metrics)
        {
            _metrics = metrics;
            _thread = new Thread(Loop);
            _thread.IsBackground = true;
        }

        public void Start()
        {
            lock (_stateLock)
            {
                if (_started || _disposed) return;
                _started = true;
                _thread.Start();
            }
        }

        public void Dispose()
        {
            bool shouldJoin;
            lock (_stateLock)
            {
                if (_disposed) return;
                _disposed = true;
                _stop = true;
                shouldJoin = _started;
            }
            if (shouldJoin)
            {
                try { _thread.Join(1500); } catch { }
            }
        }

        private void Loop()
        {
            // 启动内置硬件传感器引擎与 PerformanceCounter 均放到后台并发预热，
            // 绝不阻塞首帧快速指标（内存/硬盘/网络/音量/显卡/CPU名）。
            LhmSensors.StartInit();
            ThreadPool.QueueUserWorkItem(delegate
            {
                PerformanceCounter u = null;
                PerformanceCounter p = null;
                try
                {
                    u = new PerformanceCounter("Processor Information", "% Processor Utility", "_Total");
                    p = new PerformanceCounter("Processor Information", "% Processor Performance", "_Total");
                    u.NextValue();
                    p.NextValue();
                    lock (_perfLock)
                    {
                        if (_stop || _disposed) { u.Dispose(); p.Dispose(); return; }
                        _cpuUtility = u;
                        _cpuPerformance = p;
                    }
                }
                catch (Exception e)
                {
                    if (u != null) { try { u.Dispose(); } catch (Exception) { } }
                    if (p != null) { try { p.Dispose(); } catch (Exception) { } }
                    LastError = "perfcounter: " + e.Message;
                }
            });

            try
            {
                int tickCount = 0;
                while (!_stop)
                {
                    DateTime t0 = DateTime.UtcNow;
                    bool gotHwCpuUsage = false;
                    bool gotHwCpuClock = false;
                    bool gotHwNet = false;
                    bool gotHwGpu = false;
                    try { RefreshStorage(); }
                    catch (Exception e) { LastError = "storage: " + e.Message; }
                    try { RefreshHwInfo(out gotHwCpuUsage, out gotHwCpuClock, out gotHwNet, out gotHwGpu); }
                    catch (Exception e) { LastError = "hwinfo: " + e.Message; }
                    try { Refresh(gotHwCpuUsage, gotHwCpuClock, gotHwGpu); }
                    catch (Exception e) { LastError = e.Message; }
                    if (!gotHwNet)
                    {
                        if (!_hwNetFallbackLogged)
                        {
                            _hwNetFallbackLogged = true;
                            Trace.TraceWarning("BYMonitor64.dll 未提供网络速率，回退到系统网卡计数器采样。");
                        }
                        try { RefreshNetwork(); }
                        catch (Exception e) { LastError = "net: " + e.Message; }
                    }
                    Action sampled = Sampled;
                    if (sampled != null)
                    {
                        try { sampled(); } catch (Exception) { }
                    }
                    tickCount++;
                    // 前 4 拍加密到 350ms，保证内置传感器就绪后第一时间刷出 CPU 温度/风扇；之后恢复 1000ms。
                    int period = tickCount < 4 ? 350 : 1000;
                    int spent = (int)(DateTime.UtcNow - t0).TotalMilliseconds;
                    int wait = Math.Max(100, period - spent);
                    for (int i = 0; i < wait && !_stop; i += 50) Thread.Sleep(50);
                }
            }
            finally
            {
                PerformanceCounter u, p;
                lock (_perfLock)
                {
                    u = _cpuUtility;
                    p = _cpuPerformance;
                    _cpuUtility = null;
                    _cpuPerformance = null;
                }
                if (u != null) { try { u.Dispose(); } catch (Exception) { } }
                if (p != null) { try { p.Dispose(); } catch (Exception) { } }
            }
        }

        private void RefreshNetwork()
        {
            DateTime now = DateTime.UtcNow;
            // 物理网卡列表几乎不变：每 30 秒才重新枚举一次 GetAllNetworkInterfaces()，其余每秒直接读取已过滤网卡的实时统计。
            if (_cachedNics == null || (now - _lastNicEnumUtc).TotalSeconds >= 30.0)
            {
                System.Net.NetworkInformation.NetworkInterface[] all =
                    System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces();
                List<System.Net.NetworkInformation.NetworkInterface> active =
                    new List<System.Net.NetworkInformation.NetworkInterface>(all.Length);
                for (int i = 0; i < all.Length; i++)
                {
                    System.Net.NetworkInformation.NetworkInterface nic = all[i];
                    if (nic.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
                    if (nic.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Loopback
                        || nic.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Tunnel)
                        continue;
                    string nm = nic.Name ?? "";
                    string desc = nic.Description ?? "";
                    // 跳过 WFP / Npcap / QoS / Hyper-V 过滤驱动虚拟层，避免同一块物理网卡重复累加 5~6 次。
                    if (nm.IndexOf("WFP", StringComparison.OrdinalIgnoreCase) >= 0
                        || nm.IndexOf("Npcap", StringComparison.OrdinalIgnoreCase) >= 0
                        || nm.IndexOf("QoS", StringComparison.OrdinalIgnoreCase) >= 0
                        || nm.IndexOf("Filter", StringComparison.OrdinalIgnoreCase) >= 0
                        || nm.IndexOf("vSwitch", StringComparison.OrdinalIgnoreCase) >= 0
                        || desc.IndexOf("Filter", StringComparison.OrdinalIgnoreCase) >= 0
                        || desc.IndexOf("Virtual Switch", StringComparison.OrdinalIgnoreCase) >= 0)
                        continue;
                    active.Add(nic);
                }
                _cachedNics = active.ToArray();
                _lastNicEnumUtc = now;
            }

            // 按单块网卡 ID 分别记录上拍累计字节，只对"本拍与上拍均存在"的网卡求差：
            // 新接入 USB 网卡/VPN/Wi-Fi 重连时只建立基线，绝不把网卡开机以来的累计流量算成 1 秒毛刺。
            long drx = 0;
            long dtx = 0;
            bool hasBaseline = _lastNetAt != DateTime.MinValue;
            Dictionary<string, (long Rx, long Tx)> currentBytes =
                new Dictionary<string, (long, long)>(_cachedNics.Length, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < _cachedNics.Length; i++)
            {
                try
                {
                    System.Net.NetworkInformation.NetworkInterface nic = _cachedNics[i];
                    string id = string.IsNullOrEmpty(nic.Id) ? (nic.Name ?? i.ToString(CultureInfo.InvariantCulture)) : nic.Id;
                    System.Net.NetworkInformation.IPInterfaceStatistics st = nic.GetIPStatistics();
                    long rx = st.BytesReceived;
                    long tx = st.BytesSent;
                    currentBytes[id] = (rx, tx);
                    if (hasBaseline && _lastNicBytes.TryGetValue(id, out var prev))
                    {
                        if (rx >= prev.Rx) drx += rx - prev.Rx;
                        if (tx >= prev.Tx) dtx += tx - prev.Tx;
                    }
                }
                catch (Exception)
                {
                    // 网卡热拔插/状态变化时下拍触发重新枚举
                    _lastNicEnumUtc = DateTime.MinValue;
                }
            }

            if (hasBaseline)
            {
                double dt = (now - _lastNetAt).TotalSeconds;
                if (dt > 0.1)
                {
                    _metrics.NetDownKbps = (drx / 1024.0) / dt;
                    _metrics.NetUpKbps = (dtx / 1024.0) / dt;
                    _metrics.MarkNetSampled();
                }
            }
            _lastNicBytes.Clear();
            foreach (var kv in currentBytes) _lastNicBytes[kv.Key] = kv.Value;
            _lastNetAt = now;
        }

        /// <summary>
        /// 优先走内置 LibreHardwareMonitor 开源传感器引擎（完全独立，不依赖官方 AIGO 客户端），
        /// 若本机自备了外置 BYMonitor64.dll 亦可补充缺项（如网络速率、FPS）。
        /// </summary>
        private void RefreshHwInfo(out bool gotCpuUsage, out bool gotCpuClock,
                                   out bool gotNet, out bool gotGpu)
        {
            gotCpuUsage = false;
            gotCpuClock = false;
            gotNet = false;
            gotGpu = false;

            HwSnapshot snap;
            bool ok = LhmSensors.TryReadSnapshot(out snap);
            // 若用户自行放置了外置 BYMonitor64.dll，可补充或兜底缺失读数
            HwSnapshot extSnap;
            if (Fans.TryReadSnapshot(out extSnap))
            {
                if (!ok)
                {
                    snap = extSnap;
                    ok = true;
                }
                else
                {
                    if (double.IsNaN(snap.CpuTemp) && !double.IsNaN(extSnap.CpuTemp)) snap.CpuTemp = extSnap.CpuTemp;
                    if (double.IsNaN(snap.CpuPower) && !double.IsNaN(extSnap.CpuPower)) snap.CpuPower = extSnap.CpuPower;
                    if (double.IsNaN(snap.CpuUsage) && !double.IsNaN(extSnap.CpuUsage)) snap.CpuUsage = extSnap.CpuUsage;
                    if (double.IsNaN(snap.CpuClock) && !double.IsNaN(extSnap.CpuClock)) snap.CpuClock = extSnap.CpuClock;
                    if (double.IsNaN(snap.GpuTemp) && !double.IsNaN(extSnap.GpuTemp)) snap.GpuTemp = extSnap.GpuTemp;
                    if (double.IsNaN(snap.GpuHotSpotTemp) && !double.IsNaN(extSnap.GpuHotSpotTemp)) snap.GpuHotSpotTemp = extSnap.GpuHotSpotTemp;
                    if (double.IsNaN(snap.GpuUsage) && !double.IsNaN(extSnap.GpuUsage)) snap.GpuUsage = extSnap.GpuUsage;
                    if (double.IsNaN(snap.GpuClock) && !double.IsNaN(extSnap.GpuClock)) snap.GpuClock = extSnap.GpuClock;
                    if (double.IsNaN(snap.GpuPower) && !double.IsNaN(extSnap.GpuPower)) snap.GpuPower = extSnap.GpuPower;
                    if (snap.GpuFanRpm < 0 && extSnap.GpuFanRpm >= 0) snap.GpuFanRpm = extSnap.GpuFanRpm;
                    if (double.IsNaN(snap.DiskTemp) && !double.IsNaN(extSnap.DiskTemp)) snap.DiskTemp = extSnap.DiskTemp;
                    if (double.IsNaN(snap.Fps) && !double.IsNaN(extSnap.Fps)) snap.Fps = extSnap.Fps;
                    if (snap.BoardTemp < 0 && extSnap.BoardTemp > 0) snap.BoardTemp = extSnap.BoardTemp;
                    if (snap.Fans.Count == 0 && extSnap.Fans.Count > 0) snap.Fans.AddRange(extSnap.Fans);
                    if (!snap.HasNet && extSnap.HasNet)
                    {
                        snap.HasNet = true;
                        snap.NetDownKbps = extSnap.NetDownKbps;
                        snap.NetUpKbps = extSnap.NetUpKbps;
                    }
                }
            }
            if (!ok) return;

            bool gotAny = false;
            if (!double.IsNaN(snap.CpuTemp) && snap.CpuTemp > 0 && snap.CpuTemp < 140)
            {
                // 保留原始浮点摄氏度，避免先取整再转华氏引入二次量化误差；显示侧统一按官方 Math.Floor 截断。
                _metrics.CpuTemp = snap.CpuTemp;
                _hwCpuTempValid = true;
                gotAny = true;
            }
            else
            {
                // 若先前走的是硬件传感器而本轮失效，清空为 NaN；若原本就在用 ACPI 兜底，不抹掉 ACPI 温度。
                if (_hwCpuTempValid) _metrics.CpuTemp = double.NaN;
                _hwCpuTempValid = false;
            }
            if (!double.IsNaN(snap.CpuPower) && snap.CpuPower >= 0)
            {
                _metrics.CpuPower = snap.CpuPower;
                gotAny = true;
            }
            else { _metrics.CpuPower = double.NaN; }
            if (!double.IsNaN(snap.CpuUsage) && snap.CpuUsage >= 0)
            {
                _metrics.CpuUsage = Math.Min(100, snap.CpuUsage);
                gotCpuUsage = true;
                gotAny = true;
            }
            if (!double.IsNaN(snap.CpuClock) && snap.CpuClock > 0)
            {
                _metrics.CpuFreq = snap.CpuClock;
                gotCpuClock = true;
                gotAny = true;
            }
            if (!double.IsNaN(snap.CpuVoltage) && snap.CpuVoltage > 0)
            {
                _metrics.CpuVoltage = Math.Round(snap.CpuVoltage, 3);
                gotAny = true;
            }
            else { _metrics.CpuVoltage = double.NaN; }

            if (!string.IsNullOrEmpty(snap.GpuName))
            {
                _metrics.GpuName = snap.GpuName;
                gotAny = true;
            }
            if (!double.IsNaN(snap.GpuTemp) && snap.GpuTemp > 0 && snap.GpuTemp < 140)
            {
                _metrics.GpuTemp = snap.GpuTemp;
                gotGpu = true;
                gotAny = true;
            }
            else { _metrics.GpuTemp = double.NaN; }
            if (!double.IsNaN(snap.GpuVoltage) && snap.GpuVoltage > 0)
            {
                _metrics.GpuVoltage = Math.Round(snap.GpuVoltage, 3);
                gotAny = true;
            }
            else { _metrics.GpuVoltage = double.NaN; }
            if (!double.IsNaN(snap.GpuHotSpotTemp) && snap.GpuHotSpotTemp > 0 && snap.GpuHotSpotTemp < 140)
            {
                _metrics.GpuHotSpotTemp = snap.GpuHotSpotTemp;
                gotAny = true;
            }
            else { _metrics.GpuHotSpotTemp = double.NaN; }
            if (!double.IsNaN(snap.DiskTemp) && snap.DiskTemp > 0 && snap.DiskTemp < 120)
            {
                _metrics.DiskTemp = snap.DiskTemp;
                gotAny = true;
            }
            else { _metrics.DiskTemp = double.NaN; }
            _metrics.MemTemp = (!double.IsNaN(snap.MemTemp) && snap.MemTemp > 0 && snap.MemTemp < 120) ? snap.MemTemp : double.NaN;
            _metrics.DiskActivity = (!double.IsNaN(snap.DiskActivity) && snap.DiskActivity >= 0) ? Math.Min(100, snap.DiskActivity) : double.NaN;
            _metrics.DiskReadKbps = (!double.IsNaN(snap.DiskReadKbps) && snap.DiskReadKbps >= 0) ? snap.DiskReadKbps : double.NaN;
            _metrics.DiskWriteKbps = (!double.IsNaN(snap.DiskWriteKbps) && snap.DiskWriteKbps >= 0) ? snap.DiskWriteKbps : double.NaN;
            if (!double.IsNaN(snap.Fps) && snap.Fps >= 0)
            {
                _metrics.Fps = snap.Fps;
                gotAny = true;
            }
            else { _metrics.Fps = double.NaN; }
            if (!double.IsNaN(snap.GpuUsage) && snap.GpuUsage >= 0)
            {
                _metrics.GpuUsage = Math.Min(100, snap.GpuUsage);
                gotAny = true;
            }
            else { _metrics.GpuUsage = double.NaN; }
            if (!double.IsNaN(snap.GpuClock) && snap.GpuClock > 0)
            {
                _metrics.GpuFreq = snap.GpuClock;
                gotAny = true;
            }
            else { _metrics.GpuFreq = double.NaN; }
            if (!double.IsNaN(snap.GpuPower) && snap.GpuPower >= 0)
            {
                _metrics.GpuPower = snap.GpuPower;
                gotAny = true;
            }
            else { _metrics.GpuPower = double.NaN; }

            double pumpMax = -1;
            double cpuFanMax = -1;
            double boardFanMax = -1;
            double gpuFanMax = snap.GpuFanRpm;

            foreach (FanReading f in snap.Fans)
            {
                // 允许 0 RPM，避免风扇停转时冻结在上一次非零转速。
                if (double.IsNaN(f.Value) || double.IsInfinity(f.Value) || f.Value < 0) continue;
                bool isRpm = f.Type == 0 || f.Type == 3 || f.Type == 4;
                if (!isRpm) continue;

                string fn = f.Name ?? "";
                bool isPump = f.Type == 3
                    || fn.IndexOf("Pump", StringComparison.OrdinalIgnoreCase) >= 0
                    || fn.IndexOf("AIO", StringComparison.OrdinalIgnoreCase) >= 0;
                if (isPump)
                {
                    if (f.Value > pumpMax) pumpMax = f.Value;
                    continue;
                }
                if (f.OnBoard == 0)
                {
                    if (f.Value > gpuFanMax) gpuFanMax = f.Value;
                    continue;
                }
                if (fn.IndexOf("CPU", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    if (f.Value > cpuFanMax) cpuFanMax = f.Value;
                }
                if (f.Value > boardFanMax) boardFanMax = f.Value;
            }

            // OSD 数据源 "CPU Fan Speed" 与 "Pump Speed" 严格区分，互不混写；
            // 状态概览页单仪表盘在 OverviewPanel 侧自行按官方逻辑优先显示水泵再回退 CPU 风扇。
            double chosenCpuFan = cpuFanMax >= 0 ? cpuFanMax : boardFanMax;

            _metrics.Fans = snap.Fans;
            _metrics.PumpFan = pumpMax >= 0 ? pumpMax : -1;
            _metrics.CpuFan = chosenCpuFan >= 0 ? chosenCpuFan : -1;
            _metrics.GpuFan = gpuFanMax >= 0 ? gpuFanMax : -1;
            _metrics.BoardTemp = snap.BoardTemp > 0 ? snap.BoardTemp : -1;
            if (pumpMax >= 0 || chosenCpuFan >= 0 || gpuFanMax >= 0 || snap.BoardTemp > 0) gotAny = true;

            if (snap.HasNet)
            {
                _metrics.NetDownKbps = Math.Max(0, snap.NetDownKbps);
                _metrics.NetUpKbps = Math.Max(0, snap.NetUpKbps);
                gotNet = true;
                _metrics.MarkNetSampled();
            }

            if (gotAny)
            {
                _metrics.Now = DateTime.Now;
                _metrics.MarkHwSampled();
            }
        }

        private bool _staticHardwareQueried;

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX s);

        /// <summary>
        /// 概览页的内存/磁盘：直接走 Win32 GlobalMemoryStatusEx + DriveInfo（耗时 < 1 ms，不走慢 WMI），
        /// 5 秒采一次；硬盘/主板型号这种静态信息只在后台一次性查一次。
        /// </summary>
        private void RefreshStorage()
        {
            if ((DateTime.UtcNow - _lastStorage).TotalSeconds < 5) return;
            _lastStorage = DateTime.UtcNow;

            bool gotStorage = false;
            try
            {
                MEMORYSTATUSEX st = new MEMORYSTATUSEX();
                st.dwLength = (uint)System.Runtime.InteropServices.Marshal.SizeOf(typeof(MEMORYSTATUSEX));
                if (GlobalMemoryStatusEx(ref st) && st.ullTotalPhys > 0)
                {
                    double totalMb = st.ullTotalPhys / (1024.0 * 1024.0);
                    double availMb = st.ullAvailPhys / (1024.0 * 1024.0);
                    _metrics.MemTotalMb = totalMb;
                    _metrics.MemUsedMb = Math.Max(0, totalMb - availMb);
                    _metrics.MemLoad = _metrics.MemUsedMb * 100.0 / totalMb;
                    gotStorage = true;
                }
            }
            catch (Exception) { }

            try
            {
                string sysRoot = "";
                try { sysRoot = System.IO.Path.GetPathRoot(Environment.SystemDirectory) ?? ""; } catch (Exception) { }
                double primarySize = 0;
                double primaryFree = 0;
                double fallbackSize = 0;
                double fallbackFree = 0;
                Dictionary<string, double> driveLoads = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                foreach (System.IO.DriveInfo d in System.IO.DriveInfo.GetDrives())
                {
                    try
                    {
                        if (d.DriveType != System.IO.DriveType.Fixed || !d.IsReady) continue;
                        double dSize = d.TotalSize;
                        double dFree = d.TotalFreeSpace;
                        string devId = d.Name.TrimEnd('\\');
                        if (devId.Length > 0 && dSize > 0)
                            driveLoads[devId] = (dSize - dFree) * 100.0 / dSize;

                        // Main HardDisk * 对齐官方 primaryDisk*：取系统主盘（如 C:\），找不到才回退首个固定盘。
                        if (primarySize <= 0 && !string.IsNullOrEmpty(sysRoot)
                            && string.Equals(d.Name, sysRoot, StringComparison.OrdinalIgnoreCase))
                        {
                            primarySize = dSize;
                            primaryFree = dFree;
                        }
                        else if (fallbackSize <= 0 && dSize > 0)
                        {
                            fallbackSize = dSize;
                            fallbackFree = dFree;
                        }
                    }
                    catch (Exception) { /* 单块加密锁定/拔出盘不影响其余健康盘符统计 */ }
                }
                _metrics.ReplaceDriveLoads(driveLoads);
                double chosenSize = primarySize > 0 ? primarySize : fallbackSize;
                double chosenFree = primarySize > 0 ? primaryFree : fallbackFree;
                if (chosenSize > 0)
                {
                    _metrics.DiskTotalGb = chosenSize / (1024.0 * 1024.0 * 1024.0);
                    _metrics.DiskUsedGb = (chosenSize - chosenFree) / (1024.0 * 1024.0 * 1024.0);
                    _metrics.DiskLoad = (chosenSize - chosenFree) * 100.0 / chosenSize;
                    gotStorage = true;
                }
            }
            catch (Exception) { }

            if (gotStorage) _metrics.MarkStorageSampled();

            if (!_staticHardwareQueried)
            {
                _staticHardwareQueried = true;
                ThreadPool.QueueUserWorkItem(delegate
                {
                    try
                    {
                        if (string.IsNullOrEmpty(_metrics.DiskName))
                        {
                            using (ManagementObjectSearcher ds = new ManagementObjectSearcher("SELECT Model FROM Win32_DiskDrive"))
                            using (ManagementObjectCollection drs = ds.Get())
                            {
                                foreach (ManagementObject mo in drs)
                                {
                                    using (mo)
                                    {
                                        string model = Convert.ToString(mo["Model"], CultureInfo.InvariantCulture);
                                        if (!string.IsNullOrEmpty(model)) { _metrics.DiskName = model.Trim(); break; }
                                    }
                                }
                            }
                        }
                        if (string.IsNullOrEmpty(_metrics.MotherboardName))
                        {
                            using (ManagementObjectSearcher bs = new ManagementObjectSearcher("SELECT Product FROM Win32_BaseBoard"))
                            using (ManagementObjectCollection brs = bs.Get())
                            {
                                foreach (ManagementObject mo in brs)
                                {
                                    using (mo)
                                    {
                                        string prod = Convert.ToString(mo["Product"], CultureInfo.InvariantCulture);
                                        if (!string.IsNullOrEmpty(prod)) { _metrics.MotherboardName = prod.Trim(); break; }
                                    }
                                }
                            }
                        }
                    }
                    catch (Exception) { }
                });
            }
        }

        private void Refresh(bool gotHwCpuUsage, bool gotHwCpuClock, bool gotHwGpu)
        {
            _metrics.Now = DateTime.Now;
            bool gotAny = false;

            PerformanceCounter cpuUtil = null, cpuPerf = null;
            if (gotHwCpuUsage && gotHwCpuClock)
            {
                // 内置 LHM 已稳定提供 CPU 占用与主频后，释放兜底 PerformanceCounter 及其 PDH/注册表句柄。
                if (++_lhmCpuHits >= 3)
                {
                    PerformanceCounter dropU, dropP;
                    lock (_perfLock)
                    {
                        dropU = _cpuUtility;
                        dropP = _cpuPerformance;
                        _cpuUtility = null;
                        _cpuPerformance = null;
                    }
                    if (dropU != null) { try { dropU.Dispose(); } catch (Exception) { } }
                    if (dropP != null) { try { dropP.Dispose(); } catch (Exception) { } }
                }
            }
            else
            {
                _lhmCpuHits = 0;
                lock (_perfLock)
                {
                    cpuUtil = _cpuUtility;
                    cpuPerf = _cpuPerformance;
                }
            }
            if (cpuUtil != null && !gotHwCpuUsage)
            {
                _metrics.CpuUsage = Math.Max(0, Math.Min(100, cpuUtil.NextValue()));
                gotAny = true;
            }

            if (cpuPerf != null && _maxClock > 0 && !gotHwCpuClock)
            {
                _metrics.CpuFreq = cpuPerf.NextValue() / 100.0 * _maxClock;
                gotAny = true;
            }

            // Win32_Processor 型号/基础频率开机后不变，只查一次；后续仅在缺少硬件温度时才每 30 秒回退查 ACPI 热区。
            if (!_wmiReady || (!_hwCpuTempValid && (DateTime.UtcNow - _lastWmi).TotalSeconds > 30))
            {
                if (RefreshWmi()) gotAny = true;
                _lastWmi = DateTime.UtcNow;
            }

            // 如果内置传感器尚未拿到显卡名或显卡数据，再用 nvidia-smi 兜底（失败时退避 30 秒，防止双显/休眠本子每秒狂起子进程）。
            if ((!gotHwGpu || string.IsNullOrEmpty(_metrics.GpuName))
                && (_lastNvidiaFailUtc == DateTime.MinValue || (DateTime.UtcNow - _lastNvidiaFailUtc).TotalSeconds >= 30.0))
            {
                if (RefreshNvidia()) gotAny = true;
                else _lastNvidiaFailUtc = DateTime.UtcNow;
            }

            double vol;
            if (AudioVolume.TryRead(out vol))
            {
                // 系统音量独立刷新 AudioSampledAt，不会掩盖硬件传感器（HwStale）断采。
                _metrics.Volume = vol;
                _metrics.MarkAudioSampled();
            }
            else
            {
                _metrics.Volume = double.NaN;
            }

            // 只有真正采到至少一项硬件传感器读数才刷新 HwSampledAt，全失败时让 HwStale 生效。
            if (gotAny) _metrics.MarkHwSampled();
        }

        private bool RefreshWmi()
        {
            bool got = false;
            if (!_wmiReady)
            {
                try
                {
                    using (ManagementObjectSearcher s = new ManagementObjectSearcher(
                        "SELECT Name, MaxClockSpeed FROM Win32_Processor"))
                    using (ManagementObjectCollection results = s.Get())
                    {
                        foreach (ManagementObject o in results)
                        {
                            using (o)
                            {
                                if (!got)
                                {
                                    _cpuName = ShortCpuName(Convert.ToString(o["Name"], CultureInfo.InvariantCulture));
                                    _maxClock = Convert.ToDouble(o["MaxClockSpeed"], CultureInfo.InvariantCulture);
                                    got = true;
                                }
                            }
                        }
                    }
                    if (_cpuName.Length > 0) _metrics.CpuName = _cpuName;
                    _wmiReady = true;
                }
                catch (Exception e) { LastError = "wmi cpu: " + e.Message; }
            }

            // 仅在 BYMonitor64.dll 未提供 CPU 温度时才回退 ACPI 热区（避免假 27°C 覆盖真实传感器）。
            if (!_hwCpuTempValid)
            {
                try
                {
                    ManagementScope scope = new ManagementScope(@"\\.\root\WMI");
                    ObjectQuery query = new ObjectQuery("SELECT CurrentTemperature FROM MSAcpi_ThermalZoneTemperature");
                    using (ManagementObjectSearcher s = new ManagementObjectSearcher(scope, query))
                    using (ManagementObjectCollection results = s.Get())
                    {
                        bool found = false;
                        foreach (ManagementObject o in results)
                        {
                            using (o)
                            {
                                if (found) continue;
                                double deci = Convert.ToDouble(o["CurrentTemperature"], CultureInfo.InvariantCulture);
                                double c = deci / 10.0 - 273.15;
                                if (c > 0 && c < 150)
                                {
                                    _metrics.CpuTemp = c;
                                    found = true;
                                    got = true;
                                }
                            }
                        }
                    }
                }
                catch { /* 台式主板无 ACPI 热区时保留 NaN / 上次有效值 */ }
            }
            return got;
        }

        /// <summary>
        /// WMI 给的是带包装后缀的营销名（"AMD Ryzen 9 9950X3D 16-Core Processor"），
        /// 官方 OSD 只显示营销名本身。
        /// </summary>
        private static string ShortCpuName(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return raw;
            string s = raw.Trim();
            s = s.Replace("(R)", "").Replace("(TM)", "").Replace("(tm)", "");
            string[] suffixes = { " Processor", " CPU", " APU" };
            foreach (string suf in suffixes)
                if (s.EndsWith(suf, StringComparison.OrdinalIgnoreCase)) s = s.Substring(0, s.Length - suf.Length);
            // "9950X3D 16-Core" / "13900K 24-Core" 这种尾巴
            int i = s.LastIndexOf(" ", StringComparison.Ordinal);
            if (i > 0 && s.Substring(i + 1).EndsWith("-Core", StringComparison.OrdinalIgnoreCase))
                s = s.Substring(0, i);
            return s.Trim();
        }
        private bool RefreshNvidia()
        {
            if (_nvidiaSmi == null)
            {
                string windir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                string candidate = System.IO.Path.Combine(windir, "System32", "nvidia-smi.exe");
                _nvidiaSmi = System.IO.File.Exists(candidate) ? candidate : "";
            }
            if (_nvidiaSmi.Length == 0) return false;

            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(_nvidiaSmi,
                    "--query-gpu=name,temperature.gpu,utilization.gpu,clocks.sm,power.draw --format=csv,noheader,nounits");
                psi.UseShellExecute = false;
                psi.RedirectStandardOutput = true;
                psi.CreateNoWindow = true;
                using (Process p = Process.Start(psi))
                {
                    if (p == null) return false;
                    // 异步收首行再限时等待退出，防止驱动卡顿时 ReadLine 永久阻塞整个采集线程。
                    string firstLine = null;
                    p.OutputDataReceived += delegate(object sender, DataReceivedEventArgs e)
                    {
                        if (firstLine == null && !string.IsNullOrEmpty(e.Data)) firstLine = e.Data;
                    };
                    p.BeginOutputReadLine();
                    if (!p.WaitForExit(800))
                    {
                        try { p.Kill(); } catch { }
                        return false;
                    }
                    p.WaitForExit();
                    if (string.IsNullOrEmpty(firstLine)) return false;
                    string[] f = firstLine.Split(',');
                    if (f.Length < 5) return false;
                    _metrics.GpuName = f[0].Trim();
                    _metrics.GpuTemp = Num(f[1]);
                    _metrics.GpuUsage = Num(f[2]);
                    _metrics.GpuFreq = Num(f[3]);
                    _metrics.GpuPower = Num(f[4]);
                    return true;
                }
            }
            catch (Exception e) { LastError = "nvidia-smi: " + e.Message; return false; }
        }

        private static double Num(string s)
        {
            double v;
            return double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v)
                ? v
                : double.NaN;
        }
    }
}

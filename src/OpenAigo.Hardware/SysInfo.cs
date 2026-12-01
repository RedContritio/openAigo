// 实时快照与规格串：原生内存/电源查询、处理器频率、总量与转义。

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Management;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using OpenAigo.Core;

namespace OpenAigo.Hardware
{
    public static partial class SysInfo
    {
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

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX buffer);

        // CallNtPowerInformation(ProcessorInformation) 是任务管理器拿主频的同一个接口，
        // 不需要驱动：MaxMhz 是额定频率（HFM），MhzLimit 是当前上限（睿频封顶）。
        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESSOR_POWER_INFORMATION
        {
            public uint Number;
            public uint MaxMhz;
            public uint CurrentMhz;
            public uint MhzLimit;
            public uint MaxIdleState;
            public uint CurrentIdleState;
        }

        [DllImport("powrprof.dll")]
        private static extern uint CallNtPowerInformation(int informationLevel,
            IntPtr inputBuffer, uint inputBufferSize, IntPtr outputBuffer, uint outputBufferSize);

        /// <summary>主显示器分辨率（0 = SM_CXSCREEN，1 = SM_CYSCREEN）。</summary>
        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int index);

        /// <summary>额定频率与当前上限（MHz）；取不到时返回 0。</summary>
        private static void ProcessorPower(out uint ratedMhz, out uint limitMhz)
        {
            ratedMhz = 0;
            limitMhz = 0;
            try
            {
                int cores = Environment.ProcessorCount;
                int size = Marshal.SizeOf(typeof(PROCESSOR_POWER_INFORMATION));
                IntPtr buf = Marshal.AllocHGlobal(size * cores);
                try
                {
                    if (CallNtPowerInformation(11, IntPtr.Zero, 0, buf, (uint)(size * cores)) != 0)
                        return;
                    for (int i = 0; i < cores; i++)
                    {
                        PROCESSOR_POWER_INFORMATION info = (PROCESSOR_POWER_INFORMATION)Marshal.PtrToStructure(
                            new IntPtr(buf.ToInt64() + (long)i * size),
                            typeof(PROCESSOR_POWER_INFORMATION));
                        if (info.MaxMhz > ratedMhz) ratedMhz = info.MaxMhz;
                        if (info.MhzLimit > limitMhz) limitMhz = info.MhzLimit;
                    }
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            catch (Exception) { }
        }

        private static readonly object NetLock = new object();
        private static long _lastRx, _lastTx;
        private static DateTime _lastNet = DateTime.MinValue;

        /// <summary>一份 JSON 快照，字段与官方负载逐一对得上。</summary>
        public static string Snapshot(Metrics m)
        {
            double totalMb = 0, usedMb = 0, load = 0;
            MEMORYSTATUSEX mem = new MEMORYSTATUSEX();
            mem.dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
            if (GlobalMemoryStatusEx(ref mem) && mem.ullTotalPhys > 0)
            {
                totalMb = mem.ullTotalPhys / 1048576.0;
                double availMb = mem.ullAvailPhys / 1048576.0;
                usedMb = Math.Max(0, totalMb - availMb);
                load = usedMb * 100.0 / totalMb;
            }

            double down = 0, up = 0;
            // 优先复用 Sensors 已过滤虚拟网卡并折算好的 KB/s 读数（与官方 STATE all 单位 KB/s 对齐）；
            // 单独跑 CLI --sysinfo 且尚未采样时再自己读网卡字节并除以 1024 换算成 KB/s。
            if (m != null && !m.NetStale && !double.IsNaN(m.NetDownKbps) && !double.IsNaN(m.NetUpKbps))
            {
                down = Math.Max(0, m.NetDownKbps);
                up = Math.Max(0, m.NetUpKbps);
            }
            else
            {
                long rx = 0, tx = 0;
                try
                {
                    foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
                    {
                        if (nic.OperationalStatus != OperationalStatus.Up) continue;
                        if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback
                            || nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel)
                            continue;
                        string nm = nic.Name ?? "";
                        string desc = nic.Description ?? "";
                        if (nm.IndexOf("WFP", StringComparison.OrdinalIgnoreCase) >= 0
                            || nm.IndexOf("Npcap", StringComparison.OrdinalIgnoreCase) >= 0
                            || nm.IndexOf("QoS", StringComparison.OrdinalIgnoreCase) >= 0
                            || nm.IndexOf("Filter", StringComparison.OrdinalIgnoreCase) >= 0
                            || nm.IndexOf("vSwitch", StringComparison.OrdinalIgnoreCase) >= 0
                            || desc.IndexOf("Filter", StringComparison.OrdinalIgnoreCase) >= 0
                            || desc.IndexOf("Virtual Switch", StringComparison.OrdinalIgnoreCase) >= 0)
                            continue;
                        IPInterfaceStatistics st = nic.GetIPStatistics();
                        rx += st.BytesReceived;
                        tx += st.BytesSent;
                    }
                }
                catch (Exception) { }
                DateTime now = DateTime.UtcNow;
                lock (NetLock)
                {
                    if (_lastNet != DateTime.MinValue)
                    {
                        double secs = (now - _lastNet).TotalSeconds;
                        if (secs > 0.2)
                        {
                            down = rx >= _lastRx ? ((rx - _lastRx) / 1024.0) / secs : 0;
                            up = tx >= _lastTx ? ((tx - _lastTx) / 1024.0) / secs : 0;
                        }
                    }
                    _lastRx = rx; _lastTx = tx; _lastNet = now;
                }
            }

            double diskTotal = 0, diskUsed = 0;
            try
            {
                foreach (System.IO.DriveInfo d in System.IO.DriveInfo.GetDrives())
                {
                    try
                    {
                        if (d.DriveType != System.IO.DriveType.Fixed || !d.IsReady) continue;
                        diskTotal += d.TotalSize / 1073741824.0;
                        diskUsed += (d.TotalSize - d.TotalFreeSpace) / 1073741824.0;
                    }
                    catch (Exception) { }
                }
            }
            catch (Exception) { }

            using (System.IO.MemoryStream ms = new System.IO.MemoryStream())
            {
                using (System.Text.Json.Utf8JsonWriter w = Json.CreateWriter(ms))
                {
                    w.WriteStartObject();

                    w.WriteStartObject("network");
                    w.WriteNumber("upload", Finite(up));
                    w.WriteNumber("download", Finite(down));
                    w.WriteEndObject();

                    w.WriteStartObject("memory");
                    w.WriteNumber("total", Finite(totalMb));
                    w.WriteNumber("used", Finite(usedMb));
                    w.WriteNumber("load", Finite(load));
                    w.WriteNumber("temperature", Finite(m != null ? m.MemTemp : 0));
                    w.WriteNumber("speed", ReadMemorySpeedMhz());
                    w.WriteEndObject();

                    w.WriteStartObject("cpu");
                    w.WriteNumber("load", Finite(m != null ? m.CpuUsage : 0));
                    w.WriteNumber("temperature", Finite(m != null ? m.CpuTemp : 0));
                    w.WriteNumber("speedAverage", Finite(m != null ? m.CpuFreq : 0));
                    w.WriteNumber("power", Finite(m != null ? m.CpuPower : 0));
                    w.WriteNumber("voltage", Finite(m != null ? m.CpuVoltage : 0));
                    w.WriteNumber("usage", Finite(m != null ? m.CpuUsage : 0));
                    w.WriteEndObject();

                    w.WriteStartObject("gpu");
                    w.WriteNumber("load", Finite(m != null ? m.GpuUsage : 0));
                    w.WriteNumber("temperature", Finite(m != null ? m.GpuTemp : 0));
                    w.WriteNumber("fan", Finite(m != null && m.GpuFan > 0 ? m.GpuFan : 0));
                    w.WriteNumber("speed", Finite(m != null ? m.GpuFreq : 0));
                    w.WriteNumber("power", Finite(m != null ? m.GpuPower : 0));
                    w.WriteNumber("voltage", Finite(m != null ? m.GpuVoltage : 0));
                    w.WriteNumber("hotTemperature", Finite(m != null ? m.GpuHotSpotTemp : 0));
                    w.WriteNumber("framerate", Finite(m != null ? m.Fps : 0));
                    w.WriteEndObject();

                    w.WriteStartObject("disk");
                    w.WriteNumber("total", Finite(diskTotal));
                    w.WriteNumber("used", Finite(diskUsed));
                    w.WriteNumber("load", Finite(diskTotal > 0 ? diskUsed * 100 / diskTotal : 0));
                    w.WriteNumber("activity", Finite(m != null ? m.DiskActivity : 0));
                    w.WriteNumber("temperature", Finite(m != null ? m.DiskTemp : 0));
                    w.WriteNumber("readSpeed", Finite(m != null ? m.DiskReadKbps : 0));
                    w.WriteNumber("writeSpeed", Finite(m != null ? m.DiskWriteKbps : 0));
                    w.WriteEndObject();

                    w.WriteStartArray("fans");
                    if (m != null && m.Fans != null)
                    {
                        foreach (FanReading f in m.Fans)
                        {
                            if (f == null) continue;
                            string fanName = f.Name ?? "";
                            string fanType = f.Type == 3
                                || fanName.IndexOf("Pump", StringComparison.OrdinalIgnoreCase) >= 0
                                || fanName.IndexOf("AIO", StringComparison.OrdinalIgnoreCase) >= 0
                                ? "Pump"
                                : fanName.IndexOf("Chassis", StringComparison.OrdinalIgnoreCase) >= 0
                                    ? "Chassis"
                                    : "Fan";
                            w.WriteStartObject();
                            w.WriteBoolean("onBoard", f.OnBoard != 0);
                            w.WriteString("type", fanType);
                            w.WriteString("name", fanName);
                            w.WriteNumber("value", Finite(f.Value));
                            w.WriteEndObject();
                        }
                    }
                    w.WriteEndArray();

                    w.WriteStartObject("motherboard");
                    w.WriteNumber("temperature", Finite(m != null && m.BoardTemp > 0 ? m.BoardTemp : 0));
                    w.WriteEndObject();

                    w.WriteNumber("timestamp", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                    w.WriteEndObject();
                }
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }


        /// <summary>
        /// 官方 sysinfoSpec:spec / deviceName / osVersion / osRelease / osArch 的本地实现。
        /// CPU/GPU 名称优先取 store.json 里的 specCPU / specGPU（官方也是这么缓存厂商字符串的）。
        /// </summary>
        public static string Spec(Metrics m, string storeCpu, string storeGpu)
        {
            using (System.IO.MemoryStream ms = new System.IO.MemoryStream())
            {
                using (System.Text.Json.Utf8JsonWriter w = Json.CreateWriter(ms))
                {
                    w.WriteStartObject();
                    w.WriteString("deviceName", Environment.MachineName);
                    w.WriteString("osVersion", Environment.OSVersion.VersionString);
                    w.WriteString("osRelease", Environment.OSVersion.Version.ToString());
                    w.WriteString("osArch", Environment.Is64BitOperatingSystem ? "x64" : "x86");
                    string cpuName = !string.IsNullOrEmpty(storeCpu) ? storeCpu : (m != null ? (m.CpuName ?? "") : "");
                    string gpuName = !string.IsNullOrEmpty(storeGpu) ? storeGpu : (m != null ? (m.GpuName ?? "") : "");
                    w.WriteString("cpuName", cpuName);
                    w.WriteString("gpuName", gpuName);
                    w.WriteNumber("cores", Environment.ProcessorCount);
                    w.WriteNumber("memoryMb", Finite(TotalMemoryMb()));
                    w.WriteEndObject();
                }
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }

        private static double TotalMemoryMb()
        {
            MEMORYSTATUSEX mem = new MEMORYSTATUSEX();
            mem.dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
            return GlobalMemoryStatusEx(ref mem) ? mem.ullTotalPhys / 1048576.0 : 0;
        }

        private static int _cachedMemSpeed = -1;

        private static int ReadMemorySpeedMhz()
        {
            if (_cachedMemSpeed >= 0) return _cachedMemSpeed;
            int speed = 0;
            try
            {
                using (ManagementObjectSearcher s = new ManagementObjectSearcher(
                    "SELECT ConfiguredClockSpeed,Speed FROM Win32_PhysicalMemory"))
                using (ManagementObjectCollection results = s.Get())
                {
                    foreach (ManagementObject mo in results)
                    {
                        using (mo)
                        {
                            int v = 0;
                            if (mo["ConfiguredClockSpeed"] != null)
                                int.TryParse(Convert.ToString(mo["ConfiguredClockSpeed"], CultureInfo.InvariantCulture), out v);
                            if (v <= 0 && mo["Speed"] != null)
                                int.TryParse(Convert.ToString(mo["Speed"], CultureInfo.InvariantCulture), out v);
                            if (v > speed) speed = v;
                        }
                    }
                }
            }
            catch (Exception) { }
            _cachedMemSpeed = speed;
            return speed;
        }

        private static double Finite(double v)
        {
            return (double.IsNaN(v) || double.IsInfinity(v)) ? 0 : Math.Round(v, 3);
        }
    }
}


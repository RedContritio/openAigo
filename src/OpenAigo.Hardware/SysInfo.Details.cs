// 硬件明细：八类目强类型 HardwareSpec、多显示器真实分辨率、内存条与硬盘子组。

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml.Linq;
using OpenAigo.Core;

namespace OpenAigo.Hardware
{
    public static partial class SysInfo
    {
        private static readonly object DetailsCacheLock = new object();
        private static System.Threading.Tasks.Task<HardwareSpec> _detailsSpecTask;

        private const int DISPLAY_DEVICE_ACTIVE = 0x00000001;
        private const int ENUM_CURRENT_SETTINGS = -1;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DISPLAY_DEVICE
        {
            public int cb;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string DeviceName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string DeviceString;
            public int StateFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string DeviceID;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string DeviceKey;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DEVMODE
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string dmDeviceName;
            public ushort dmSpecVersion;
            public ushort dmDriverVersion;
            public ushort dmSize;
            public ushort dmDriverExtra;
            public uint dmFields;
            public int dmPositionX;
            public int dmPositionY;
            public uint dmDisplayOrientation;
            public uint dmDisplayFixedOutput;
            public short dmColor;
            public short dmDuplex;
            public short dmYResolution;
            public short dmTTOption;
            public short dmCollate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string dmFormName;
            public ushort dmLogPixels;
            public uint dmBitsPerPel;
            public uint dmPelsWidth;
            public uint dmPelsHeight;
            public uint dmDisplayFlags;
            public uint dmDisplayFrequency;
            public uint dmICMMethod;
            public uint dmICMIntent;
            public uint dmMediaType;
            public uint dmDitherType;
            public uint dmReserved1;
            public uint dmReserved2;
            public uint dmPanningWidth;
            public uint dmPanningHeight;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool EnumDisplayDevices(string lpDevice, uint iDevNum, ref DISPLAY_DEVICE lpDisplayDevice, uint dwFlags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool EnumDisplaySettings(string lpszDeviceName, int iModeNum, ref DEVMODE lpDevMode);

        private sealed class ActiveDisplayInfo
        {
            public string AdapterName;
            public string MonitorDeviceId;
            public string MonitorName;
            public string Resolution;
            public bool Matched;
        }

        /// <summary>
        /// 应用启动时在后台提前预加载八类目硬件详情（对齐官方 initDetails），
        /// 点开「硬件信息」页时直接命中缓存瞬开。
        /// </summary>
        public static void PreloadDetails()
        {
            EnsureDetailsTask();
        }

        private static System.Threading.Tasks.Task<HardwareSpec> EnsureDetailsTask()
        {
            lock (DetailsCacheLock)
            {
                bool needsRetry = _detailsSpecTask == null
                    || _detailsSpecTask.IsFaulted
                    || _detailsSpecTask.IsCanceled
                    || (_detailsSpecTask.IsCompletedSuccessfully
                        && (_detailsSpecTask.Result == null || !_detailsSpecTask.Result.HasAnyData));
                if (needsRetry)
                    _detailsSpecTask = System.Threading.Tasks.Task.Run(ComputeDetailsSpec);
                return _detailsSpecTask;
            }
        }

        /// <summary>如果预加载已完成，立即返回缓存强类型规格（0 ms 瞬开，不闪「正在读取」）。</summary>
        public static bool TryGetCachedDetailsSpec(out HardwareSpec spec)
        {
            System.Threading.Tasks.Task<HardwareSpec> t;
            lock (DetailsCacheLock) t = _detailsSpecTask;
            if (t != null && t.IsCompletedSuccessfully && t.Result != null && t.Result.HasAnyData)
            {
                spec = t.Result;
                return true;
            }
            spec = null;
            return false;
        }

        /// <summary>返回八类目强类型硬件详情（带进程级预加载缓存）。</summary>
        public static HardwareSpec DetailsSpec()
        {
            return EnsureDetailsTask().GetAwaiter().GetResult() ?? new HardwareSpec();
        }

        /// <summary>如果预加载已完成，立即返回缓存 JSON（供 CLI 与旧调用方使用）。</summary>
        public static bool TryGetCachedDetails(out string json)
        {
            HardwareSpec spec;
            if (TryGetCachedDetailsSpec(out spec))
            {
                json = SerializeHardwareSpec(spec);
                return !string.IsNullOrEmpty(json);
            }
            json = null;
            return false;
        }

        /// <summary>返回八类目硬件详情 JSON（带进程级预加载缓存）。</summary>
        public static string Details()
        {
            return SerializeHardwareSpec(DetailsSpec());
        }

        private static HardwareSpec ComputeDetailsSpec()
        {
            string hwXml;
            if (Fans.TryGetReportXml(out hwXml))
            {
                HardwareSpec fromHw = ParseHWiNFOReportSpec(hwXml);
                if (fromHw != null && fromHw.HasAnyData) return fromHw;
                Trace.TraceWarning("HWi32_GetReportXml returned data but failed to parse; falling back to WMI.");
            }
            return DetailsFromWmiSpec();
        }

        public static string ParseHWiNFOReport(string xml)
        {
            HardwareSpec spec = ParseHWiNFOReportSpec(xml);
            return spec == null ? null : SerializeHardwareSpec(spec);
        }

        public static HardwareSpec ParseHWiNFOReportSpec(string xml)
        {
            try
            {
                XDocument doc = XDocument.Parse(xml);
                XElement computer = doc.Root == null ? null : doc.Root.Element("COMPUTER");
                if (computer == null) return null;

                HardwareSpec spec = new HardwareSpec();

                // 1. CPU
                XElement cpuNode = FindSection(computer, "CPU");
                Dictionary<string, string> cpuProps = CollectProperties(cpuNode, true);
                SetIfNonEmpty(spec.Cpu, "title", FirstNonEmpty(NodeTitle(cpuNode), GetProp(cpuProps, "Processor Name"), "CPU"));
                PutMapped(spec.Cpu, "ProcessorCount", cpuProps, "Number Of Processor Packages (Physical)");
                PutMapped(spec.Cpu, "NumberOfCores", cpuProps, "Number Of Processor Cores", "Number of CPU Cores");
                PutMapped(spec.Cpu, "NumberOfLogicalProcessors", cpuProps, "Number Of Logical Processors", "Number of Logical CPUs");
                PutMapped(spec.Cpu, "Name", cpuProps, "Processor Name", "CPU Brand Name");
                PutMapped(spec.Cpu, "CurrentClockSpeed", cpuProps, "Original Processor Frequency");
                PutMapped(spec.Cpu, "ProcessorId", cpuProps, "CPU ID");
                PutMapped(spec.Cpu, "BrandName", cpuProps, "CPU Brand Name", "Processor Name");
                PutMapped(spec.Cpu, "Manufacturer", cpuProps, "CPU Vendor");
                PutMapped(spec.Cpu, "Tdp", cpuProps, "CPU Thermal Design Power (TDP)");
                PutMapped(spec.Cpu, "SocketDesignation", cpuProps, "CPU Platform");
                PutMapped(spec.Cpu, "CpuCores", cpuProps, "Number of CPU Cores", "Number Of Processor Cores");
                PutMapped(spec.Cpu, "CpuLogical", cpuProps, "Number of Logical CPUs", "Number Of Logical Processors");
                PutMapped(spec.Cpu, "LfmMhz", cpuProps, "CPU LFM (Minimum)");
                PutMapped(spec.Cpu, "RatedMhz", cpuProps, "CPU HFM (Base)");
                PutMapped(spec.Cpu, "TurboMhz", cpuProps, "CPU Turbo Max");

                // 2. GPU
                XElement videoNode = FindSection(computer, "VIDEO");
                foreach (XElement g in DirectChildren(videoNode))
                {
                    Dictionary<string, string> gp = CollectProperties(g, true);
                    if (gp.Count == 0) continue;
                    Dictionary<string, string> row = new Dictionary<string, string>();
                    SetIfNonEmpty(row, "title", FirstNonEmpty(NodeTitle(g), GetProp(gp, "Video Card")));
                    PutMapped(row, "VideoProcessor", gp, "Video Chipset");
                    PutMapped(row, "AdapterRAM", gp, "Video Memory");
                    PutMapped(row, "Name", gp, "Video Card");
                    spec.Gpus.Add(row);
                }

                // 3. Motherboard
                XElement moboNode = FindSection(computer, "MOBO");
                Dictionary<string, string> moboProps = CollectProperties(moboNode, false);
                Dictionary<string, string> compProps = CollectProperties(computer, false);
                SetIfNonEmpty(spec.Motherboard, "title", FirstNonEmpty(GetProp(moboProps, "Motherboard Model"), NodeTitle(moboNode)));
                SetIfNonEmpty(spec.Motherboard, "Manufacturer",
                    FirstNonEmpty(GetProp(moboProps, "Computer Brand Name"), GetProp(compProps, "Computer Brand Name"), GetProp(moboProps, "Motherboard Model")));
                PutMapped(spec.Motherboard, "Chipset", moboProps, "Motherboard Chipset");

                // 4. Memory
                XElement memNode = FindSection(computer, "MEMORY");
                Dictionary<string, string> memProps = CollectProperties(memNode, false);
                SetIfNonEmpty(spec.MemorySummary, "title", NodeTitle(memNode));
                PutMapped(spec.MemorySummary, "Total", memProps, "Total Memory Size");
                PutMapped(spec.MemorySummary, "TotalMb", memProps, "Total Memory Size [MB]");
                PutMapped(spec.MemorySummary, "ChannelsSupported", memProps, "Memory Channels Supported");
                PutMapped(spec.MemorySummary, "ChannelsActive", memProps, "Memory Channels Active");
                foreach (XElement m in DirectChildren(memNode))
                {
                    Dictionary<string, string> mp = CollectProperties(m, true);
                    if (mp.Count == 0) continue;
                    Dictionary<string, string> mod = new Dictionary<string, string>();
                    SetIfNonEmpty(mod, "title", FirstNonEmpty(NodeTitle(m), GetProp(mp, "Module Part Number")));
                    PutMapped(mod, "DeviceLocator", mp, "Module Number");
                    PutMapped(mod, "Capacity", mp, "Module Size");
                    PutMapped(mod, "MemoryType", mp, "Memory Type");
                    PutMapped(mod, "Speed", mp, "Memory Speed");
                    PutMapped(mod, "Manufacturer", mp, "Module Manufacturer");
                    PutMapped(mod, "PartNumber", mp, "Module Part Number");
                    spec.MemoryModules.Add(mod);
                }

                // 5. Disk
                XElement drivesNode = FindSection(computer, "DRIVES");
                foreach (XElement d in LeafDevices(drivesNode, "Drive Model"))
                {
                    Dictionary<string, string> dp = CollectProperties(d, true);
                    Dictionary<string, string> row = new Dictionary<string, string>();
                    SetIfNonEmpty(row, "title", FirstNonEmpty(GetProp(dp, "Drive Model"), NodeTitle(d)));
                    PutMapped(row, "Model", dp, "Drive Model");
                    PutMapped(row, "SerialNumber", dp, "Drive Serial Number");
                    PutMapped(row, "Size", dp, "Drive Capacity");
                    PutMapped(row, "SizeMb", dp, "Drive Capacity [MB]");
                    spec.Disks.Add(row);
                }

                // 6. Monitor
                XElement monNode = FindSection(computer, "MONITOR");
                List<ActiveDisplayInfo> activeDisplays = EnumerateActiveDisplays();
                int monIdx = 0;
                foreach (XElement mon in DirectChildren(monNode))
                {
                    Dictionary<string, string> mp = CollectProperties(mon, true);
                    if (mp.Count == 0) continue;
                    Dictionary<string, string> row = new Dictionary<string, string>();
                    SetIfNonEmpty(row, "title", FirstNonEmpty(GetProp(mp, "Monitor Name"), NodeTitle(mon)));
                    PutMapped(row, "Name", mp, "Monitor Name");
                    PutMapped(row, "Manufacturer", mp, "Monitor Name (Manuf)");
                    PutMapped(row, "SerialNumber", mp, "Serial Number");
                    string res = GetProp(mp, "Monitor Resolution");
                    if (res.Length == 0 && monIdx < activeDisplays.Count) res = activeDisplays[monIdx].Resolution;
                    if (res.Length == 0) res = FallbackPrimaryResolution();
                    SetIfNonEmpty(row, "Resolution", res);
                    spec.Monitors.Add(row);
                    monIdx++;
                }

                // 7. Network
                XElement netNode = FindSection(computer, "NETWORK");
                foreach (XElement nic in DirectChildren(netNode))
                {
                    Dictionary<string, string> np = CollectProperties(nic, true);
                    if (np.Count == 0) continue;
                    Dictionary<string, string> row = new Dictionary<string, string>();
                    SetIfNonEmpty(row, "title", FirstNonEmpty(GetProp(np, "Network Card"), NodeTitle(nic)));
                    PutMapped(row, "Name", np, "Network Card");
                    PutMapped(row, "AdapterType", np, "Vendor Description");
                    PutMapped(row, "MACAddress", np, "MAC Address");
                    PutMapped(row, "Speed", np, "Maximum Link Speed");
                    spec.Networks.Add(row);
                }

                // 8. Audio
                XElement sndNode = FindSection(computer, "SOUND");
                foreach (XElement snd in DirectChildren(sndNode))
                {
                    Dictionary<string, string> sp = CollectProperties(snd, true);
                    if (sp.Count == 0) continue;
                    Dictionary<string, string> row = new Dictionary<string, string>();
                    SetIfNonEmpty(row, "title", FirstNonEmpty(GetProp(sp, "Audio Adapter"), NodeTitle(snd)));
                    PutMapped(row, "Name", sp, "Audio Adapter");
                    PutMapped(row, "AudioHwId", sp, "Audio Controller Hardware ID");
                    PutMapped(row, "CodecName", sp, "High Definition Audio Codec");
                    PutMapped(row, "CodecHwId", sp, "Audio Codec Hardware ID");
                    spec.Audios.Add(row);
                }

                return spec;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static HardwareSpec DetailsFromWmiSpec()
        {
            HardwareSpec spec = new HardwareSpec();

            // 1. CPU
            PopulateGroup(spec.Cpu, "CPU", new string[][] {
                new string[] { "ProcessorCount", "count:Win32_Processor", "" },
                new string[] { "RatedMhz", "power:rated", "" },
                new string[] { "TurboMhz", "power:turbo", "" },
                new string[] { "Name", "Win32_Processor", "Name" },
                new string[] { "Manufacturer", "Win32_Processor", "Manufacturer" },
                new string[] { "SocketDesignation", "Win32_Processor", "SocketDesignation" },
                new string[] { "NumberOfCores", "Win32_Processor", "NumberOfCores" },
                new string[] { "NumberOfLogicalProcessors", "Win32_Processor", "NumberOfLogicalProcessors" },
                new string[] { "MaxClockSpeed", "Win32_Processor", "MaxClockSpeed" },
                new string[] { "CurrentClockSpeed", "Win32_Processor", "CurrentClockSpeed" },
                new string[] { "L2CacheSize", "Win32_Processor", "L2CacheSize" },
                new string[] { "L3CacheSize", "Win32_Processor", "L3CacheSize" },
                new string[] { "ProcessorId", "Win32_Processor", "ProcessorId" } }, null);

            // 2. GPU
            List<Dictionary<string, string>> gpus = VideoControllers();
            for (int i = 0; i < gpus.Count; i++)
            {
                Dictionary<string, string> g = gpus[i];
                Dictionary<string, string> row = new Dictionary<string, string>();
                string name = g.ContainsKey("Name") ? g["Name"] : "";
                SetIfNonEmpty(row, "title", name);
                SetIfNonEmpty(row, "Name", name);
                if (g.ContainsKey("DriverVersion")) SetIfNonEmpty(row, "DriverVersion", g["DriverVersion"]);
                if (g.ContainsKey("AdapterRAM")) SetIfNonEmpty(row, "AdapterRAM", g["AdapterRAM"]);
                if (g.ContainsKey("VideoProcessor")) SetIfNonEmpty(row, "VideoProcessor", g["VideoProcessor"]);
                spec.Gpus.Add(row);
            }

            // 3. Motherboard
            {
                List<Dictionary<string, string>> boards = Rows("", "SELECT Manufacturer, Product, Version, SerialNumber FROM Win32_BaseBoard");
                List<Dictionary<string, string>> biosList = Rows("", "SELECT SMBIOSBIOSVersion, ReleaseDate FROM Win32_BIOS");
                string maker = boards.Count > 0 && boards[0].ContainsKey("Manufacturer") ? boards[0]["Manufacturer"].Trim() : "";
                string prod = boards.Count > 0 && boards[0].ContainsKey("Product") ? boards[0]["Product"].Trim() : "";
                SetIfNonEmpty(spec.Motherboard, "title", (maker + " " + prod).Trim());
                SetIfNonEmpty(spec.Motherboard, "Manufacturer", maker);
                SetIfNonEmpty(spec.Motherboard, "Product", prod);
                if (boards.Count > 0 && boards[0].ContainsKey("Version")) SetIfNonEmpty(spec.Motherboard, "Version", boards[0]["Version"]);
                if (boards.Count > 0 && boards[0].ContainsKey("SerialNumber")) SetIfNonEmpty(spec.Motherboard, "SerialNumber", boards[0]["SerialNumber"]);
                if (biosList.Count > 0 && biosList[0].ContainsKey("SMBIOSBIOSVersion")) SetIfNonEmpty(spec.Motherboard, "SMBIOSBIOSVersion", biosList[0]["SMBIOSBIOSVersion"]);
                if (biosList.Count > 0 && biosList[0].ContainsKey("ReleaseDate")) SetIfNonEmpty(spec.Motherboard, "BIOSReleaseDate", biosList[0]["ReleaseDate"]);
            }

            // 4. Memory
            {
                double totalMb = TotalMemoryMb();
                List<Dictionary<string, string>> mods = Rows("", "SELECT Capacity, SMBIOSMemoryType, ConfiguredClockSpeed, Speed, Manufacturer, PartNumber, DeviceLocator, BankLabel FROM Win32_PhysicalMemory");
                int activeChannels = EstimateActiveMemoryChannels(mods);

                SetIfNonEmpty(spec.MemorySummary, "Total", Bytes((long)(totalMb * 1048576)));
                if (totalMb > 0)
                    SetIfNonEmpty(spec.MemorySummary, "TotalMb", Math.Round(totalMb).ToString("0", CultureInfo.InvariantCulture) + " MB");
                // WMI 不提供主板物理支持的最大通道数，严禁编造 ChannelsSupported；仅在可靠识别通道标签时写入 ChannelsActive。
                if (activeChannels > 0)
                    SetIfNonEmpty(spec.MemorySummary, "ChannelsActive", activeChannels.ToString(CultureInfo.InvariantCulture));
                long load = 0;
                MEMORYSTATUSEX st = new MEMORYSTATUSEX();
                st.dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
                if (GlobalMemoryStatusEx(ref st)) load = st.dwMemoryLoad;
                SetIfNonEmpty(spec.MemorySummary, "Used", load.ToString(CultureInfo.InvariantCulture) + "%");

                for (int i = 0; i < mods.Count; i++)
                {
                    string capRaw;
                    mods[i].TryGetValue("Capacity", out capRaw);
                    string capacity = capRaw == null ? "" : Bytes(ToLong(capRaw));
                    string typeRaw;
                    mods[i].TryGetValue("SMBIOSMemoryType", out typeRaw);
                    string kind = DdrName(ToLong(typeRaw));
                    string maker;
                    mods[i].TryGetValue("Manufacturer", out maker);
                    string suffix = "";
                    mods[i].TryGetValue("PartNumber", out suffix);
                    string locator = "";
                    mods[i].TryGetValue("DeviceLocator", out locator);
                    string bank = "";
                    mods[i].TryGetValue("BankLabel", out bank);
                    string slotText = !string.IsNullOrEmpty(bank) && !string.IsNullOrEmpty(locator)
                        ? bank.Trim() + " / " + locator.Trim()
                        : FirstNonEmpty(locator, bank);

                    long cfgSpd = mods[i].ContainsKey("ConfiguredClockSpeed") ? ToLong(mods[i]["ConfiguredClockSpeed"]) : 0;
                    long baseSpd = mods[i].ContainsKey("Speed") ? ToLong(mods[i]["Speed"]) : 0;
                    long speedMt = cfgSpd > 0 ? cfgSpd : baseSpd;

                    StringBuilder heading = new StringBuilder();
                    if (capacity.Length > 0) heading.Append(capacity).Append(' ');
                    if (kind.Length > 0) heading.Append(kind).Append(' ');
                    if (maker != null && maker.Trim().Length > 0) heading.Append(maker.Trim()).Append(' ');
                    if (suffix != null && suffix.Trim().Length > 0) heading.Append(suffix.Trim());

                    Dictionary<string, string> mod = new Dictionary<string, string>();
                    SetIfNonEmpty(mod, "title", heading.ToString().Trim());
                    SetIfNonEmpty(mod, "DeviceLocator", slotText);
                    SetIfNonEmpty(mod, "Capacity", capacity);
                    SetIfNonEmpty(mod, "MemoryType", kind);
                    // SMBIOS / WMI ConfiguredClockSpeed 返回的是 DDR 等效传输速率，硬件准确单位为 MT/s。
                    if (speedMt > 0) SetIfNonEmpty(mod, "Speed", FormatMemoryTransferRate(speedMt));
                    if (!string.IsNullOrEmpty(maker)) SetIfNonEmpty(mod, "Manufacturer", maker.Trim());
                    if (!string.IsNullOrEmpty(suffix)) SetIfNonEmpty(mod, "PartNumber", suffix.Trim());
                    spec.MemoryModules.Add(mod);
                }
            }

            // 5. Disk
            {
                List<Dictionary<string, string>> disks = Rows("", "SELECT Model, Size, InterfaceType, MediaType, SerialNumber FROM Win32_DiskDrive");
                for (int i = 0; i < disks.Count; i++)
                {
                    Dictionary<string, string> row = new Dictionary<string, string>();
                    if (disks[i].ContainsKey("Model")) SetIfNonEmpty(row, "title", disks[i]["Model"].Trim());
                    foreach (KeyValuePair<string, string> kv in disks[i])
                    {
                        if (kv.Key == "Size")
                        {
                            long bytes = ToLong(kv.Value);
                            SetIfNonEmpty(row, "Size", Bytes(bytes));
                            if (bytes > 0)
                                SetIfNonEmpty(row, "SizeMb", (bytes / 1048576L).ToString(CultureInfo.InvariantCulture) + " MB");
                        }
                        else
                        {
                            SetIfNonEmpty(row, kv.Key, kv.Value);
                        }
                    }
                    spec.Disks.Add(row);
                }
            }

            // 6. Monitor（逐屏枚举真实分辨率，支持双屏/多屏独立匹配）
            {
                List<Dictionary<string, string>> mons = Rows("root\\wmi",
                    "SELECT InstanceName, ManufacturerName, UserFriendlyName, ProductCodeID, SerialNumberID, YearOfManufacture FROM WmiMonitorID");
                List<ActiveDisplayInfo> displays = EnumerateActiveDisplays();
                for (int i = 0; i < mons.Count; i++)
                {
                    Dictionary<string, string> mon = mons[i];
                    string inst = mon.ContainsKey("InstanceName") ? mon["InstanceName"].Trim() : "";
                    string name = mon.ContainsKey("UserFriendlyName") ? mon["UserFriendlyName"].Trim() : "";
                    string maker = mon.ContainsKey("ManufacturerName") ? mon["ManufacturerName"].Trim() : "";
                    string prod = mon.ContainsKey("ProductCodeID") ? mon["ProductCodeID"].Trim() : "";
                    string serial = mon.ContainsKey("SerialNumberID") ? mon["SerialNumberID"].Trim() : "";
                    string year = mon.ContainsKey("YearOfManufacture") ? mon["YearOfManufacture"].Trim() : "";
                    string title = !string.IsNullOrEmpty(name) ? name : (maker + " " + prod).Trim();
                    string res = MatchDisplayResolution(inst, displays);

                    Dictionary<string, string> row = new Dictionary<string, string>();
                    SetIfNonEmpty(row, "title", title);
                    SetIfNonEmpty(row, "Name", name);
                    SetIfNonEmpty(row, "Manufacturer", maker);
                    SetIfNonEmpty(row, "ProductCode", prod);
                    SetIfNonEmpty(row, "SerialNumber", serial);
                    SetIfNonEmpty(row, "Resolution", res);
                    SetIfNonEmpty(row, "YearOfManufacture", year);
                    spec.Monitors.Add(row);
                }
                if (spec.Monitors.Count == 0 && displays.Count > 0)
                {
                    foreach (ActiveDisplayInfo d in displays)
                    {
                        Dictionary<string, string> row = new Dictionary<string, string>();
                        string name = FirstNonEmpty(d.MonitorName, d.AdapterName);
                        SetIfNonEmpty(row, "title", name);
                        SetIfNonEmpty(row, "Name", name);
                        SetIfNonEmpty(row, "Resolution", d.Resolution);
                        spec.Monitors.Add(row);
                    }
                }
            }

            // 7. Network
            {
                List<Dictionary<string, string>> nic = Rows("",
                    "SELECT Name, MACAddress, Speed, AdapterType, NetConnectionID FROM Win32_NetworkAdapter WHERE PhysicalAdapter = TRUE");
                for (int i = 0; i < nic.Count; i++)
                {
                    Dictionary<string, string> row = new Dictionary<string, string>();
                    string title = nic[i].ContainsKey("NetConnectionID") && nic[i]["NetConnectionID"].Length > 0
                        ? nic[i]["NetConnectionID"].Trim()
                        : (nic[i].ContainsKey("Name") ? nic[i]["Name"].Trim() : "");
                    SetIfNonEmpty(row, "title", title);
                    foreach (KeyValuePair<string, string> kv in nic[i])
                    {
                        string val = kv.Key == "Speed" ? Bits(ToLong(kv.Value)) : kv.Value;
                        SetIfNonEmpty(row, kv.Key, val);
                    }
                    spec.Networks.Add(row);
                }
            }

            // 8. Audio
            {
                List<Dictionary<string, string>> snd = Rows("", "SELECT Name, Manufacturer, Status, PNPDeviceID FROM Win32_SoundDevice");
                for (int i = 0; i < snd.Count; i++)
                {
                    Dictionary<string, string> row = new Dictionary<string, string>();
                    if (snd[i].ContainsKey("Name")) SetIfNonEmpty(row, "title", snd[i]["Name"].Trim());
                    foreach (KeyValuePair<string, string> kv in snd[i])
                    {
                        string outKey = kv.Key == "PNPDeviceID" ? "AudioHwId" : kv.Key;
                        SetIfNonEmpty(row, outKey, kv.Value);
                    }
                    spec.Audios.Add(row);
                }
            }

            return spec;
        }

        public static string FormatMemoryTransferRate(long transferRate)
        {
            return transferRate > 0 ? transferRate.ToString(CultureInfo.InvariantCulture) + " MT/s" : "";
        }

        public static string SerializeHardwareSpec(HardwareSpec spec)
        {
            if (spec == null) spec = new HardwareSpec();
            using (System.IO.MemoryStream ms = new System.IO.MemoryStream())
            {
                using (System.Text.Json.Utf8JsonWriter w = Json.CreateWriter(ms))
                {
                    w.WriteStartObject();
                    WriteDictSection(w, "cpu", spec.Cpu, "CPU");
                    WriteListSection(w, "gpu", "drives", spec.Gpus);
                    WriteDictSection(w, "motherboard", spec.Motherboard, "");
                    WriteMemorySection(w, spec.MemorySummary, spec.MemoryModules);
                    WriteListSection(w, "disk", "drives", spec.Disks);
                    WriteListSection(w, "monitor", "drives", spec.Monitors);
                    WriteListSection(w, "network", "drives", spec.Networks);
                    WriteListSection(w, "audio", "drives", spec.Audios);
                    w.WriteEndObject();
                }
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }

        private static void WriteDictSection(System.Text.Json.Utf8JsonWriter w, string name,
            Dictionary<string, string> dict, string defaultTitle)
        {
            w.WriteStartObject(name);
            string title = (dict != null && dict.ContainsKey("title")) ? dict["title"] : defaultTitle;
            w.WriteString("title", title ?? "");
            if (dict != null)
            {
                foreach (KeyValuePair<string, string> kv in dict)
                {
                    if (kv.Key == "title" || string.IsNullOrEmpty(kv.Value)) continue;
                    w.WriteString(kv.Key, kv.Value);
                }
            }
            w.WriteEndObject();
        }

        private static void WriteListSection(System.Text.Json.Utf8JsonWriter w, string name, string arrayKey,
            List<Dictionary<string, string>> items)
        {
            w.WriteStartObject(name);
            w.WriteString("title", "");
            w.WriteStartArray(arrayKey);
            if (items != null)
            {
                foreach (Dictionary<string, string> item in items)
                {
                    w.WriteStartObject();
                    string title = item.ContainsKey("title") ? item["title"] : "";
                    w.WriteString("title", title ?? "");
                    foreach (KeyValuePair<string, string> kv in item)
                    {
                        if (kv.Key == "title" || string.IsNullOrEmpty(kv.Value)) continue;
                        w.WriteString(kv.Key, kv.Value);
                    }
                    w.WriteEndObject();
                }
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }

        private static void WriteMemorySection(System.Text.Json.Utf8JsonWriter w,
            Dictionary<string, string> summary, List<Dictionary<string, string>> modules)
        {
            w.WriteStartObject("memory");
            string title = (summary != null && summary.ContainsKey("title")) ? summary["title"] : "";
            w.WriteString("title", title ?? "");
            if (summary != null)
            {
                foreach (KeyValuePair<string, string> kv in summary)
                {
                    if (kv.Key == "title" || string.IsNullOrEmpty(kv.Value)) continue;
                    w.WriteString(kv.Key, kv.Value);
                }
            }
            w.WriteStartArray("memorys");
            if (modules != null)
            {
                foreach (Dictionary<string, string> mod in modules)
                {
                    w.WriteStartObject();
                    string mt = mod.ContainsKey("title") ? mod["title"] : "";
                    w.WriteString("title", mt ?? "");
                    foreach (KeyValuePair<string, string> kv in mod)
                    {
                        if (kv.Key == "title" || string.IsNullOrEmpty(kv.Value)) continue;
                        w.WriteString(kv.Key, kv.Value);
                    }
                    w.WriteEndObject();
                }
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }

        private static List<ActiveDisplayInfo> EnumerateActiveDisplays()
        {
            List<ActiveDisplayInfo> list = new List<ActiveDisplayInfo>();
            try
            {
                for (uint i = 0; i < 32; i++)
                {
                    DISPLAY_DEVICE adapter = new DISPLAY_DEVICE();
                    adapter.cb = Marshal.SizeOf(typeof(DISPLAY_DEVICE));
                    if (!EnumDisplayDevices(null, i, ref adapter, 0)) break;
                    if ((adapter.StateFlags & DISPLAY_DEVICE_ACTIVE) == 0) continue;

                    DEVMODE dm = new DEVMODE();
                    dm.dmSize = (ushort)Marshal.SizeOf(typeof(DEVMODE));
                    if (!EnumDisplaySettings(adapter.DeviceName, ENUM_CURRENT_SETTINGS, ref dm)) continue;
                    if (dm.dmPelsWidth == 0 || dm.dmPelsHeight == 0) continue;

                    string res = dm.dmPelsWidth.ToString(CultureInfo.InvariantCulture)
                        + " x " + dm.dmPelsHeight.ToString(CultureInfo.InvariantCulture);

                    bool foundMon = false;
                    for (uint j = 0; j < 8; j++)
                    {
                        DISPLAY_DEVICE mon = new DISPLAY_DEVICE();
                        mon.cb = Marshal.SizeOf(typeof(DISPLAY_DEVICE));
                        if (!EnumDisplayDevices(adapter.DeviceName, j, ref mon, 0)) break;
                        if ((mon.StateFlags & DISPLAY_DEVICE_ACTIVE) == 0) continue;
                        list.Add(new ActiveDisplayInfo
                        {
                            AdapterName = adapter.DeviceName ?? "",
                            MonitorDeviceId = mon.DeviceID ?? "",
                            MonitorName = mon.DeviceString ?? "",
                            Resolution = res
                        });
                        foundMon = true;
                    }
                    if (!foundMon)
                    {
                        list.Add(new ActiveDisplayInfo
                        {
                            AdapterName = adapter.DeviceName ?? "",
                            MonitorDeviceId = "",
                            MonitorName = adapter.DeviceString ?? "",
                            Resolution = res
                        });
                    }
                }
            }
            catch (Exception) { }
            return list;
        }

        private static string MatchDisplayResolution(string wmiInstanceName, List<ActiveDisplayInfo> displays)
        {
            if (displays != null && displays.Count > 0)
            {
                string pnpId = ExtractMonitorPnpId(wmiInstanceName);
                if (pnpId.Length > 0)
                {
                    for (int i = 0; i < displays.Count; i++)
                    {
                        if (displays[i].Matched) continue;
                        if (!string.IsNullOrEmpty(displays[i].MonitorDeviceId)
                            && displays[i].MonitorDeviceId.IndexOf(pnpId, StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            displays[i].Matched = true;
                            return displays[i].Resolution;
                        }
                    }
                }
                for (int i = 0; i < displays.Count; i++)
                {
                    if (!displays[i].Matched)
                    {
                        displays[i].Matched = true;
                        return displays[i].Resolution;
                    }
                }
            }
            return FallbackPrimaryResolution();
        }

        private static string ExtractMonitorPnpId(string instanceName)
        {
            if (string.IsNullOrEmpty(instanceName)) return "";
            // e.g. "DISPLAY\\DELA0F1\\5&12345&0&UID256_0" -> "DELA0F1"
            string[] parts = instanceName.Split('\\');
            return parts.Length >= 2 ? parts[1].Trim() : "";
        }

        private static string FallbackPrimaryResolution()
        {
            long w = GetSystemMetrics(0);
            long h = GetSystemMetrics(1);
            return (w > 0 && h > 0)
                ? w.ToString(CultureInfo.InvariantCulture) + " x " + h.ToString(CultureInfo.InvariantCulture)
                : "";
        }

        private static XElement FindSection(XElement computer, string tag)
        {
            if (computer == null) return null;
            XElement direct = computer.Element(tag);
            if (direct != null) return direct;
            XElement sub = computer.Element("SubNodes");
            if (sub != null)
            {
                direct = sub.Element(tag);
                if (direct != null) return direct;
            }
            foreach (XElement e in computer.Descendants(tag)) return e;
            return null;
        }

        private static List<XElement> DirectChildren(XElement node)
        {
            List<XElement> list = new List<XElement>();
            if (node == null) return list;
            foreach (XElement c in node.Elements("SubNode")) list.Add(c);
            if (list.Count == 0)
            {
                XElement sub = node.Element("SubNodes");
                if (sub != null)
                {
                    foreach (XElement c in sub.Elements()) list.Add(c);
                }
            }
            if (list.Count == 0 && CollectProperties(node, false).Count > 0)
                list.Add(node);
            return list;
        }

        private static List<XElement> LeafDevices(XElement node, string requiredEntry)
        {
            List<XElement> list = new List<XElement>();
            if (node == null) return list;
            foreach (XElement cand in node.Descendants())
            {
                if (cand.Name.LocalName == "Property" || cand.Name.LocalName == "SubNodes"
                    || cand.Name.LocalName == "NodeName" || cand.Name.LocalName == "Entry"
                    || cand.Name.LocalName == "Description" || cand.Name.LocalName == "PropertyType") continue;
                Dictionary<string, string> own = CollectProperties(cand, false);
                if (own.ContainsKey(requiredEntry)) list.Add(cand);
            }
            return list;
        }

        private static string NodeTitle(XElement node)
        {
            if (node == null) return "";
            XElement nn = node.Element("NodeName");
            return nn == null ? "" : CollapseSpaces(nn.Value);
        }

        private static string CollapseSpaces(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            StringBuilder sb = new StringBuilder(s.Length);
            bool space = false;
            for (int i = 0; i < s.Length; i++)
            {
                char ch = s[i];
                if (char.IsWhiteSpace(ch))
                {
                    if (sb.Length > 0 && !space) { sb.Append(' '); space = true; }
                }
                else
                {
                    sb.Append(ch);
                    space = false;
                }
            }
            return sb.ToString().Trim();
        }

        private static Dictionary<string, string> CollectProperties(XElement node, bool includeDescendants)
        {
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (node == null) return map;
            IEnumerable<XElement> props = includeDescendants ? node.Descendants("Property") : node.Elements("Property");
            foreach (XElement p in props)
            {
                XElement entry = p.Element("Entry");
                XElement desc = p.Element("Description");
                if (entry == null || desc == null) continue;
                string k = entry.Value.Trim();
                string v = desc.Value.Trim();
                if (k.Length > 0 && v.Length > 0 && !map.ContainsKey(k))
                    map[k] = v;
            }
            return map;
        }

        private static string GetProp(Dictionary<string, string> map, params string[] keys)
        {
            if (map == null) return "";
            for (int i = 0; i < keys.Length; i++)
            {
                string v;
                if (map.TryGetValue(keys[i], out v) && !string.IsNullOrEmpty(v)) return v;
            }
            return "";
        }

        private static void SetIfNonEmpty(Dictionary<string, string> dst, string key, string val)
        {
            if (dst == null || string.IsNullOrEmpty(key) || string.IsNullOrEmpty(val)) return;
            dst[key] = val;
        }

        private static void PutMapped(Dictionary<string, string> dst, string key,
            Dictionary<string, string> props, params string[] xmlKeys)
        {
            string val = GetProp(props, xmlKeys);
            if (val.Length > 0) dst[key] = val;
        }

        private static string FirstNonEmpty(params string[] values)
        {
            for (int i = 0; i < values.Length; i++)
                if (!string.IsNullOrEmpty(values[i])) return values[i];
            return "";
        }

        private static void PopulateGroup(Dictionary<string, string> dst, string title, string[][] fields, string scope)
        {
            Dictionary<string, List<string>> classProps = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (string[] f in fields)
            {
                string cls = f[1];
                if (cls.StartsWith("count:", StringComparison.Ordinal)
                    || cls.StartsWith("ddr:", StringComparison.Ordinal)
                    || cls.StartsWith("power:", StringComparison.Ordinal)
                    || cls == "res:" || string.IsNullOrEmpty(f[2]))
                    continue;
                List<string> props;
                if (!classProps.TryGetValue(cls, out props))
                {
                    props = new List<string>();
                    classProps[cls] = props;
                }
                if (!props.Contains(f[2])) props.Add(f[2]);
            }

            Dictionary<string, List<Dictionary<string, string>>> batchCache =
                new Dictionary<string, List<Dictionary<string, string>>>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, List<string>> kv in classProps)
            {
                string sql = "SELECT " + string.Join(", ", kv.Value) + " FROM " + kv.Key;
                batchCache[kv.Key] = Rows(scope, sql);
            }

            SetIfNonEmpty(dst, "title", title);
            foreach (string[] f in fields)
            {
                string v = FieldValue(f, scope, batchCache);
                if (v.Length > 0) dst[f[0]] = v;
            }
        }

        private static string FieldValue(string[] f, string scope,
            Dictionary<string, List<Dictionary<string, string>>> batchCache)
        {
            string cls = f[1];
            if (cls.StartsWith("count:", StringComparison.Ordinal))
            {
                string target = cls.Substring(6);
                List<Dictionary<string, string>> cached;
                int n = (batchCache != null && batchCache.TryGetValue(target, out cached))
                    ? cached.Count
                    : Rows(scope, "SELECT DeviceID FROM " + target).Count;
                return n > 0 ? n.ToString(CultureInfo.InvariantCulture) : "";
            }
            if (cls.StartsWith("ddr:", StringComparison.Ordinal))
            {
                string raw = scope == null ? Query(f[2], cls.Substring(4)) : Decode(cls.Substring(4), f[2]);
                return DdrName(ToLong(raw));
            }
            if (cls.StartsWith("power:", StringComparison.Ordinal))
            {
                uint rated, limit;
                ProcessorPower(out rated, out limit);
                uint v = cls == "power:turbo" ? (limit > rated ? limit : 0) : rated;
                return v > 0 ? v.ToString(CultureInfo.InvariantCulture) + " MHz" : "";
            }
            if (batchCache != null)
            {
                List<Dictionary<string, string>> rows;
                if (batchCache.TryGetValue(cls, out rows) && rows.Count > 0)
                {
                    string val;
                    if (rows[0].TryGetValue(f[2], out val) && val != null)
                    {
                        if ((f[2] == "CurrentClockSpeed" || f[2] == "MaxClockSpeed") && ToLong(val) > 0)
                            return val + " MHz";
                        return val;
                    }
                    return "";
                }
            }
            return scope == null ? Query(cls, f[2]) : Decode(cls, f[2]);
        }

        private static string DdrName(long code)
        {
            switch (code)
            {
                case 20: return "DDR";
                case 21: return "DDR2";
                case 24: return "DDR3";
                case 26: return "DDR4";
                case 27: return "LPDDR";
                case 28: return "LPDDR2";
                case 29: return "LPDDR3";
                case 30: return "LPDDR4";
                case 34: return "DDR5";
                case 35: return "LPDDR5";
                default: return "";
            }
        }

        private static long ToLong(string s)
        {
            long v;
            return long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : 0;
        }

        private static string Bytes(long n)
        {
            if (n <= 0) return "";
            if (n >= 1073741824L) return (n / 1073741824.0).ToString("0.##", CultureInfo.InvariantCulture) + " GB";
            if (n >= 1048576L) return (n / 1048576.0).ToString("0.##", CultureInfo.InvariantCulture) + " MB";
            return n.ToString(CultureInfo.InvariantCulture) + " B";
        }

        /// <summary>格式化网卡链路速率；拦截 Windows 断线/未知时返回的 Int64.MaxValue 哨兵值。</summary>
        public static string FormatLinkSpeedBits(long n)
        {
            if (n <= 0 || n >= 1000000000000L) return "";
            if (n >= 1000000000L) return (n / 1000000000.0).ToString("0.##", CultureInfo.InvariantCulture) + " Gbps";
            if (n >= 1000000L) return (n / 1000000.0).ToString("0.##", CultureInfo.InvariantCulture) + " Mbps";
            return n.ToString(CultureInfo.InvariantCulture) + " bps";
        }

        private static string Bits(long n) { return FormatLinkSpeedBits(n); }

        private static List<Dictionary<string, string>> Rows(string scope, string query)
        {
            List<Dictionary<string, string>> list = new List<Dictionary<string, string>>();
            try
            {
                System.Management.ManagementObjectSearcher searcher = scope == null || scope.Length == 0
                    ? new System.Management.ManagementObjectSearcher(query)
                    : new System.Management.ManagementObjectSearcher(new System.Management.ManagementScope(scope), new System.Management.ObjectQuery(query));
                using (searcher)
                using (System.Management.ManagementObjectCollection results = searcher.Get())
                {
                    foreach (System.Management.ManagementBaseObject o in results)
                    {
                        using (o)
                        {
                            Dictionary<string, string> row = new Dictionary<string, string>();
                            foreach (System.Management.PropertyData pd in o.Properties)
                            {
                                object v = null;
                                try { v = pd.Value; }
                                catch (Exception) { continue; }
                                if (v == null) continue;
                                string text = v is ushort[] ? DecodeId((ushort[])v)
                                            : v is string ? ((string)v).Trim()
                                            : Convert.ToString(v, CultureInfo.InvariantCulture);
                                if (text == null || text.Length == 0) continue;
                                row[pd.Name] = text;
                            }
                            if (row.Count > 0) list.Add(row);
                        }
                    }
                }
            }
            catch (Exception) { }
            return list;
        }

        private static string DecodeId(ushort[] raw)
        {
            StringBuilder sb = new StringBuilder(raw.Length);
            foreach (ushort u in raw) { if (u == 0) break; sb.Append((char)u); }
            return sb.ToString().Trim();
        }

        private static int EstimateActiveMemoryChannels(List<Dictionary<string, string>> mods)
        {
            if (mods == null || mods.Count == 0) return 0;
            HashSet<string> channels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Dictionary<string, string> m in mods)
            {
                string bank = m.ContainsKey("BankLabel") ? (m["BankLabel"] ?? "") : "";
                string loc = m.ContainsKey("DeviceLocator") ? (m["DeviceLocator"] ?? "") : "";
                string combined = (bank + " " + loc).ToUpperInvariant();
                string ch = ExtractMemoryChannel(combined);
                if (!string.IsNullOrEmpty(ch)) channels.Add(ch);
            }
            return channels.Count;
        }

        private static string ExtractMemoryChannel(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(
                text, @"\b(?:CHANNEL|CH)[\s_-]*([A-H])\b");
            if (m.Success) return m.Groups[1].Value;
            m = System.Text.RegularExpressions.Regex.Match(
                text, @"\bDIMM[\s_-]*([A-H])[0-9]\b");
            if (m.Success) return m.Groups[1].Value;
            m = System.Text.RegularExpressions.Regex.Match(
                text, @"\b([A-H])[1-4]\b");
            if (m.Success) return m.Groups[1].Value;
            return "";
        }

        private static string Decode(string cls, string prop)
        {
            List<Dictionary<string, string>> rows = Rows("root\\wmi", "SELECT " + prop + " FROM " + cls);
            if (rows.Count == 0) return "";
            string v;
            return rows[0].TryGetValue(prop, out v) ? v : "";
        }
    }
}

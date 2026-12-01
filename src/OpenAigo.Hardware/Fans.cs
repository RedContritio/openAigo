// 风扇转速与主板温度，走厂商的传感器库。
//
// 官方客户端加载 lib/BYMonitor64.dll，这其实是 HWiNFO 的 SDK DLL 改名而来（它的导出目录里
// 写着 "HWiNFO64.dll"）。这个 DLL 只按序号导出 678 个函数，所以下面的序号是照着跟它一起发的
// 那个调用方复原出来的（hwinfoAddon.node 用 GetProcAddress(h, (LPCSTR)ordinal) 一个个取出来
// 存进全局变量）：
//
//   564 HWi32_Init                       1 个参数（flags）
//   712 HWi32_DeInit                     0 个参数（只调一次，有 "inited" 字节守着）
//   945 HWi32_GetReportXml               2 个参数（buf、&len）
//   397 HWi32_GetNumberOfDetectedSensors 0 个参数
//   268 HWi32_ReadDataFromSensor         1 个参数（index）
//   538 HWi32_GetSensorName              3 个参数（index、buf、size）——调用点传 0x100
//   871 HWi32_GetSensorValue             4 个参数（type、index、sub index、&result）
//
// SENSOR_READ_RESULT 按偏移读而不是整体 marshal：它内嵌两个 128 字节的名字数组，
// 用裸偏移能把布局摆在明面上（BOOL、padding、double、char[32]，然后是 SENSOR_INFO）。
//
// 读传感器要提权（SMBus/EC 驱动），所以失败是常态而且是静默的：调用方只会看到 -1 或空列表，
// 跟一台没有传感器的机器完全一样，程序别处不受影响。

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

using OpenAigo.Core;
namespace OpenAigo.Hardware
{
    public sealed class HwSnapshot
    {
        public List<FanReading> Fans = new List<FanReading>();
        public double CpuTemp = double.NaN;
        public double CpuPower = double.NaN;
        public double CpuUsage = double.NaN;
        public double CpuClock = double.NaN;
        public double CpuVoltage = double.NaN;
        public double BoardTemp = -1;
        public string GpuName = "";
        public double GpuTemp = double.NaN;
        public double GpuHotSpotTemp = double.NaN;
        public double DiskTemp = double.NaN;
        public double DiskActivity = double.NaN;
        public double DiskReadKbps = double.NaN;
        public double DiskWriteKbps = double.NaN;
        public double MemTemp = double.NaN;
        public double GpuUsage = double.NaN;
        public double GpuClock = double.NaN;
        public double GpuPower = double.NaN;
        public double GpuVoltage = double.NaN;
        public double GpuFanRpm = -1;
        public double Fps = double.NaN;
        public double NetDownKbps = double.NaN;
        public double NetUpKbps = double.NaN;
        public bool HasNet;
    }

    public static class Fans
    {
        private const int ReadingTemp = 1;
        private const int ReadingFan = 3;
        private const int ReadingPower = 5;
        private const int ReadingClock = 6;
        private const int ReadingUsage = 7;
        private const int ReadingOther = 8;
        // 与官方 hwinfo/lib/binding.ts 的 HWi_FLAG_DEFAULT 完全一致：
        // HWi_FLAG_EC_DISABLE (0x80) | HWi_FLAG_SMBUS_ENABLE (0x40) | HWi_FLAG_CORSAIR_ASETEK (0x80000)
        private const uint InitFlags = 0x800C0;

        private const int SensorLocSystem = 10;
        private const int SensorLocCpu = 11;
        private const int SensorLocMobo = 12;
        private const int SensorLocGpu = 13;
        private const int SensorLocDisk = 15;
        private const int SensorLocNetwork = 16;

        private const int ReadingLocPackage = 10;
        private const int ReadingLocCpu = 14;

        private const int FanTypeStandard = 0;
        private const int FanTypePump = 3;

        private const int OtherRateRead = 22;   // OTHER_RATE_READ: network download rate in KB/s
        private const int OtherRateWrite = 23;  // OTHER_RATE_WRITE: network upload rate in KB/s
        private const int OtherFps = 26;        // OTHER_FPS: Frames Per Second

        // SENSOR_READ_RESULT 的偏移
        private const int OffValid = 0;           // BOOL
        private const int OffValue = 8;           // double
        private const int OffUnits = 16;          // char[32]
        private const int OffInfo = 48;           // SENSOR_INFO
        private const int OffSensorLoc = OffInfo + 0;
        private const int OffSensorName = OffInfo + 12;
        private const int OffReadLoc = OffInfo + 268;
        private const int OffReadName = OffInfo + 280;
        private const int OffReadType = OffInfo + 408;
        private const int OffReadSubType = OffInfo + 412;
        private const int ResultSize = 464;

        private static readonly object Sync = new object();
        private static bool _ready;
        private static bool _noDllFound;
        private static DateTime _lastInitAttempt = DateTime.MinValue;
        private static bool _loggedFirstScan;
        private static IntPtr _module;
        private static string _loadedPath;
        private static InitFn _init;
        private static DeInitFn _deInit;
        private static ReportXmlFn _reportXml;
        private static CountFn _count;
        private static ReadFn _readSensor;
        private static NameFn _sensorName;
        private static ValueFn _sensorValue;

        /// <summary>外部日志钩子（由 OpenAigo.App 接入 editor.log）；(level, message)。</summary>
        public static Action<string, string> Logger;

        private static void EmitLog(string level, string msg)
        {
            Action<string, string> fn = Logger;
            if (fn != null)
            {
                try { fn(level, msg); } catch (Exception) { }
            }
            if (level == "warn" || level == "error")
                System.Diagnostics.Trace.TraceWarning("hwinfo: " + msg);
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int InitFn(uint flags);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int DeInitFn();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int ReportXmlFn(IntPtr buffer, ref int length);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int CountFn();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void ReadFn(int index);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void NameFn(int index, IntPtr buffer, int size);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int ValueFn(int type, int index, int subIndex, IntPtr result);

        private const uint LOAD_WITH_ALTERED_SEARCH_PATH = 0x00000008;

        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryExW(string path, IntPtr hFile, uint flags);

        [DllImport("kernel32", SetLastError = true)]
        private static extern bool FreeLibrary(IntPtr module);

        [DllImport("kernel32", SetLastError = true)]
        private static extern IntPtr GetProcAddress(IntPtr module, IntPtr ordinal);

        [DllImport("shell32.dll")]
        private static extern bool IsUserAnAdmin();

        /// <summary>传感器库成功回过一次 init 之后为真。</summary>
        public static bool Available
        {
            get { lock (Sync) { LoadLocked(); return _ready; } }
        }

        /// <summary>可选传感器库候选位置（不假设已安装官方 AIGO，仅查程序自身与数据目录）。</summary>
        private static IEnumerable<string> Candidates()
        {
            string here = AppDomain.CurrentDomain.BaseDirectory;
            yield return Path.Combine(here, "lib", "BYMonitor64.dll");
            yield return Path.Combine(here, "BYMonitor64.dll");
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (!string.IsNullOrEmpty(appData))
                yield return Path.Combine(appData, "openAigo", "lib", "BYMonitor64.dll");
        }

        private static volatile bool _shutdown;
        private static bool _processExitHooked;

        private static void LoadLocked()
        {
            if (_shutdown || _ready || _noDllFound) return;
            // 初始化失败时不永久放弃，隔 5 秒允许重试（例如刚退出官方客户端驱动尚未释放）。
            if ((DateTime.UtcNow - _lastInitAttempt).TotalSeconds < 5) return;
            _lastInitAttempt = DateTime.UtcNow;

            bool isAdmin = false;
            try { isAdmin = IsUserAnAdmin(); } catch (Exception) { }

            try
            {
                if (_module == IntPtr.Zero)
                {
                    bool foundAny = false;
                    foreach (string path in Candidates())
                    {
                        if (!File.Exists(path)) continue;
                        foundAny = true;
                        _module = LoadLibraryExW(path, IntPtr.Zero, LOAD_WITH_ALTERED_SEARCH_PATH);
                        if (_module == IntPtr.Zero)
                        {
                            EmitLog("warn", "LoadLibraryExW 失败 (err=" + Marshal.GetLastWin32Error() + "): " + path);
                            continue;
                        }

                        _init = (InitFn)Bind(564, typeof(InitFn));
                        _deInit = (DeInitFn)Bind(712, typeof(DeInitFn));
                        _reportXml = (ReportXmlFn)Bind(945, typeof(ReportXmlFn));
                        _count = (CountFn)Bind(397, typeof(CountFn));
                        _readSensor = (ReadFn)Bind(268, typeof(ReadFn));
                        _sensorName = (NameFn)Bind(538, typeof(NameFn));
                        _sensorValue = (ValueFn)Bind(871, typeof(ValueFn));
                        if (_init == null || _count == null || _readSensor == null
                            || _sensorName == null || _sensorValue == null)
                        {
                            EmitLog("warn", "BYMonitor64.dll 导出序号缺失: " + path);
                            FreeLibrary(_module);
                            _module = IntPtr.Zero;
                            continue;
                        }
                        _loadedPath = path;
                        break;
                    }
                    if (_module == IntPtr.Zero)
                    {
                        if (!foundAny)
                        {
                            _noDllFound = true;
                            EmitLog("info", "未检测到外置 BYMonitor64.dll，将直接使用内置硬件传感器引擎");
                        }
                        return;
                    }
                }

                // 官方 hwinfoAddon.node（0x4310: call HWi32_Init; test eax,eax; sete cl）：
                // 返回 0 才是初始化成功，非 0 表示失败（未提权、驱动被占用或启动冲突）。
                int initRc = _init(InitFlags);
                if (initRc != 0)
                {
                    EmitLog("warn", "HWi32_Init(0x800C0) 返回 " + initRc + " (admin=" + isAdmin + ", dll=" + _loadedPath + ")，尝试回退标志 0x80040");
                    initRc = _init(0x80040);
                }
                _ready = initRc == 0;
                if (_ready)
                {
                    int cnt = 0;
                    try { cnt = _count(); } catch (Exception) { }
                    EmitLog("info", "BYMonitor64.dll 初始化成功 (admin=" + isAdmin + ", sensors=" + cnt + ", dll=" + _loadedPath + ")");
                    if (!_processExitHooked)
                    {
                        _processExitHooked = true;
                        AppDomain.CurrentDomain.ProcessExit += delegate { Shutdown(); };
                    }
                }
                else
                {
                    EmitLog("warn", "HWi32_Init 失败 rc=" + initRc + " (admin=" + isAdmin + ", dll=" + _loadedPath + ")");
                }
            }
            catch (Exception ex)
            {
                _ready = false;
                EmitLog("warn", "BYMonitor64.dll 加载异常: " + ex.Message);
            }
        }

        private static Delegate Bind(int ordinal, Type type)
        {
            IntPtr fn = GetProcAddress(_module, (IntPtr)ordinal);
            if (fn == IntPtr.Zero) return null;
            return Marshal.GetDelegateForFunctionPointer(fn, type);
        }

        public static void Shutdown()
        {
            lock (Sync)
            {
                _shutdown = true;
                if (_ready)
                {
                    _ready = false;
                    try { if (_deInit != null) _deInit(); } catch (Exception) { }
                }
            }
            LhmSensors.Shutdown();
        }

        /// <summary>调用官方 HWi32_GetReportXml（序号 945）读取完整硬件 XML 报告。</summary>
        public static bool TryGetReportXml(out string xml)
        {
            xml = "";
            lock (Sync)
            {
                LoadLocked();
                if (!_ready || _reportXml == null) return false;

                IntPtr buf = IntPtr.Zero;
                try
                {
                    int len = 0;
                    int ret = _reportXml(IntPtr.Zero, ref len);
                    if (ret == 0 || len <= 0 || len > 32 * 1024 * 1024) return false;
                    buf = Marshal.AllocHGlobal(len + 16);
                    Marshal.WriteByte(buf, 0, 0);
                    int actual = len;
                    _reportXml(buf, ref actual);
                    int bytes = actual > 0 && actual <= len ? actual : len;
                    byte[] raw = new byte[bytes];
                    Marshal.Copy(buf, raw, 0, bytes);
                    int nul = Array.IndexOf(raw, (byte)0);
                    if (nul >= 0) bytes = nul;
                    if (bytes <= 0) return false;
                    xml = System.Text.Encoding.UTF8.GetString(raw, 0, bytes);
                    return xml.IndexOf("<HWINFO", StringComparison.OrdinalIgnoreCase) >= 0;
                }
                catch (Exception)
                {
                    xml = "";
                    return false;
                }
                finally
                {
                    if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf);
                }
            }
        }

        /// <summary>
        /// 兼容旧调用：读取风扇转速与主板温度。
        /// </summary>
        public static bool TryRead(out List<FanReading> fans, out double boardTemp)
        {
            HwSnapshot snap;
            bool ok = TryReadSnapshot(out snap);
            fans = snap.Fans;
            boardTemp = snap.BoardTemp;
            return ok;
        }

        /// <summary>
        /// 一趟扫描 BYMonitor64.dll 的全部传感器（与官方 hwinfoAddon.node 完全一致）：
        /// CPU 温度/功耗/占用/频率、GPU 温度/占用/频率/功耗/风扇、主板温度与风扇/水泵、网络上传/下载速率。
        /// </summary>
        public static bool TryReadSnapshot(out HwSnapshot snap)
        {
            snap = new HwSnapshot();
            double cpuTempPriority1 = double.NaN; // CPU (Tctl/Tdie) / CPU (Tctl) / CPU Package
            double cpuTempCoreMax = double.NaN;   // Core Max
            double cpuTempFallback = double.NaN;
            double moboCpuTemp = double.NaN;
            double netDownSum = 0;
            double netUpSum = 0;
            bool gotNet = false;

            lock (Sync)
            {
                LoadLocked();
                if (!_ready) return false;

                IntPtr buffer = IntPtr.Zero;
                IntPtr name = IntPtr.Zero;
                try
                {
                    int sensors = _count();
                    if (sensors <= 0) return false;

                    buffer = Marshal.AllocHGlobal(ResultSize);
                    name = Marshal.AllocHGlobal(256);

                    for (int i = 0; i < sensors; i++)
                    {
                        try { _readSensor(i); }
                        catch (Exception) { continue; }

                        string sensor = "";
                        try
                        {
                            Marshal.WriteByte(name, 0, 0);
                            _sensorName(i, name, 256);
                            sensor = ReadString(name, 0, 256);
                        }
                        catch (Exception) { sensor = ""; }

                        bool sensorIsGpu = sensor.IndexOf("GPU", StringComparison.OrdinalIgnoreCase) >= 0
                            || sensor.IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) >= 0
                            || sensor.IndexOf("GeForce", StringComparison.OrdinalIgnoreCase) >= 0
                            || sensor.IndexOf("Radeon", StringComparison.OrdinalIgnoreCase) >= 0;
                        bool sensorIsCpu = !sensorIsGpu && (
                            sensor.StartsWith("CPU", StringComparison.OrdinalIgnoreCase)
                            || sensor.IndexOf("Ryzen", StringComparison.OrdinalIgnoreCase) >= 0
                            || sensor.IndexOf("Intel Core", StringComparison.OrdinalIgnoreCase) >= 0);
                        bool sensorIsDisk = sensor.IndexOf("S.M.A.R.T.", StringComparison.OrdinalIgnoreCase) >= 0
                            || sensor.IndexOf("NVMe", StringComparison.OrdinalIgnoreCase) >= 0;
                        bool sensorIsNet = sensor.IndexOf("Network:", StringComparison.OrdinalIgnoreCase) >= 0;

                        // 与官方 hwinfoAddon.node（0x49b0..0x56c5）完全一致：
                        // 按 0..511 槽位遍历各读数类型，不在首条返回 0 时提前截断，且同时兼容名称与位置枚举匹配。
                        for (int sub = 0; sub < 512; sub++)
                        {
                            // 1. 温度（READING_TEMP = 1）
                            if (QueryStatus(ReadingTemp, i, sub, buffer) > 0)
                            {
                                int sLoc = ReadInt(buffer, OffSensorLoc);
                                int rLoc = ReadInt(buffer, OffReadLoc);
                                string rName = ReadString(buffer, OffReadName, 128);
                                double val = ReadDouble(buffer, OffValue);
                                if (!double.IsNaN(val) && !double.IsInfinity(val) && val > 0 && val < 140)
                                {
                                    bool isGpu = sLoc == SensorLocGpu || sensorIsGpu
                                        || rName.StartsWith("GPU ", StringComparison.OrdinalIgnoreCase);
                                    bool isDisk = sLoc == SensorLocDisk || sensorIsDisk
                                        || rName.IndexOf("Drive Temperature", StringComparison.OrdinalIgnoreCase) >= 0;
                                    bool isCpu = !isGpu && !isDisk && (sLoc == SensorLocCpu || sensorIsCpu);

                                    if (isGpu)
                                    {
                                        if (rName.Equals("GPU Hot Spot Temperature", StringComparison.OrdinalIgnoreCase))
                                            snap.GpuHotSpotTemp = val;
                                        else if (rName.Equals("GPU Temperature", StringComparison.OrdinalIgnoreCase)
                                            || rName.Equals("GPU Core Temperature", StringComparison.OrdinalIgnoreCase))
                                            snap.GpuTemp = val;
                                        else if (double.IsNaN(snap.GpuTemp))
                                            snap.GpuTemp = val;
                                    }
                                    else if (isDisk)
                                    {
                                        if (double.IsNaN(snap.DiskTemp)) snap.DiskTemp = val;
                                    }
                                    else
                                    {
                                        // 优先按官方精确读数名匹配（不依赖 sLoc 是否等于 11）
                                        if (rName.Equals("CPU (Tctl/Tdie)", StringComparison.OrdinalIgnoreCase)
                                            || rName.Equals("CPU (Tctl)", StringComparison.OrdinalIgnoreCase)
                                            || rName.Equals("CPU Package", StringComparison.OrdinalIgnoreCase)
                                            || rName.Equals("CPU (PECI)", StringComparison.OrdinalIgnoreCase)
                                            || (isCpu && rLoc == ReadingLocPackage))
                                        {
                                            if (double.IsNaN(cpuTempPriority1)) cpuTempPriority1 = val;
                                        }
                                        else if (rName.Equals("Core Max", StringComparison.OrdinalIgnoreCase)
                                            || rName.Equals("CPU Die (average)", StringComparison.OrdinalIgnoreCase)
                                            || rName.Equals("CPU CCD1 (Tdie)", StringComparison.OrdinalIgnoreCase))
                                        {
                                            if (double.IsNaN(cpuTempCoreMax)) cpuTempCoreMax = val;
                                        }
                                        else if (isCpu)
                                        {
                                            if (double.IsNaN(cpuTempFallback)) cpuTempFallback = val;
                                        }
                                        else
                                        {
                                            if (double.IsNaN(moboCpuTemp)
                                                && (rLoc == ReadingLocCpu
                                                    || rName.Equals("CPU", StringComparison.OrdinalIgnoreCase)
                                                    || rName.StartsWith("CPU ", StringComparison.OrdinalIgnoreCase)))
                                                moboCpuTemp = val;
                                            else if (snap.BoardTemp < 0
                                                && (rName.IndexOf("Motherboard", StringComparison.OrdinalIgnoreCase) >= 0
                                                    || rName.IndexOf("System", StringComparison.OrdinalIgnoreCase) >= 0))
                                                snap.BoardTemp = val;
                                        }
                                    }
                                }
                            }

                            // 2. 风扇与水泵（READING_FAN = 3）
                            if (QueryStatus(ReadingFan, i, sub, buffer) > 0)
                            {
                                int sLoc = ReadInt(buffer, OffSensorLoc);
                                int subType = ReadInt(buffer, OffReadSubType);
                                string units = ReadString(buffer, OffUnits, 32);
                                string rName = ReadString(buffer, OffReadName, 128);
                                double val = ReadDouble(buffer, OffValue);
                                bool isPercent = units.IndexOf('%') >= 0 || subType == 1 || subType == 2;
                                if (!isPercent && !double.IsNaN(val) && !double.IsInfinity(val) && val >= 0)
                                {
                                    bool isGpuFan = sLoc == SensorLocGpu || sensorIsGpu
                                        || rName.IndexOf("GPU", StringComparison.OrdinalIgnoreCase) >= 0;
                                    snap.Fans.Add(new FanReading
                                    {
                                        OnBoard = isGpuFan ? 0 : 1,
                                        Type = subType,
                                        Name = Label(sensor, rName),
                                        Value = val
                                    });
                                    if (isGpuFan && val > snap.GpuFanRpm)
                                        snap.GpuFanRpm = val;
                                }
                            }

                            // 3. 功耗（READING_POWER = 5）
                            if (QueryStatus(ReadingPower, i, sub, buffer) > 0)
                            {
                                int sLoc = ReadInt(buffer, OffSensorLoc);
                                string rName = ReadString(buffer, OffReadName, 128);
                                double val = ReadDouble(buffer, OffValue);
                                if (!double.IsNaN(val) && !double.IsInfinity(val) && val >= 0)
                                {
                                    bool isGpu = sLoc == SensorLocGpu || sensorIsGpu
                                        || rName.StartsWith("GPU ", StringComparison.OrdinalIgnoreCase);
                                    if (!isGpu && double.IsNaN(snap.CpuPower)
                                        && (rName.Equals("CPU Package Power", StringComparison.OrdinalIgnoreCase)
                                            || rName.Equals("CPU PPT", StringComparison.OrdinalIgnoreCase)))
                                        snap.CpuPower = val;
                                    else if (isGpu && double.IsNaN(snap.GpuPower)
                                        && (rName.Equals("GPU Power", StringComparison.OrdinalIgnoreCase)
                                            || rName.Equals("GPU Power (Total)", StringComparison.OrdinalIgnoreCase)
                                            || rName.Equals("Total GPU Power", StringComparison.OrdinalIgnoreCase)
                                            || rName.Equals("Total Graphics Power", StringComparison.OrdinalIgnoreCase)
                                            || rName.Equals("GPU PPT", StringComparison.OrdinalIgnoreCase)
                                            || rName.Equals("GPU ASIC Power", StringComparison.OrdinalIgnoreCase)))
                                        snap.GpuPower = val;
                                }
                            }

                            // 4. 频率（READING_CLOCK = 6）
                            if (QueryStatus(ReadingClock, i, sub, buffer) > 0)
                            {
                                int sLoc = ReadInt(buffer, OffSensorLoc);
                                string rName = ReadString(buffer, OffReadName, 128);
                                double val = ReadDouble(buffer, OffValue);
                                if (!double.IsNaN(val) && !double.IsInfinity(val) && val > 0)
                                {
                                    bool isGpu = sLoc == SensorLocGpu || sensorIsGpu
                                        || rName.StartsWith("GPU ", StringComparison.OrdinalIgnoreCase);
                                    if (!isGpu && double.IsNaN(snap.CpuClock)
                                        && rName.Equals("Average Effective Clock", StringComparison.OrdinalIgnoreCase))
                                        snap.CpuClock = val;
                                    else if (isGpu && double.IsNaN(snap.GpuClock)
                                        && (rName.Equals("GPU Clock", StringComparison.OrdinalIgnoreCase)
                                            || rName.Equals("GPU Effective Clock", StringComparison.OrdinalIgnoreCase)))
                                        snap.GpuClock = val;
                                }
                            }

                            // 5. 占用率（READING_USAGE = 7）
                            if (QueryStatus(ReadingUsage, i, sub, buffer) > 0)
                            {
                                int sLoc = ReadInt(buffer, OffSensorLoc);
                                string rName = ReadString(buffer, OffReadName, 128);
                                double val = ReadDouble(buffer, OffValue);
                                if (!double.IsNaN(val) && !double.IsInfinity(val) && val >= 0)
                                {
                                    bool isGpu = sLoc == SensorLocGpu || sensorIsGpu
                                        || rName.StartsWith("GPU ", StringComparison.OrdinalIgnoreCase);
                                    if (!isGpu)
                                    {
                                        if (rName.Equals("Total CPU Utility", StringComparison.OrdinalIgnoreCase))
                                            snap.CpuUsage = val;
                                        else if (double.IsNaN(snap.CpuUsage)
                                            && rName.Equals("Total CPU Usage", StringComparison.OrdinalIgnoreCase))
                                            snap.CpuUsage = val;
                                    }
                                    else if (double.IsNaN(snap.GpuUsage)
                                        && (rName.Equals("GPU D3D Usage", StringComparison.OrdinalIgnoreCase)
                                            || rName.Equals("GPU Core Load", StringComparison.OrdinalIgnoreCase)
                                            || rName.Equals("GPU Utilization", StringComparison.OrdinalIgnoreCase)))
                                    {
                                        snap.GpuUsage = val;
                                    }
                                }
                            }

                            // 6. 网络速率与 FPS（READING_OTHER = 8）
                            if (QueryStatus(ReadingOther, i, sub, buffer) > 0)
                            {
                                int sLoc = ReadInt(buffer, OffSensorLoc);
                                int subType = ReadInt(buffer, OffReadSubType);
                                string rName = ReadString(buffer, OffReadName, 128);
                                double val = ReadDouble(buffer, OffValue);
                                if (!double.IsNaN(val) && !double.IsInfinity(val) && val >= 0)
                                {
                                    if ((subType == OtherFps || rName.Equals("Framerate", StringComparison.OrdinalIgnoreCase))
                                        && double.IsNaN(snap.Fps))
                                    {
                                        snap.Fps = val;
                                    }
                                    else if (sLoc == SensorLocNetwork || sensorIsNet)
                                    {
                                        if (subType == OtherRateRead
                                            || rName.Equals("Current DL rate", StringComparison.OrdinalIgnoreCase))
                                        {
                                            netDownSum += val;
                                            gotNet = true;
                                        }
                                        else if (subType == OtherRateWrite
                                            || rName.Equals("Current UP rate", StringComparison.OrdinalIgnoreCase))
                                        {
                                            netUpSum += val;
                                            gotNet = true;
                                        }
                                    }
                                }
                            }
                        }
                    }

                    snap.CpuTemp = !double.IsNaN(cpuTempPriority1) ? cpuTempPriority1
                        : !double.IsNaN(cpuTempCoreMax) ? cpuTempCoreMax
                        : !double.IsNaN(cpuTempFallback) ? cpuTempFallback
                        : moboCpuTemp;
                    if (gotNet)
                    {
                        snap.HasNet = true;
                        snap.NetDownKbps = netDownSum;
                        snap.NetUpKbps = netUpSum;
                    }
                    if (!_loggedFirstScan)
                    {
                        _loggedFirstScan = true;
                        EmitLog("info", string.Format(System.Globalization.CultureInfo.InvariantCulture,
                            "首轮传感器扫描: sensors={0}, cpuTemp={1}, cpuClk={2}, gpuTemp={3}, gpuFan={4}, fans={5}, net={6}",
                            sensors,
                            double.IsNaN(snap.CpuTemp) ? "NaN" : snap.CpuTemp.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture),
                            double.IsNaN(snap.CpuClock) ? "NaN" : snap.CpuClock.ToString("0", System.Globalization.CultureInfo.InvariantCulture),
                            double.IsNaN(snap.GpuTemp) ? "NaN" : snap.GpuTemp.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture),
                            snap.GpuFanRpm.ToString("0", System.Globalization.CultureInfo.InvariantCulture),
                            snap.Fans.Count,
                            snap.HasNet));
                    }
                }
                catch (Exception)
                {
                    snap.CpuTemp = !double.IsNaN(cpuTempPriority1) ? cpuTempPriority1
                        : !double.IsNaN(cpuTempCoreMax) ? cpuTempCoreMax
                        : !double.IsNaN(cpuTempFallback) ? cpuTempFallback
                        : moboCpuTemp;
                    if (gotNet)
                    {
                        snap.HasNet = true;
                        snap.NetDownKbps = netDownSum;
                        snap.NetUpKbps = netUpSum;
                    }
                    return snap.Fans.Count > 0 || !double.IsNaN(snap.CpuTemp) || snap.HasNet;
                }
                finally
                {
                    if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
                    if (name != IntPtr.Zero) Marshal.FreeHGlobal(name);
                }
                return true;
            }
        }

        private static int QueryStatus(int type, int sensor, int sub, IntPtr result)
        {
            for (int i = 0; i < ResultSize; i += 8) Marshal.WriteInt64(result, i, 0);
            if (_sensorValue(type, sensor, sub, result) == 0) return -1;
            return ReadInt(result, OffValid) != 0 ? 1 : 0;
        }

        private static string Label(string sensor, string reading)
        {
            if (reading.Length == 0) reading = sensor;
            if (reading.Length == 0) return "Fan";
            return "Fan " + reading;
        }

        private static int ReadInt(IntPtr p, int offset)
        {
            return Marshal.ReadInt32(p, offset);
        }

        private static double ReadDouble(IntPtr p, int offset)
        {
            byte[] raw = new byte[8];
            Marshal.Copy(new IntPtr(p.ToInt64() + offset), raw, 0, 8);
            return BitConverter.ToDouble(raw, 0);
        }

        private static string ReadString(IntPtr p, int offset, int max)
        {
            if (max <= 0) return "";
            int len = 0;
            while (len < max && Marshal.ReadByte(p, offset + len) != 0) len++;
            if (len == 0) return "";
            return Marshal.PtrToStringAnsi(new IntPtr(p.ToInt64() + offset), len) ?? "";
        }
    }
}

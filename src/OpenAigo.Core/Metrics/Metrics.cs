using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Text;

namespace OpenAigo.Core;

/// <summary>
/// 厂商传感器 SDK 报上来的一条风扇/水泵读数。
///
/// 类型放在 Core 而不是设备侧，是为了让渲染层不必引用它：渲染层只消费测量值，
/// 不应该知道 HID 或面板的存在。
/// </summary>
public sealed class FanReading
{
    /// <summary>1 表示传感器在主板/EC 上，0 表示在独立板卡上。</summary>
    public int OnBoard;
    /// <summary>EFAN_TYPE：0 转速，1 百分比，2 占空比，3 水泵，4 水冷。</summary>
    public int Type;
    public string Name = "";
    /// <summary>读数单位由 <see cref="Type"/> 决定。</summary>
    public double Value;
}

public sealed class Metrics
{
    // NaN 表示"没测到"：读取失败不能看起来像个合理的数字。
    // Metrics.Demo() 填的是预览和基准用的那组数。
    public double CpuTemp = double.NaN, CpuUsage = double.NaN, CpuFreq = double.NaN, CpuPower = double.NaN, CpuVoltage = double.NaN;
    public double GpuTemp = double.NaN, GpuUsage = double.NaN, GpuFreq = double.NaN, GpuPower = double.NaN, GpuVoltage = double.NaN;
    public double GpuHotSpotTemp = double.NaN, DiskTemp = double.NaN, Fps = double.NaN, Volume = double.NaN;
    public double MemTemp = double.NaN, DiskActivity = double.NaN, DiskReadKbps = double.NaN, DiskWriteKbps = double.NaN;
    // 风扇与主板温度来自厂商传感器库（见 OpenAigo.Hardware/Fans.cs）：-1 表示读不到——
    // 没有提权、这块主板上没有该传感器，或者根本没装那支库。
    public double CpuFan = -1, GpuFan = -1, PumpFan = -1, BoardTemp = -1;
    // 概览页的内存/磁盘：官方取 telemetry 的 memory.load / memory.used / memory.total
    // 与 disk.load / disk.used / disk.total，这里由 Sensors 的 WMI 采样填。
    public double MemLoad = -1, DiskLoad = -1;
    public double MemUsedMb, MemTotalMb, DiskUsedGb, DiskTotalGb;
    /// <summary>各盘符占用率（"C:" -> 0..100），供主题控件盘符数据源使用。</summary>
    public readonly Dictionary<string, double> DriveLoads = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
    /// <summary>实时网络下载/上传速率（KB/s），由网卡字节计数填充；未采到前为 NaN。</summary>
    public double NetDownKbps = double.NaN, NetUpKbps = double.NaN;
    public System.Collections.Generic.List<FanReading> Fans =
        new System.Collections.Generic.List<FanReading>();
    public string CpuName = "";
    public string GpuName = "";
    public string MotherboardName = "";
    public string DiskName = "";
    public DateTime Now = DateTime.Now;
    public double[] History = new double[64];

    public Metrics() { for (int i = 0; i < History.Length; i++) History[i] = History.Length - i; }

    /// <summary>各采集源独立新鲜度时刻：单路挂掉只让对应指标显示 "—"，互不拖黑、互不续命。</summary>
    public DateTime SampledAt = DateTime.MinValue;
    public DateTime HwSampledAt = DateTime.MinValue;
    public DateTime StorageSampledAt = DateTime.MinValue;
    public DateTime NetSampledAt = DateTime.MinValue;
    public DateTime AudioSampledAt = DateTime.MinValue;

    /// <summary>超过这个秒数的读数按"不可用"上报，而不是把旧值冻在那里。</summary>
    public const int StaleSeconds = 10;

    private static bool IsStaleAt(DateTime at, int seconds = StaleSeconds)
    {
        return at == DateTime.MinValue || (DateTime.UtcNow - at).TotalSeconds > seconds;
    }

    public bool HwStale { get { return IsStaleAt(HwSampledAt) && IsStaleAt(SampledAt); } }
    public bool StorageStale { get { return IsStaleAt(StorageSampledAt, 15) && IsStaleAt(SampledAt); } }
    public bool NetStale { get { return IsStaleAt(NetSampledAt) && IsStaleAt(SampledAt); } }
    public bool AudioStale { get { return IsStaleAt(AudioSampledAt) && IsStaleAt(SampledAt); } }

    /// <summary>全部采集源均超时才算整体过期。</summary>
    public bool Stale
    {
        get { return HwStale && StorageStale && NetStale && AudioStale; }
    }

    public void MarkSampled()
    {
        DateTime now = DateTime.UtcNow;
        SampledAt = now;
        HwSampledAt = now;
        StorageSampledAt = now;
        NetSampledAt = now;
        AudioSampledAt = now;
    }

    public void MarkHwSampled() { HwSampledAt = DateTime.UtcNow; }
    public void MarkStorageSampled() { StorageSampledAt = DateTime.UtcNow; }
    public void MarkNetSampled() { NetSampledAt = DateTime.UtcNow; }
    public void MarkAudioSampled() { AudioSampledAt = DateTime.UtcNow; }

    /// <summary>
    /// 预览和基准渲染用的那组数。生产路径不会调用它：这是显式的"假装"模型，
    /// 免得一次真实读取失败被当成数据。
    /// </summary>
    public static Metrics Demo()
    {
        Metrics m = new Metrics();
        m.CpuTemp = 56; m.CpuUsage = 13; m.CpuFreq = 4863; m.CpuPower = 90;
        m.GpuTemp = 50; m.GpuUsage = 32; m.GpuFreq = 2652; m.GpuPower = 108;
        m.CpuName = "AMD Ryzen 9 9950X3D";
        m.GpuName = "NVIDIA GeForce RTX 5070 Ti";
        m.MarkSampled();
        return m;
    }

    /// <summary>
    /// 一次渲染所依赖、但不属于主题树的那些量的指纹：时钟与各项读数。
    /// 编辑器据此跳过结果必然相同的渲染。
    /// </summary>
    public string Fingerprint()
    {
        StringBuilder drivePart = new StringBuilder();
        lock (_chartLock)
        {
            if (DriveLoads.Count > 0)
            {
                List<string> keys = new List<string>(DriveLoads.Keys);
                keys.Sort(StringComparer.OrdinalIgnoreCase);
                foreach (string k in keys)
                {
                    drivePart.Append(k).Append('=');
                    drivePart.Append(DriveLoads[k].ToString("0", CultureInfo.InvariantCulture)).Append(';');
                }
            }
        }
        return string.Join("|", new string[]
        {
            Now.ToString("yyyyMMddHHmmss"), NormalizeTempUnit(TempUnit),
            CpuTemp.ToString("R", CultureInfo.InvariantCulture),
            CpuUsage.ToString("R", CultureInfo.InvariantCulture),
            CpuFreq.ToString("R", CultureInfo.InvariantCulture),
            CpuPower.ToString("R", CultureInfo.InvariantCulture),
            GpuTemp.ToString("R", CultureInfo.InvariantCulture),
            GpuHotSpotTemp.ToString("R", CultureInfo.InvariantCulture),
            GpuUsage.ToString("R", CultureInfo.InvariantCulture),
            GpuFreq.ToString("R", CultureInfo.InvariantCulture),
            GpuPower.ToString("R", CultureInfo.InvariantCulture),
            CpuFan.ToString("R", CultureInfo.InvariantCulture),
            GpuFan.ToString("R", CultureInfo.InvariantCulture),
            PumpFan.ToString("R", CultureInfo.InvariantCulture),
            BoardTemp.ToString("R", CultureInfo.InvariantCulture),
            MemLoad.ToString("R", CultureInfo.InvariantCulture),
            MemUsedMb.ToString("0", CultureInfo.InvariantCulture),
            MemTotalMb.ToString("0", CultureInfo.InvariantCulture),
            DiskLoad.ToString("R", CultureInfo.InvariantCulture),
            DiskUsedGb.ToString("0", CultureInfo.InvariantCulture),
            DiskTotalGb.ToString("0", CultureInfo.InvariantCulture),
            DiskTemp.ToString("R", CultureInfo.InvariantCulture),
            NetDownKbps.ToString("0.0", CultureInfo.InvariantCulture),
            NetUpKbps.ToString("0.0", CultureInfo.InvariantCulture),
            Fps.ToString("0", CultureInfo.InvariantCulture),
            Volume.ToString("0", CultureInfo.InvariantCulture),
            drivePart.ToString(),
            CpuName, GpuName, MotherboardName, DiskName,
            (HwStale ? "1" : "0") + (StorageStale ? "1" : "0") + (NetStale ? "1" : "0") + (AudioStale ? "1" : "0"),
        });
    }

    /// <summary>没测到或对应采集源已过期时显示 "—"，按官方 Index-f911b9b9.js 使用 Math.Floor 截断取整。</summary>
    private static string ShowCore(double value, string unit, bool stale)
    {
        if (stale || double.IsNaN(value) || double.IsInfinity(value)) return "—";
        return ((long)Math.Floor(value)).ToString(CultureInfo.InvariantCulture) + unit;
    }

    private static string ShowNonNegCore(double value, string unit, bool stale)
    {
        if (stale || double.IsNaN(value) || double.IsInfinity(value) || value < 0) return "—";
        return ((long)Math.Floor(value)).ToString(CultureInfo.InvariantCulture) + unit;
    }

    private string Show(double value, string unit) { return ShowCore(value, unit, HwStale); }
    private string ShowNonNeg(double value, string unit) { return ShowNonNegCore(value, unit, HwStale); }

    private static string FormatNetRate(double kbps)
    {
        if (double.IsNaN(kbps) || double.IsInfinity(kbps) || kbps < 0) return "—";
        if (kbps >= 1048576) return TrimDotZero((kbps / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture)) + "GB/s";
        if (kbps >= 1024) return TrimDotZero((kbps / 1024.0).ToString("0.0", CultureInfo.InvariantCulture)) + "MB/s";
        return TrimDotZero(Math.Round(kbps, 1).ToString("0.0", CultureInfo.InvariantCulture)) + "KB/s";
    }

    private static string TrimDotZero(string s)
    {
        return s.EndsWith(".0", StringComparison.Ordinal) ? s.Substring(0, s.Length - 2) : s;
    }

    private static string FormatGb(double gb)
    {
        if (double.IsNaN(gb) || double.IsInfinity(gb) || gb < 0) return "—";
        if (gb == 0) return "0G";
        return gb < 1 ? gb.ToString("0.0", CultureInfo.InvariantCulture) + "G" : ((long)Math.Floor(gb)).ToString(CultureInfo.InvariantCulture) + "G";
    }

    private static readonly string[] WeekCn =
        { "星期日", "星期一", "星期二", "星期三", "星期四", "星期五", "星期六" };

    /// <summary>把控件的 `source` 字符串解成设备上会显示的那段文本（覆盖官方全部 34+26 项数据源）。</summary>
    public string Resolve(string source)
    {
        if (string.IsNullOrEmpty(source)) return "";
        string tempUnit = NormalizeTempUnit(TempUnit);
        switch (source)
        {
            case "Time": return Now.ToString("HH:mm:ss");
            case "Time2": return Now.ToString("HH:mm");
            case "Date": return Now.ToString("yyyy-MM-dd");
            case "Week": return WeekCn[(int)Now.DayOfWeek];
            case "Week2": return Now.DayOfWeek.ToString();
            case "CPU Temperature": return Show(Temp(CpuTemp), UnitOf(source, tempUnit));
            case "CPU Usage": return Show(CpuUsage, "%");
            case "CPU Frequency": return Show(CpuFreq, "MHz");
            case "CPU Power": return Show(CpuPower, "W");
            case "CPU Name": return HwStale || CpuName.Length == 0 ? "—" : CpuName;
            case "GPU Temperature": return Show(Temp(GpuTemp), UnitOf(source, tempUnit));
            case "GPU Hot Spot Temperature": return Show(Temp(GpuHotSpotTemp), UnitOf(source, tempUnit));
            case "GPU Usage": return Show(GpuUsage, "%");
            case "GPU Frequency": return Show(GpuFreq, "MHz");
            case "GPU Power": return Show(GpuPower, "W");
            case "GPU Name": return HwStale || GpuName.Length == 0 ? "—" : GpuName;
            case "CPU Fan Speed": return ShowNonNeg(CpuFan, "RPM");
            case "GPU Fan Speed": return ShowNonNeg(GpuFan, "RPM");
            case "Pump Speed": return ShowNonNeg(PumpFan, "RPM");
            case "Memory Usage": return ShowNonNegCore(MemLoad, "%", StorageStale);
            case "Memory Total": return StorageStale || MemTotalMb <= 0 ? "—" : FormatGb(MemTotalMb / 1024.0);
            case "Memory Used": return StorageStale || MemTotalMb <= 0 ? "—" : FormatGb(MemUsedMb / 1024.0);
            case "Memory Free": return StorageStale || MemTotalMb <= 0 ? "—" : FormatGb(Math.Max(0, MemTotalMb - MemUsedMb) / 1024.0);
            case "Main HardDisk Usage": return ShowNonNegCore(DiskLoad, "%", StorageStale);
            case "Main HardDisk Total": return StorageStale || DiskTotalGb <= 0 ? "—" : FormatGb(DiskTotalGb);
            case "Main HardDisk Used": return StorageStale || DiskTotalGb <= 0 ? "—" : FormatGb(DiskUsedGb);
            case "Main HardDisk Free": return StorageStale || DiskTotalGb <= 0 ? "—" : FormatGb(Math.Max(0, DiskTotalGb - DiskUsedGb));
            case "Upload Speed": return NetStale ? "—" : FormatNetRate(NetUpKbps);
            case "Download Speed": return NetStale ? "—" : FormatNetRate(NetDownKbps);
            case "Motherboard Name": return (HwStale && StorageStale) || MotherboardName.Length == 0 ? "—" : MotherboardName;
            case "Disk Name": return (HwStale && StorageStale) || DiskName.Length == 0 ? "—" : DiskName;
            case "Disk Temperature": return Show(Temp(DiskTemp), UnitOf(source, tempUnit));
            case "Volume": return ShowNonNegCore(Volume, "%", AudioStale);
            case "FPS": return ShowNonNeg(Fps, "");
            default:
                if (source.Length == 2 && char.IsLetter(source[0]) && source[1] == ':')
                {
                    if (StorageStale) return "—";
                    double drv;
                    lock (_chartLock)
                    {
                        if (DriveLoads.TryGetValue(source, out drv))
                            return ShowNonNegCore(drv, "%", false);
                    }
                    return "—";
                }
                return "";
        }
    }

    /// <summary>
    /// OSD 显示的温标。官方设置与前端（Index-f911b9b9.js / Index-93b35d9b.js）均使用 "°C" / "°F"（U+00B0 + C/F）；
    /// 华氏是 `floor(9c/5 + 32)`，同时兼容历史 "℃" / "℉" 自动规范化。
    /// </summary>
    public string TempUnit = "°C";

    public static string NormalizeTempUnit(string unit)
    {
        if (string.IsNullOrEmpty(unit)) return "°C";
        return unit.IndexOf('F') >= 0 || unit.IndexOf('f') >= 0 || unit.IndexOf('℉') >= 0 ? "°F" : "°C";
    }

    public double Temp(double celsius)
    {
        if (double.IsNaN(celsius) || double.IsInfinity(celsius)) return celsius;
        return NormalizeTempUnit(TempUnit) == "°F" ? Math.Floor(9 * celsius / 5 + 32) : celsius;
    }

    /// <summary>官方 OSD 给数值类数据源配的单位后缀。</summary>
    public static string UnitOf(string source, string tempUnit)
    {
        if (string.IsNullOrEmpty(source)) return "";
        if (source.EndsWith("Usage", StringComparison.Ordinal) || source == "Volume") return "%";
        if (source.Length == 2 && char.IsLetter(source[0]) && source[1] == ':') return "%";
        if (source.EndsWith("Temperature", StringComparison.Ordinal)) return NormalizeTempUnit(tempUnit);
        if (source.EndsWith("Frequency", StringComparison.Ordinal)) return "MHz";
        if (source.EndsWith("Power", StringComparison.Ordinal)) return "W";
        if (source == "CPU Fan Speed" || source == "GPU Fan Speed" || source == "Pump Speed") return "RPM";
        if (source.StartsWith("Memory ", StringComparison.Ordinal) || source.StartsWith("Main HardDisk ", StringComparison.Ordinal)) return "G";
        if (source == "Upload Speed" || source == "Download Speed") return "KB/s";
        return "";
    }

    public readonly Dictionary<string, List<double>> ChartHistory =
        new Dictionary<string, List<double>>(StringComparer.Ordinal);

    public double[] ForcedHistory;

    /// <summary>保护共享 Metrics 在预览线程与推流线程并发读写图表历史。</summary>
    private readonly object _chartLock = new object();

    /// <summary>每个数据源见过的最大窗口，免得共用的序列被小窗口裁过头。</summary>
    private readonly Dictionary<string, int> _chartCaps = new Dictionary<string, int>(StringComparer.Ordinal);
    private string _lastChartTempUnit = "°C";

    /// <summary>
    /// 每个数据源每拍只采一次。同一数据源上的两张图各追加一次、又各自按自己的
    /// `maxTickCount` 裁剪共享序列的话，画出来的窗口就取决于控件的遍历顺序；
    /// 所以序列按所有图表里最大的窗口保留，图表自己在渲染时切自己的那一段。
    /// </summary>
    public void SampleCharts(System.Collections.Generic.IDictionary<string, int> caps)
    {
        if (caps == null) return;
        string unit = NormalizeTempUnit(TempUnit);
        lock (_chartLock)
        {
            if (unit != _lastChartTempUnit)
            {
                // 温标切换后清空温度类曲线旧单位历史，避免 °C 与 °F 混画在同一折线里。
                List<string> tempKeys = new List<string>();
                foreach (string k in ChartHistory.Keys)
                    if (k.EndsWith("Temperature", StringComparison.Ordinal)) tempKeys.Add(k);
                foreach (string k in tempKeys) ChartHistory.Remove(k);
                _lastChartTempUnit = unit;
            }
            foreach (System.Collections.Generic.KeyValuePair<string, int> kv in caps)
            {
                int asked = Math.Max(2, kv.Value);
                int known;
                if (!_chartCaps.TryGetValue(kv.Key, out known) || asked > known) _chartCaps[kv.Key] = asked;
                double v = Value(kv.Key);
                if (double.IsNaN(v) || double.IsInfinity(v)) continue;          // 采不到就整段跳过，不动序列
                PushLocked(kv.Key, v, _chartCaps[kv.Key]);
            }
        }
    }

    public void Push(string source, double value, int cap)
    {
        if (string.IsNullOrEmpty(source)) return;
        lock (_chartLock)
        {
            PushLocked(source, value, cap);
        }
    }

    private void PushLocked(string source, double value, int cap)
    {
        List<double> s;
        if (!ChartHistory.TryGetValue(source, out s))
        {
            s = new List<double>();
            ChartHistory[source] = s;
        }
        s.Add(value);
        while (s.Count > cap) s.RemoveAt(0);
    }

    public double[] ChartSamples(string source, int max)
    {
        if (ForcedHistory != null)
            return ForcedHistory.Length <= max
                ? ForcedHistory
                : Slice(ForcedHistory, ForcedHistory.Length - max, max);
        lock (_chartLock)
        {
            List<double> s;
            if (ChartHistory.TryGetValue(source, out s) && s.Count > 0)
            {
                double[] snap = s.ToArray();
                return snap.Length <= max ? snap : Slice(snap, snap.Length - max, max);
            }
        }
        // 还没有历史：这个控件才第一拍。
        return new double[] { Value(source) };
    }

    private static double[] Slice(double[] a, int from, int count)
    {
        double[] r = new double[count];
        Array.Copy(a, from, r, 0, count);
        return r;
    }

    public double Value(string source)
    {
        if (string.IsNullOrEmpty(source)) return double.NaN;
        switch (source)
        {
            case "CPU Temperature": return HwStale ? double.NaN : Temp(CpuTemp);
            case "CPU Usage": return HwStale ? double.NaN : CpuUsage;
            case "CPU Frequency": return HwStale ? double.NaN : CpuFreq;
            case "CPU Power": return HwStale ? double.NaN : CpuPower;
            case "GPU Temperature": return HwStale ? double.NaN : Temp(GpuTemp);
            case "GPU Hot Spot Temperature": return HwStale ? double.NaN : Temp(GpuHotSpotTemp);
            case "GPU Usage": return HwStale ? double.NaN : GpuUsage;
            case "GPU Frequency": return HwStale ? double.NaN : GpuFreq;
            case "GPU Power": return HwStale ? double.NaN : GpuPower;
            case "CPU Fan Speed": return !HwStale && CpuFan >= 0 ? CpuFan : double.NaN;
            case "GPU Fan Speed": return !HwStale && GpuFan >= 0 ? GpuFan : double.NaN;
            case "Pump Speed": return !HwStale && PumpFan >= 0 ? PumpFan : double.NaN;
            case "Memory Usage": return !StorageStale && MemLoad >= 0 ? MemLoad : double.NaN;
            case "Memory Total": return !StorageStale && MemTotalMb > 0 ? MemTotalMb / 1024.0 : double.NaN;
            case "Memory Used": return !StorageStale && MemTotalMb > 0 ? MemUsedMb / 1024.0 : double.NaN;
            case "Memory Free": return !StorageStale && MemTotalMb > 0 ? Math.Max(0, MemTotalMb - MemUsedMb) / 1024.0 : double.NaN;
            case "Main HardDisk Usage": return !StorageStale && DiskLoad >= 0 ? DiskLoad : double.NaN;
            case "Main HardDisk Total": return !StorageStale && DiskTotalGb > 0 ? DiskTotalGb : double.NaN;
            case "Main HardDisk Used": return !StorageStale && DiskTotalGb > 0 ? DiskUsedGb : double.NaN;
            case "Main HardDisk Free": return !StorageStale && DiskTotalGb > 0 ? Math.Max(0, DiskTotalGb - DiskUsedGb) : double.NaN;
            case "Upload Speed": return NetStale ? double.NaN : NetUpKbps;
            case "Download Speed": return NetStale ? double.NaN : NetDownKbps;
            case "Disk Temperature": return HwStale ? double.NaN : Temp(DiskTemp);
            case "Volume": return AudioStale ? double.NaN : Volume;
            case "FPS": return HwStale ? double.NaN : Fps;
            default:
                if (!StorageStale && source.Length == 2 && char.IsLetter(source[0]) && source[1] == ':')
                {
                    double drv;
                    lock (_chartLock)
                    {
                        if (DriveLoads.TryGetValue(source, out drv)) return drv;
                    }
                }
                return double.NaN;
        }
    }

    public void SetDriveLoad(string driveKey, double percent)
    {
        lock (_chartLock) { DriveLoads[driveKey] = percent; }
    }

    /// <summary>整表替换当前在线固定盘符占用率，自动清理已拔出的硬盘。</summary>
    public void ReplaceDriveLoads(IDictionary<string, double> fresh)
    {
        lock (_chartLock)
        {
            DriveLoads.Clear();
            if (fresh != null)
            {
                foreach (KeyValuePair<string, double> kv in fresh)
                    DriveLoads[kv.Key] = kv.Value;
            }
        }
    }
}

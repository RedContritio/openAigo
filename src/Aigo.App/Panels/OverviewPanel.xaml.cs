// OverviewPanel —— 官方的 状态概览 页（路由 /system-info）。
//
// 严格对齐 Index-f911b9b9.js 与 Index-426d0dc4.css：
//   · 左侧斜向折线槽（PolyLineProgress1）显示 CPU 占用率
//   · 右侧斜向折线槽（PolyLineProgress2）显示 GPU 占用率
//   · 中央单圈马蹄环（sysInfoCircle / svg17）显示内存占用率
//   · 下方梯形 U 型双边槽（PolyLineProgress3 / svg14）显示硬盘占用率
//   · 底部两条实时网络速率折线图（Download / Upload）

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

using Aigo.Core;

namespace Aigo.App
{
    /// <summary>状态概览页：四处官方进度槽、大号占用读数、六条滑条、实时网络折线。</summary>
    public partial class OverviewPanel : UserControl
    {
        private static readonly Point[] CpuWingPoints = new Point[]
        {
            new Point(231.909, 392.398),
            new Point(134.037, 392.398),
            new Point(8.7109, 62.522),
            new Point(54.1717, 0)
        };

        private static readonly Point[] GpuWingPoints = new Point[]
        {
            new Point(7.03329, 390.398),
            new Point(114.905, 390.398),
            new Point(238.032, 61.522),
            new Point(194.771, 0)
        };

        private static readonly Point[] DiskRightPoints = new Point[]
        {
            new Point(61.1755, 149),
            new Point(92.1755, 149),
            new Point(119.811, 0.580109)
        };

        private static readonly Point[] DiskLeftPoints = new Point[]
        {
            new Point(61.1755, 149),
            new Point(30.7813, 149),
            new Point(4.729858, 0.580109)
        };

        private Metrics _metrics = new Metrics();
        private HorseshoeRing _memRing;
        private LineGauge[] _gauges;

        private readonly List<double> _downHistory = new List<double>();
        private readonly List<double> _upHistory = new List<double>();
        private DateTime _lastNetPushUtc = DateTime.MinValue;
        // 对齐官方 Index-f911b9b9.js Net 组件默认 maxSize: 20
        private const int NetHistoryLimit = 20;

        public OverviewPanel()
        {
            InitializeComponent();
            ArtImage.Source = Ui.Image("bg-dashboard.png");
            Localize();
        }

        /// <summary>把页面接到一个指标源上，并初始化官方进度环与滑条。</summary>
        public void Attach(Metrics metrics)
        {
            _metrics = metrics ?? new Metrics();

            _memRing = new HorseshoeRing(157, 70, 13, MemRingHost);

            string[] names = new string[]
            {
                Lang.T("sysInfo.cpuTemp"), Lang.T("sysInfo.cpuHz"), Lang.T("sysInfo.cpuFan"),
                Lang.T("sysInfo.gpuTemp"), Lang.T("sysInfo.gpuHz"), Lang.T("sysInfo.gpuFan")
            };
            string[] units = new string[] { "°C", "MHz", "RPM", "°C", "MHz", "RPM" };
            ContentControl[] hosts = new ContentControl[]
            {
                GaugeHost0, GaugeHost1, GaugeHost2, GaugeHost3, GaugeHost4, GaugeHost5
            };

            _gauges = new LineGauge[names.Length];
            for (int i = 0; i < names.Length; i++)
            {
                _gauges[i] = new LineGauge(names[i], units[i]);
                hosts[i].Content = _gauges[i].Root;
            }

            // 预填两个 0 点，让网络折线底基在首帧就立即可见，避免纯黑空白。
            if (_downHistory.Count == 0) { _downHistory.Add(0); _downHistory.Add(0); }
            if (_upHistory.Count == 0) { _upHistory.Add(0); _upHistory.Add(0); }

            Refresh();
        }

        /// <summary>按当前语言重贴固定文案。</summary>
        public void Localize()
        {
            CpuUsageLabel.Text = Lang.T("sysInfo.cpuUsage");
            GpuUsageLabel.Text = Lang.T("sysInfo.gpuUsage");
            MemUsageLabel.Text = Lang.T("sysInfo.memory");
            DiskUseLabel.Text = Lang.T("sysInfo.hardDiskUse");
            if (_gauges != null && _gauges.Length == 6)
            {
                _gauges[0].SetTitle(Lang.T("sysInfo.cpuTemp"));
                _gauges[1].SetTitle(Lang.T("sysInfo.cpuHz"));
                _gauges[2].SetTitle(Lang.T("sysInfo.cpuFan"));
                _gauges[3].SetTitle(Lang.T("sysInfo.gpuTemp"));
                _gauges[4].SetTitle(Lang.T("sysInfo.gpuHz"));
                _gauges[5].SetTitle(Lang.T("sysInfo.gpuFan"));
            }
        }

        /// <summary>从 Metrics 里取当前数值；取不到的仍然是“—”。</summary>
        public void Refresh()
        {
            if (_gauges == null) return;
            bool hwOk = !_metrics.HwStale;
            bool storageOk = !_metrics.StorageStale;
            bool netOk = !_metrics.NetStale;

            if (hwOk && IsFinite(_metrics.CpuUsage))
            {
                double cpuUsage = Math.Max(0, Math.Min(100, Math.Floor(_metrics.CpuUsage)));
                CpuUsageText.Text = cpuUsage.ToString("0", CultureInfo.InvariantCulture);
                SetPolylineFraction(CpuWingFill, CpuWingPoints, cpuUsage / 100.0);
            }
            else
            {
                CpuUsageText.Text = "—";
                SetPolylineFraction(CpuWingFill, CpuWingPoints, 0);
            }

            if (hwOk && IsFinite(_metrics.GpuUsage))
            {
                double gpuUsage = Math.Max(0, Math.Min(100, Math.Floor(_metrics.GpuUsage)));
                GpuUsageText.Text = gpuUsage.ToString("0", CultureInfo.InvariantCulture);
                SetPolylineFraction(GpuWingFill, GpuWingPoints, gpuUsage / 100.0);
            }
            else
            {
                GpuUsageText.Text = "—";
                SetPolylineFraction(GpuWingFill, GpuWingPoints, 0);
            }

            if (storageOk && IsFinite(_metrics.MemTotalMb) && _metrics.MemTotalMb > 0
                && IsFinite(_metrics.MemLoad) && _metrics.MemLoad >= 0)
            {
                double mem = Math.Max(0, Math.Min(100, Math.Floor(_metrics.MemLoad)));
                MemUsageText.Text = mem.ToString("0", CultureInfo.InvariantCulture);
                _memRing.Set(mem / 100.0);
            }
            else
            {
                MemUsageText.Text = "—";
                _memRing.Set(0);
            }

            if (storageOk && IsFinite(_metrics.DiskTotalGb) && _metrics.DiskTotalGb > 0
                && IsFinite(_metrics.DiskUsedGb) && _metrics.DiskUsedGb >= 0
                && IsFinite(_metrics.DiskLoad) && _metrics.DiskLoad >= 0)
            {
                double disk = Math.Max(0, Math.Min(100, Math.Floor(_metrics.DiskLoad)));
                DiskUsageText.Text = disk.ToString("0", CultureInfo.InvariantCulture);
                // 与官方 c.value.use + "G/" + c.value.total + "G" 一致，Math.Floor 截断取整。
                DiskUsedText.Text = ((long)Math.Floor(_metrics.DiskUsedGb)).ToString(CultureInfo.InvariantCulture)
                    + "G/" + ((long)Math.Floor(_metrics.DiskTotalGb)).ToString(CultureInfo.InvariantCulture) + "G";
                SetPolylineFraction(DiskRightFill, DiskRightPoints, disk / 100.0);
                SetPolylineFraction(DiskLeftFill, DiskLeftPoints, disk / 100.0);
            }
            else
            {
                DiskUsageText.Text = "—";
                DiskUsedText.Text = "—";
                SetPolylineFraction(DiskRightFill, DiskRightPoints, 0);
                SetPolylineFraction(DiskLeftFill, DiskLeftPoints, 0);
            }

            CpuNameText.Text = _metrics.CpuName;
            GpuNameText.Text = _metrics.GpuName;

            string unitText = Metrics.NormalizeTempUnit(_metrics.TempUnit);
            double tempUnitMax = unitText == "°F" ? 212 : 100;
            // 官方概览页单风扇条优先显示有效水泵（> 0 RPM），停转或无水泵时回退 CPU 风扇。
            double overviewFan = IsFinite(_metrics.PumpFan) && _metrics.PumpFan > 0
                ? _metrics.PumpFan
                : _metrics.CpuFan;
            _gauges[0].Set(_metrics.Temp(_metrics.CpuTemp), tempUnitMax, unitText, !hwOk || !IsFinite(_metrics.CpuTemp));
            _gauges[1].Set(_metrics.CpuFreq, 5000, "MHz", !hwOk || !IsFinite(_metrics.CpuFreq) || _metrics.CpuFreq < 0);
            _gauges[2].Set(overviewFan, 4000, "RPM", !hwOk || !IsFinite(overviewFan) || overviewFan < 0);
            _gauges[3].Set(_metrics.Temp(_metrics.GpuTemp), tempUnitMax, unitText, !hwOk || !IsFinite(_metrics.GpuTemp));
            _gauges[4].Set(_metrics.GpuFreq, 3000, "MHz", !hwOk || !IsFinite(_metrics.GpuFreq) || _metrics.GpuFreq < 0);
            _gauges[5].Set(_metrics.GpuFan, 3000, "RPM", !hwOk || !IsFinite(_metrics.GpuFan) || _metrics.GpuFan < 0);

            double downKb = netOk && IsFinite(_metrics.NetDownKbps) && _metrics.NetDownKbps >= 0 ? _metrics.NetDownKbps : 0;
            double upKb = netOk && IsFinite(_metrics.NetUpKbps) && _metrics.NetUpKbps >= 0 ? _metrics.NetUpKbps : 0;
            string downVal, downUnit, upVal, upUnit;
            FormatRate(downKb, out downVal, out downUnit);
            FormatRate(upKb, out upVal, out upUnit);
            NetDownText.Text = downVal;
            NetDownUnitText.Text = downUnit + "/s";
            NetUpText.Text = upVal;
            NetUpUnitText.Text = upUnit + "/s";
            DateTime nowUtc = DateTime.UtcNow;
            if (_lastNetPushUtc == DateTime.MinValue || (nowUtc - _lastNetPushUtc).TotalMilliseconds >= 900)
            {
                _lastNetPushUtc = nowUtc;
                PushNetSample(_downHistory, downKb);
                PushNetSample(_upHistory, upKb);
            }
            DrawNetChart(DownLine, _downHistory);
            DrawNetChart(UpLine, _upHistory);
        }

        private static bool IsFinite(double v)
        {
            return !double.IsNaN(v) && !double.IsInfinity(v);
        }

        private static void FormatRate(double kbps, out string value, out string unit)
        {
            // 对齐官方 normal-4e3cef8e.js:
            // < 1024 → KB；< 1048576 → (t/1024).toFixed(1) 去尾零 MB；否则 GB
            if (kbps >= 1048576)
            {
                value = TrimDotZero((kbps / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture));
                unit = "GB";
            }
            else if (kbps >= 1024)
            {
                value = TrimDotZero((kbps / 1024.0).ToString("0.0", CultureInfo.InvariantCulture));
                unit = "MB";
            }
            else
            {
                value = TrimDotZero(Math.Round(kbps, 1).ToString("0.0", CultureInfo.InvariantCulture));
                unit = "KB";
            }
        }

        private static string TrimDotZero(string s)
        {
            return s.EndsWith(".0", StringComparison.Ordinal) ? s.Substring(0, s.Length - 2) : s;
        }

        private static void PushNetSample(List<double> list, double value)
        {
            list.Add(value);
            while (list.Count > NetHistoryLimit) list.RemoveAt(0);
        }

        private static void DrawNetChart(Path line, List<double> samples)
        {
            if (line == null || samples.Count < 2) return;
            double maxVal = 0;
            for (int i = 0; i < samples.Count; i++)
                if (samples[i] > maxVal) maxVal = samples[i];
            double peak = Math.Max(8.0, maxVal * 1.25);

            double w = 401.0;
            double h = 65.0;
            double bottom = h - 3.0;
            double usableH = h - 8.0;
            double step = w / (NetHistoryLimit - 1);
            double x0 = w - (samples.Count - 1) * step;

            Point[] pts = new Point[samples.Count];
            for (int i = 0; i < samples.Count; i++)
            {
                double x = x0 + i * step;
                double frac = Math.Max(0, Math.Min(1, samples[i] / peak));
                double y = bottom - frac * usableH;
                pts[i] = new Point(x, y);
            }

            // 对齐官方 ECharts smooth:true（Catmull-Rom 风格平滑三次贝塞尔曲线）。
            PathFigure fig = new PathFigure { StartPoint = pts[0], IsClosed = false };
            for (int i = 0; i < pts.Length - 1; i++)
            {
                Point p0 = i > 0 ? pts[i - 1] : pts[i];
                Point p1 = pts[i];
                Point p2 = pts[i + 1];
                Point p3 = i + 2 < pts.Length ? pts[i + 2] : p2;
                double c1x = p1.X + (p2.X - p0.X) / 6.0;
                double c1y = Math.Max(2.0, Math.Min(bottom, p1.Y + (p2.Y - p0.Y) / 6.0));
                double c2x = p2.X - (p3.X - p1.X) / 6.0;
                double c2y = Math.Max(2.0, Math.Min(bottom, p2.Y - (p3.Y - p1.Y) / 6.0));
                fig.Segments.Add(new BezierSegment(new Point(c1x, c1y), new Point(c2x, c2y), p2, true));
            }
            PathGeometry geo = new PathGeometry();
            geo.Figures.Add(fig);
            line.Data = geo;
        }

        /// <summary>按折线总长度的比例截取前段，还原官方 SVG stroke-dashoffset 进度条效果。</summary>
        private static void SetPolylineFraction(Polyline target, Point[] path, double fraction)
        {
            if (target == null || path == null || path.Length < 2) return;
            if (double.IsNaN(fraction) || double.IsInfinity(fraction) || fraction <= 0.001)
            {
                target.Points = new PointCollection();
                return;
            }
            fraction = Math.Max(0, Math.Min(1, fraction));
            double total = 0;
            for (int i = 1; i < path.Length; i++)
                total += Dist(path[i - 1], path[i]);
            double want = total * fraction;

            PointCollection pts = new PointCollection();
            pts.Add(path[0]);
            double acc = 0;
            for (int i = 1; i < path.Length; i++)
            {
                double seg = Dist(path[i - 1], path[i]);
                if (acc + seg <= want)
                {
                    pts.Add(path[i]);
                    acc += seg;
                }
                else
                {
                    double t = seg > 0 ? (want - acc) / seg : 0;
                    pts.Add(new Point(
                        path[i - 1].X + (path[i].X - path[i - 1].X) * t,
                        path[i - 1].Y + (path[i].Y - path[i - 1].Y) * t));
                    break;
                }
            }
            target.Points = pts;
        }

        private static double Dist(Point a, Point b)
        {
            double dx = b.X - a.X;
            double dy = b.Y - a.Y;
            return Math.Sqrt(dx * dx + dy * dy);
        }

        /// <summary>官方 sysInfoCircle（svg17）：157×157 单圈马蹄环，起点 125°、满幅 290°。</summary>
        private sealed class HorseshoeRing
        {
            private const double StartDeg = 125.0;
            private const double MaxSweep = 290.0;
            private readonly Path _arc;
            private readonly double _radius;
            private readonly Point _center;

            public HorseshoeRing(double size, double radius, double stroke, Canvas host)
            {
                _radius = radius;
                _center = new Point(size / 2.0, size / 2.0);

                Path track = new Path();
                track.Stroke = Brushes.Black;
                track.StrokeThickness = stroke;
                track.StrokeStartLineCap = PenLineCap.Flat;
                track.StrokeEndLineCap = PenLineCap.Flat;
                track.Data = BuildArc(MaxSweep);
                host.Children.Add(track);

                _arc = new Path();
                LinearGradientBrush g = new LinearGradientBrush();
                g.MappingMode = BrushMappingMode.Absolute;
                g.StartPoint = new Point(0, size / 2.0);
                g.EndPoint = new Point(size, size / 2.0);
                g.GradientStops.Add(new GradientStop(Color.FromRgb(0xFE, 0x01, 0xCE), 0));
                g.GradientStops.Add(new GradientStop(Color.FromRgb(0x66, 0x3F, 0xFE), 1));
                _arc.Stroke = g;
                _arc.StrokeThickness = stroke;
                _arc.StrokeStartLineCap = PenLineCap.Flat;
                _arc.StrokeEndLineCap = PenLineCap.Flat;
                host.Children.Add(_arc);
                Set(0);
            }

            public void Set(double fraction)
            {
                if (double.IsNaN(fraction) || double.IsInfinity(fraction) || fraction <= 0.001)
                {
                    _arc.Data = Geometry.Empty;
                    return;
                }
                fraction = Math.Max(0, Math.Min(1, fraction));
                _arc.Data = BuildArc(fraction * MaxSweep);
            }

            private Geometry BuildArc(double sweep)
            {
                Point from = OnCircle(StartDeg);
                Point to = OnCircle(StartDeg + sweep);
                PathFigure figure = new PathFigure();
                figure.StartPoint = from;
                figure.IsClosed = false;
                ArcSegment arc = new ArcSegment();
                arc.Point = to;
                arc.Size = new Size(_radius, _radius);
                arc.SweepDirection = SweepDirection.Clockwise;
                arc.IsLargeArc = sweep > 180;
                figure.Segments.Add(arc);
                PathGeometry geo = new PathGeometry();
                geo.Figures.Add(figure);
                return geo;
            }

            private Point OnCircle(double degrees)
            {
                double rad = degrees * Math.PI / 180.0;
                return new Point(_center.X + _radius * Math.Cos(rad),
                                 _center.Y + _radius * Math.Sin(rad));
            }
        }

        /// <summary>官方 LineProgress（data-v-7af61248）：文字行 + 170x20 渐变滑条。</summary>
        private sealed class LineGauge
        {
            private readonly TextBlock _title;
            private readonly TextBlock _value;
            private readonly Border _fill;
            private readonly TextBlock _unit;
            private readonly double _max;

            public LineGauge(string name, string unit)
            {
                Root = new StackPanel();
                Root.Width = 170;

                Grid text = new Grid();
                _title = new TextBlock();
                _title.Text = name;
                _title.FontSize = 12;
                _title.Foreground = Brushes.White;
                _title.HorizontalAlignment = HorizontalAlignment.Left;
                _title.VerticalAlignment = VerticalAlignment.Bottom;
                text.Children.Add(_title);

                StackPanel right = new StackPanel();
                right.Orientation = Orientation.Horizontal;
                right.HorizontalAlignment = HorizontalAlignment.Right;
                _value = new TextBlock();
                _value.FontSize = 16;
                _value.FontWeight = FontWeights.Bold;
                _value.Foreground = Brushes.White;
                right.Children.Add(_value);
                _unit = new TextBlock();
                _unit.Text = unit;
                _unit.FontSize = 12;
                _unit.Margin = new Thickness(5, 0, 0, 1);
                _unit.VerticalAlignment = VerticalAlignment.Bottom;
                _unit.Foreground = (Brush)new BrushConverter().ConvertFromString("#fe01ce");
                right.Children.Add(_unit);
                text.Children.Add(right);
                Root.Children.Add(text);

                // svg 170x20：轨道 y=10 从 x=10 到 x=160，线宽 10
                Grid bar = new Grid();
                bar.Width = 170;
                bar.Height = 20;
                Border rail = new Border();
                rail.Width = 150;
                rail.Height = 10;
                rail.CornerRadius = new CornerRadius(5);
                rail.Background = (Brush)new BrushConverter().ConvertFromString("#111320");
                rail.HorizontalAlignment = HorizontalAlignment.Left;
                rail.VerticalAlignment = VerticalAlignment.Center;
                rail.Margin = new Thickness(10, 0, 0, 0);
                bar.Children.Add(rail);

                _fill = new Border();
                _fill.Width = 150;
                _fill.Height = 10;
                LinearGradientBrush g = new LinearGradientBrush();
                g.MappingMode = BrushMappingMode.Absolute;
                g.StartPoint = new Point(0, 5);
                g.EndPoint = new Point(150, 5);
                g.GradientStops.Add(new GradientStop(Color.FromRgb(0xFE, 0x01, 0xCE), 0));
                g.GradientStops.Add(new GradientStop(Color.FromRgb(0x66, 0x3F, 0xFE), 1));
                _fill.Background = g;
                _fill.Clip = new RectangleGeometry(new Rect(0, 0, 0, 10), 5, 5);
                _fill.HorizontalAlignment = HorizontalAlignment.Left;
                _fill.VerticalAlignment = VerticalAlignment.Center;
                _fill.Margin = new Thickness(10, 0, 0, 0);
                bar.Children.Add(_fill);
                Root.Children.Add(bar);

                _max = 150;
            }

            public StackPanel Root { get; private set; }

            public void SetTitle(string name) { _title.Text = name; }

            public void Set(double value, double max, string unit) { Set(value, max, unit, false); }

            public void Set(double value, double max, string unit, bool unknown)
            {
                _unit.Text = unit;
                if (unknown || max <= 0 || double.IsNaN(value) || double.IsInfinity(value))
                {
                    _value.Text = "—";
                    _fill.Clip = new RectangleGeometry(new Rect(0, 0, 0, 10), 5, 5);
                    return;
                }
                _value.Text = ((long)Math.Floor(value)).ToString(CultureInfo.InvariantCulture);
                double fraction = Math.Max(0, Math.Min(1, value / max));
                double w = fraction * _max;
                double r = Math.Min(5, w / 2.0);
                _fill.Clip = new RectangleGeometry(new Rect(0, 0, w, 10), r, r);
            }
        }
    }
}

// ColorPicker —— 主题里的颜色点开就是这个对话框。
//
// 主题把颜色存成 CSS 字符串，所以这里内部用 HSV 干活（色域和三条滑杆本来就是在它上面建模的），
// 写回去是 `rgba(r, g, b, a)`——官方客户端吐的、`J.Color` 也认的就是这个写法。
//
// 做成类而不是方法，是为了让自检能在没有界面的情况下把它建出来。

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

using OpenAigo.Core;
using OpenAigo.Render;
using OpenAigo.Hardware;
using OpenAigo.Transport;
namespace OpenAigo.App
{
    public sealed class ColorPicker
    {
        public readonly Window Window;

        /// <summary>同一个窗口，换成具体类型以便取到标记里的字段。</summary>
        private ColorPickerDialog Dlg { get { return (ColorPickerDialog)Window; } }

        private readonly Rectangle _hueFill;
        private readonly Rectangle _alphaFill;
        private readonly Ellipse _fieldThumb;
        private readonly Rectangle _hueThumb;
        private readonly Rectangle _alphaThumb;
        private readonly TextBox _valueBox;
        private readonly Grid _field;
        private readonly Grid _hueBar;
        private readonly Grid _alphaBar;
        private readonly WrapPanel _presets;

        private double _hue;          // 0..360
        private double _sat;          // 0..1
        private double _val;          // 0..1
        private double _alpha = 1;    // 0..1
        private bool _loaded;

        public string Result;         // 用户确认之前是 null

        public ColorPicker(Window owner, string css, IEnumerable<string> presets)
        {
            Window = new ColorPickerDialog();
            Lang.Apply(Window);
            Window.Title = Lang.T("theme.color");
            Window resolvedOwner = Ui.ResolveOwner(owner);
            if (resolvedOwner != null) Window.Owner = resolvedOwner;

            _hueFill = Dlg.HueFill;
            _alphaFill = Dlg.AlphaFill;
            _fieldThumb = Dlg.FieldThumb;
            _hueThumb = Dlg.HueThumb;
            _alphaThumb = Dlg.AlphaThumb;
            _valueBox = Dlg.ValueBox;
            _field = Dlg.Field;
            _hueBar = Dlg.HueBar;
            _alphaBar = Dlg.AlphaBar;
            _presets = Dlg.Presets;

            SetFromColor(FromCss(css));
            BuildPresets(presets);

            _field.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
            {
                _field.CaptureMouse();
                PickField(e.GetPosition(_field));
            };
            _field.MouseMove += delegate(object s, MouseEventArgs e)
            {
                if (_field.IsMouseCaptured) PickField(e.GetPosition(_field));
            };
            _field.MouseLeftButtonUp += delegate { _field.ReleaseMouseCapture(); };

            _hueBar.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
            {
                _hueBar.CaptureMouse();
                PickHue(e.GetPosition(_hueBar));
            };
            _hueBar.MouseMove += delegate(object s, MouseEventArgs e)
            {
                if (_hueBar.IsMouseCaptured) PickHue(e.GetPosition(_hueBar));
            };
            _hueBar.MouseLeftButtonUp += delegate { _hueBar.ReleaseMouseCapture(); };

            _alphaBar.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
            {
                _alphaBar.CaptureMouse();
                PickAlpha(e.GetPosition(_alphaBar));
            };
            _alphaBar.MouseMove += delegate(object s, MouseEventArgs e)
            {
                if (_alphaBar.IsMouseCaptured) PickAlpha(e.GetPosition(_alphaBar));
            };
            _alphaBar.MouseLeftButtonUp += delegate { _alphaBar.ReleaseMouseCapture(); };

            _valueBox.LostFocus += delegate { ParseText(); };
            _valueBox.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Key != Key.Enter) return;
                ParseText();
            };

            Dlg.Title = Lang.T("theme.color");
            Dlg.CancelButton.Content = Lang.T("theme.cancel");
            Dlg.OkButton.Content = Lang.T("theme.comfirm");

            Dlg.OkButton.Click += delegate
            {
                ParseText();
                Result = Format(Current);
                Window.Close();
            };
            Dlg.CancelButton.Click += delegate
            {
                // 官方 .remove-clear 禁用了清空按钮；左侧按钮只做非破坏性取消，不把控件颜色清成全透明。
                Result = null;
                Window.Close();
            };

            _loaded = true;
            Refresh();

            // 两个滑块的位置是按量出来的宽度摆的，而窗口排过一次版之前那些宽度都是 0。
            Window.Loaded += delegate { Refresh(); };
        }

        /// <summary>弹出对话框，返回选中的 CSS 颜色；取消时返回 null。</summary>
        public static string Run(Window owner, string css, IEnumerable<string> presets)
        {
            ColorPicker picker = new ColorPicker(owner, css, presets);
            picker.Window.ShowDialog();
            return picker.Result;
        }

        /// <summary>把主题里的 CSS 颜色解析成一个 WPF 颜色。</summary>
        internal static Color FromCss(string css)
        {
            System.Drawing.Color c = J.Color(css, System.Drawing.Color.White);
            return Color.FromArgb(c.A, c.R, c.G, c.B);
        }

        private Color Current
        {
            get
            {
                Color rgb = HsvToColor(_hue, _sat, _val);
                return Color.FromArgb((byte)Math.Round(_alpha * 255), rgb.R, rgb.G, rgb.B);
            }
        }

        private void SetFromColor(Color c)
        {
            double h, s, v;
            RgbToHsv(c, out h, out s, out v);
            _hue = h;
            _sat = s;
            _val = v;
            _alpha = c.A / 255.0;
        }

        private void PickField(Point pt)
        {
            double w = Math.Max(1, _field.ActualWidth);
            double h = Math.Max(1, _field.ActualHeight);
            _sat = Math.Min(1, Math.Max(0, pt.X / w));
            _val = Math.Min(1, Math.Max(0, 1 - pt.Y / h));
            Refresh();
        }

        private void PickHue(Point pt)
        {
            double w = Math.Max(1, _hueBar.ActualWidth);
            _hue = Math.Min(360, Math.Max(0, pt.X / w * 360));
            Refresh();
        }

        private void PickAlpha(Point pt)
        {
            double w = Math.Max(1, _alphaBar.ActualWidth);
            _alpha = Math.Min(1, Math.Max(0, pt.X / w));
            Refresh();
        }

        private void ParseText()
        {
            if (!_loaded) return;
            string raw = _valueBox.Text;
            // 双哨兵法判断 CSS 是否合法：非法输入时回退当前有效色，不静默覆写成纯白。
            System.Drawing.Color c1 = J.Color(raw, System.Drawing.Color.FromArgb(0, 1, 2, 3));
            System.Drawing.Color c2 = J.Color(raw, System.Drawing.Color.FromArgb(255, 254, 253, 252));
            if (c1.ToArgb() == c2.ToArgb())
                SetFromColor(Color.FromArgb(c1.A, c1.R, c1.G, c1.B));
            Refresh();
        }

        private void BuildPresets(IEnumerable<string> presets)
        {
            if (presets == null) return;
            int count = 0;
            foreach (string css in presets)
            {
                if (count++ >= 18) break;
                Color c = FromCss(css);
                // el-color-predefine__color-selector：20×20、margin 0 0 8 8、圆角 4
                Border b = new Border();
                b.Width = 20;
                b.Height = 20;
                b.Margin = new Thickness(0, 0, 8, 8);
                b.CornerRadius = new CornerRadius(4);
                b.Background = new SolidColorBrush(c);
                b.BorderBrush = new SolidColorBrush(Color.FromRgb(0xdc, 0xdf, 0xe6));
                b.BorderThickness = new Thickness(0);
                b.ToolTip = css;
                b.Cursor = System.Windows.Input.Cursors.Hand;
                string captured = css;
                b.MouseLeftButtonUp += delegate
                {
                    SetFromColor(FromCss(captured));
                    Refresh();
                };
                _presets.Children.Add(b);
            }
        }

        private void Refresh()
        {
            Color pureHue = HsvToColor(_hue, 1, 1);
            Color rgb = HsvToColor(_hue, _sat, _val);
            Color shown = Current;

            // 色域底层必须是纯色相 (S=1, V=1)，饱和度与明度由 XAML 上方的白/黑两层渐变负责。
            _hueFill.Fill = new SolidColorBrush(Color.FromRgb(pureHue.R, pureHue.G, pureHue.B));
            double w = Math.Max(1, _field.ActualWidth);
            double h = Math.Max(1, _field.ActualHeight);
            Canvas.SetLeft(_fieldThumb, _sat * w - _fieldThumb.Width / 2);
            Canvas.SetTop(_fieldThumb, (1 - _val) * h - _fieldThumb.Height / 2);
            _fieldThumb.Stroke = _val > 0.6 && _sat < 0.3 ? Brushes.Black : Brushes.White;

            Canvas.SetLeft(_hueThumb, _hue / 360 * Math.Max(1, _hueBar.ActualWidth) - 2);

            LinearGradientBrush ramp = new LinearGradientBrush();
            ramp.StartPoint = new Point(0, 0);
            ramp.EndPoint = new Point(1, 0);
            ramp.GradientStops.Add(new GradientStop(Color.FromArgb(0, rgb.R, rgb.G, rgb.B), 0));
            ramp.GradientStops.Add(new GradientStop(Color.FromArgb(255, rgb.R, rgb.G, rgb.B), 1));
            _alphaFill.Fill = ramp;
            Canvas.SetLeft(_alphaThumb, _alpha * Math.Max(1, _alphaBar.ActualWidth) - 2);

            if (_loaded) _valueBox.Text = Format(shown);
        }

        internal static Color HsvToColor(double h, double s, double v)
        {
            h = ((h % 360) + 360) % 360;
            double c = v * s;
            double x = c * (1 - Math.Abs((h / 60) % 2 - 1));
            double m = v - c;
            double r = 0, g = 0, b = 0;
            if (h < 60) { r = c; g = x; }
            else if (h < 120) { r = x; g = c; }
            else if (h < 180) { g = c; b = x; }
            else if (h < 240) { g = x; b = c; }
            else if (h < 300) { r = x; b = c; }
            else { r = c; b = x; }
            return Color.FromRgb(Byte(r + m), Byte(g + m), Byte(b + m));
        }

        internal static void RgbToHsv(Color c, out double h, out double s, out double v)
        {
            double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
            double max = Math.Max(r, Math.Max(g, b));
            double min = Math.Min(r, Math.Min(g, b));
            double d = max - min;
            v = max;
            s = max <= 0 ? 0 : d / max;
            if (d <= 0) { h = 0; return; }
            if (max == r) h = ((g - b) / d) % 6;
            else if (max == g) h = (b - r) / d + 2;
            else h = (r - g) / d + 4;
            h *= 60;
            if (h < 0) h += 360;
        }

        private static byte Byte(double v)
        {
            int i = (int)Math.Round(v * 255);
            if (i < 0) i = 0;
            if (i > 255) i = 255;
            return (byte)i;
        }

        /// <summary>按主题 JSON 的写法格式化：rgba(r, g, b, a)。</summary>
        internal static string Format(Color c)
        {
            return string.Format(CultureInfo.InvariantCulture, "rgba({0}, {1}, {2}, {3})",
                c.R, c.G, c.B, TrimAlpha(c.A / 255.0));
        }

        private static string TrimAlpha(double a)
        {
            string text = a.ToString("0.###", CultureInfo.InvariantCulture);
            return text.Length == 0 ? "1" : text;
        }
    }
}

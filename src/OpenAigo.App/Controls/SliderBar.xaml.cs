// SliderBar —— 官方那条 250px 进度条，配 13×23 的白色手柄。
// 结构在 SliderBar.xaml 里；这个文件管拖动、吸附和夹取。

using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace OpenAigo.App
{
    /// <summary>一条 0..250 像素的滑条：轨道、渐变填充、白色手柄、数值与可选刻度。</summary>
    public partial class SliderBar : UserControl
    {
        private double _min;
        private double _max = 100;
        private double _step = 1;
        private int _current;
        private bool _dragging;

        public SliderBar()
        {
            InitializeComponent();
            ValueText.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
            // 仅绑定在滑轨 Rail 上，避免点击数值文字或刻度标签误触拖动并发出 HID 指令。
            Rail.MouseLeftButtonDown += OnDown;
            Rail.MouseMove += OnMove;
            Rail.MouseLeftButtonUp += OnUp;
            Rail.LostMouseCapture += OnLostCapture;
        }

        /// <summary>每次拖完才发一次。</summary>
        public event Action<int> Changed;

        public int Value { get { return _current; } }

        /// <summary>设置取值范围；给了刻度就一并铺上。</summary>
        public void Configure(double min, double max, double step, string[] marks)
        {
            _min = min;
            _max = max;
            _step = step;
            if (marks != null) SetMarks(marks);
        }

        public void SetValue(int value)
        {
            double v = Math.Max(_min, Math.Min(_max, value));
            if (_step > 0 && _max - _min > 0)
                v = _min + Math.Round((v - _min) / _step) * _step;
            _current = (int)Math.Round(v);
            double fraction = _max > _min ? (_current - _min) / (_max - _min) : 0;
            Fill.Width = Math.Max(0, Math.Min(1, fraction)) * 250;
            HandleShift.X = -5.0 + fraction * 250;
            ValueText.Text = _current.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>按精确比例 i/(N-1) 摆放刻度，首尾贴边、中间刻度中心与滑块位置 0px 偏差。</summary>
        private void SetMarks(string[] marks)
        {
            MarkRow.Height = new GridLength(22);
            MarkHost.Children.Clear();
            if (marks == null || marks.Length == 0) return;

            for (int i = 0; i < marks.Length; i++)
            {
                TextBlock mark = Look.Text(marks[i], 14, Look.Ink);
                mark.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
                mark.Height = 20;
                mark.Measure(new Size(double.PositiveInfinity, 20));
                double w = mark.DesiredSize.Width;
                double left;
                if (marks.Length == 1)
                    left = (250.0 - w) / 2.0;
                else if (i == 0)
                    left = 0;
                else if (i == marks.Length - 1)
                    left = Math.Max(0, 250.0 - w);
                else
                    left = Math.Max(0, Math.Min(250.0 - w, 250.0 * i / (marks.Length - 1) - w / 2.0));
                Canvas.SetLeft(mark, left);
                Canvas.SetTop(mark, 0);
                MarkHost.Children.Add(mark);
            }
        }

        private int _dragStartValue;

        private void OnDown(object sender, MouseButtonEventArgs e)
        {
            _dragStartValue = _current;
            _dragging = true;
            Rail.CaptureMouse();
            Pick(e.GetPosition(Rail).X);
        }

        private void OnMove(object sender, MouseEventArgs e)
        {
            if (!_dragging) return;
            Pick(e.GetPosition(Rail).X);
        }

        private void OnUp(object sender, MouseButtonEventArgs e)
        {
            if (!_dragging) return;
            _dragging = false;
            Rail.ReleaseMouseCapture();
            Action<int> handler = Changed;
            if (handler != null) handler(_current);
        }

        private void OnLostCapture(object sender, MouseEventArgs e)
        {
            if (!_dragging) return;
            _dragging = false;
            SetValue(_dragStartValue);
        }

        private void Pick(double x)
        {
            double fraction = Math.Max(0, Math.Min(1, x / 250));
            SetValue((int)Math.Round(_min + fraction * (_max - _min)));
        }
    }
}

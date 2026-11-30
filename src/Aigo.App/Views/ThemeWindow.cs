// ThemeWindow — 官方那扇 630×850 的主题窗口。
//
// 官方把主题页放在独立窗口里（Index-aa8e0017.js 的 .themeModule：630×850、圆角 10、
// 深色 #0b0d1a、顶部 .mytop 标题栏 19px/700/#ff003d + 23×23 最小化与关闭按钮），
// 主窗口的「主題编辑」走的是 /theme-editor（编辑器）。这里照同一套尺寸与配色开窗，
// 内容就是主题页（当前主题大图 + 近期使用卡片条 + 六个按钮 + 主题选择抽屉）。

using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

using Aigo.Core;
using Aigo.Render;
using Aigo.Hardware;
using Aigo.Transport;
namespace Aigo.App
{
    public sealed class ThemeWindow
    {
        private readonly Grid _host;

        public readonly Window Window;
        public bool AllowClose { get; set; }

        public ThemeWindow(Window owner, string title)
        {
            Window = new Window();
            Window.Owner = owner;
            Window.Title = title;
            Window.Width = 630;
            double workH = SystemParameters.WorkArea.Height;
            Window.Height = workH > 0 ? Math.Min(850, Math.Max(560, workH - 24)) : 850;
            Window.WindowStyle = WindowStyle.None;
            Window.AllowsTransparency = true;
            Window.ResizeMode = ResizeMode.NoResize;
            Window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Window.Background = Brushes.Transparent;
            // Alt+F4 或任务栏关闭时改为隐藏而非销毁窗口，避免再次 OpenThemeWindow() 对已关闭 Window 调 Show() 崩溃。
            Window.Closing += delegate(object s, System.ComponentModel.CancelEventArgs e)
            {
                if (AllowClose) return;
                e.Cancel = true;
                Window.Hide();
            };

            // 官方 .themeModule{border-radius:10px; background:#0b0d1a} + .myBgColor 右侧径向红紫辉光
            Border shell = new Border();
            shell.CornerRadius = new CornerRadius(10);
            shell.Background = new SolidColorBrush(Color.FromRgb(0x0b, 0x0d, 0x1a));
            shell.ClipToBounds = true;

            Grid root = new Grid();
            RadialGradientBrush glow = new RadialGradientBrush();
            glow.GradientOrigin = new Point(1.11, 0.5);
            glow.Center = new Point(1.11, 0.5);
            glow.RadiusX = 1.05;
            glow.RadiusY = 1.07;
            glow.GradientStops.Add(new GradientStop(Color.FromRgb(0x72, 0x0d, 0x19), 0));
            glow.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0x21, 0x29, 0x39), 1));
            Border ambient = new Border();
            ambient.Background = glow;
            ambient.Opacity = 0.51;
            ambient.IsHitTestVisible = false;
            ambient.RenderTransformOrigin = new Point(0.5, 0.5);
            ambient.RenderTransform = new ScaleTransform(-1, 1);
            Grid.SetRowSpan(ambient, 2);

            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.Children.Add(ambient);
            root.Children.Add(BuildTopBar(title));

            _host = new Grid();
            Grid.SetRow(_host, 1);
            root.Children.Add(_host);
            shell.Child = root;
            Window.Content = shell;
        }

        /// <summary>
        /// .mytop{-webkit-app-region:drag;display:flex;justify-content:space-between;margin-bottom:30px}
        /// .tile{font-size:19px;font-weight:700;color:#ff003d}
        /// .minbtn / .closebtn{width:23px;height:23px}
        /// </summary>
        private UIElement BuildTopBar(string title)
        {
            Grid bar = new Grid();
            bar.Margin = new Thickness(20, 15, 20, 30);
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            TextBlock label = new TextBlock();
            label.Text = title;
            label.FontSize = 19;
            label.FontWeight = FontWeights.Bold;
            label.Foreground = new SolidColorBrush(Color.FromRgb(0xff, 0x00, 0x3d));
            label.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(label, 0);
            bar.Children.Add(label);

            StackPanel buttons = new StackPanel();
            buttons.Orientation = Orientation.Horizontal;
            buttons.VerticalAlignment = VerticalAlignment.Center;
            buttons.Children.Add(ChromeButton(false));
            buttons.Children.Add(ChromeButton(true));
            Grid.SetColumn(buttons, 1);
            bar.Children.Add(buttons);

            // 无边框窗口靠这一条拖拽（.mytop 的 -webkit-app-region:drag）
            bar.MouseLeftButtonDown += delegate
            {
                try { Window.DragMove(); }
                catch (InvalidOperationException) { }
            };
            return bar;
        }

        private UIElement ChromeButton(bool close)
        {
            Button b = new Button();
            b.Width = 23;
            b.Height = 23;
            b.Margin = new Thickness(close ? 15 : 0, 0, 0, 0);
            b.Cursor = System.Windows.Input.Cursors.Hand;
            b.ToolTip = close ? Lang.T("sysInfo.close") : Lang.T("最小化");
            b.Style = (Style)b.FindResource("GlyphButton");

            Path glyph = new Path();
            glyph.Stroke = Brushes.White;
            glyph.StrokeThickness = 1.4;
            glyph.StrokeStartLineCap = PenLineCap.Round;
            glyph.StrokeEndLineCap = PenLineCap.Round;
            glyph.Data = Geometry.Parse(close ? "M0,0 L11,11 M11,0 L0,11" : "M0,6 L11,6");
            b.Content = glyph;

            if (close) b.Click += delegate { Window.Hide(); };
            else b.Click += delegate { ToggleMinimize(); };
            return b;
        }

        private void ToggleMinimize()
        {
            Window.WindowState = Window.WindowState == WindowState.Minimized
                ? WindowState.Normal
                : WindowState.Minimized;
        }


        public void SetContent(UIElement content)
        {
            _host.Children.Clear();
            if (content != null) _host.Children.Add(content);
        }

        /// <summary>离线 dump 用：窗口内容根（标题栏 + 主题页）。</summary>
        public FrameworkElement Root
        {
            get { return Window.Content as FrameworkElement; }
        }

        /// <summary>量尺寸时不抢焦点，和主窗口的 Park 同一条规则。</summary>
        public void ShowParked()
        {
            Window.WindowStartupLocation = WindowStartupLocation.Manual;
            Window.ShowActivated = false;
            Window.Left = -6000;
            Window.Top = -6000;
            Window.Show();
        }
    }
}

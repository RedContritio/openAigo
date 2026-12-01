// HomeView —— 主题页。版式在 HomeView.xaml 里；这个文件接上两处窗口没法声明式绑定的点击区
// （卡片条的拖动面），并且每个命令按钮发一个事件。

using System;
using System.Windows.Controls;
using System.Windows.Input;

namespace OpenAigo.App
{
    /// <summary>主题页：当前主题大图、卡片条、操作按钮组、抽屉。</summary>
    public partial class HomeView : UserControl
    {
        public HomeView()
        {
            InitializeComponent();
            Localize();
        }

        /// <summary>上一格 / 下一格，参数 -1 或 +1。</summary>
        public event Action<int> StepRequested;

        public event Action SwitchBackdropRequested;

        public event Action UseThemeRequested;

        public event Action DeleteThemeRequested;

        public event Action ImportThemeRequested;

        public event Action ExportThemeRequested;

        public event Action EditThemeRequested;

        public event Action ChooseThemeRequested;

        /// <summary>按下卡片条。</summary>
        public event MouseButtonEventHandler StripeDown;

        /// <summary>指针在卡片条上移动。</summary>
        public event MouseEventHandler StripeMove;

        /// <summary>松开卡片条。</summary>
        public event MouseButtonEventHandler StripeUp;

        /// <summary>把高亮主题的宽高调整到 canvasProperties 给的值。</summary>
        public void SizeActiveFrame(double width, double height)
        {
            ActiveFrame.Width = width;
            ActiveFrame.Height = height;
        }

        /// <summary>圆屏/方屏切换只改内层黑色胶囊的圆角，不扭曲外层 #0b0d1a 抽屉容器。</summary>
        public void ApplyScreenShape(bool round)
        {
            ThemeDrawer.CornerRadius = new System.Windows.CornerRadius(0);
            DrawerPill.CornerRadius = new System.Windows.CornerRadius(round ? 96 : 16);
        }

        /// <summary>按当前语言重贴那六处文案。</summary>
        public void Localize()
        {
            RecentText.Text = Lang.T("theme.recentUseTheme");
            ChangeBackdropButton.Content = Lang.T("theme.switchBgImg");
            EditButton.Content = Lang.T("theme.themeEdit");
            ChooseButton.Content = Lang.T("theme.themeChoose");
            UseButton.Content = Lang.T("theme.themeUse");
            DeleteButton.Content = Lang.T("theme.deleteTheme");
            ImportButton.Content = Lang.T("theme.importTheme");
            ExportButton.Content = Lang.T("theme.exportTheme");
        }

        private void OnPrev(object sender, System.Windows.RoutedEventArgs e)
        {
            Action<int> handler = StepRequested;
            if (handler != null) handler(-1);
        }

        private void OnNext(object sender, System.Windows.RoutedEventArgs e)
        {
            Action<int> handler = StepRequested;
            if (handler != null) handler(1);
        }

        private void OnSwitchBackdrop(object sender, System.Windows.RoutedEventArgs e)
        {
            Action handler = SwitchBackdropRequested;
            if (handler != null) handler();
        }

        private void OnUseTheme(object sender, System.Windows.RoutedEventArgs e) { Raise(UseThemeRequested); }

        private void OnDeleteTheme(object sender, System.Windows.RoutedEventArgs e) { Raise(DeleteThemeRequested); }

        private void OnImportTheme(object sender, System.Windows.RoutedEventArgs e) { Raise(ImportThemeRequested); }

        private void OnExportTheme(object sender, System.Windows.RoutedEventArgs e) { Raise(ExportThemeRequested); }

        private void OnEditTheme(object sender, System.Windows.RoutedEventArgs e) { Raise(EditThemeRequested); }

        private void OnChooseTheme(object sender, System.Windows.RoutedEventArgs e) { Raise(ChooseThemeRequested); }

        private void OnStripeDown(object sender, MouseButtonEventArgs e)
        {
            MouseButtonEventHandler handler = StripeDown;
            if (handler != null) handler(sender, e);
        }

        private void OnStripeMove(object sender, MouseEventArgs e)
        {
            MouseEventHandler handler = StripeMove;
            if (handler != null) handler(sender, e);
        }

        private void OnStripeUp(object sender, MouseButtonEventArgs e)
        {
            MouseButtonEventHandler handler = StripeUp;
            if (handler != null) handler(sender, e);
        }

        private static void Raise(Action handler)
        {
            if (handler != null) handler();
        }
    }
}

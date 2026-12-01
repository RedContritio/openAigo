using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Path = System.IO.Path;
using System.Windows.Threading;
using OpenAigo.Hardware;
using OpenAigo.Render;
using OpenAigo.Transport;

using OpenAigo.Core;

namespace OpenAigo.App
{
    /// <summary>窗口外壳、导航、页面切换。</summary>
    public sealed partial class Editor : Window, IInspectorHost
    {
        private const string BackupSuffix = ".editor.bak";

        private readonly string _storePath;
        private readonly string _initialPick;


        private readonly Metrics _metrics = new Metrics();
        private Sensors _sensors;
        private DispatcherTimer _timer;
        private DispatcherTimer _toastTimer;
        private bool _suppress;                 // 挡住 UI → 模型 的回环反馈
        private readonly List<int> _visibleThemeIndices = new List<int>();
        private int _screenW = 1920;
        private int _screenH = 462;
        private string _activeDeviceSn;

        private readonly StageDragSession _drag = new StageDragSession();
        private static readonly double[] NoLines = new double[0];


        // 文档本身住在 DocumentSession 里；下面这些只是转发，让窗口保留原来的说法而不持有数据。

        private readonly DocumentSession _doc = new DocumentSession();

        private Dictionary<string, object> _store
        {
            get { return _doc.Store; }
            set { _doc.Store = value; }
        }

        private List<object> _themes
        {
            get { return _doc.Themes; }
            set { _doc.Themes = value; }
        }

        private Dictionary<string, object> _theme
        {
            get { return _doc.Theme; }
            set { _doc.Theme = value; }
        }

        private List<object> _widgets
        {
            get { return _doc.Widgets; }
            set { _doc.Widgets = value; }
        }

        private int _currentIndex
        {
            get { return _doc.Index; }
            set { _doc.Index = value; }
        }

        private int _sel
        {
            get { return _doc.Selection; }
            set { _doc.Selection = value; }
        }

        private List<int> _picked { get { return _doc.Picked; } }
        private List<string> _undo { get { return _doc.Undo; } }
        private List<string> _redo { get { return _doc.Redo; } }
        private string _baseline { get { return _doc.Baseline; } }
        private bool _dirty { get { return _doc.IsDirty; } }

        private StoreFile.Snapshot _storeSnapshot
        {
            get { return _doc.StoreSnapshot; }
            set { _doc.StoreSnapshot = value; }
        }

        // 界面句柄
        private string _widgetSig = "";

        // 官方外壳：左侧导航 + 右侧内容页（见 EditorWindow.xaml 顶部注释）
        private readonly Dictionary<string, UIElement> _pages = new Dictionary<string, UIElement>();
        private string _page;                  // 首屏由 ShowPage 决定（官方从主题页进）
        private static readonly string[][] NavEntries = new string[][] {
            new string[] { "overview", "tab.overview", "nav-overview.png" },
            new string[] { "hardware", "tab.hardware", "nav-hardware.png" },
            new string[] { "device",   "tab.device",   "nav-device.png" },
            new string[] { "theme",    "tab.theme",    "nav-theme.png" },
            new string[] { "setting",  "tab.setting",  "nav-setting.png" } };

        private OverviewPanel _overview;
        private SysInfoPanel _sysInfo;       // 硬件信息页，--dump-all 用来切类目
        private ThemeWindow _themeWindow;    // 官方那扇 630×850 的主题窗口
        private HomeController _homeCtrl;    // 主题页控制器（卡片条/抽屉/预览缓存）
        private string _deviceThemeId = "";     // 水冷屏正在显示的那个主题
        private bool _roundScreen;              // 设备屏是圆的（deviceConfig.screenStatus == "round"）
        private string _clipboard;              // 复制下来的单个控件，JSON 形式

        public Metrics PreviewMetrics { get { return _metrics; } }

        public Editor(string storePath, string initialPick)
        {
            InitializeComponent();
            _storePath = storePath;
            _initialPick = initialPick;


            BuildNav();
            WireChrome();
            WireBackdropVideo();
            this.IsVisibleChanged += delegate { OnWindowVisibilityChanged(); };
            this.StateChanged += delegate { OnWindowVisibilityChanged(); };

            Overlay.Background = Brushes.Transparent;
            Overlay.MouseLeftButtonDown += OverlayDown;
            Overlay.MouseMove += OverlayMove;
            Overlay.MouseLeftButtonUp += OverlayUp;
            Overlay.LostMouseCapture += OverlayLostCapture;

            ThemeList.SelectionChanged += delegate { SelectVisibleTheme(ThemeList.SelectedIndex); };
            WidgetList.SelectionChanged += WidgetListChanged;

            LocalizeEditorChrome();

            // 主题名称输入框就是官方 .ops_right1--input：改完回车或失焦即改名。
            if (ThemeTitle != null)
            {
                ThemeTitle.LostFocus += delegate { CommitThemeName(); };
                ThemeTitle.KeyDown += delegate(object s, KeyEventArgs e)
                {
                    if (e.Key != Key.Enter) return;
                    CommitThemeName();
                    e.Handled = true;
                };
            }

            Wire("ResetButton", delegate { ClearWidgets(); });
            Wire("UploadButton", delegate { UploadBackdrop(); });
            Wire("ApplyButton", delegate { ApplyCurrentTheme(); });

            Wire("SettingsButton", delegate { ShowPage("setting"); });
            Wire("ScreenButton", delegate { ShowPage("device"); });
            Wire("FirmwareButton", delegate { FlashFirmware(); });
            Wire("HardwareButton", delegate { ShowPage("hardware"); });
            Wire("LangButton", delegate { ToggleLanguage(); });
            Wire("UndoButton", delegate { Undo(); });
            Wire("RedoButton", delegate { Redo(); });
            Wire("SaveButton", delegate { Save(showSavedFeedback: true); });
                Wire("NewButton", delegate { NewTheme(); });
            Wire("SaveAsButton", delegate { SaveAs(); });
            Wire("RenameButton", delegate { Rename(); });
            Wire("ImportButton", delegate { ImportTheme(); });
            Wire("ExportButton", delegate { ExportTheme(); });
            Wire("UpButton", delegate { Reorder(-1); });
            Wire("DownButton", delegate { Reorder(1); });
            Wire("DupButton", delegate { Duplicate(); });
            Wire("DelButton", delegate { Delete(); });
            Wire("BackdropButton", delegate { ChooseBackdrop(); });
            for (int i = 1; i <= 9; i++)
            {
                int slot = i;
                Wire("Align" + i, delegate { AlignSlot(slot); });
            }
            Wire("DistributeVButton", delegate { Distribute(false); });

            this.KeyDown += WindowKeyDown;

            // XAML 里的文案要等视觉树建起来才换得动，也就是 Loaded 时——解析发生在套模板之前。
            this.Loaded += delegate
            {
                Lang.Apply(this);
            };

            _metrics.TempUnit = Settings.TempUnit;
            BuildPalette();
            LiveToggle.Checked += delegate { SyncTimer(); };
            LiveToggle.Unchecked += delegate { SyncTimer(); };
        }

        private void Wire(string name, RoutedEventHandler handler)
        {
            Button b = this.FindName(name) as Button;
            if (b != null) b.Click += handler;
        }

        // 官方窗口是无边框的：顶部 23px 渐变条既是拖拽区，右下角两个 23×23 的最小化/关闭。
        // 事件在代码里挂——XAML 里的事件属性解析不了。

        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        private DispatcherTimer _usbDebounceTimer;
        private bool? _lastUsbPresent;
        private bool _lastSessionConnected;
        private System.Windows.Interop.HwndSource _hwndSource;

        private const int WM_DEVICECHANGE = 0x0219;
        private const int DBT_DEVNODES_CHANGED = 0x0007;
        private const int DBT_DEVICEARRIVAL = 0x8000;
        private const int DBT_DEVICEREMOVECOMPLETE = 0x8004;

        private void WireChrome()
        {
            // 用 Windows 11 原生 DWM 硬件圆角替代 AllowsTransparency，保持全窗口 ClearType 字体抗锯齿。
            // 同时挂载 WM_DEVICECHANGE 钩子实现 USB 热插拔自动刷新设备页。
            this.SourceInitialized += delegate
            {
                try
                {
                    IntPtr hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                    if (hwnd != IntPtr.Zero)
                    {
                        int round = 2; // DWMWCP_ROUND
                        DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));
                        _hwndSource = System.Windows.Interop.HwndSource.FromHwnd(hwnd);
                        if (_hwndSource != null) _hwndSource.AddHook(WndProc);
                    }
                }
                catch (Exception) { }
            };

            Border bar = this.FindName("ChromeBar") as Border;
            if (bar != null)
                bar.MouseLeftButtonDown += delegate
                {
                    try { this.DragMove(); }
                    catch (InvalidOperationException) { }
                };

            // 关闭/最小化图标就是官方样式表里那两张 13×13 的 PNG（蓝白主题下自动着深蓝灰）。
            RefreshChromeIcons();
            AppTheme.Changed += OnAppThemeChanged;
            this.Closed += delegate { AppTheme.Changed -= OnAppThemeChanged; };

            Button min = this.FindName("MinButton") as Button;
            if (min != null) min.Click += delegate { this.WindowState = WindowState.Minimized; };

            Button closeButton = this.FindName("CloseWindowButton") as Button;
            if (closeButton != null) closeButton.Click += delegate { this.Close(); };
        }

        private void RefreshChromeIcons()
        {
            Image close = this.FindName("CloseGlyph") as Image;
            if (close != null) close.Source = AppTheme.Icon("chrome-close.png");
            Image minGlyph = this.FindName("MinGlyph") as Image;
            if (minGlyph != null) minGlyph.Source = AppTheme.Icon("chrome-min.png");
        }

        private void OnAppThemeChanged()
        {
            RefreshChromeIcons();
            if (NavHost != null) NavHost.RefreshIcons();
            if (_overview != null) _overview.RefreshThemeAssets();
            if (_sel >= 0) BuildInspector();
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_DEVICECHANGE)
            {
                int ev = wParam.ToInt32();
                if (ev == DBT_DEVNODES_CHANGED || ev == DBT_DEVICEARRIVAL || ev == DBT_DEVICEREMOVECOMPLETE)
                    ScheduleUsbRefresh();
            }
            return IntPtr.Zero;
        }

        private void ScheduleUsbRefresh()
        {
            if (_usbDebounceTimer == null)
            {
                _usbDebounceTimer = new DispatcherTimer();
                _usbDebounceTimer.Interval = TimeSpan.FromMilliseconds(450);
                _usbDebounceTimer.Tick += delegate
                {
                    _usbDebounceTimer.Stop();
                    ProbeUsbPresenceAsync();
                };
            }
            _usbDebounceTimer.Stop();
            _usbDebounceTimer.Start();
        }

        private void ProbeUsbPresenceAsync()
        {
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                bool present = false;
                try
                {
                    present = Hid.Enumerate(Streamer.DefaultVid, Streamer.DefaultPid).Count > 0;
                }
                catch (Exception) { present = false; }
                try
                {
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        bool changed = !_lastUsbPresent.HasValue || _lastUsbPresent.Value != present;
                        _lastUsbPresent = present;
                        if (!changed) return;
                        Log.Info("usb", present ? "检测到设备热插接入" : "检测到设备断开");
                        UIElement devPage;
                        if (_pages.TryGetValue("device", out devPage) && devPage is SerialPanel)
                            ((SerialPanel)devPage).OnUsbPresenceChanged(present);
                    }));
                }
                catch (Exception) { }
            });
        }

        // 官方主窗口是「左侧 177px 竖排菜单 + 右侧标题与内容页」，路由为
        // /system-info、/system-specification、/serial、/theme-editor、/setting
        // （见 /out/renderer/assets/index-7d471f67.js 的菜单数组）。
        //
        // 版式数值全部照 index-0113497c.css：
        //   .el-menu-item  高 51px、上下外边距 23px、图标 20×21.67 左右外边距 20px、字号 16px
        //   .is-active     linear-gradient(90deg,rgba(44,16,29,0) -4.53%,#663ffe 101.85%)、圆角 0 10px 10px 0
        //   图标本身是官方打包的 20px PNG（`aigo-re icons sync` 导出）。


        private void BuildNav()
        {
            Image slogan = this.FindName("Slogan") as Image;
            if (slogan != null) slogan.Source = Ui.Image("logo.png");

            List<NavItem> items = new List<NavItem>(NavEntries.Length);
            for (int i = 0; i < NavEntries.Length; i++)
            {
                string key = NavEntries[i][0];
                items.Add(new NavItem(key, NavEntries[i][1], Lang.T(NavEntries[i][1]), NavEntries[i][2]));
                items[i].Select = new RelayCommand(delegate(object k) { ShowPage((string)k); }, key);
            }
            NavHost.Show(items);
            HighlightNav();
        }

        private void HighlightNav()
        {
            NavHost.Highlight(_page);
        }

        /// <summary>托盘隐藏窗口收到 WM_DEVICECHANGE 时转交此处（--tray 启动未建主窗句柄也能感知热插拔）。</summary>
        public void OnExternalDeviceChange()
        {
            ScheduleUsbRefresh();
        }

        public void ShowPage(string key)
        {
            bool reopenHiddenHome = key == "home" && (_themeWindow == null || !_themeWindow.Window.IsVisible);
            if (key == _page && !reopenHiddenHome && key != "hardware" && key != "device" && key != "overview") return;
            _page = key;
            HighlightNav();

            if (key == "theme")
            {
                PageHost.Visibility = Visibility.Collapsed;
                PageHost.Children.Clear();
                EditorRoot.Visibility = Visibility.Visible;
                SyncBackdropVideoPlayback();
                Render();
                return;
            }

            // 主题页住在那扇 630×850 的独立窗口里（官方 .themeModule），不进 PageHost。
            if (key == "home")
            {
                SyncBackdropVideoPlayback();
                OpenThemeWindow();
                return;
            }

            EditorRoot.Visibility = Visibility.Collapsed;
            SyncBackdropVideoPlayback();
            PageHost.Visibility = Visibility.Visible;
            PageHost.Children.Clear();

            UIElement page;
            if (!_pages.TryGetValue(key, out page))
            {
                page = CreatePage(key);
                _pages[key] = page;
            }
            else
            {
                if (key == "overview" && _overview != null) _overview.Refresh();
                else if (key == "device" && page is SerialPanel) ((SerialPanel)page).Reload();
            }
            if (page != null) PageHost.Children.Add(page);
        }

        /// <summary>
        /// 打开主题窗口（官方 630×850 的 .themeModule）。内容就是主题页本身：
        /// 当前主题大图、近期使用的卡片条、六个 .cgbtn.diybtn、主题选择抽屉。
        /// </summary>
        public void OpenThemeWindow()
        {
            UIElement view;
            if (!_pages.TryGetValue("home", out view) || view == null)
            {
                view = BuildHome();
                _pages["home"] = view;
            }

            if (_themeWindow == null) _themeWindow = new ThemeWindow(this, Lang.T("theme.currentTheme"));
            _themeWindow.SetContent(view);
            if (!_themeWindow.Window.IsVisible) _themeWindow.Window.Show();
            else _themeWindow.Window.Activate();

            _page = "home";
            HighlightNav();
            RefreshHome();
        }
    }
}

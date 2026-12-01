// TrayIcon —— 面板客户端栖身的通知区图标。
//
// WPF 没有托盘原语，所以这是在一个隐藏顶层工具窗口上走 Shell_NotifyIcon（不用 HWND_MESSAGE，
// 才能接收 Explorer 重启广播 TaskbarCreated，也让 SetForegroundWindow 生效以正常收起右键菜单）。
// 菜单是放在光标位置的 WPF ContextMenu；每次打开都重建，这样推流状态不用任何变更通知管道
// 也始终是真的。

using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace OpenAigo.App
{
    /// <summary>通知区图标及其菜单。</summary>
    public sealed class TrayIcon : IDisposable
    {
        private const int WM_NULL = 0x0000;
        private const int WM_USER = 0x0400;
        private const int CallbackMessage = WM_USER + 1;
        private const int WM_DEVICECHANGE = 0x0219;
        private const int DBT_DEVNODES_CHANGED = 0x0007;
        private const int DBT_DEVICEARRIVAL = 0x8000;
        private const int DBT_DEVICEREMOVECOMPLETE = 0x8004;

        private const int WS_POPUP = unchecked((int)0x80000000);
        private const int WS_EX_TOOLWINDOW = 0x00000080;

        private const int NIM_ADD = 0x00000000;
        private const int NIM_MODIFY = 0x00000001;
        private const int NIM_DELETE = 0x00000002;

        private const int NIF_MESSAGE = 0x00000001;
        private const int NIF_ICON = 0x00000002;
        private const int NIF_TIP = 0x00000004;

        private const int WM_LBUTTONUP = 0x0202;
        private const int WM_RBUTTONUP = 0x0205;
        private const int WM_LBUTTONDBLCLK = 0x0203;

        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;

        private readonly IntPtr _window;
        private readonly HwndSource _source;
        private readonly int _taskbarCreatedMsg;
        private readonly Action _show;
        private readonly Action _togglePush;
        private readonly Func<bool> _pushEnabled;
        private readonly Action _quit;
        private readonly Action _onDeviceChange;
        private readonly Action _onStartupChanged;

        private IntPtr _icon;
        private bool _added;
        private string _lastTooltip = "openAigo";
        private long _lastShowTick;
        private volatile bool _startupBusy;
        private ContextMenu _activeMenu;

        public TrayIcon(Action show, Action togglePush, Func<bool> pushEnabled, Action quit,
            Action onDeviceChange = null, Action onStartupChanged = null)
        {
            _show = show;
            _togglePush = togglePush;
            _pushEnabled = pushEnabled;
            _quit = quit;
            _onDeviceChange = onDeviceChange;
            _onStartupChanged = onStartupChanged;

            _taskbarCreatedMsg = (int)RegisterWindowMessage("TaskbarCreated");

            HwndSourceParameters parameters = new HwndSourceParameters("AigoTrayWindow");
            parameters.Width = 0;
            parameters.Height = 0;
            parameters.PositionX = -32000;
            parameters.PositionY = -32000;
            parameters.WindowStyle = WS_POPUP;
            parameters.ExtendedWindowStyle = WS_EX_TOOLWINDOW;
            parameters.ParentWindow = IntPtr.Zero;
            _source = new HwndSource(parameters);
            _source.AddHook(WndProc);
            _window = _source.Handle;

            // Aigo.exe 以管理员权限运行而 Explorer 为普通权限：必须通过 UIPI 放行 TaskbarCreated，
            // 否则开机 Explorer 晚起或重启后收不到重建托盘广播。
            try
            {
                if (_taskbarCreatedMsg != 0)
                    ChangeWindowMessageFilterEx(_window, (uint)_taskbarCreatedMsg, MSGFLT_ALLOW, IntPtr.Zero);
                ChangeWindowMessageFilterEx(_window, (uint)WM_DEVICECHANGE, MSGFLT_ALLOW, IntPtr.Zero);
            }
            catch (Exception) { }

            _icon = LoadAppIcon();
            Add();
        }

        /// <summary>换悬停文字；若开机瞬间通知区未就绪导致注册失败，顺带自动重试注册。</summary>
        public void Update(string tooltip)
        {
            _lastTooltip = Clip(tooltip, 127);
            if (!_added)
            {
                Add();
                if (!_added) return;
            }
            NOTIFYICONDATA data = NewData();
            data.uFlags = NIF_TIP;
            data.szTip = _lastTooltip;
            Shell_NotifyIcon(NIM_MODIFY, ref data);
        }

        public void Dispose()
        {
            if (_activeMenu != null)
            {
                _activeMenu.IsOpen = false;
                _activeMenu = null;
            }
            if (_added)
            {
                NOTIFYICONDATA data = NewData();
                Shell_NotifyIcon(NIM_DELETE, ref data);
                _added = false;
            }
            if (_icon != IntPtr.Zero)
            {
                DestroyIcon(_icon);
                _icon = IntPtr.Zero;
            }
            if (_source != null) _source.Dispose();
        }

        private void Add()
        {
            NOTIFYICONDATA data = NewData();
            data.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP;
            data.uCallbackMessage = CallbackMessage;
            data.hIcon = _icon;
            data.szTip = string.IsNullOrEmpty(_lastTooltip) ? "openAigo" : _lastTooltip;
            _added = Shell_NotifyIcon(NIM_ADD, ref data);
        }

        private NOTIFYICONDATA NewData()
        {
            NOTIFYICONDATA data = new NOTIFYICONDATA();
            data.cbSize = Marshal.SizeOf(typeof(NOTIFYICONDATA));
            data.hWnd = _window;
            data.uID = 1;
            return data;
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (_taskbarCreatedMsg != 0 && msg == _taskbarCreatedMsg)
            {
                // Explorer 重启后自动重新注册托盘图标，避免常驻进程图标永久消失。
                Add();
                return IntPtr.Zero;
            }
            if (msg == WM_DEVICECHANGE && _onDeviceChange != null)
            {
                int ev = wParam.ToInt32();
                if (ev == DBT_DEVNODES_CHANGED || ev == DBT_DEVICEARRIVAL || ev == DBT_DEVICEREMOVECOMPLETE)
                    Invoke(_onDeviceChange);
                return IntPtr.Zero;
            }
            if (msg != CallbackMessage) return IntPtr.Zero;
            int mouse = lParam.ToInt32() & 0xFFFF;
            if (mouse == WM_LBUTTONDBLCLK || mouse == WM_LBUTTONUP)
            {
                InvokeShowDebounced();
                handled = true;
            }
            else if (mouse == WM_RBUTTONUP)
            {
                ShowMenu();
                handled = true;
            }
            return IntPtr.Zero;
        }

        private void InvokeShowDebounced()
        {
            long now = Environment.TickCount64;
            if (now - _lastShowTick < 300) return;
            _lastShowTick = now;
            Invoke(_show);
        }

        private static void ApplyResourceStyle(FrameworkElement el, string key)
        {
            Application app = Application.Current;
            if (app == null || el == null) return;
            Style s = app.TryFindResource(key) as Style;
            if (s != null) el.Style = s;
        }

        private void ShowMenu()
        {
            if (_activeMenu != null)
            {
                _activeMenu.IsOpen = false;
                _activeMenu = null;
            }

            ContextMenu menu = new ContextMenu();
            ApplyResourceStyle(menu, "TrayContextMenu");

            MenuItem open = new MenuItem();
            ApplyResourceStyle(open, "TrayMenuItem");
            open.Header = Lang.T("pet.showMainWindow");
            open.FontWeight = FontWeights.SemiBold;
            open.Click += delegate { Invoke(_show); };
            menu.Items.Add(open);

            bool pushing = _pushEnabled != null && _pushEnabled();
            MenuItem push = new MenuItem();
            ApplyResourceStyle(push, "TrayMenuItem");
            // 动作项不挂勾号，避免出现「✓ 停止推流」这种语义矛盾。
            push.Header = pushing ? Lang.T("停止推流") : Lang.T("开始推流");
            push.Click += delegate { Invoke(_togglePush); };
            menu.Items.Add(push);

            Separator sep1 = new Separator();
            ApplyResourceStyle(sep1, "TraySeparator");
            menu.Items.Add(sep1);

            MenuItem startup = new MenuItem();
            ApplyResourceStyle(startup, "TrayMenuItem");
            startup.Header = Lang.T("setting.startup");
            startup.IsCheckable = true;
            startup.IsChecked = Settings.StartWithWindows && File.Exists(AppInstaller.DefaultInstalledExePath);
            startup.IsEnabled = !_startupBusy;
            startup.Click += delegate { ToggleStartup(); };
            menu.Items.Add(startup);

            Separator sep2 = new Separator();
            ApplyResourceStyle(sep2, "TraySeparator");
            menu.Items.Add(sep2);

            MenuItem quit = new MenuItem();
            ApplyResourceStyle(quit, "TrayMenuItem");
            quit.Header = Lang.T("退出");
            quit.Click += delegate { Invoke(_quit); };
            menu.Items.Add(quit);

            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.AbsolutePoint;
            POINT cursor;
            if (GetCursorPos(out cursor))
            {
                // 把隐藏宿主窗移到光标所在显示器，再换算 DIP，避免跨屏/不同 DPI 时菜单偏出屏幕。
                SetWindowPos(_window, IntPtr.Zero, cursor.X, cursor.Y, 0, 0,
                    SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
                double x = cursor.X;
                double y = cursor.Y;
                if (_source != null && _source.CompositionTarget != null)
                {
                    Point dip = _source.CompositionTarget.TransformFromDevice.Transform(new Point(cursor.X, cursor.Y));
                    x = dip.X;
                    y = dip.Y;
                }
                menu.HorizontalOffset = x;
                menu.VerticalOffset = y;
            }
            _activeMenu = menu;
            menu.Closed += delegate { if (ReferenceEquals(_activeMenu, menu)) _activeMenu = null; };
            // Foreground + WM_NULL（KB135788）：保证点击菜单外部时菜单立刻收起。
            SetForegroundWindow(_window);
            menu.IsOpen = true;
            PostMessage(_window, WM_NULL, IntPtr.Zero, IntPtr.Zero);
        }

        private void ToggleStartup()
        {
            if (_startupBusy) return;
            bool previous = Settings.StartWithWindows;
            bool target = !previous;
            string targetExe = AppInstaller.DefaultInstalledExePath;

            // 未安装到系统目录时不允许开启开机自启，直接报错提示。
            if (target && !File.Exists(targetExe))
            {
                Settings.StartWithWindows = false;
                Ui.Message(null, Lang.T("theme.tips"), Lang.T("install.errStartupNotInstalled"));
                Invoke(_onStartupChanged);
                return;
            }

            _startupBusy = true;
            Settings.StartWithWindows = target;
            var dispatcher = _source != null ? _source.Dispatcher : Application.Current?.Dispatcher;
            ThreadPool.QueueUserWorkItem(delegate
            {
                string error;
                bool ok = Settings.ApplyStartup(target, targetExe, out error);
                Action finish = delegate
                {
                    _startupBusy = false;
                    if (!ok)
                    {
                        Settings.StartWithWindows = previous;
                        if (!string.IsNullOrEmpty(error))
                            Ui.Message(null, Lang.T("theme.tips"), error);
                    }
                    else
                    {
                        Settings.Save();
                    }
                    Invoke(_onStartupChanged);
                };
                if (dispatcher != null)
                {
                    try { dispatcher.BeginInvoke(finish); }
                    catch (Exception) { _startupBusy = false; }
                }
                else
                {
                    finish();
                }
            });
        }

        private static void Invoke(Action action)
        {
            if (action != null) action();
        }

        private static string Clip(string text, int max)
        {
            if (string.IsNullOrEmpty(text)) return "";
            return text.Length <= max ? text : text.Substring(0, max);
        }

        /// <summary>应用图标，取自编辑器本来就嵌着的那张 logo。</summary>
        private static IntPtr LoadAppIcon()
        {
            try
            {
                using (Stream s = typeof(TrayIcon).Assembly
                    .GetManifestResourceStream("OpenAigo.Assets.logo.png"))
                {
                    if (s == null) return IntPtr.Zero;
                    using (System.Drawing.Bitmap source = new System.Drawing.Bitmap(s))
                    using (System.Drawing.Bitmap scaled = new System.Drawing.Bitmap(32, 32,
                        System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                    {
                        using (System.Drawing.Graphics g = System.Drawing.Graphics.FromImage(scaled))
                        {
                            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.HighQuality;
                            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                            g.DrawImage(source, 0, 0, 32, 32);
                        }
                        return scaled.GetHicon();
                    }
                }
            }
            catch (Exception)
            {
                return IntPtr.Zero;
            }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct NOTIFYICONDATA
        {
            public int cbSize;
            public IntPtr hWnd;
            public int uID;
            public int uFlags;
            public int uCallbackMessage;
            public IntPtr hIcon;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
            public int dwState;
            public int dwStateMask;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
            public int uVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
            public int dwInfoFlags;
            public Guid guidItem;
            public IntPtr hBalloonIcon;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern bool Shell_NotifyIcon(int message, ref NOTIFYICONDATA data);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern uint RegisterWindowMessage(string lpString);

        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr icon);

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out POINT point);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        private const uint MSGFLT_ALLOW = 1;

        [DllImport("user32.dll")]
        private static extern bool ChangeWindowMessageFilterEx(IntPtr hwnd, uint message, uint action, IntPtr pChangeFilterStruct);

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
    }
}

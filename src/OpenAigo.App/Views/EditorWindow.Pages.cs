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
    public sealed partial class Editor
    {

        private UIElement CreatePage(string key)
        {
            try
            {
                // 设备信息与设置两页按官方版式重建（SerialPanel / SettingPanel），
                // 硬件信息页仍是 SysInfoPanel 的对话框布局。
                if (key == "device")
                {
                    string dpi = _theme == null
                        ? ""
                        : J.Num(_theme, "width").ToString("0") + "X"
                            + J.Num(_theme, "height").ToString("0");
                    SerialPanel serial = new SerialPanel();
                    serial.Attach(this, _store, dpi,
                        delegate(string sn)
                        {
                            if (!string.IsNullOrEmpty(sn)) _activeDeviceSn = sn;
                            ShowPage("theme");
                        },
                        FlashFirmware,
                        delegate(string msg) { ShowToast(msg); },
                        delegate { PersistStoreSilently(); });
                    serial.Localize();
                    return serial;
                }
                if (key == "home") return BuildHome();
                if (key == "setting")
                {
                    SettingPanel setting = new SettingPanel();
                    setting.Attach(this, ExportLog, ApplyTempUnit, RefreshLocalization,
                        RequestPostExitQuit, ImportOfficialToCurrentStore);
                    return setting;
                }
                if (key == "overview")
                {
                    _overview = new OverviewPanel();
                    _overview.Attach(_metrics);
                    return _overview;
                }

                Window dlg = null;
                if (key == "hardware") { _sysInfo = new SysInfoPanel(this); dlg = _sysInfo; }
                if (dlg != null)
                {
                    UIElement hosted = HostWindow(dlg, key == "hardware" ? new Thickness(0) : new Thickness(16, 8, 16, 12));
                    // 内嵌时窗口不会显示，Close() 是空操作，改成切回主题编辑页。
                    Button close = dlg.FindName("CloseButton") as Button;
                    if (close != null) close.Click += delegate { ShowPage("theme"); };
                    return hosted;
                }
                // 五个导航项都有各自的页面；构造失败时 CreatePage 自己返回错误行。
                return new Grid();
            }
            catch (Exception e)
            {
                TextBlock tb = new TextBlock();
                tb.Text = Lang.T("页面打开失败：") + e.Message;
                tb.Foreground = new SolidColorBrush(Color.FromRgb(0xc9, 0x6b, 0x6b));
                tb.Margin = new Thickness(20);
                tb.TextWrapping = TextWrapping.Wrap;
                return tb;
            }
        }

        /// <summary>由 Program 注入：请求优雅退出并在释放所有句柄后启动新安装路径或执行延迟自删。</summary>
        public Action<string, string> RequestPostExitQuit;

        /// <summary>托盘在便携运行态请求开启开机自启时，走统一的系统安装引导并移交到安装目录。</summary>
        public void PromptInstallForStartup()
        {
            string exePath = Environment.ProcessPath;
            InstallState state = AppInstaller.GetState(exePath);
            if (state == InstallState.RunningInstalled) return;
            if (!AppInstaller.IsSingleFileExecutable(exePath))
            {
                Ui.Message(this, Lang.T("install.startupPromptTitle"),
                    Lang.T("install.errStartupRequiresInstall"));
                return;
            }
            InstallOptions opts = InstallDialog.ShowPortableStartupInstall(
                this, state == InstallState.PortableWithExistingInstall);
            if (opts == null) return;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                InstallResult res = AppInstaller.Install(exePath, opts, stopExistingInstance: false);
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (!res.Success)
                    {
                        Ui.Message(this, Lang.T("install.title"),
                            res.Error ?? Lang.T("install.errInstallFailed"));
                        return;
                    }
                    if (!string.IsNullOrEmpty(res.Warning))
                        Ui.Message(this, Lang.T("theme.tips"),
                            Lang.T("install.startupWarnPrefix") + res.Warning);
                    if (RequestPostExitQuit != null)
                        RequestPostExitQuit(res.InstalledExePath, null);
                }));
            });
        }

        /// <summary>托盘菜单或启动巡检改动自启状态后，同步刷新已打开的设置页下拉框。</summary>
        public void RefreshStartupSetting()
        {
            UIElement page;
            if (_pages.TryGetValue("setting", out page) && page is SettingPanel)
                ((SettingPanel)page).SyncStartupUi();
        }

        /// <summary>把一个对话框的内容搬进内容区，窗口本身不再显示。</summary>
        private UIElement HostWindow(Window dlg)
        {
            return HostWindow(dlg, new Thickness(16, 8, 16, 12));
        }

        private UIElement HostWindow(Window dlg, Thickness margin)
        {
            if (dlg == null) return null;
            UIElement content = dlg.Content as UIElement;
            if (content == null) return null;
            dlg.Content = null;
            content.SetValue(FrameworkElement.MarginProperty, margin);
            return content;
        }

    }
}

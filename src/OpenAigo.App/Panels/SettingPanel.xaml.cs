// SettingPanel —— 设置页（路由 /setting）。

using System;
using System.Diagnostics;
using System.IO;
using System.Windows;

using OpenAigo.Core;
using OpenAigo.Hardware;
using OpenAigo.Render;
using OpenAigo.Transport;

namespace OpenAigo.App
{
    /// <summary>设置页：语言、界面主题、温标、开机自启、系统安装、官方主题导入、日志、版本、锁屏熄屏。</summary>
    public partial class SettingPanel : System.Windows.Controls.UserControl
    {
        /// <summary>显示在「软件版本」旁边，与程序集/系统安装版本号同源。</summary>
        public static string EditorVersion { get { return "v" + AppInstaller.AppVersion; } }

        /// <summary>语言标识，顺序与语言下拉的选项一致。</summary>
        private static readonly string[] LangLocales = new string[]
        {
            Lang.ZhCn, Lang.En, Lang.ZhTw, Lang.Ko
        };

        private Window _owner;
        private Action<Window> _exportLog;
        private Action<string> _tempUnitChanged;
        private Action _languageChanged;
        private Action<string, string> _requestPostExitQuit;
        private Action<Action<MigrationResult>> _importOfficial;
        private Action<string> _notify;
        private int _startupGen;
        private bool _startupBusy;
        private bool _installBusy;

        public SettingPanel()
        {
            InitializeComponent();
        }

        /// <summary>把页面接到它的窗口、「导出日志」、温标变更、语言变更、退出移交、官方导入与轻提示回调上。</summary>
        public void Attach(Window owner, Action<Window> exportLog,
            Action<string> tempUnitChanged = null, Action languageChanged = null,
            Action<string, string> requestPostExitQuit = null,
            Action<Action<MigrationResult>> importOfficial = null,
            Action<string> notify = null)
        {
            _owner = owner;
            _exportLog = exportLog;
            _tempUnitChanged = tempUnitChanged;
            _languageChanged = languageChanged;
            _requestPostExitQuit = requestPostExitQuit;
            _importOfficial = importOfficial;
            _notify = notify;
            BuildRows();
            int gen = ++_startupGen;
            // 后台核对 Windows 任务计划程序中 \OpenAigo 真实启用态与配置健康度（旧版 72h/电池限制自动升级），
            // 带版本号防止覆盖用户新切换的状态。
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                bool registered = Settings.ReconcileStartupTaskIfNeeded(Environment.ProcessPath);
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (gen != _startupGen) return;
                    if (registered != Settings.StartWithWindows)
                    {
                        Settings.StartWithWindows = registered;
                        RefreshStartupUi();
                    }
                }));
            });
        }

        /// <summary>供外部（如托盘菜单）切换自启后同步本页状态。</summary>
        public void SyncStartupUi()
        {
            ++_startupGen;
            RefreshStartupUi();
            RefreshInstallUi();
        }

        /// <summary>按当前语言重贴每一处文案。</summary>
        public void Localize()
        {
            LangLabel.Text = Lang.T("setting.lang");
            ThemeLabel.Text = Lang.T("setting.uiTheme");
            UnitLabel.Text = Lang.T("setting.tempUnit");
            StreamModeLabel.Text = Lang.T("setting.streamMode");
            StartupLabel.Text = Lang.T("setting.startup");
            InstallLabel.Text = Lang.T("setting.install");
            OfficialImportLabel.Text = Lang.T("setting.officialThemes");
            LogLabel.Text = Lang.T("setting.log");
            VersionLabel.Text = Lang.T("setting.appVersion");
            LockLabel.Text = Lang.T("setting.lockWindowTurnOffScreen");
            ExportButton.Content = Lang.T("setting.export");
            LatestButton.Content = Lang.T("setting.getLatest");
            VersionNote.Text = EditorVersion;
            RefreshStartupUi();
            RefreshInstallUi();
            RefreshThemeOptions();
            StreamModeField.Configure(new[] { Lang.T("setting.streamRealtime"), Lang.T("setting.streamTransport") },
                null, Settings.StreamMode == DisplayMode.Realtime ? 0 : 1, delegate(int index)
                {
                    Settings.StreamMode = index == 0 ? DisplayMode.Realtime : DisplayMode.Transport;
                    if (Device.Session is Streamer session) session.Mode = Settings.StreamMode;
                    Settings.Save();
                });
            RefreshSwitchOptions();
        }

        private void RefreshStartupUi()
        {
            string[] switches = new string[] { Lang.T("setting.open"), Lang.T("setting.close") };
            bool enabled = Settings.StartWithWindows && File.Exists(AppInstaller.DefaultInstalledExePath);
            StartupField.Configure(switches, null, enabled ? 0 : 1, OnStartupSelectionChanged);
            StartupField.IsEnabled = !_startupBusy && !_installBusy;
        }

        private void RefreshInstallUi()
        {
            InstallState state = AppInstaller.GetState(Environment.ProcessPath);
            if (state == InstallState.RunningInstalled)
                InstallButton.Content = Lang.T("install.btnUninstall");
            else if (state == InstallState.PortableWithExistingInstall)
                InstallButton.Content = Lang.T("install.btnUpdate");
            else
                InstallButton.Content = Lang.T("install.btnInstall");
            InstallButton.IsEnabled = !_installBusy;

            bool hasOfficial = OfficialMigrator.HasOfficialStore();
            OfficialImportRow.Visibility = hasOfficial ? Visibility.Visible : Visibility.Collapsed;
            ImportOfficialButton.Content = Lang.T("setting.import");
            ImportOfficialButton.IsEnabled = !_installBusy;
        }

        private void OnImportOfficial(object sender, RoutedEventArgs e)
        {
            if (_installBusy) return;
            _installBusy = true;
            RefreshInstallUi();
            StartupField.IsEnabled = false;

            Action<MigrationResult> finish = delegate(MigrationResult res)
            {
                _installBusy = false;
                RefreshInstallUi();
                RefreshStartupUi();
                if (res == null) return;
                if (!res.Success)
                {
                    Ui.Message(_owner, Lang.T("theme.tips"), res.Error ?? Lang.T("install.errOfficialInvalid"));
                    return;
                }
                string summary = Editor.FormatOfficialImportMessage(res);
                if (_notify != null) _notify(summary);
                else Ui.Message(_owner, Lang.T("theme.tips"), summary);
            };

            if (_importOfficial != null)
            {
                _importOfficial(finish);
                return;
            }

            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                MigrationResult res = OfficialMigrator.ImportFromOfficial();
                Dispatcher.BeginInvoke(new Action(delegate { finish(res); }));
            });
        }

        private void RefreshThemeOptions()
        {
            string[] themes = new string[]
            {
                Lang.T("setting.themeBlueWhite"),
                Lang.T("setting.themePurple")
            };
            int active = AppTheme.Normalize(Settings.UiTheme) == AppTheme.Purple ? 1 : 0;
            ThemeField.Configure(themes, null, active, delegate(int i)
            {
                string next = i == 1 ? AppTheme.Purple : AppTheme.BlueWhite;
                Settings.UiTheme = next;
                Settings.Save();
                AppTheme.Apply(next);
            });
        }

        private void RefreshSwitchOptions()
        {
            string[] switches = new string[] { Lang.T("setting.open"), Lang.T("setting.close") };
            LockField.Configure(switches, null, Settings.LockWindowTurnOffScreen ? 0 : 1, delegate(int i)
            {
                Settings.LockWindowTurnOffScreen = i == 0;
                Device.UpdateLockPolicy();
                Settings.Save();
            });
        }

        private void OnStartupSelectionChanged(int index)
        {
            if (_startupBusy || _installBusy) { RefreshStartupUi(); return; }
            bool desired = index == 0;
            string targetExe = AppInstaller.DefaultInstalledExePath;

            // 开机自启只绑定固定系统安装路径；未安装时直接报错并回退为关闭。
            if (desired && !File.Exists(targetExe))
            {
                Settings.StartWithWindows = false;
                RefreshStartupUi();
                Ui.Message(_owner, Lang.T("theme.tips"), Lang.T("install.errStartupNotInstalled"));
                return;
            }

            if (desired == Settings.StartWithWindows) return;

            bool previous = Settings.StartWithWindows;
            int gen = ++_startupGen;
            _startupBusy = true;
            StartupField.IsEnabled = false;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                string error;
                bool ok = Settings.ApplyStartup(desired, targetExe, out error);
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    _startupBusy = false;
                    if (gen != _startupGen) { RefreshStartupUi(); return; }
                    if (!ok)
                    {
                        Settings.StartWithWindows = previous;
                        RefreshStartupUi();
                        if (!string.IsNullOrEmpty(error))
                            Ui.Message(_owner, Lang.T("theme.tips"), error);
                        return;
                    }
                    Settings.StartWithWindows = desired;
                    Settings.Save();
                    RefreshStartupUi();
                }));
            });
        }

        private void BuildRows()
        {
            Localize();

            string[] langs = new string[]
            {
                Lang.LocaleName(Lang.ZhCn), Lang.LocaleName(Lang.En),
                Lang.LocaleName(Lang.ZhTw), Lang.LocaleName(Lang.Ko)
            };
            int langAt = 0;
            for (int i = 0; i < langs.Length; i++)
                if (LangLocales[i] == Lang.Mode) langAt = i;
            LangField.Configure(langs, null, langAt, delegate(int i)
            {
                Lang.SetMode(LangLocales[i]);
                Lang.Save();
                if (_languageChanged != null) _languageChanged();
                else Lang.Apply(_owner);
            });

            string[] units = new string[] { "°C", "°F" };
            UnitField.Configure(units, null, Metrics.NormalizeTempUnit(Settings.TempUnit) == "°F" ? 1 : 0, delegate(int i)
            {
                Settings.TempUnit = i == 1 ? "°F" : "°C";
                Settings.Save();
                if (_tempUnitChanged != null) _tempUnitChanged(Settings.TempUnit);
            });
        }

        private void OnInstallOrUninstall(object sender, RoutedEventArgs e)
        {
            if (_installBusy) return;
            string exePath = Environment.ProcessPath;
            InstallState state = AppInstaller.GetState(exePath);

            if (state == InstallState.RunningInstalled)
            {
                bool deleteData;
                if (!InstallDialog.ShowUninstall(_owner, out deleteData)) return;
                _installBusy = true;
                InstallButton.IsEnabled = false;
                System.Threading.ThreadPool.QueueUserWorkItem(delegate
                {
                    UninstallResult res = AppInstaller.Uninstall(deleteData, stopRunningInstance: false);
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        _installBusy = false;
                        if (!res.Success)
                        {
                            RefreshInstallUi();
                            Ui.Message(_owner, Lang.T("install.uninstallTitle"),
                                res.Error ?? Lang.T("install.errUninstallFailed"));
                            return;
                        }
                        string delDir = res.NeedsDeferredSelfDelete ? res.DeferredDeleteDir : null;
                        if (_requestPostExitQuit != null)
                        {
                            _requestPostExitQuit(null, delDir);
                        }
                        else
                        {
                            if (!string.IsNullOrEmpty(delDir))
                                AppInstaller.ScheduleDeferredDirectoryDelete(delDir);
                            Application app = Application.Current;
                            if (app != null) app.Shutdown();
                        }
                    }));
                });
                return;
            }

            if (!AppInstaller.IsSingleFileExecutable(exePath))
            {
                Ui.Message(_owner, Lang.T("install.title"), Lang.T("install.errNotSingleFile"));
                return;
            }

            InstallOptions opts = InstallDialog.ShowInstall(
                _owner,
                isUpdate: state == InstallState.PortableWithExistingInstall,
                defaultStartup: true);
            if (opts == null) return;
            ExecuteInstall(opts);
        }

        private void ExecuteInstall(InstallOptions opts)
        {
            if (_installBusy) return;
            _installBusy = true;
            InstallButton.IsEnabled = false;
            StartupField.IsEnabled = false;
            string exePath = Environment.ProcessPath;

            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                InstallResult res = AppInstaller.Install(exePath, opts, stopExistingInstance: false);
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    _installBusy = false;
                    RefreshInstallUi();
                    RefreshStartupUi();

                    if (!res.Success)
                    {
                        Ui.Message(_owner, Lang.T("install.title"),
                            res.Error ?? Lang.T("install.errInstallFailed"));
                        return;
                    }

                    if (!string.IsNullOrEmpty(res.Warning))
                        Ui.Message(_owner, Lang.T("theme.tips"),
                            Lang.T("install.startupWarnPrefix") + res.Warning);

                    if (_requestPostExitQuit != null)
                        _requestPostExitQuit(res.InstalledExePath, null);
                }));
            });
        }

        private void OnExportLog(object sender, RoutedEventArgs e)
        {
            if (_exportLog != null) _exportLog(_owner);
        }

        private void OnGetLatest(object sender, RoutedEventArgs e)
        {
            try
            {
                Process.Start(new ProcessStartInfo("https://github.com/RedContritio/openAigo/releases")
                {
                    UseShellExecute = true
                });
            }
            catch (Exception ex) { Ui.Message(_owner, Lang.T("theme.tips"), ex.Message); }
        }
    }
}

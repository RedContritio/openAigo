// SettingPanel —— 官方的 设置 页（路由 /setting）。
//
// 版式取自 Index-5b149d1b.css（组件作用域 data-v-f2168b96）和 Index-93b35d9b.js 里的渲染
// 函数。页面骨架在 SettingPanel.xaml；这个文件只负责填那六行、转发两个按钮。

using System;
using System.Diagnostics;
using System.Windows;

using OpenAigo.Core;
using OpenAigo.Hardware;
using OpenAigo.Render;
using OpenAigo.Transport;

namespace OpenAigo.App
{
    /// <summary>设置页：语言、温标、开机自启、日志、版本、锁屏熄屏。</summary>
    public partial class SettingPanel : System.Windows.Controls.UserControl
    {
        /// <summary>显示在「软件版本」旁边，与官方 Index-93b35d9b.js 保持一致。</summary>
        public const string EditorVersion = "V1.3.10";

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
        private int _startupGen;
        private bool _startupBusy;
        private bool _installBusy;

        public SettingPanel()
        {
            InitializeComponent();
        }

        /// <summary>把页面接到它的窗口、「导出日志」、温标变更、语言变更、退出移交与官方导入回调上。</summary>
        public void Attach(Window owner, Action<Window> exportLog,
            Action<string> tempUnitChanged = null, Action languageChanged = null,
            Action<string, string> requestPostExitQuit = null,
            Action<Action<MigrationResult>> importOfficial = null)
        {
            _owner = owner;
            _exportLog = exportLog;
            _tempUnitChanged = tempUnitChanged;
            _languageChanged = languageChanged;
            _requestPostExitQuit = requestPostExitQuit;
            _importOfficial = importOfficial;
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
            StartupLabel.Text = Lang.T("setting.startup");
            InstallLabel.Text = Lang.T("setting.install");
            LogLabel.Text = Lang.T("setting.log");
            VersionLabel.Text = Lang.T("setting.appVersion");
            LockLabel.Text = Lang.T("setting.lockWindowTurnOffScreen");
            ExportButton.Content = Lang.T("setting.export");
            LatestButton.Content = Lang.T("setting.getLatest");
            VersionNote.Text = Lang.T("setting.version") + "：" + EditorVersion;
            RefreshStartupUi();
            RefreshInstallUi();
            RefreshThemeOptions();
            RefreshSwitchOptions();
        }

        private void RefreshStartupUi()
        {
            InstallState state = AppInstaller.GetState(Environment.ProcessPath);
            if (state == InstallState.RunningInstalled)
            {
                StartupNote.Text = Lang.T(Settings.StartWithWindows ? "install.startupOn" : "install.startupOff");
                StartupButton.Content = Lang.T(Settings.StartWithWindows
                    ? "install.btnDisableStartup"
                    : "install.btnEnableStartup");
            }
            else if (state == InstallState.PortableWithExistingInstall)
            {
                StartupNote.Text = Lang.T(Settings.StartWithWindows
                    ? "install.startupInstalledOn"
                    : "install.startupInstalledOff");
                StartupButton.Content = Lang.T(Settings.StartWithWindows
                    ? "install.btnDisableStartup"
                    : "install.btnUpdateAndStartup");
            }
            else
            {
                StartupNote.Text = Lang.T("install.startupNeedInstall");
                StartupButton.Content = Lang.T("install.btnInstallAndStartup");
            }
            StartupButton.IsEnabled = !_startupBusy && !_installBusy;
        }

        private void RefreshInstallUi()
        {
            InstallState state = AppInstaller.GetState(Environment.ProcessPath);
            if (state == InstallState.RunningInstalled)
            {
                InstallNote.Text = Lang.T("install.stateInstalled") + " (" + AppInstaller.DefaultInstallDir + ")";
                InstallButton.Content = Lang.T("install.btnUninstall");
            }
            else if (state == InstallState.PortableWithExistingInstall)
            {
                InstallNote.Text = Lang.T("install.statePortableWithExisting");
                InstallButton.Content = Lang.T("install.btnUpdate");
            }
            else
            {
                InstallNote.Text = Lang.T("install.statePortable");
                InstallButton.Content = Lang.T("install.btnInstall");
            }
            InstallButton.IsEnabled = !_installBusy;
            bool hasOfficial = OfficialMigrator.HasOfficialStore();
            ImportOfficialButton.Content = Lang.T("install.btnImportOfficial");
            ImportOfficialButton.Visibility = hasOfficial ? Visibility.Visible : Visibility.Collapsed;
            ImportOfficialButton.IsEnabled = !_installBusy;
        }

        private void OnImportOfficial(object sender, RoutedEventArgs e)
        {
            if (_installBusy) return;
            _installBusy = true;
            RefreshInstallUi();
            StartupButton.IsEnabled = false;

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
                string summary = string.Format(Lang.T("install.importOfficialDone"),
                    res.ImportedThemes, res.CopiedMedia, res.SkippedThemes);
                Ui.Message(_owner, Lang.T("theme.tips"), summary);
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
                Lang.T("setting.themePurple"),
                Lang.T("setting.themeBlueWhite")
            };
            int active = AppTheme.Normalize(Settings.UiTheme) == AppTheme.BlueWhite ? 1 : 0;
            ThemeField.Configure(themes, null, active, delegate(int i)
            {
                string next = i == 1 ? AppTheme.BlueWhite : AppTheme.Purple;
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
                Settings.Save();
            });
        }

        private void OnToggleStartup(object sender, RoutedEventArgs e)
        {
            if (_startupBusy || _installBusy) return;
            string exePath = Environment.ProcessPath;
            InstallState state = AppInstaller.GetState(exePath);
            bool desired = !Settings.StartWithWindows;

            // 便携未安装时即使内存标志异常，也统一引导安装；不提供从当前路径自启。
            if (state == InstallState.PortableNotInstalled || desired && state != InstallState.RunningInstalled)
            {
                if (!AppInstaller.IsSingleFileExecutable(exePath))
                {
                    Ui.Message(_owner, Lang.T("install.startupPromptTitle"),
                        Lang.T("install.errStartupRequiresInstall"));
                    return;
                }
                InstallOptions opts = InstallDialog.ShowPortableStartupInstall(
                    _owner, state == InstallState.PortableWithExistingInstall);
                if (opts != null) ExecuteInstall(opts);
                return;
            }

            bool previous = Settings.StartWithWindows;
            int gen = ++_startupGen;
            _startupBusy = true;
            StartupButton.IsEnabled = false;
            string targetExe = AppInstaller.DefaultInstalledExePath;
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

            // 官方四种 locale，语言列表由 settings().languageOptions() 下发；这里直接用
            // LangTable 里的四种，改完立刻切。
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
                        Ui.Message(_owner, Lang.T("install.uninstallTitle"), Lang.T("install.uninstallDone"));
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
            StartupButton.IsEnabled = false;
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
                    {
                        _requestPostExitQuit(res.InstalledExePath, null);
                    }
                    else
                    {
                        Ui.Message(_owner, Lang.T("install.title"),
                            Lang.T("install.installDone") + "\n" + res.InstalledExePath);
                    }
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

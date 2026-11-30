// SettingPanel —— 官方的 设置 页（路由 /setting）。
//
// 版式取自 Index-5b149d1b.css（组件作用域 data-v-f2168b96）和 Index-93b35d9b.js 里的渲染
// 函数。页面骨架在 SettingPanel.xaml；这个文件只负责填那六行、转发两个按钮。

using System;
using System.Diagnostics;
using System.Windows;

using Aigo.Core;
using Aigo.Hardware;
using Aigo.Render;
using Aigo.Transport;

namespace Aigo.App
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
        private int _startupGen;

        public SettingPanel()
        {
            InitializeComponent();
        }

        /// <summary>把页面接到它的窗口、「导出日志」、温标变更与语言变更回调上。</summary>
        public void Attach(Window owner, Action<Window> exportLog,
            Action<string> tempUnitChanged = null, Action languageChanged = null)
        {
            _owner = owner;
            _exportLog = exportLog;
            _tempUnitChanged = tempUnitChanged;
            _languageChanged = languageChanged;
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
                        RefreshSwitchOptions();
                    }
                }));
            });
        }

        /// <summary>供外部（如托盘菜单）切换自启后同步本页下拉状态。</summary>
        public void SyncStartupUi()
        {
            ++_startupGen;
            RefreshSwitchOptions();
        }

        /// <summary>按当前语言重贴每一处文案。</summary>
        public void Localize()
        {
            LangLabel.Text = Lang.T("setting.lang");
            ThemeLabel.Text = Lang.T("setting.uiTheme");
            UnitLabel.Text = Lang.T("setting.tempUnit");
            StartupLabel.Text = Lang.T("setting.startup");
            LogLabel.Text = Lang.T("setting.log");
            VersionLabel.Text = Lang.T("setting.appVersion");
            LockLabel.Text = Lang.T("setting.lockWindowTurnOffScreen");
            ExportButton.Content = Lang.T("setting.export");
            LatestButton.Content = Lang.T("setting.getLatest");
            VersionNote.Text = Lang.T("setting.version") + "：" + EditorVersion;
            RefreshThemeOptions();
            RefreshSwitchOptions();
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
            StartupField.Configure(switches, null, Settings.StartWithWindows ? 0 : 1, delegate(int i)
            {
                bool previous = Settings.StartWithWindows;
                bool desired = i == 0;
                int gen = ++_startupGen;
                Settings.StartWithWindows = desired;
                StartupField.IsEnabled = false;
                string exePath = Environment.ProcessPath;
                System.Threading.ThreadPool.QueueUserWorkItem(delegate
                {
                    string error;
                    bool ok = Settings.ApplyStartup(desired, exePath, out error);
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        if (gen != _startupGen) return;
                        StartupField.IsEnabled = true;
                        if (!ok)
                        {
                            // 失败必须回滚状态与 UI，绝不把未生效的配置写入 settings.json。
                            Settings.StartWithWindows = previous;
                            RefreshSwitchOptions();
                            if (!string.IsNullOrEmpty(error))
                                Ui.Message(_owner, Lang.T("theme.tips"), error);
                            return;
                        }
                        Settings.Save();
                    }));
                });
            });
            LockField.Configure(switches, null, Settings.LockWindowTurnOffScreen ? 0 : 1, delegate(int i)
            {
                Settings.LockWindowTurnOffScreen = i == 0;
                Settings.Save();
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

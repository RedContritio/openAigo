// Aigo —— 面板客户端：主题编辑器、设备会话和托盘都在一个进程里。
//
// 用法：
//   Aigo.exe [--store <store.json>] [--theme <id|name>] [--lang <locale>] [--trace]
//   Aigo.exe --tray      隐藏启动（任务计划程序开机自启用的就是这个）
//   Aigo.exe --exit      让正在跑的实例退出
//   Aigo.exe --install   安装/更新单文件版到 C:\Program Files\openAigo
//   Aigo.exe --uninstall 卸载系统目录中的 openAigo（--quiet / --delete-data 可选）

using System;
using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace OpenAigo.App
{
    public static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            Options options = Options.Parse(args);
            if (options.Store == null)
            {
                options.Store = Path.Combine(MediaLib.AppDataRoot(), "store.json");
            }
            if (options.Trace) OpenAigo.App.Log.Verbose = true;
            OpenAigo.Core.J.Warn = delegate(string msg) { OpenAigo.App.Log.Warn("core", msg); };
            OpenAigo.Hardware.Fans.Logger = delegate(string level, string msg)
            {
                if (level == "warn") OpenAigo.App.Log.Warn("hwinfo", msg);
                else if (level == "error") OpenAigo.App.Log.Error("hwinfo", msg, null);
                else OpenAigo.App.Log.Info("hwinfo", msg);
            };
            OpenAigo.Hardware.LhmSensors.Logger = delegate(string level, string msg)
            {
                if (level == "warn") OpenAigo.App.Log.Warn("sensors", msg);
                else if (level == "error") OpenAigo.App.Log.Error("sensors", msg, null);
                else OpenAigo.App.Log.Info("sensors", msg);
            };
            OpenAigo.Core.FfmpegTool.Logger = delegate(string level, string msg)
            {
                if (level == "warn") OpenAigo.App.Log.Warn("ffmpeg", msg);
                else if (level == "error") OpenAigo.App.Log.Error("ffmpeg", msg, null);
                else OpenAigo.App.Log.Info("ffmpeg", msg);
            };

            // 独立的安装 / 卸载流程必须在 SingleInstance.Acquire 之前执行，
            // 这样即使托盘里已有旧实例在运行，也能先优雅退出它再覆盖安装或卸载。
            if (options.Install || options.Uninstall)
            {
                RunMaintenanceFlow(options);
                return;
            }

            // 一个进程一份设备：第二份启动只负责把第一份叫出来，然后自己退出。
            SingleInstance instance = SingleInstance.Acquire(options.Quit);
            if (instance == null) return;

            Settings.Load();
            Lang.Load();
            // 官方四种 locale：zh-cn / en / zh-tw / ko。旧的 cn / tw 简写继续认。
            // 命令行给的只在本次运行生效，不写回 editor.json。
            if (options.Language == "tw") Lang.SetMode(Lang.ZhTw, false);
            else if (options.Language == "cn") Lang.SetMode(Lang.ZhCn, false);
            else if (options.Language != null) Lang.SetMode(options.Language, false);

            Application app = new Application();
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            app.DispatcherUnhandledException += delegate(object s,
                DispatcherUnhandledExceptionEventArgs e)
            {
                Log(e.Exception);
                e.Handled = true;
                app.Shutdown(1);
            };

            try
            {
                app.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri("/openAigo;component/Themes/styles.xaml", UriKind.Relative)
                });
                AppTheme.Apply(Settings.UiTheme);
            }
            catch (Exception e)
            {
                Log(e);
                Ui.Message(null, Lang.T("theme.tips"), Lang.T("样式加载失败：\n") + e.Message);
                instance.Dispose();
                return;
            }

            Editor editor = null;
            TrayIcon tray = null;
            bool pendingActivate = false;
            bool pendingQuit = false;
            string handoffLaunchPath = null;
            string deferredDeleteDir = null;
            object ipcLock = new object();

            Action cleanupResources = delegate
            {
                if (tray != null) { try { tray.Dispose(); } catch (Exception) { } tray = null; }
                try { OpenAigo.Hardware.Fans.Shutdown(); } catch (Exception) { }
                try { OpenAigo.Hardware.LhmSensors.Shutdown(); } catch (Exception) { }
                try { Device.Shutdown(); } catch (Exception) { }
            };

            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
            {
                Exception ex = e.ExceptionObject as Exception;
                if (ex != null) Log(ex);
                if (e.IsTerminating) cleanupResources();
            };
            System.Threading.Tasks.TaskScheduler.UnobservedTaskException += delegate(object s,
                System.Threading.Tasks.UnobservedTaskExceptionEventArgs e)
            {
                Log(e.Exception);
                e.SetObserved();
            };

            Action quit = delegate
            {
                if (tray != null) { tray.Dispose(); tray = null; }
                if (editor != null) { editor.AllowClose = true; editor.Close(); }
                cleanupResources();
                app.Shutdown();
            };

            app.SessionEnding += delegate
            {
                if (editor != null) { editor.AllowClose = true; try { editor.PrepareExit(); } catch (Exception) { } }
                cleanupResources();
            };

            instance.ActivateRequested += delegate
            {
                Editor target;
                lock (ipcLock)
                {
                    target = editor;
                    if (target == null) { pendingActivate = true; return; }
                }
                try { target.Dispatcher.BeginInvoke(new Action(target.ShowFromTray)); } catch (Exception) { }
            };
            instance.QuitRequested += delegate
            {
                Editor target;
                lock (ipcLock)
                {
                    target = editor;
                    if (target == null) { pendingQuit = true; return; }
                }
                try { target.Dispatcher.BeginInvoke(quit); } catch (Exception) { }
            };

            try
            {
                app.Startup += delegate
                {
                    Editor opened = Open(app, options);
                    if (opened == null) { app.Shutdown(1); return; }

                    bool runQuit, runActivate;
                    lock (ipcLock)
                    {
                        editor = opened;
                        runQuit = pendingQuit;
                        runActivate = pendingActivate;
                        pendingQuit = false;
                        pendingActivate = false;
                    }

                    if (runQuit) { quit(); return; }

                    editor.RequestPostExitQuit = delegate(string launchPath, string deleteDir)
                    {
                        handoffLaunchPath = launchPath;
                        deferredDeleteDir = deleteDir;
                        quit();
                    };

                    tray = new TrayIcon(
                        delegate { editor.ShowFromTray(); },
                        delegate { editor.TogglePush(); },
                        delegate { return editor.PushEnabled; },
                        quit,
                        delegate { editor.OnExternalDeviceChange(); },
                        delegate { editor.RefreshStartupSetting(); },
                        delegate { editor.PromptInstallForStartup(); });
                    tray.Update(Tooltip(editor));

                    // 后台巡检开机自启计划任务：若现存旧版 72h 强杀/电池限制或路径漂移则无感升级，并同步真实启用态。
                    System.Threading.ThreadPool.QueueUserWorkItem(delegate
                    {
                        bool active = Settings.ReconcileStartupTaskIfNeeded(Environment.ProcessPath);
                        if (active != Settings.StartWithWindows)
                        {
                            Settings.StartWithWindows = active;
                            try { editor.Dispatcher.BeginInvoke(new Action(editor.RefreshStartupSetting)); }
                            catch (Exception) { }
                        }
                    });

                    DispatcherTimer tick = new DispatcherTimer();
                    tick.Interval = TimeSpan.FromSeconds(2);
                    tick.Tick += delegate { if (tray != null) tray.Update(Tooltip(editor)); };
                    tick.Start();

                    if (!options.Tray || runActivate) editor.ShowFromTray();
                };

                app.Run();
            }
            finally
            {
                if (editor != null) { try { editor.PrepareExit(); } catch (Exception) { } }
                cleanupResources();
                instance.Dispose();
                // 此时互斥体、托盘与设备句柄已全部释放，可安全执行卸载自删或移交启动安装版。
                if (!string.IsNullOrEmpty(deferredDeleteDir))
                    AppInstaller.ScheduleDeferredDirectoryDelete(deferredDeleteDir);
                else if (!string.IsNullOrEmpty(handoffLaunchPath))
                    AppInstaller.LaunchInstalled(handoffLaunchPath, false);
            }
        }

        /// <summary>执行独立 CLI 安装 (--install) 或卸载 (--uninstall) 流程。</summary>
        private static void RunMaintenanceFlow(Options options)
        {
            Settings.Load();
            Lang.Load();
            if (options.Language == "tw") Lang.SetMode(Lang.ZhTw, false);
            else if (options.Language == "cn") Lang.SetMode(Lang.ZhCn, false);
            else if (options.Language != null) Lang.SetMode(options.Language, false);

            Application app = null;
            if (!options.Quiet)
            {
                app = new Application();
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                try
                {
                    app.Resources.MergedDictionaries.Add(new ResourceDictionary
                    {
                        Source = new Uri("/openAigo;component/Themes/styles.xaml", UriKind.Relative)
                    });
                    AppTheme.Apply(Settings.UiTheme);
                }
                catch (Exception e) { Log(e); }
            }

            try
            {
                if (options.Uninstall)
                {
                    bool deleteData = options.DeleteData;
                    if (!options.Quiet && !InstallDialog.ShowUninstall(null, out deleteData))
                        return;

                    UninstallResult res = AppInstaller.Uninstall(deleteData, stopRunningInstance: true);
                    if (!res.Success)
                    {
                        Environment.ExitCode = 1;
                        if (!options.Quiet)
                            Ui.Message(null, Lang.T("install.uninstallTitle"), res.Error ?? Lang.T("install.errUninstallFailed"));
                        return;
                    }

                    if (!options.Quiet)
                        Ui.Message(null, Lang.T("install.uninstallTitle"), Lang.T("install.uninstallDone"));

                    // 提示框关闭后再调度延迟目录删除，确保本进程马上退出并释放 exe 文件锁。
                    if (res.NeedsDeferredSelfDelete && !string.IsNullOrEmpty(res.DeferredDeleteDir))
                        AppInstaller.ScheduleDeferredDirectoryDelete(res.DeferredDeleteDir);
                    return;
                }

                if (options.Install)
                {
                    string selfExe = Environment.ProcessPath;
                    if (!AppInstaller.IsSingleFileExecutable(selfExe))
                    {
                        Environment.ExitCode = 1;
                        if (!options.Quiet)
                            Ui.Message(null, Lang.T("install.title"), Lang.T("install.errNotSingleFile"));
                        return;
                    }

                    InstallOptions installOpts;
                    if (options.Quiet)
                    {
                        installOpts = new InstallOptions
                        {
                            CreateDesktopShortcut = !options.NoDesktopShortcut,
                            EnableStartup = !options.NoStartup,
                            ImportOfficialData = options.ImportOfficial
                        };
                    }
                    else
                    {
                        bool isUpdate = File.Exists(AppInstaller.DefaultInstalledExePath);
                        installOpts = InstallDialog.ShowInstall(null, isUpdate, !options.NoStartup);
                        if (installOpts == null) return;
                    }

                    InstallResult res = AppInstaller.Install(selfExe, installOpts, stopExistingInstance: true);
                    if (!res.Success)
                    {
                        Environment.ExitCode = 1;
                        if (!options.Quiet)
                            Ui.Message(null, Lang.T("install.title"), res.Error ?? Lang.T("install.errInstallFailed"));
                        return;
                    }

                    if (!options.Quiet && !string.IsNullOrEmpty(res.Warning))
                        Ui.Message(null, Lang.T("theme.tips"), Lang.T("install.startupWarnPrefix") + res.Warning);

                    if (!options.Quiet)
                        AppInstaller.LaunchInstalled(res.InstalledExePath, options.Tray);
                }
            }
            catch (Exception ex)
            {
                Log(ex);
                Environment.ExitCode = 1;
                if (!options.Quiet)
                    Ui.Message(null, Lang.T("theme.tips"), ex.Message);
            }
            finally
            {
                if (app != null) { try { app.Shutdown(); } catch (Exception) { } }
            }
        }

        /// <summary>建窗口并把 store 交给它；打不开时返回 null。</summary>
        private static Editor Open(Application app, Options options)
        {
            Editor editor;
            try
            {
                editor = new Editor(options.Store, options.Theme);
                Lang.Apply(editor);
            }
            catch (Exception e)
            {
                Log(e);
                Ui.Message(null, Lang.T("theme.tips"), Lang.T("界面加载失败：\n") + e.Message);
                return null;
            }

            try
            {
                editor.Load();
            }
            catch (Exception e)
            {
                Log(e);
                Ui.Message(null, Lang.T("theme.tips"), Lang.T("编辑器初始化失败：\n") + e);
                return null;
            }

            app.MainWindow = editor;
            return editor;
        }

        private static string Tooltip(Editor editor)
        {
            return editor.PushTooltip;
        }

        /// <summary>
        /// 启动期的失败除了弹窗还要写文件：本进程是 GUI 进程，日志是 shell 唯一能读到的东西。
        /// </summary>
        internal static void LogError(Exception e) { Log(e); }

        private static void Log(Exception e)
        {
            try
            {
                string path = Path.Combine(Path.GetTempPath(), "aigo-error.log");
                File.AppendAllText(path, DateTime.Now.ToString("s") + "  " + e + Environment.NewLine);
            }
            catch (Exception) { }
        }
    }
}

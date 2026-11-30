// Aigo —— 面板客户端：主题编辑器、设备会话和托盘都在一个进程里。
//
// 用法：
//   Aigo.exe [--store <store.json>] [--theme <id|name>] [--lang <locale>] [--trace]
//   Aigo.exe --tray      隐藏启动（Run 注册表项用的就是这个）
//   Aigo.exe --exit      让正在跑的实例退出

using System;
using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace Aigo.App
{
    public static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            Options options = Options.Parse(args);
            if (options.Store == null)
            {
                options.Store = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "aigo", "store.json");
            }
            if (options.Trace) Aigo.App.Log.Verbose = true;
            Aigo.Core.J.Warn = delegate(string msg) { Aigo.App.Log.Warn("core", msg); };
            Aigo.Hardware.Fans.Logger = delegate(string level, string msg)
            {
                if (level == "warn") Aigo.App.Log.Warn("hwinfo", msg);
                else if (level == "error") Aigo.App.Log.Error("hwinfo", msg, null);
                else Aigo.App.Log.Info("hwinfo", msg);
            };
            Aigo.Hardware.LhmSensors.Logger = delegate(string level, string msg)
            {
                if (level == "warn") Aigo.App.Log.Warn("sensors", msg);
                else if (level == "error") Aigo.App.Log.Error("sensors", msg, null);
                else Aigo.App.Log.Info("sensors", msg);
            };
            Aigo.Core.FfmpegTool.Logger = delegate(string level, string msg)
            {
                if (level == "warn") Aigo.App.Log.Warn("ffmpeg", msg);
                else if (level == "error") Aigo.App.Log.Error("ffmpeg", msg, null);
                else Aigo.App.Log.Info("ffmpeg", msg);
            };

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
                    Source = new Uri("/Aigo;component/Themes/styles.xaml", UriKind.Relative)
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
            object ipcLock = new object();

            Action cleanupResources = delegate
            {
                if (tray != null) { try { tray.Dispose(); } catch (Exception) { } tray = null; }
                try { Aigo.Hardware.Fans.Shutdown(); } catch (Exception) { }
                try { Aigo.Hardware.LhmSensors.Shutdown(); } catch (Exception) { }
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

                    tray = new TrayIcon(
                        delegate { editor.ShowFromTray(); },
                        delegate { editor.TogglePush(); },
                        delegate { return editor.PushEnabled; },
                        quit,
                        delegate { editor.OnExternalDeviceChange(); },
                        delegate { editor.RefreshStartupSetting(); });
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

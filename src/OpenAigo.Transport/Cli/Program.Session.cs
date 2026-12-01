// 会话锁钩子、日志与 JPEG 质量配置。

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using OpenAigo.Core;

namespace OpenAigo.Transport
{
    public static partial class Program
    {
        /// <summary>实时通道的 JPEG 质量，默认 70，可用 --jpeg-quality 覆盖。</summary>
        public static long JpegQuality = 70;

        /// <summary>
        /// 官方 settings.json 的 lockWindowTurnOffScreen：锁屏时让机箱屏休眠，解锁再唤醒。
        /// 默认开（官方文件里就是 true），命令行 --no-lock-sleep 可临时关掉。
        /// </summary>
        public static bool LockSleepEnabled()
        {
            try
            {
                string path = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "openAigo", "settings.json");
                if (!File.Exists(path)) return true;
                object root = Json.Parse(File.ReadAllText(path, Encoding.UTF8));
                Dictionary<string, object> d = J.Obj(root);
                if (d == null) return true;
                if (!d.ContainsKey("lockWindowTurnOffScreen")) return true;
                return J.Bool(d, "lockWindowTurnOffScreen");
            }
            catch (Exception) { return true; }
        }

        private sealed class SessionLockSubscription : IDisposable
        {
            private Microsoft.Win32.SessionSwitchEventHandler _handler;
            public SessionLockSubscription(Microsoft.Win32.SessionSwitchEventHandler handler)
            {
                _handler = handler;
                Microsoft.Win32.SystemEvents.SessionSwitch += handler;
            }
            public void Dispose()
            {
                Microsoft.Win32.SessionSwitchEventHandler h = Interlocked.Exchange(ref _handler, null);
                if (h != null) Microsoft.Win32.SystemEvents.SessionSwitch -= h;
            }
        }

        /// <summary>锁屏/解锁时在共享锁内下发 suspend / resume；返回的句柄在释放时退订事件。</summary>
        private static IDisposable HookSessionLock(Link link, object ioLock)
        {
            if (link == null) return null;
            return new SessionLockSubscription(delegate(object sender,
                Microsoft.Win32.SessionSwitchEventArgs e)
            {
                try
                {
                    if (e.Reason == Microsoft.Win32.SessionSwitchReason.SessionLock)
                    {
                        lock (ioLock)
                        {
                            if (link.IsAlive) link.Command("power", "{\"event\":\"suspend\"}", 500);
                        }
                        Console.WriteLine("session lock  -> suspend");
                    }
                    else if (e.Reason == Microsoft.Win32.SessionSwitchReason.SessionUnlock)
                    {
                        lock (ioLock)
                        {
                            if (link.IsAlive) link.Command("power", "{\"event\":\"resume\"}", 500);
                        }
                        Console.WriteLine("session unlock-> resume");
                    }
                }
                catch (Exception) { }
            });
        }

        /// <summary>会话日志：%APPDATA%\openAigo\logs\aigo.log，供编辑器「导出日志」打包。</summary>
        public static void LogLine(string text)
        {
            try
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "openAigo", "logs");
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "aigo.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + text + Environment.NewLine,
                    new UTF8Encoding(false));
            }
            catch (Exception) { }
        }
    }
}

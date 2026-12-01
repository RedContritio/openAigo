// Log —— 编辑器唯一的那份结构化日志。
//
// 每行一个事件：区域 + 级别 + 消息，写到 %APPDATA%\aigo\editor.log，按大小轮转，有控制台时
// 同时镜像过去。窗口程序没有可见的控制台，所以排查只能靠这个文件。

using System;
using System.Globalization;
using System.IO;
using System.Text;

using OpenAigo.Core;
using OpenAigo.Render;
using OpenAigo.Hardware;
using OpenAigo.Transport;
namespace OpenAigo.App
{
    public static class Log
    {
        private static readonly object Gate = new object();
        private static string _path;
        private static long _limit = 4L * 1024 * 1024;

        /// <summary>日志文件位置；第一次用到时才建目录。</summary>
        public static string Path_
        {
            get
            {
                if (_path != null) return _path;
                string dir = MediaLib.AppDataRoot();
                try { Directory.CreateDirectory(dir); } catch (Exception) { }
                _path = System.IO.Path.Combine(dir, "editor.log");
                return _path;
            }
        }

        /// <summary>某个区域最近报的错，供状态栏取用。</summary>
        public static string LastError { get; private set; }

        public static void Info(string area, string message) { Write("info", area, message); }
        public static void Warn(string area, string message) { Write("warn", area, message); }

        /// <summary>报一次失败：既记日志，也留着让界面能显示出来。</summary>
        public static void Error(string area, string message, Exception e)
        {
            string text = e == null ? message : message + ": " + e.GetType().Name + ": " + e.Message;
            LastError = text;
            Write("error", area, text);
        }

        /// <summary>诊断细节；调用方不主动打开就不写。</summary>
        public static bool Verbose;

        public static void Debug(string area, string message)
        {
            if (!Verbose) return;
            Write("debug", area, message);
        }

        private static void Write(string level, string area, string message)
        {
            string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)
                + " " + level.ToUpperInvariant().PadRight(5)
                + " [" + area + "] " + (message ?? "");
            lock (Gate)
            {
                try
                {
                    Rotate();
                    using (StreamWriter w = new StreamWriter(Path_, true, new UTF8Encoding(false)))
                        w.WriteLine(line);
                }
                catch (Exception) { /* 记日志绝不能把编辑器带走 */ }
            }
            try
            {
                if (level == "error") Console.Error.WriteLine(line);
                else Console.WriteLine(line);
            }
            catch (Exception) { }
        }

        private static void Rotate()
        {
            try
            {
                FileInfo f = new FileInfo(Path_);
                if (!f.Exists || f.Length < _limit) return;
                string old = Path_ + ".1";
                if (File.Exists(old)) File.Delete(old);
                File.Move(Path_, old);
            }
            catch (Exception) { }
        }
    }
}

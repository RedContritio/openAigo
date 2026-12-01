using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

using OpenAigo.Hardware;
using OpenAigo.Render;
using OpenAigo.Transport;

using OpenAigo.Core;

namespace OpenAigo.Probe
{
    /// <summary>
    /// 共用引擎之上的一层适配。探针故意不自己留任何传输代码：读走 Hid.Reader（缓冲钉住、
    /// 取消的请求会抽干），写走 Hid.WriteSync，只有应答的美化打印是探针独有的。
    /// </summary>
    public static class Probe
    {
        /// <summary>探针的请求构造器，落到共用的请求编码上。</summary>
        public static byte[] BuildReq(string method, string cmd, string json, long seq, bool withBody)
        {
            return Proto.BuildRequest(method, cmd, withBody ? json : null, seq);
        }

        public static int Read(IntPtr h, byte[] buf, int timeoutMs)
        {
            using (Hid.Reader reader = new Hid.Reader(h)) return reader.Read(buf, timeoutMs);
        }

        public static bool Write(IntPtr h, byte[] report, out int err)
        {
            // 探针使用 OpenOverlapped 打开句柄，必须走重叠写（同步 WriteFile 传 null OVERLAPPED 会报 win32 87）。
            return Hid.Write(h, report, 1500, out err);
        }

        public static string Describe(byte[] payload)
        {
            if (payload == null) return "(null)";
            StringBuilder sb = new StringBuilder();
            foreach (char c in Encoding.UTF8.GetString(payload))
            {
                if (c == '\r') continue;
                if (c == '\n') sb.Append(" | ");
                else if (c >= 32) sb.Append(c);
                else sb.Append('?');
            }
            return sb.ToString();
        }
    }

    public static partial class Program
    {
        private const int VID = 0x1D6B, PID = 0x0103;
        private static string _path;
        private static int _inLen = 1025, _outLen = 1025;
        private static long _seq = 0;
        private static int _err;

        [MTAThread]
        private static void Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            string mode = args.Length > 0 ? args[0] : "probe";

            // 渲染类动词不碰设备：先分流，免得没插面板时直接被下面的枚举卡掉。
            if (mode == "list" || mode == "render" || mode == "all")
            {
                Environment.ExitCode = RenderCommand.Run(args);
                return;
            }

            bool found = false;
            Hid.DeviceInfo target = new Hid.DeviceInfo();
            foreach (Hid.DeviceInfo d in Hid.Enumerate(VID, PID))
                if (d.Vid == VID && d.Pid == PID) { target = d; found = true; break; }
            if (!found) { Console.WriteLine("未找到 VID_1D6B&PID_0103"); return; }
            _path = target.Path; _inLen = target.InputLen; _outLen = target.OutputLen;
            Console.WriteLine(string.Format("目标设备 in={0} out={1}", _inLen, _outLen));

            switch (mode)
            {
                case "probe": VerbProbe(); break;
                case "probe2": VerbProbe2(); break;
                case "one": VerbOne(args); break;
                case "onenp": VerbOneNoPrefix(args); break;
                case "png": VerbPng(args); break;
                case "v2": VerbV2(args); break;
                case "trial": VerbTrial(args); break;
                case "stream": VerbStream(args); break;
                case "conn": VerbConn(); break;
                case "aigo": VerbAigo(args); break;
                case "push": VerbPush(args); break;
                default:
                    Console.WriteLine("未知动词：" + mode);
                    break;
            }
        }

        // 一条命令 = 打开 → 写 → 轮询读 → 关闭（不常驻读线程，避免 CancelIo 干扰应答）
        private static void Run(string cmd, string json, bool prefix, int waitMs)
        {
            IntPtr h = Hid.OpenOverlapped(_path);
            if (h.ToInt64() == -1) { Console.WriteLine("  打开失败 err=" + Marshal.GetLastWin32Error()); return; }

            byte[] frame = Proto.BuildFrame(Proto.BuildPost(cmd, json, ++_seq));
            byte[] report = new byte[_outLen];
            int off = prefix ? 1 : 0;
            if (prefix) report[0] = 0x00;
            Array.Copy(frame, 0, report, off, Math.Min(frame.Length, report.Length - off));

            int err;
            bool ok = Probe.Write(h, report, out err);
            Console.WriteLine(string.Format(">>> {0,-16} {1}  帧={2}B 报告={3}B 前缀={4} ok={5}",
                cmd, json == null ? "(无 body)" : (json.Length > 60 ? json.Substring(0, 60) + "…" : json),
                frame.Length, report.Length, prefix, ok));
            if (!ok) { Console.WriteLine("  写入失败 err=" + err); Hid.Close(h); return; }

            int got = 0;
            byte[] buf = new byte[4096];
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(waitMs);
            while (DateTime.UtcNow < deadline)
            {
                int n = Probe.Read(h, buf, 500);
                if (n <= 0) continue;
                got++;
                int i = 0; bool any = false;
                while (i < n - 4)
                {
                    if (buf[i] != 0x5A) { i++; continue; }
                    int len = buf[i + 2];
                    if (len < 5 || i + len > n || buf[i + len - 1] != 0x5A) { i++; continue; }
                    byte[] pl = new byte[len - 5];
                    Array.Copy(buf, i + 3, pl, 0, pl.Length);
                    Console.WriteLine("   <<< " + Probe.Describe(pl));
                    any = true; i += len;
                }
                if (!any)
                {
                    StringBuilder hex = new StringBuilder();
                    for (int k = 0; k < Math.Min(n, 32); k++) hex.Append(buf[k].ToString("X2") + " ");
                    Console.WriteLine("   <<< [raw " + n + "B] " + hex);
                }
            }
            if (got == 0) Console.WriteLine("   (无任何回包)");
            Hid.Close(h);
        }

        private static byte[] Slice(byte[] buf, int n)
        {
            int i = 0;
            while (i < n - 4)
            {
                if (buf[i] != 0x5A) { i++; continue; }
                int len = buf[i + 2];
                if (len < 5 || i + len > n || buf[i + len - 1] != 0x5A) { i++; continue; }
                byte[] p = new byte[len - 5];
                Array.Copy(buf, i + 3, p, 0, p.Length);
                return p;
            }
            return new byte[0];
        }
    }
}

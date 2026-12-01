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
    public static partial class Program
    {
        private static void VerbStream(string[] args)
        {
            string path = args[1];
            int count = args.Length > 2 ? int.Parse(args[2]) : 10;
            byte[] file = System.IO.File.ReadAllBytes(path);
            string name = System.IO.Path.GetFileName(path);
            IntPtr h = Hid.OpenOverlapped(_path);
            if (h.ToInt64() == -1) { Console.WriteLine("打开失败"); return; }
            byte[] buf = new byte[4096];

            long s = 0;
            byte[] f1 = Proto.BuildFrame(Probe.BuildReq("POST", "conn", null, s, false));
            byte[] r1 = new byte[_outLen]; r1[0] = 0; Array.Copy(f1, 0, r1, 1, Math.Min(f1.Length, r1.Length - 1));
            Probe.Write(h, r1, out _err); Probe.Read(h, buf, 400);
            s++;
            byte[] fb = Proto.BuildFrame(Probe.BuildReq("POST", "brightness", "{\"value\":100}", s, true));
            byte[] rb = new byte[_outLen]; rb[0] = 0; Array.Copy(fb, 0, rb, 1, Math.Min(fb.Length, rb.Length - 1));
            Probe.Write(h, rb, out _err); Probe.Read(h, buf, 400);
            s++;
            byte[] fp = Proto.BuildFrame(Probe.BuildReq("POST", "power", "{\"event\":\"resume\"}", s, true));
            byte[] rp = new byte[_outLen]; rp[0] = 0; Array.Copy(fp, 0, rp, 1, Math.Min(fp.Length, rp.Length - 1));
            Probe.Write(h, rp, out _err); Probe.Read(h, buf, 400);
            Console.WriteLine("握手完成，开始连推 " + count + " 帧（每帧约 1 秒）");

            for (int k = 0; k < count; k++)
            {
                s++;
                byte[] fa = Proto.BuildFrame(Probe.BuildReq("POST", "transport",
                    "{\"type\":\"media\",\"fileSize\":" + file.Length + ",\"fileName\":\"" + name + "\"}", s, true));
                byte[] ra = new byte[_outLen]; ra[0] = 0; Array.Copy(fa, 0, ra, 1, Math.Min(fa.Length, ra.Length - 1));
                Probe.Write(h, ra, out _err);
                int n = Probe.Read(h, buf, 800);
                string ack = n > 0 ? Probe.Describe(Slice(buf, n)) : "(无)";

                int block = 1024, total = (file.Length + block - 1) / block;
                for (int i = 0; i < total; i++)
                {
                    byte[] blk = new byte[_outLen];
                    blk[0] = 0;
                    int len = Math.Min(block, file.Length - i * block);
                    Array.Copy(file, i * block, blk, 1, len);
                    Probe.Write(h, blk, out _err);
                }
                s++;
                byte[] fd = Proto.BuildFrame(Probe.BuildReq("POST", "transported",
                    "{\"md5\":\"todo\",\"fileName\":\"" + name + "\"}", s, true));
                byte[] rd = new byte[_outLen]; rd[0] = 0; Array.Copy(fd, 0, rd, 1, Math.Min(fd.Length, rd.Length - 1));
                Probe.Write(h, rd, out _err);
                int n2 = Probe.Read(h, buf, 800);
                string done = n2 > 0 ? Probe.Describe(Slice(buf, n2)) : "(无)";
                Console.WriteLine("  帧 " + (k + 1) + "/" + count + " 块=" + total
                    + "  宣告:" + ack.Substring(0, Math.Min(40, ack.Length))
                    + "  完成:" + done.Substring(0, Math.Min(36, done.Length)));
                Thread.Sleep(200);
            }
            Hid.Close(h);
            Console.WriteLine("连推结束（保持最后一帧）");
        }

        private static void VerbConn()
        {
            IntPtr h = Hid.OpenOverlapped(_path);
            if (h.ToInt64() == -1) { Console.WriteLine("打开失败"); return; }
            byte[] frame = Proto.BuildFrame(Probe.BuildReq("POST", "conn", null, 0, false));
            byte[] rep = new byte[_outLen]; rep[0] = 0; Array.Copy(frame, 0, rep, 1, Math.Min(frame.Length, rep.Length - 1));
            Console.WriteLine("conn write=" + Probe.Write(h, rep, out _err));
            byte[] buf = new byte[4096];
            DateTime dl = DateTime.UtcNow.AddMilliseconds(2500);
            while (DateTime.UtcNow < dl)
            {
                int n = Probe.Read(h, buf, 500);
                if (n <= 0) continue;
                StringBuilder sb = new StringBuilder();
                for (int k = 0; k < n; k++)
                {
                    byte c = buf[k];
                    if (c >= 32 && c < 127) sb.Append((char)c);
                    else if (c == 10 || c == 13) sb.Append('|');
                }
                Console.WriteLine("   [ASCII " + n + "B] " + sb.ToString());
            }
            Hid.Close(h);
        }

        private static void VerbAigo(string[] args)
        {
            if (args.Length < 2 || string.IsNullOrWhiteSpace(args[1]))
            {
                Console.WriteLine("用法：AigoProbe aigo <osd文件路径>");
                return;
            }
            string path = args[1];
            byte[] file = System.IO.File.ReadAllBytes(path);
            IntPtr h = Hid.OpenOverlapped(_path);
            if (h.ToInt64() == -1) { Console.WriteLine("打开失败"); return; }
            byte[] buf = new byte[4096];

            // 1) conn 握手（Seq=0，无 Content-Type）
            long s = 0;
            byte[] f1 = Proto.BuildFrame(Probe.BuildReq("POST", "conn", null, s, false));
            byte[] r1 = new byte[_outLen]; r1[0] = 0; Array.Copy(f1, 0, r1, 1, Math.Min(f1.Length, r1.Length - 1));
            Console.WriteLine("1) conn 握手 write=" + Probe.Write(h, r1, out _err));
            for (int i = 0; i < 3; i++)
            {
                int n = Probe.Read(h, buf, 500);
                if (n > 0) { Console.WriteLine("   <<< " + Probe.Describe(Slice(buf, n))); break; }
            }

            // 1b) 唤醒屏幕 + 恢复永不休眠
            s++;
            byte[] fw1 = Proto.BuildFrame(Probe.BuildReq("POST", "brightness", "{\"value\":100}", s, true));
            byte[] rw1 = new byte[_outLen]; rw1[0] = 0; Array.Copy(fw1, 0, rw1, 1, Math.Min(fw1.Length, rw1.Length - 1));
            Console.WriteLine("1b) brightness 100 write=" + Probe.Write(h, rw1, out _err));
            { int n = Probe.Read(h, buf, 400); if (n > 0) Console.WriteLine("   <<< 亮度: " + Probe.Describe(Slice(buf, n))); }
            s++;
            byte[] fw2 = Proto.BuildFrame(Probe.BuildReq("POST", "timeout", "{\"timeout\":2147483647}", s, true));
            byte[] rw2 = new byte[_outLen]; rw2[0] = 0; Array.Copy(fw2, 0, rw2, 1, Math.Min(fw2.Length, rw2.Length - 1));
            Console.WriteLine("1c) timeout 2147483647 write=" + Probe.Write(h, rw2, out _err));
            { int n = Probe.Read(h, buf, 400); if (n > 0) Console.WriteLine("   <<< 超时: " + Probe.Describe(Slice(buf, n))); }
            s++;
            byte[] fw3 = Proto.BuildFrame(Probe.BuildReq("POST", "screenDisplay", "{\"enable\":1}", s, true));
            byte[] rw3 = new byte[_outLen]; rw3[0] = 0; Array.Copy(fw3, 0, rw3, 1, Math.Min(fw3.Length, rw3.Length - 1));
            Console.WriteLine("1d) screenDisplay enable write=" + Probe.Write(h, rw3, out _err));
            { int n = Probe.Read(h, buf, 400); if (n > 0) Console.WriteLine("   <<< 屏幕: " + Probe.Describe(Slice(buf, n))); }

            // 2) STATE all 遥测
            string state = "{\"network\":{\"upload\":0,\"download\":0},"
                + "\"memory\":{\"total\":0,\"used\":0,\"load\":0,\"temperature\":0,\"speed\":0},"
                + "\"cpu\":{\"load\":12,\"temperature\":48,\"speedAverage\":4300,\"power\":45,\"voltage\":1200,\"usage\":12},"
                + "\"gpu\":{\"load\":15,\"temperature\":43,\"fan\":0,\"speed\":0,\"power\":0,\"voltage\":0,"
                + "\"hotTemperature\":43,\"framerate\":0},"
                + "\"disk\":{\"total\":0,\"used\":0,\"load\":0,\"activity\":0,\"temperature\":0,\"readSpeed\":0,\"writeSpeed\":0},"
                + "\"fans\":[],\"motherboard\":{\"temperature\":0},\"timestamp\":"
                + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + "}";
            s++;
            byte[] f2 = Proto.BuildFrame(Probe.BuildReq("STATE", "all", state, s, true));
            byte[] r2 = new byte[_outLen]; r2[0] = 0; Array.Copy(f2, 0, r2, 1, Math.Min(f2.Length, r2.Length - 1));
            Console.WriteLine("2) STATE all (" + state.Length + " 字节) write=" + Probe.Write(h, r2, out _err));
            { int n = Probe.Read(h, buf, 800); Console.WriteLine("   <<< " + (n > 0 ? Probe.Describe(Slice(buf, n)) : "(无)")); }

            // 3) 唤醒设备
            s++;
            byte[] f3 = Proto.BuildFrame(Probe.BuildReq("POST", "power", "{\"event\":\"resume\"}", s, true));
            byte[] r3 = new byte[_outLen]; r3[0] = 0; Array.Copy(f3, 0, r3, 1, Math.Min(f3.Length, r3.Length - 1));
            Console.WriteLine("3) power resume write=" + Probe.Write(h, r3, out _err));
            { int n = Probe.Read(h, buf, 800); Console.WriteLine("   <<< " + (n > 0 ? Probe.Describe(Slice(buf, n)) : "(无)")); }

            // 4) 传输文件
            s++;
            string name = System.IO.Path.GetFileName(path);
            byte[] f4 = Proto.BuildFrame(Probe.BuildReq("POST", "transport",
                "{\"type\":\"media\",\"fileSize\":" + file.Length + ",\"fileName\":\"" + name + "\"}", s, true));
            byte[] r4 = new byte[_outLen]; r4[0] = 0; Array.Copy(f4, 0, r4, 1, Math.Min(f4.Length, r4.Length - 1));
            Console.WriteLine("4) transport 宣告 (" + file.Length + "B) write=" + Probe.Write(h, r4, out _err));
            { int n = Probe.Read(h, buf, 1200); Console.WriteLine("   <<< " + (n > 0 ? Probe.Describe(Slice(buf, n)) : "(无)")); }

            int block = 1024, total = (file.Length + block - 1) / block;
            IntPtr hw = Hid.OpenSync(_path);
            System.Diagnostics.Stopwatch swBlk = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < total; i++)
            {
                byte[] blk = new byte[_outLen];
                blk[0] = 0;
                int len = Math.Min(block, file.Length - i * block);
                Array.Copy(file, i * block, blk, 1, len);
                if (!Hid.WriteSync(hw, blk)) { Console.WriteLine("   块 " + i + " 写失败"); break; }
            }
            swBlk.Stop();
            Hid.Close(hw);
            Console.WriteLine("   已发 " + total + " 块，用时 " + swBlk.ElapsedMilliseconds + " ms（AIGO 是 14ms）");
            for (int i = 0; i < 3; i++)
            {
                int n = Probe.Read(h, buf, 300);
                if (n > 0) Console.WriteLine("   块应答: " + Probe.Describe(Slice(buf, n)));
            }

            s++;
            byte[] f5 = Proto.BuildFrame(Probe.BuildReq("POST", "transported",
                "{\"md5\":\"todo\",\"fileName\":\"" + name + "\"}", s, true));
            byte[] r5 = new byte[_outLen]; r5[0] = 0; Array.Copy(f5, 0, r5, 1, Math.Min(f5.Length, r5.Length - 1));
            Console.WriteLine("5) transported write=" + Probe.Write(h, r5, out _err));
            { int n = Probe.Read(h, buf, 2000); Console.WriteLine("   <<< " + (n > 0 ? Probe.Describe(Slice(buf, n)) : "(无)")); }

            Hid.Close(h);
        }

        private static void VerbPush(string[] args)
        {
            string path = args[1];
            string name = args.Length > 2 ? args[2] : System.IO.Path.GetFileName(path);
            byte[] file = System.IO.File.ReadAllBytes(path);
            IntPtr h = Hid.OpenOverlapped(_path);
            if (h.ToInt64() == -1) { Console.WriteLine("打开失败"); return; }

            // 1) 宣告
            byte[] frame = Proto.BuildFrame(Proto.BuildPost("transport",
                "{\"type\":\"media\",\"fileSize\":" + file.Length + ",\"fileName\":\"" + name + "\"}", ++_seq));
            byte[] rep = new byte[_outLen];
            rep[0] = 0x00;
            Array.Copy(frame, 0, rep, 1, Math.Min(frame.Length, rep.Length - 1));
            int err;
            Console.WriteLine("宣告: fileSize=" + file.Length + " 帧=" + frame.Length + "B");
            Console.WriteLine("  write ok=" + Probe.Write(h, rep, out err));
            byte[] buf = new byte[4096];
            int n = Probe.Read(h, buf, 1500);
            Console.WriteLine("  宣告应答: " + (n > 0 ? Probe.Describe(Slice(buf, n)) : "(无)"));

            // 2) 分块发送
            int block = 1024, total = (file.Length + block - 1) / block, ack = 0;
            Console.WriteLine("分块: " + total + " 块 × " + block + "B（裸报告，无 5A 帧）");
            for (int i = 0; i < total; i++)
            {
                byte[] blk = new byte[_outLen];
                blk[0] = 0x00;
                int len = Math.Min(block, file.Length - i * block);
                Array.Copy(file, i * block, blk, 1, len);
                if (!Probe.Write(h, blk, out err)) { Console.WriteLine("  块 " + i + " 写失败 err=" + err); break; }
                int r = Probe.Read(h, buf, 300);
                if (r > 0)
                {
                    ack++;
                    if (i < 3 || i == total - 1) Console.WriteLine("  块" + i + " ack: " + Probe.Describe(Slice(buf, r)));
                }
            }
            Console.WriteLine("收到块应答: " + ack + "/" + total);

            // 3) 完成
            byte[] f2 = Proto.BuildFrame(Proto.BuildPost("transported",
                "{\"md5\":\"todo\",\"fileName\":\"" + name + "\"}", ++_seq));
            byte[] rep2 = new byte[_outLen];
            rep2[0] = 0x00;
            Array.Copy(f2, 0, rep2, 1, Math.Min(f2.Length, rep2.Length - 1));
            Console.WriteLine("完成: write ok=" + Probe.Write(h, rep2, out err));
            int n2 = Probe.Read(h, buf, 2000);
            Console.WriteLine("  完成应答: " + (n2 > 0 ? Probe.Describe(Slice(buf, n2)) : "(无)"));
            Hid.Close(h);
        }
    }
}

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
        /// <summary>正确格式：25 字节块头 + 1000 字节数据，载荷为 PNG。</summary>
        private static void VerbPng(string[] args)
        {
            string path = args[1];
            int repeat = args.Length > 2 ? int.Parse(args[2]) : 3;
            byte[] file = System.IO.File.ReadAllBytes(path);
            string name = DateTime.Now.ToString("yyyy-MM-dd") + ".osd";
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
            byte[] fpw = Proto.BuildFrame(Probe.BuildReq("POST", "power", "{\"event\":\"resume\"}", s, true));
            byte[] rpw = new byte[_outLen]; rpw[0] = 0; Array.Copy(fpw, 0, rpw, 1, Math.Min(fpw.Length, rpw.Length - 1));
            Probe.Write(h, rpw, out _err); Probe.Read(h, buf, 400);

            int chunk = 1000;
            int total = (file.Length + chunk - 1) / chunk;
            ushort seq = 100;
            for (int k = 0; k < repeat; k++)
            {
                seq++;
                s++;
                byte[] fa = Proto.BuildFrame(Probe.BuildReq("POST", "transport",
                    "{\"type\":\"media\",\"fileSize\":" + file.Length + ",\"fileName\":\"" + name + "\"}", s, true));
                byte[] ra = new byte[_outLen]; ra[0] = 0; Array.Copy(fa, 0, ra, 1, Math.Min(fa.Length, ra.Length - 1));
                Probe.Write(h, ra, out _err);
                int n = Probe.Read(h, buf, 700);
                string ack = n > 0 ? Probe.Describe(Slice(buf, n)) : "(无)";

                for (int i = 0; i < total; i++)
                {
                    byte[] blk = new byte[_outLen];
                    blk[0] = 0x00;
                    blk[1] = 0x5C;
                    blk[2] = 0x03;
                    blk[3] = (byte)(i == total - 1 ? 0x2E : 0xFD);
                    blk[4] = (byte)(seq & 0xFF);
                    blk[5] = (byte)(seq >> 8);
                    blk[6] = (byte)(total & 0xFF);
                    blk[7] = (byte)(total >> 8);
                    blk[8] = (byte)(i & 0xFF);
                    blk[9] = 0x01;
                    int len = Math.Min(chunk, file.Length - i * chunk);
                    Array.Copy(file, i * chunk, blk, 25, len);
                    Probe.Write(h, blk, out _err);
                }
                s++;
                byte[] fd = Proto.BuildFrame(Probe.BuildReq("POST", "transported",
                    "{\"md5\":\"todo\",\"fileName\":\"" + name + "\"}", s, true));
                byte[] rd = new byte[_outLen]; rd[0] = 0; Array.Copy(fd, 0, rd, 1, Math.Min(fd.Length, rd.Length - 1));
                Probe.Write(h, rd, out _err);
                Probe.Read(h, buf, 700);
                Console.WriteLine("帧 " + (k + 1) + "/" + repeat + "  块=" + total + "  fileSize=" + file.Length
                    + "  宣告:" + ack.Substring(0, Math.Min(48, ack.Length)));
                Thread.Sleep(300);
            }
            Hid.Close(h);
        }

        private static void VerbV2(string[] args)
        {
            string path = args[1];
            byte[] file = System.IO.File.ReadAllBytes(path);
            string name = System.IO.Path.GetFileName(path);
            IntPtr h = Hid.OpenOverlapped(_path);
            if (h.ToInt64() == -1) { Console.WriteLine("打开失败"); return; }
            byte[] buf = new byte[4096];
            long s = 0;
            byte[] f1 = Proto.BuildFrame(Probe.BuildReq("POST", "conn", null, s, false));
            byte[] r1 = new byte[_outLen]; r1[0] = 0; Array.Copy(f1, 0, r1, 1, Math.Min(f1.Length, r1.Length - 1));
            Probe.Write(h, r1, out _err); Probe.Read(h, buf, 300);
            s++;
            byte[] fb = Proto.BuildFrame(Probe.BuildReq("POST", "brightness", "{\"value\":100}", s, true));
            byte[] rb = new byte[_outLen]; rb[0] = 0; Array.Copy(fb, 0, rb, 1, Math.Min(fb.Length, rb.Length - 1));
            Probe.Write(h, rb, out _err); Probe.Read(h, buf, 300);
            s++;
            byte[] fp = Proto.BuildFrame(Probe.BuildReq("POST", "power", "{\"event\":\"resume\"}", s, true));
            byte[] rp = new byte[_outLen]; rp[0] = 0; Array.Copy(fp, 0, rp, 1, Math.Min(fp.Length, rp.Length - 1));
            Probe.Write(h, rp, out _err); Probe.Read(h, buf, 300);

            int block = 1024, total = (file.Length + block - 1) / block;
            s++;
            byte[] fa = Proto.BuildFrame(Probe.BuildReq("POST", "transport",
                "{\"type\":\"media\",\"fileSize\":" + file.Length + ",\"fileName\":\"" + name + "\"}", s, true));
            byte[] ra = new byte[_outLen]; ra[0] = 0; Array.Copy(fa, 0, ra, 1, Math.Min(fa.Length, ra.Length - 1));
            Probe.Write(h, ra, out _err);
            int n1 = Probe.Read(h, buf, 700);
            Console.WriteLine("1) transport  -> " + (n1 > 0 ? Probe.Describe(Slice(buf, n1)) : "(无)"));

            s++;
            byte[] ft = Proto.BuildFrame(Probe.BuildReq("POST", "transporting",
                "{\"blockCount\":" + total + ",\"fileName\":\"" + name + "\"}", s, true));
            byte[] rt = new byte[_outLen]; rt[0] = 0; Array.Copy(ft, 0, rt, 1, Math.Min(ft.Length, rt.Length - 1));
            Probe.Write(h, rt, out _err);
            int n2 = Probe.Read(h, buf, 700);
            Console.WriteLine("2) transporting(" + total + ") -> " + (n2 > 0 ? Probe.Describe(Slice(buf, n2)) : "(无)"));

            System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < total; i++)
            {
                byte[] blk = new byte[_outLen]; blk[0] = 0;
                int len = Math.Min(block, file.Length - i * block);
                Array.Copy(file, i * block, blk, 1, len);
                Probe.Write(h, blk, out _err);
            }
            sw.Stop();
            Console.WriteLine("3) " + total + " 块，用时 " + sw.ElapsedMilliseconds + " ms");

            s++;
            byte[] fd = Proto.BuildFrame(Probe.BuildReq("POST", "transported",
                "{\"md5\":\"todo\",\"fileName\":\"" + name + "\"}", s, true));
            byte[] rd = new byte[_outLen]; rd[0] = 0; Array.Copy(fd, 0, rd, 1, Math.Min(fd.Length, rd.Length - 1));
            Probe.Write(h, rd, out _err);
            int n3 = Probe.Read(h, buf, 900);
            Console.WriteLine("4) transported -> " + (n3 > 0 ? Probe.Describe(Slice(buf, n3)) : "(无)"));
            Hid.Close(h);
        }

        private static void VerbTrial(string[] args)
        {
            string path = args[1];
            string typeVal = args.Length > 2 ? args[2] : "media";
            int count = args.Length > 3 ? int.Parse(args[3]) : 2;
            byte[] file = System.IO.File.ReadAllBytes(path);
            string name = System.IO.Path.GetFileName(path);
            IntPtr h = Hid.OpenOverlapped(_path);
            if (h.ToInt64() == -1) { Console.WriteLine("打开失败"); return; }
            byte[] buf = new byte[4096];
            long s = 0;
            byte[] f1 = Proto.BuildFrame(Probe.BuildReq("POST", "conn", null, s, false));
            byte[] r1 = new byte[_outLen]; r1[0] = 0; Array.Copy(f1, 0, r1, 1, Math.Min(f1.Length, r1.Length - 1));
            Probe.Write(h, r1, out _err); Probe.Read(h, buf, 300);
            string lastAck = "?";
            for (int k = 0; k < count; k++)
            {
                s++;
                byte[] fa = Proto.BuildFrame(Probe.BuildReq("POST", "transport",
                    "{\"type\":\"" + typeVal + "\",\"fileSize\":" + file.Length + ",\"fileName\":\"" + name + "\"}", s, true));
                byte[] ra = new byte[_outLen]; ra[0] = 0; Array.Copy(fa, 0, ra, 1, Math.Min(fa.Length, ra.Length - 1));
                Probe.Write(h, ra, out _err);
                int n = Probe.Read(h, buf, 600);
                lastAck = n > 0 ? Probe.Describe(Slice(buf, n)) : "(无)";
                int block = 1024, total = (file.Length + block - 1) / block;
                for (int i = 0; i < total; i++)
                {
                    byte[] blk = new byte[_outLen]; blk[0] = 0;
                    int len = Math.Min(block, file.Length - i * block);
                    Array.Copy(file, i * block, blk, 1, len);
                    Probe.Write(h, blk, out _err);
                }
                s++;
                byte[] fd = Proto.BuildFrame(Probe.BuildReq("POST", "transported",
                    "{\"md5\":\"todo\",\"fileName\":\"" + name + "\"}", s, true));
                byte[] rd = new byte[_outLen]; rd[0] = 0; Array.Copy(fd, 0, rd, 1, Math.Min(fd.Length, rd.Length - 1));
                Probe.Write(h, rd, out _err);
                Probe.Read(h, buf, 600);
                Thread.Sleep(250);
            }
            Hid.Close(h);
            Console.WriteLine("type=\"" + typeVal + "\"  块=" + ((file.Length + 1023) / 1024)
                + "  宣告应答: " + lastAck.Substring(0, Math.Min(90, lastAck.Length)));
        }
    }
}

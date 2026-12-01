// 推送与预热。

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using OpenAigo.Hardware;
using OpenAigo.Render;
using OpenAigo.Core;
using System.Threading;

namespace OpenAigo.Transport
{
    public static partial class Program
    {
        /// <summary>反复推一个准备好的文件——用来量块吞吐。</summary>
        private static int PushFile(string path, int frames, int window, bool dryRun, byte payloadFlag, bool sendPower, string dumpBlocks)
        {
            byte[] data = File.ReadAllBytes(path);
            Console.WriteLine(string.Format("file   : {0} ({1} bytes, {2} blocks)",
                Path.GetFileName(path), data.Length,
                (data.Length + Proto.DataPerBlock - 1) / Proto.DataPerBlock));
            if (dryRun)
            {
                if (dumpBlocks == null) return 0;
                // 对位检查：原样吐出 BuildBlocks 会发上线的东西，这样块布局可以离线跟官方抓包逐字节对。
                List<byte[]> blocks = Proto.BuildBlocks(data, 0, payloadFlag);
                using (FileStream fs = File.Create(dumpBlocks))
                {
                    foreach (byte[] b in blocks) fs.Write(b, 0, b.Length);
                }
                Console.WriteLine("blocks : " + blocks.Count + " -> " + dumpBlocks);
                return 0;
            }

            using (Link link = new Link())
            {
                link.Open(VID, PID);
                link.Window = window;
                link.Command("conn", null, 1500);
                int n = frames < 0 ? 1 : frames;
                for (int i = 0; i < n; i++)
                    link.Transfer(Path.GetFileName(path), data, payloadFlag, true);
            }
            return 0;
        }

        /// <summary>
        /// 先拿几次小传输把链路热起来。设备头几次传输每次要回约 1 秒，之后才切到快路径
        /// （实测 8000+ 块/s），所以先预热能把一次 15 秒的背景上传压到两三秒。
        /// </summary>
        private static void WarmUp(Dictionary<string, object> theme, Metrics metrics, Link link, int count)
        {
            byte[] frame;
            using (Bitmap bmp = Renderer.RenderTheme(theme, metrics)) frame = Streamer.EncodePng(bmp);
            Console.WriteLine(string.Format("warmup : {0} x {1} bytes", count, frame.Length));
            for (int i = 0; i < count; i++) link.Transfer("warmup.osd", frame, 0x01, true);
        }
    }
}

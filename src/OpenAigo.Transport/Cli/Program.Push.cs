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
        private static int PushFile(string path, int frames, int window, bool dryRun, byte? flag, bool sendPower, string dumpBlocks)
        {
            TransferKind kind = Path.GetExtension(path).Equals(".osd", StringComparison.OrdinalIgnoreCase)
                ? TransferKind.Osd : TransferKind.Background;
            byte payloadFlag = flag ?? (kind == TransferKind.Osd ? Proto.OsdFlag : Proto.BackgroundFlag(path));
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
                {
                    TransferResult result = link.Transfer(Path.GetFileName(path), data, kind, payloadFlag, true);
                    if (!result.Ok) { Console.WriteLine(result.Message); return 1; }
                }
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
            for (int i = 0; i < count; i++)
            {
                TransferResult result = link.Transfer("warmup.osd", frame, TransferKind.Osd, Proto.OsdFlag, true);
                if (!result.Ok) throw new IOException(result.Message);
            }
        }
    }
}

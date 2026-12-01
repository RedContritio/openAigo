using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;

using OpenAigo.Core;
using OpenAigo.Hardware;
using OpenAigo.Render;

namespace OpenAigo.Transport
{
    public static partial class Program
    {
        private static int StreamVerb(ProgramOptions o)
        {
            try
            {
                List<Dictionary<string, object>> themes = Renderer.LoadThemes(o.Store);
                Dictionary<string, object> theme = PickTheme(themes, o.ThemeName);
                if (theme == null)
                {
                    Console.WriteLine("theme not found: " + (o.ThemeName ?? "<first>"));
                    return 1;
                }

                Console.WriteLine(string.Format("theme  : {0} ({1})  {2}x{3}  widgets={4}",
                    J.Str(theme, "name"), J.Str(theme, "id"),
                    J.Num(theme, "width"), J.Num(theme, "height"),
                    J.GetArr(J.Get(theme, "osd"), "widget") == null
                        ? 0 : J.GetArr(J.Get(theme, "osd"), "widget").Count));

                bool realtime = o.Mode == "realtime";
                Link link = null;
                Sensors sensors = null;
                IDisposable lockSub = null;
                object ioLock = new object();
                try
                {
                    if (o.UseSensors)
                    {
                        sensors = new Sensors(o.Metrics);
                        sensors.Start();
                        Thread.Sleep(600);   // 等第一次采样落地
                        Console.WriteLine(string.Format(
                            "sensors: cpu {0} {1}C {2}MHz | gpu {3} {4}C {5}% {6}MHz",
                            o.Metrics.CpuName, o.Metrics.CpuTemp, o.Metrics.CpuFreq,
                            o.Metrics.GpuName, o.Metrics.GpuTemp, o.Metrics.GpuUsage, o.Metrics.GpuFreq));
                    }

                    if (!o.DryRun)
                    {
                        link = new Link();
                        link.Open(VID, PID);
                        link.Window = o.Window;
                        Console.WriteLine("device : " + link.DevicePath);
                        LogLine("session: theme=" + J.Str(theme, "id") + " device=" + link.DevicePath);
                        string st = link.Command("conn", null, 1500);
                        Console.WriteLine("conn   : " + (st ?? "<no reply>"));
                        link.Command("power", "{\"event\":\"resume\"}", 300);
                        // 确保显示层打开：recovery 会把 osdState 复位成 0，不开的话后续帧不会上屏。
                        if (!realtime) link.Command("osdState", "{\"enable\":true}", 500);
                        if (o.LockSleep) lockSub = HookSessionLock(link, ioLock);
                        if (o.SimulateLock) SimulateLock(link);
                    }

                    // 实时帧是一整幅不透明 JPEG，设备自己那层背景根本透不出来；再上传一份背景
                    // 只会把第一帧拖住（1.9 MB 的背景从冷启动要传约 80 秒）。
                    if (o.Background && link != null && !realtime)
                    {
                        lock (ioLock)
                        {
                            if (o.Warmup > 0) WarmUp(theme, o.Metrics, link, o.Warmup);
                            Streamer.UploadBackground(theme, link);
                        }
                    }

                    // 叠加模式只在背景传完之后发一次：官方会话在 11512 ms 发 `mode {"value":1}`，
                    // 正好在背景素材 11193 ms 传完之后（protocol.md §5b）。实时会话从不发它
                    // （protocol.md §7），所以这边也不发。
                    if (link != null && !realtime)
                    {
                        lock (ioLock) link.Command("mode", "{\"value\":1}", 300);
                    }

                    if (realtime && link != null)
                    {
                        lock (ioLock) EnableRealtime(link);
                    }

                    // 帧率：`--fps 0`（默认）跟着面板实际撑得住的速度走。
                    int fps = o.Fps <= 0 ? (realtime ? 3 : 1) : o.Fps;

                    // 面板在实时帧背后不合成任何东西（protocol.md §8c），所以背景必须在这里画；
                    // 传输通道送的是透明 OSD 层，背景由设备自己留。
                    Backdrop backdrop = null;
                    if (realtime)
                    {
                        backdrop = Backdrop.Load(theme, (int)J.Num(theme, "width", 1920),
                            (int)J.Num(theme, "height", 462), fps);
                    }
                    try
                    {
                        StreamFrames(o, theme, link, ioLock, backdrop, realtime, fps);
                    }
                    finally
                    {
                        if (backdrop != null) backdrop.Dispose();
                    }
                }
                finally
                {
                    if (lockSub != null) lockSub.Dispose();
                    if (sensors != null) sensors.Dispose();
                    if (link != null) { lock (ioLock) link.Dispose(); }
                }
            }
            catch (Exception e)
            {
                Console.WriteLine("ERROR " + e);
                // 光一句 message 对“跑 N 帧就死”的流毫无用处：把栈留下，才认得出是哪一步挂的。
                Console.WriteLine(e.ToString());
                return 1;
            }
            return 0;
        }

        /// <summary>命令行点名的那个主题，没点名就用库里的第一个。</summary>
        private static Dictionary<string, object> PickTheme(List<Dictionary<string, object>> themes, string wanted)
        {
            if (wanted == null) return themes.Count > 0 ? themes[0] : null;
            foreach (Dictionary<string, object> t in themes)
                if (J.Str(t, "id") == wanted || J.Str(t, "name") == wanted) return t;
            return null;
        }

        /// <summary>离线验证：手动触发一次锁屏/解锁分支，不必真的锁屏。</summary>
        private static void SimulateLock(Link link)
        {
            link.Command("power", "{\"event\":\"suspend\"}", 500);
            Console.WriteLine("simulate lock  -> suspend : " + (link.LastStatus ?? "TIMEOUT"));
            Thread.Sleep(1500);
            link.Command("power", "{\"event\":\"resume\"}", 500);
            Console.WriteLine("simulate unlock-> resume  : " + (link.LastStatus ?? "TIMEOUT"));
        }

        /// <summary>
        /// 官方的实时会话是 `conn` → `power resume` → `STATE all {"heartbeat":1}` →
        /// `realtimeDisplay {"enable":true}` → 裸块推送约 17 fps，全程没有 transport 握手。
        /// </summary>
        private static void EnableRealtime(Link link)
        {
            string beat = link.CommandMethod("STATE", "all", "{\"heartbeat\":1}", 1500, true);
            Console.WriteLine("state  : " + (link.LastStatus ?? "TIMEOUT") + " " + (beat ?? "<none>"));
            // realtimeDisplay 把帧直接流进 RAM 缓冲而不是写 flash，所以它不受约 26 KB/s 的文件写入
            // 上限约束。
            string r = link.Command("realtimeDisplay", "{\"enable\":true}", 600);
            Console.WriteLine("realtime: enable -> "
                + (r == null ? "<fail>" : (r.Length == 0 ? "<ack>" : r)));
        }

        /// <summary>渲染、编码、推送，直到帧数预算用完。</summary>
        private static void StreamFrames(ProgramOptions o, Dictionary<string, object> theme,
            Link link, object ioLock, Backdrop backdrop, bool realtime, int fps)
        {
            string lastHash = null;
            DateTime lastPushUtc = DateTime.MinValue;
            int pushed = 0, skipped = 0;
            int frameIndex = 0;
            Stopwatch total = Stopwatch.StartNew();
            long bytesSent = 0;

            while (o.Frames < 0 || frameIndex < o.Frames)
            {
                o.Metrics.Now = DateTime.Now;
                // 参考客户端每次更新只给每张图喂一个采样点，所以序列要跟着时钟走，而不是只在
                // 控件被画出来的时候才走。
                Streamer.PushChartSamples(theme, o.Metrics);

                byte[] payload;
                if (realtime)
                {
                    using (Bitmap bg = backdrop == null ? null : backdrop.Frame(frameIndex))
                    using (Bitmap full = Renderer.RenderFrame(theme, o.Metrics, bg))
                        payload = Streamer.EncodeJpeg(full, JpegQuality);
                }
                else
                {
                    using (Bitmap bmp = Renderer.RenderTheme(theme, o.Metrics))
                        payload = Streamer.EncodePng(bmp);
                }

                string hash = Streamer.Hash(payload);
                if (o.DumpFrame != null && frameIndex == 0)
                {
                    // 离线看面板被要求显示什么：实时帧是不透明的，这个文件就是整块屏幕。
                    File.WriteAllBytes(o.DumpFrame, payload);
                    Console.WriteLine("frame  : " + payload.Length + " bytes -> " + o.DumpFrame);
                }

                // 实时通道每拍必发；传输通道保留去重但带保活，防止静态主题 60 秒后触发设备息屏。
                bool stale = lastPushUtc == DateTime.MinValue
                    || (DateTime.UtcNow - lastPushUtc).TotalSeconds >= Streamer.KeepaliveSeconds;
                if (!realtime && hash == lastHash && !stale)
                {
                    skipped++;
                }
                else
                {
                    lastHash = hash;
                    lastPushUtc = DateTime.UtcNow;
                    bytesSent += payload.Length;
                    if (link == null)
                        Console.WriteLine(string.Format("    dry-run frame {0}: {1} bytes", frameIndex, payload.Length));
                    else if (realtime)
                    {
                        lock (ioLock) link.PushFrame(payload, true);
                    }
                    else
                    {
                        string fileName = DateTime.Now.ToString("yyyy-MM-dd") + ".osd";
                        lock (ioLock) link.Transfer(fileName, payload, 0x01, true);
                    }
                    pushed++;
                }

                frameIndex++;
                if (o.Frames < 0 || frameIndex < o.Frames)
                    Thread.Sleep(Math.Max(1, 1000 / Math.Max(1, fps)));
            }

            total.Stop();
            Console.WriteLine(string.Format(
                "done   : {0} frames in {1:0.0}s  pushed={2} skipped={3}  bytes={4} ({5:0.0} KB/s)",
                frameIndex, total.Elapsed.TotalSeconds, pushed, skipped, bytesSent,
                total.Elapsed.TotalSeconds > 0 ? bytesSent / 1024.0 / total.Elapsed.TotalSeconds : 0));
        }
    }
}

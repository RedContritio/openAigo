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
                bool enteredRealtime = false;
                int deviceMode = -1;
                int deviceTimeout = 60;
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
                        CommandResult conn = link.Execute("conn", null, 1500);
                        if (!conn.Ok) throw new IOException("conn: " + conn.Message);
                        Console.WriteLine("conn   : " + conn.Body);
                        var state = J.Obj(Json.Parse(conn.Body ?? "null"));
                        deviceMode = (int)J.Num(state, "mode", -1);
                        deviceTimeout = (int)J.Num(state, "timeout", 60);
                        CommandResult resume = link.Execute("power", """{"event":"resume"}""", 500);
                        if (!resume.Ok) throw new IOException("resume: " + resume.Message);
                        if (!realtime && J.Num(state, "osdState", 1) == 0
                            && !string.Equals(J.Str(state, "OS"), "RTOS", StringComparison.OrdinalIgnoreCase))
                        {
                            CommandResult osd = link.Execute("osdState", """{"enable":true}""", 500);
                            if (!osd.Ok) throw new IOException("osdState: " + osd.Message);
                        }
                        if (o.LockSleep) lockSub = HookSessionLock(link, ioLock);
                        if (o.SimulateLock) SimulateLock(link);
                    }

                    if (link != null && !realtime)
                    {
                        lock (ioLock)
                        {
                            if (o.Background && J.Str(J.Get(theme, "background"), "path").Length > 0)
                            {
                                if (o.Warmup > 0) WarmUp(theme, o.Metrics, link, o.Warmup);
                                if (!Streamer.UploadBackground(theme, link)) throw new IOException("background upload failed");
                            }
                            if (deviceMode != 1)
                            {
                                CommandResult mode = link.Execute("mode", """{"value":1}""", 1000);
                                if (!mode.Ok) throw new IOException("mode: " + mode.Message);
                            }
                        }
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
                        if (realtime && link != null)
                        {
                            lock (ioLock) EnableRealtime(link);
                            enteredRealtime = true;
                        }
                        StreamFrames(o, theme, link, ioLock, backdrop, realtime, fps, deviceTimeout);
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
                    if (link != null)
                    {
                        lock (ioLock)
                        {
                            try
                            {
                                if (enteredRealtime && link.IsAlive)
                                    link.Execute("realtimeDisplay", """{"enable":false}""", 500);
                            }
                            finally { link.Dispose(); }
                        }
                    }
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
            CommandResult beat = link.Execute("all", """{"heartbeat":1}""", 400, method: "STATE");
            Console.WriteLine("state  : " + beat.Message);
            CommandResult enter = link.Execute("realtimeDisplay", """{"enable":true}""", 1000);
            if (!enter.Ok) throw new IOException("realtimeDisplay: " + enter.Message);
        }

        /// <summary>渲染、编码、推送，直到帧数预算用完。</summary>
        private static void StreamFrames(ProgramOptions o, Dictionary<string, object> theme,
            Link link, object ioLock, Backdrop backdrop, bool realtime, int fps, int deviceTimeout)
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
                TimeSpan interval = Streamer.KeepaliveInterval(deviceTimeout);
                bool stale = interval > TimeSpan.Zero && DateTime.UtcNow - lastPushUtc >= interval;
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
                        lock (ioLock)
                        {
                            string error = link.PushFrame(payload, true);
                            if (error.Length != 0) throw new IOException(error);
                        }
                    }
                    else
                    {
                        string fileName = DateTime.Now.ToString("yyyy-MM-dd") + ".osd";
                        lock (ioLock)
                        {
                            TransferResult result = link.Transfer(fileName, payload, TransferKind.Osd, Proto.OsdFlag, true);
                            if (!result.Ok) throw new IOException(result.Message);
                        }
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

// 背景视频的预解码缓存。

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using OpenAigo.Core;

namespace OpenAigo.Transport
{
    /// <summary>
    /// 主题的背景层，做成一小段循环帧，用来垫在 OSD 层下面推给实时通道。
    /// </summary>
    public sealed class Backdrop : IDisposable
    {
        private const int MaxCacheBytes = 32 * 1024 * 1024;
        private List<byte[]> _frames = new();
        public int Count => _frames.Count;

        private Backdrop() { }

        internal Backdrop Share() => new() { _frames = _frames };

        /// <summary>解出第 `index` 帧（按循环取模）；位图归调用方释放。</summary>
        public Bitmap Frame(int index)
        {
            if (_frames.Count == 0) return null;
            int i = ((index % _frames.Count) + _frames.Count) % _frames.Count;
            // GDI+ 要求 new Bitmap(Stream) 在位图存活期间保持流打开；拷成独立内存位图再关流。
            using (MemoryStream stream = new MemoryStream(_frames[i]))
            using (Bitmap tmp = new Bitmap(stream))
            {
                if ((long)tmp.Width * tmp.Height > 33_554_432)
                    throw new IOException("background image is too large");
                return new Bitmap(tmp);
            }
        }

        public static Backdrop Load(Dictionary<string, object> theme, int width, int height, int fps,
            bool allowDownload = true, CancellationToken cancellation = default)
        {
            Dictionary<string, object> bg = J.Get(theme, "background");
            string path = J.Str(bg, "path");
            var backdrop = new Backdrop();
            if (path.Length == 0 || !File.Exists(path)) return backdrop;
            cancellation.ThrowIfCancellationRequested();

            string extension = Path.GetExtension(path).ToLowerInvariant();
            bool video = J.Str(bg, "type").Equals("MP4", StringComparison.OrdinalIgnoreCase)
                || extension is ".mp4" or ".mov" or ".m4v" or ".avi" or ".gif";
            if (!video)
            {
                if (new FileInfo(path).Length <= MaxCacheBytes)
                    backdrop._frames.Add(File.ReadAllBytes(path));
                return backdrop;
            }

            string ffmpeg = FfmpegTool.Resolve(allowDownload);
            if (ffmpeg == null || (long)width * height > 8_388_608) return backdrop;
            cancellation.ThrowIfCancellationRequested();
            string dir = Path.Combine(Path.GetTempPath(), "aigo-bg-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                fps = Math.Clamp(fps, 1, 24);
                int count = Math.Min(fps * 30, 360);
                string output = Path.Combine(dir, "frames.mjpg");
                var start = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, CreateNoWindow = true };
                foreach (string arg in new[] { "-nostdin", "-y", "-loglevel", "error", "-threads", "2", "-i", path,
                    "-vf", FormattableString.Invariant($"fps={fps},scale={width}:{height}:force_original_aspect_ratio=increase,crop={width}:{height}"),
                    "-frames:v", FormattableString.Invariant($"{count}"), "-q:v", "5", "-threads", "2",
                    "-c:v", "mjpeg", "-f", "image2pipe", "-fs", FormattableString.Invariant($"{MaxCacheBytes}"), output })
                    start.ArgumentList.Add(arg);
                using Process process = Process.Start(start);
                if (process == null) return backdrop;
                using var stop = cancellation.Register(() => StopDecode(process));
                if (!process.WaitForExit(30_000))
                {
                    StopDecode(process);
                    process.WaitForExit(1000);
                    return backdrop;
                }
                cancellation.ThrowIfCancellationRequested();
                if (process.ExitCode != 0 || !File.Exists(output)) return backdrop;

                using FileStream frames = File.OpenRead(output);
                byte[] data = new byte[Math.Min(frames.Length, MaxCacheBytes)];
                frames.ReadExactly(data);
                backdrop._frames = SplitJpegFrames(data, cancellation);
                return backdrop;
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        internal static List<byte[]> SplitJpegFrames(ReadOnlySpan<byte> data, CancellationToken cancellation = default)
        {
            var frames = new List<byte[]>();
            while (data.Length >= 4 && data[0] == 0xff && data[1] == 0xd8)
            {
                cancellation.ThrowIfCancellationRequested();
                // The local MJPEG encoder emits standalone images with no embedded thumbnails.
                int end = data.Slice(2).IndexOf(new byte[] { 0xff, 0xd9 });
                if (end < 0) break;
                int length = end + 4;
                frames.Add(data[..length].ToArray());
                data = data[length..];
            }
            return frames;
        }

        private static void StopDecode(Process process)
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }

        /// <summary>查找本地 ffmpeg.exe，缺失时自动联网下载到托管工具目录（不依赖官方 AIGO）。</summary>
        public static string Ffmpeg()
        {
            return FfmpegTool.Resolve(true);
        }

        public void Dispose() { _frames = new(); }
    }

}

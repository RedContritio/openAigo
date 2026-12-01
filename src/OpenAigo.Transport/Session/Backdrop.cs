// 背景视频的预解码缓存。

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
    /// <summary>
    /// 主题的背景层，做成一小段循环帧，用来垫在 OSD 层下面推给实时通道。
    /// </summary>
    /// <remarks>
    /// PNG/JPG 背景就是单帧。视频背景在启动时用官方客户端自带的那份 ffmpeg 解一次：
    /// 这块面板的实时通道上限本来就只有几帧每秒，预解出来的循环跟现场解码分不出来，
    /// 而每帧的开销是零。
    /// </remarks>
    public sealed class Backdrop : IDisposable
    {
        private readonly List<byte[]> _frames = new List<byte[]>();
        private readonly bool _verbose;

        public Backdrop(bool verbose) { _verbose = verbose; }
        public int Count { get { return _frames.Count; } }

        /// <summary>解出第 `index` 帧（按循环取模）；位图归调用方释放。</summary>
        public Bitmap Frame(int index)
        {
            if (_frames.Count == 0) return null;
            int i = ((index % _frames.Count) + _frames.Count) % _frames.Count;
            // GDI+ 要求 new Bitmap(Stream) 在位图存活期间保持流打开；拷成独立内存位图再关流。
            using (MemoryStream stream = new MemoryStream(_frames[i]))
            using (Bitmap tmp = new Bitmap(stream))
                return new Bitmap(tmp);
        }

        /// <summary>
        /// 读 `theme.background`：图片文件原样收下，视频按 `fps` 解出十秒的帧。主题没有背景
        /// 或者素材文件不在时，返回一个空背景（黑）。
        /// </summary>
        public static Backdrop Load(Dictionary<string, object> theme, int width, int height, int fps)
        {
            Dictionary<string, object> bg = J.Obj(J.Get(theme, "background"));
            string path = J.Str(bg, "path");
            string type = J.Str(bg, "type").ToUpperInvariant();
            Backdrop b = new Backdrop(true);
            if (path.Length == 0 || !File.Exists(path))
            {
                Console.WriteLine("backdrop: none (" + (path.Length == 0 ? "theme has no background" : "missing " + path) + ")");
                return b;
            }

            bool video = type == "MP4"
                || path.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith(".mov", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith(".m4v", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith(".avi", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith(".gif", StringComparison.OrdinalIgnoreCase);
            if (!video)
            {
                b._frames.Add(File.ReadAllBytes(path));
                Console.WriteLine("backdrop: " + Path.GetFileName(path) + " (1 frame)");
                return b;
            }

            string ffmpeg = Ffmpeg();
            if (ffmpeg == null)
            {
                Console.WriteLine("backdrop: video background but no ffmpeg; frames arrive on black");
                return b;
            }

            // 上限 60 秒防止超长视频撑爆内存，同时保留常见 15–30s 动态壁纸完整循环；
            // 保持宽高比裁切铺满，不拉伸变形。
            int count = Math.Max(1, fps * 60);
            string dir = Path.Combine(Path.GetTempPath(), "aigo-bg-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(ffmpeg);
                psi.ArgumentList.Add("-y");
                psi.ArgumentList.Add("-loglevel");
                psi.ArgumentList.Add("error");
                psi.ArgumentList.Add("-i");
                psi.ArgumentList.Add(path);
                psi.ArgumentList.Add("-vf");
                psi.ArgumentList.Add("fps=" + fps + ",scale=" + width + ":" + height
                    + ":force_original_aspect_ratio=increase,crop=" + width + ":" + height);
                psi.ArgumentList.Add("-frames:v");
                psi.ArgumentList.Add(count.ToString(CultureInfo.InvariantCulture));
                psi.ArgumentList.Add(Path.Combine(dir, "f%04d.jpg"));
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                using (Process p = Process.Start(psi))
                    if (p != null && !p.WaitForExit(60000)) { try { p.Kill(); } catch (Exception) { } }
                string[] files = Directory.GetFiles(dir, "f*.jpg");
                Array.Sort(files, StringComparer.Ordinal);
                foreach (string f in files) b._frames.Add(File.ReadAllBytes(f));
            }
            catch (Exception e)
            {
                Console.WriteLine("backdrop: decode failed: " + e.Message);
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch (Exception) { }
            }
            Console.WriteLine("backdrop: " + Path.GetFileName(path) + " (" + b._frames.Count + " frames @ " + fps + " fps)");
            return b;
        }

        /// <summary>查找本地 ffmpeg.exe，缺失时自动联网下载到托管工具目录（不依赖官方 AIGO）。</summary>
        public static string Ffmpeg()
        {
            return FfmpegTool.Resolve(true);
        }

        public void Dispose() { _frames.Clear(); }
    }

}

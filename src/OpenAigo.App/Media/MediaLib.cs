// 客户端的背景素材库。
//
// `store.json` 把所有上传过的背景和视频存在一张表里（`waterBlockScreenCustomMedia`），
// 每个主题用绝对路径指向其中一个文件。所以选背景就是把一个路径写进 `theme.background`，
// 上传新素材就是把文件复制到一个稳定的地方、再往这张表里补一行。
//
// 视频在 JSON 里没有帧，所以预览用第一帧：拿官方客户端自带的 ffmpeg 抽一次，
// 按 路径+大小+时间戳 做键缓存到 %TEMP%。

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media.Imaging;
using OpenAigo.Hardware;
using OpenAigo.Render;
using OpenAigo.Transport;

using OpenAigo.Core;
namespace OpenAigo.App
{
    /// <summary>背景库里的一行，摊平成可直接绑定的字段。</summary>
    public sealed class MediaEntry
    {
        public Dictionary<string, object> Node;
        public string Name;
        public string Type;
        public string Path;
        public string Dpi;
        public string Ratio;

        /// <summary>这一行指向的文件还在不在。</summary>
        public bool Exists { get { return Path.Length > 0 && File.Exists(Path); } }

        public override string ToString() { return Name; }
    }

    public static class MediaLib
    {
        public const string StoreKey = "waterBlockScreenCustomMedia";

        /// <summary>查找本地 ffmpeg.exe，缺失时自动联网下载到 %APPDATA%\aigo\tools\ffmpeg.exe（不依赖官方 AIGO）。</summary>
        public static string Ffmpeg()
        {
            return FfmpegTool.Resolve(true);
        }

        public static List<object> Rows(Dictionary<string, object> store)
        {
            if (store == null) return new List<object>();
            List<object> rows = J.GetArr(store, StoreKey);
            if (rows == null)
            {
                rows = new List<object>();
                store[StoreKey] = rows;
            }
            return rows;
        }

        public static List<MediaEntry> Entries(Dictionary<string, object> store, string filterDpi = null)
        {
            List<MediaEntry> list = new List<MediaEntry>();
            string wantDpi = string.IsNullOrEmpty(filterDpi) ? null : filterDpi.Trim();
            foreach (object o in Rows(store))
            {
                Dictionary<string, object> d = J.Obj(o);
                if (d == null) continue;
                MediaEntry e = new MediaEntry();
                e.Node = d;
                e.Name = J.Str(d, "name");
                if (e.Name.Length == 0) e.Name = System.IO.Path.GetFileName(J.Str(d, "path"));
                e.Type = J.Str(d, "type");
                if (e.Type.Length == 0) e.Type = KindOf(J.Str(d, "path"));
                e.Path = J.Str(d, "path");
                e.Dpi = J.Str(d, "dpi");
                e.Ratio = J.Str(d, "ratio");
                if (wantDpi != null && !MatchesDpi(e, wantDpi)) continue;
                list.Add(e);
            }
            list.Sort(delegate(MediaEntry a, MediaEntry b)
            {
                return string.Compare(b.Name, a.Name, StringComparison.OrdinalIgnoreCase);
            });
            return list;
        }

        private static bool MatchesDpi(MediaEntry e, string wantDpi)
        {
            if (string.IsNullOrEmpty(wantDpi)) return true;
            if (!string.IsNullOrEmpty(e.Dpi))
                return string.Equals(e.Dpi.Trim(), wantDpi, StringComparison.OrdinalIgnoreCase);
            if (!string.IsNullOrEmpty(e.Path))
            {
                if (e.Path.IndexOf(wantDpi, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
                // 若路径里显式包含其他分辨率目录（如 480X480），则拒绝跨分辨率混入当前屏素材库。
                if (System.Text.RegularExpressions.Regex.IsMatch(e.Path, @"(?:^|[\\/])\d{3,4}[xX]\d{3,4}(?:[\\/]|$)"))
                    return false;
            }
            return true;
        }

        /// <summary>设备按视频解码的容器给 "MP4"，其余给图片类型。</summary>
        public static string KindOf(string path)
        {
            string ext = System.IO.Path.GetExtension(path == null ? "" : path).ToLowerInvariant();
            // 官方上传器把 .mp4/.gif/.avi 都归到视频那一支，交给设备解码器处理，这里照办。
            if (ext == ".mp4" || ext == ".mov" || ext == ".m4v" || ext == ".avi" || ext == ".gif")
                return "MP4";
            if (ext == ".jpg" || ext == ".jpeg") return "JPG";
            if (ext == ".png") return "PNG";
            return "PNG";
        }

        public static bool IsVideo(string path) { return KindOf(path) == "MP4"; }

        /// <summary>
        /// 库文件的预览位图，按上限缩放。视频给第一帧；读不出来的给 null，让调用方自己兜底。
        /// </summary>
        public static BitmapSource Preview(string path, int maxWidth)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
            try
            {
                string image = IsVideo(path) ? FirstFrame(path) : path;
                if (image == null) return null;
                BitmapImage bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(image, UriKind.Absolute);
                if (maxWidth > 0) bmp.DecodePixelWidth = maxWidth;
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static readonly object FrameExtractGate = new object();
        private static readonly Dictionary<string, object> FrameExtractLocks =
            new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

        private static object LockForFrame(string outFile)
        {
            lock (FrameExtractGate)
            {
                object gate;
                if (!FrameExtractLocks.TryGetValue(outFile, out gate))
                {
                    if (FrameExtractLocks.Count > 256) FrameExtractLocks.Clear();
                    gate = new object();
                    FrameExtractLocks[outFile] = gate;
                }
                return gate;
            }
        }

        private static void PruneFrameCacheIfNeeded(string dir)
        {
            try
            {
                DirectoryInfo di = new DirectoryInfo(dir);
                FileInfo[] files = di.GetFiles("*.png");
                if (files.Length <= 150) return;
                Array.Sort(files, delegate(FileInfo a, FileInfo b) { return a.LastWriteTimeUtc.CompareTo(b.LastWriteTimeUtc); });
                int drop = files.Length - 100;
                for (int i = 0; i < drop; i++)
                {
                    try { files[i].Delete(); } catch (Exception) { }
                }
            }
            catch (Exception) { }
        }

        /// <summary>视频的代表帧，按（路径、大小、修改时间）缓存；同键串行抽帧并走临时文件原子落盘，杜绝并发覆盖与 0 字节投毒。</summary>
        public static string FirstFrame(string path)
        {
            string ffmpeg = Ffmpeg();
            if (ffmpeg == null) return null;
            FileInfo info = new FileInfo(path);
            if (!info.Exists) return null;
            string key = path + "|" + info.Length.ToString() + "|"
                + info.LastWriteTimeUtc.Ticks.ToString();
            string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "openAigo-frames");
            Directory.CreateDirectory(dir);
            string outFile = System.IO.Path.Combine(dir, Hash(key) + ".png");

            lock (LockForFrame(outFile))
            {
                if (File.Exists(outFile))
                {
                    try
                    {
                        if (new FileInfo(outFile).Length > 0) return outFile;
                        File.Delete(outFile);
                    }
                    catch (Exception) { }
                }

                string tmpFile = outFile + "." + Guid.NewGuid().ToString("N") + ".tmp.png";
                try
                {
                    // 取第一秒而不是第零帧：随附的几段循环是从黑场淡入的，黑缩略图什么也说明不了。
                    bool ok = Extract(ffmpeg, path, "1", tmpFile) || Extract(ffmpeg, path, "0", tmpFile);
                    if (!ok || !File.Exists(tmpFile) || new FileInfo(tmpFile).Length <= 0)
                    {
                        try { if (File.Exists(tmpFile)) File.Delete(tmpFile); } catch (Exception) { }
                        return null;
                    }
                    File.Move(tmpFile, outFile, true);
                    PruneFrameCacheIfNeeded(dir);
                    return outFile;
                }
                catch (Exception)
                {
                    try { if (File.Exists(tmpFile)) File.Delete(tmpFile); } catch (Exception) { }
                    return null;
                }
            }
        }

        private static bool Extract(string ffmpeg, string video, string seek, string outFile)
        {
            // 故意不重定向 stdout：多一条要养活的子进程管道就多一个会坏的地方，而退出码加上
            // 输出文件本身已经说明抽帧成没成。
            ProcessStartInfo psi = new ProcessStartInfo(ffmpeg);
            psi.ArgumentList.Add("-y");
            psi.ArgumentList.Add("-loglevel");
            psi.ArgumentList.Add("error");
            psi.ArgumentList.Add("-ss");
            psi.ArgumentList.Add(seek);
            psi.ArgumentList.Add("-i");
            psi.ArgumentList.Add(video);
            psi.ArgumentList.Add("-frames:v");
            psi.ArgumentList.Add("1");
            psi.ArgumentList.Add(outFile);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            try
            {
                using (Process p = Process.Start(psi))
                {
                    if (p == null) return false;
                    if (!p.WaitForExit(20000))
                    {
                        try { p.Kill(); } catch (Exception) { }
                        return false;
                    }
                    return p.ExitCode == 0 && File.Exists(outFile);
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static string Hash(string s)
        {
            using (SHA1 sha = SHA1.Create())
            {
                byte[] raw = sha.ComputeHash(Encoding.UTF8.GetBytes(s));
                StringBuilder sb = new StringBuilder(raw.Length * 2);
                foreach (byte b in raw) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }

        /// <summary>
        /// 把一个选中的文件复制进客户端自己的素材目录，并返回它在库里的那一行。文件落在
        /// %APPDATA%\aigo\media\media\&lt;dpi&gt; 下，不放进安装目录——那里可能就在 Program Files 里。
        /// </summary>
        public static MediaEntry Import(Dictionary<string, object> store, string file,
                                        string dpi, string ratio, out string error, string mediaRoot = null)
        {
            error = null;
            string kind = KindOf(file);
            // 设备自己解容器；ffmpeg 只是用来画编辑器缩略图的，所以缺了也只算警告，不能拦。
            if (!File.Exists(file)) { error = Lang.T("theme.importErrorMsg") + "：" + file; return null; }
            try
            {
                string normDpi = SanitizeDpiToken(dpi);
                string normRatio = string.IsNullOrEmpty(ratio) ? "320:77" : ratio.Trim();
                mediaRoot ??= System.IO.Path.Combine(AppDataRoot(), "media");
                string dir = System.IO.Path.GetFullPath(System.IO.Path.Combine(mediaRoot, normDpi));
                if (!IsInsideDirectory(dir, mediaRoot))
                {
                    normDpi = "1920X462";
                    dir = System.IO.Path.Combine(mediaRoot, normDpi);
                }
                Directory.CreateDirectory(dir);

                // 按内容寻址：同样的字节在同一分辨率下永远落到同一个文件，素材重复导入不会变。
                string hash;
                using (FileStream fs = File.OpenRead(file))
                using (System.Security.Cryptography.SHA1 sha = System.Security.Cryptography.SHA1.Create())
                    hash = BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();

                string name = hash + System.IO.Path.GetExtension(file).ToLowerInvariant();
                string target = System.IO.Path.Combine(dir, name);
                if (!File.Exists(target)) File.Copy(file, target, true);

                Dictionary<string, object> row = new Dictionary<string, object>();
                row["type"] = kind;
                row["path"] = target;
                row["name"] = name;
                row["hash"] = hash;
                row["ratio"] = normRatio;
                row["dpi"] = normDpi;
                // 按 (hash, dpi) 复合键去重：不同屏幕分辨率保留独立条目；若旧条目指向的文件已丢失则自动修复路径。
                Dictionary<string, object> existingNode = null;
                foreach (object existing in Rows(store))
                {
                    Dictionary<string, object> prior = J.Obj(existing);
                    if (prior == null || J.Str(prior, "hash") != hash) continue;
                    string priorDpi = J.Str(prior, "dpi");
                    if (string.Equals(priorDpi, normDpi, StringComparison.OrdinalIgnoreCase))
                    {
                        existingNode = prior;
                        break;
                    }
                }
                if (existingNode != null)
                {
                    string priorPath = J.Str(existingNode, "path");
                    if (string.IsNullOrEmpty(priorPath) || !File.Exists(priorPath))
                    {
                        if (!File.Exists(target)) File.Copy(file, target, true);
                        existingNode["path"] = target;
                        existingNode["name"] = name;
                    }
                    row = existingNode;
                }
                else
                {
                    Rows(store).Add(row);
                }
                Log.Info("media", "import " + J.Str(row, "name") + " (" + J.Str(row, "type") + ", " + hash.Substring(0, 12) + ")");

                MediaEntry e = new MediaEntry();
                e.Node = row;
                e.Name = J.Str(row, "name");
                e.Type = J.Str(row, "type");
                e.Path = J.Str(row, "path");
                e.Dpi = J.Str(row, "dpi");
                e.Ratio = J.Str(row, "ratio");
                return e;
            }
            catch (Exception e2)
            {
                error = e2.Message;
                return null;
            }
        }

        private static string SanitizeDpiToken(string dpi)
        {
            if (string.IsNullOrWhiteSpace(dpi)) return "1920X462";
            StringBuilder sb = new StringBuilder(dpi.Length);
            foreach (char c in dpi.Trim())
            {
                if ((c >= '0' && c <= '9') || c == 'X' || c == 'x' || c == '_' || c == '-')
                    sb.Append(c);
            }
            return sb.Length > 0 ? sb.ToString() : "1920X462";
        }

        /// <summary>本客户端独立的配置与素材目录（%APPDATA%\openAigo），与官方 %APPDATA%\aigo 完全隔离。</summary>
        public static string AppDataRoot()
        {
            return System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "openAigo");
        }

        /// <summary>官方 AIGO 客户端的历史数据目录（%APPDATA%\aigo），仅用于安装/迁移时只读导入。</summary>
        public static string OfficialAppDataRoot()
        {
            return System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "aigo");
        }

        /// <summary>校验路径是否位于托管素材目录（%APPDATA%\openAigo\media\）内，防止提权删除目录外文件。</summary>
        public static bool IsInsideMediaRoot(string path)
        {
            return IsInsideDirectory(path, System.IO.Path.Combine(AppDataRoot(), "media"));
        }

        /// <summary>规范化路径后判断 <paramref name="path"/> 是否严格落在 <paramref name="rootDir"/> 下。</summary>
        public static bool IsInsideDirectory(string path, string rootDir)
        {
            if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(rootDir)) return false;
            try
            {
                string fullPath = System.IO.Path.GetFullPath(path);
                string fullRoot = System.IO.Path.GetFullPath(rootDir)
                    .TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar)
                    + System.IO.Path.DirectorySeparatorChar;
                return fullPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// 有多少个主题引用了这份素材。
        ///
        /// 两边都有哈希时按内容比，所以同一张图即使换了绝对路径引用，也照样算“在用”。
        /// </summary>
        public static int Users(Dictionary<string, object> store, string path)
        {
            if (store == null || string.IsNullOrEmpty(path)) return 0;
            string hash = HashOf(path);
            int count = 0;
            List<object> themes = J.GetArr(store, "customizationTheme");
            if (themes != null)
            {
                foreach (object o in themes)
                {
                    Dictionary<string, object> theme = J.Obj(o);
                    if (theme == null) continue;
                    string used = J.Str(J.Get(theme, "background"), "path");
                    if (used.Length == 0) continue;
                    if (string.Equals(used, path, StringComparison.OrdinalIgnoreCase)) { count++; continue; }
                    if (hash.Length > 0 && HashOf(used) == hash) count++;
                }
            }
            Dictionary<string, object> devs = J.Get(store, "devicesInfo");
            if (devs != null)
            {
                foreach (object dv in devs.Values)
                {
                    Dictionary<string, object> dev = J.Obj(dv);
                    if (dev == null) continue;
                    string bg = J.Str(dev, "currentThemeBg");
                    if (bg.Length == 0) continue;
                    if (string.Equals(bg, path, StringComparison.OrdinalIgnoreCase)
                        || (hash.Length > 0 && HashOf(bg) == hash))
                        count++;
                }
            }
            return count;
        }

        private static readonly object HashCacheLock = new object();
        private static readonly Dictionary<string, (long Length, long MtimeTicks, string Hash)> HashCache =
            new Dictionary<string, (long, long, string)>(StringComparer.OrdinalIgnoreCase);

        /// <summary>文件字节的 SHA-1，小写十六进制（按路径+长度+修改时间缓存，避免重复读大视频）。</summary>
        public static string HashOf(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return "";
            try
            {
                string full = System.IO.Path.GetFullPath(path);
                FileInfo fi = new FileInfo(full);
                long len = fi.Length;
                long ticks = fi.LastWriteTimeUtc.Ticks;
                lock (HashCacheLock)
                {
                    if (HashCache.TryGetValue(full, out var cached) && cached.Length == len && cached.MtimeTicks == ticks)
                        return cached.Hash;
                }
                string h;
                using (FileStream fs = File.OpenRead(full))
                using (System.Security.Cryptography.SHA1 sha = System.Security.Cryptography.SHA1.Create())
                    h = BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
                lock (HashCacheLock)
                {
                    if (HashCache.Count > 512) HashCache.Clear();
                    HashCache[full] = (len, ticks, h);
                }
                return h;
            }
            catch (Exception)
            {
                return "";
            }
        }
    }
}

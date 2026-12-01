// FfmpegTool —— 独立的 ffmpeg.exe 查找与按需自动下载器。
// 不依赖官方 AIGO 安装目录：优先用本地缓存或系统 PATH，缺失时自动拉取精简静态版并解压出单个 ffmpeg.exe。

using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;

namespace OpenAigo.Core
{
    public static class FfmpegTool
    {
        private static readonly object Gate = new object();
        private static readonly string[] DownloadUrls = new string[]
        {
            "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip",
            "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-gpl.zip"
        };

        private static string _cachedPath;
        private static DateTime _lastDownloadFailUtc = DateTime.MinValue;

        /// <summary>可选状态通知钩子（如写日志或弹出提示）。</summary>
        public static Action<string, string> Logger;

        /// <summary>本客户端托管的 ffmpeg.exe 存放路径（%APPDATA%\openAigo\tools\ffmpeg.exe）。</summary>
        public static string ManagedPath
        {
            get
            {
                string root = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "openAigo", "tools");
                return Path.Combine(root, "ffmpeg.exe");
            }
        }

        /// <summary>
        /// 返回可用的 ffmpeg.exe 路径：
        /// 1) 托管目录 %APPDATA%\openAigo\tools\ffmpeg.exe
        /// 2) 程序同级目录 ffmpeg.exe
        /// 3) 系统 PATH
        /// 4) 若 <paramref name="allowDownload"/> 为真，自动联网下载并解压单文件 ffmpeg.exe。
        /// </summary>
        public static string Resolve(bool allowDownload = true)
        {
            lock (Gate)
            {
                if (!string.IsNullOrEmpty(_cachedPath) && File.Exists(_cachedPath))
                    return _cachedPath;

                string local = FindLocal();
                if (local != null)
                {
                    _cachedPath = local;
                    return local;
                }

                if (!allowDownload) return null;

                // 下载失败后冷却 60 秒，避免离线环境下每次抽帧都反复阻塞重试。
                if ((DateTime.UtcNow - _lastDownloadFailUtc).TotalSeconds < 60)
                    return null;

                string downloaded = DownloadTo(ManagedPath);
                if (downloaded != null)
                {
                    _cachedPath = downloaded;
                    return downloaded;
                }

                _lastDownloadFailUtc = DateTime.UtcNow;
                return null;
            }
        }

        private static string FindLocal()
        {
            string managed = ManagedPath;
            if (File.Exists(managed)) return managed;

            string alongside = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ffmpeg.exe");
            if (File.Exists(alongside)) return alongside;

            string toolsAlongside = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "tools", "ffmpeg.exe");
            if (File.Exists(toolsAlongside)) return toolsAlongside;

            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("where.exe", "ffmpeg");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                using (Process p = Process.Start(psi))
                {
                    if (p != null)
                    {
                        var outTask = p.StandardOutput.ReadToEndAsync();
                        if (!p.WaitForExit(5000))
                        {
                            try { p.Kill(); } catch (Exception) { }
                            return null;
                        }
                        string text = "";
                        try { if (outTask.Wait(500)) text = outTask.Result ?? ""; } catch (Exception) { }
                        foreach (string line in text.Split('\n'))
                        {
                            string f = line.Trim();
                            if (f.Length > 0 && File.Exists(f)) return f;
                        }
                    }
                }
            }
            catch (Exception) { }
            return null;
        }

        private static string DownloadTo(string destExe)
        {
            string dir = Path.GetDirectoryName(destExe);
            if (string.IsNullOrEmpty(dir)) return null;
            try { Directory.CreateDirectory(dir); }
            catch (Exception ex)
            {
                Emit("warn", "无法创建 ffmpeg 工具目录: " + ex.Message);
                return null;
            }

            string zipPart = Path.Combine(dir, "ffmpeg-" + Guid.NewGuid().ToString("N") + ".zip.part");
            try
            {
                using (HttpClient http = new HttpClient())
                {
                    http.Timeout = System.Threading.Timeout.InfiniteTimeSpan;
                    http.DefaultRequestHeaders.UserAgent.ParseAdd("openAigo/1.0");
                    const long MaxDownloadBytes = 256L * 1024 * 1024;

                    foreach (string url in DownloadUrls)
                    {
                        try
                        {
                            Emit("info", "本机未找到 ffmpeg，正在自动下载: " + url);
                            using (System.Threading.CancellationTokenSource cts =
                                new System.Threading.CancellationTokenSource(TimeSpan.FromMinutes(3)))
                            using (HttpResponseMessage resp = http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token).GetAwaiter().GetResult())
                            {
                                if (!resp.IsSuccessStatusCode)
                                {
                                    Emit("warn", "ffmpeg 下载返回状态码 " + (int)resp.StatusCode + ": " + url);
                                    continue;
                                }
                                if (resp.Content.Headers.ContentLength.HasValue
                                    && resp.Content.Headers.ContentLength.Value > MaxDownloadBytes)
                                {
                                    Emit("warn", "ffmpeg 下载包体过大，已拒绝: " + url);
                                    continue;
                                }
                                using (Stream src = resp.Content.ReadAsStreamAsync(cts.Token).GetAwaiter().GetResult())
                                using (FileStream dst = File.Create(zipPart))
                                {
                                    byte[] buf = new byte[65536];
                                    long total = 0;
                                    int n;
                                    while ((n = src.ReadAsync(buf, 0, buf.Length, cts.Token).GetAwaiter().GetResult()) > 0)
                                    {
                                        total += n;
                                        if (total > MaxDownloadBytes)
                                            throw new IOException("ffmpeg 下载超过 256MB 上限");
                                        dst.Write(buf, 0, n);
                                    }
                                }
                            }

                            if (ExtractFfmpegFromZip(zipPart, destExe))
                            {
                                Emit("info", "ffmpeg 自动下载并解压完成: " + destExe);
                                return destExe;
                            }
                            Emit("warn", "下载的压缩包中未包含有效的 ffmpeg.exe: " + url);
                        }
                        catch (Exception ex)
                        {
                            Emit("warn", "ffmpeg 下载失败 (" + url + "): " + ex.Message);
                        }
                        finally
                        {
                            try { if (File.Exists(zipPart)) File.Delete(zipPart); } catch (Exception) { }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Emit("warn", "ffmpeg 自动下载异常: " + ex.Message);
            }
            return null;
        }

        /// <summary>从 zip 压缩包中安全提取单个 ffmpeg.exe 并校验 PE 头，原子替换到目标路径。</summary>
        public static bool ExtractFfmpegFromZip(string zipPath, string destExePath)
        {
            if (string.IsNullOrEmpty(zipPath) || !File.Exists(zipPath) || string.IsNullOrEmpty(destExePath))
                return false;

            string dir = Path.GetDirectoryName(destExePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string tmpExe = destExePath + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                bool extracted = false;
                using (ZipArchive zip = ZipFile.OpenRead(zipPath))
                {
                    foreach (ZipArchiveEntry entry in zip.Entries)
                    {
                        if (!string.Equals(Path.GetFileName(entry.Name), "ffmpeg.exe", StringComparison.OrdinalIgnoreCase))
                            continue;
                        if (entry.Length < 2 || entry.Length > 256L * 1024 * 1024) continue;
                        using (Stream src = entry.Open())
                        using (FileStream dst = File.Create(tmpExe))
                        {
                            byte[] buf = new byte[65536];
                            long total = 0;
                            int n;
                            while ((n = src.Read(buf, 0, buf.Length)) > 0)
                            {
                                total += n;
                                if (total > 256L * 1024 * 1024)
                                    throw new IOException("ffmpeg.exe 解压超过 256MB 上限");
                                dst.Write(buf, 0, n);
                            }
                        }
                        extracted = true;
                        break;
                    }
                }

                if (!extracted || !IsPeExecutable(tmpExe))
                {
                    try { if (File.Exists(tmpExe)) File.Delete(tmpExe); } catch (Exception) { }
                    return false;
                }

                if (File.Exists(destExePath))
                    File.Replace(tmpExe, destExePath, null, true);
                else
                    File.Move(tmpExe, destExePath);
                return true;
            }
            catch (Exception)
            {
                try { if (File.Exists(tmpExe)) File.Delete(tmpExe); } catch (Exception) { }
                return false;
            }
        }

        private static bool IsPeExecutable(string path)
        {
            try
            {
                using (FileStream fs = File.OpenRead(path))
                {
                    if (fs.Length < 2) return false;
                    int b0 = fs.ReadByte();
                    int b1 = fs.ReadByte();
                    return b0 == 'M' && b1 == 'Z';
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static void Emit(string level, string msg)
        {
            Action<string, string> fn = Logger;
            if (fn != null)
            {
                try { fn(level, msg); } catch (Exception) { }
            }
            else if (level == "warn" || level == "error")
            {
                J.EmitWarn("ffmpeg: " + msg);
            }
        }
    }
}

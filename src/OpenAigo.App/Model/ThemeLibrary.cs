// ThemeLibrary —— 主题库纯数据操作（新建、克隆、导入、活跃主题记账、设备状态读取、命名与 ID 生成）。
// 与 WPF 窗口彻底解耦，便于离线单元测试与复用。

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using OpenAigo.Core;

namespace OpenAigo.App
{
    public static class ThemeLibrary
    {
        public static Dictionary<string, object> CreateBlank(List<object> themes, int screenW = 1920, int screenH = 462)
        {
            if (screenW <= 0) screenW = 1920;
            if (screenH <= 0) screenH = 462;
            int n = 1;
            while (NameTaken(themes, "新主题 " + n)) n++;

            Dictionary<string, object> bg = new Dictionary<string, object>
            {
                { "type", "PNG" },
                { "path", "" },
                { "pathData", "" }
            };
            Dictionary<string, object> osd = new Dictionary<string, object>
            {
                { "path", "" },
                { "pathData", "" },
                { "widget", new List<object>() }
            };
            Dictionary<string, object> t = new Dictionary<string, object>
            {
                { "id", NewId(themes) },
                { "name", "新主题 " + n },
                { "width", (double)screenW },
                { "height", (double)screenH },
                { "ratio", RatioFor(screenW, screenH) },
                { "background", bg },
                { "osd", osd }
            };
            themes.Add(t);
            return t;
        }

        public static string RatioFor(int w, int h)
        {
            if (w <= 0 || h <= 0) return "320:77";
            int g = Gcd(w, h);
            return (w / g).ToString(CultureInfo.InvariantCulture) + ":"
                + (h / g).ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// 按主题分辨率推导逻辑编辑画布大小（与官方 index-ed981a3e.js 一致：大屏取一半，小屏取 1:1），
        /// 不再把所有屏幕都硬编码成 960×231。
        /// </summary>
        public static void DefaultCanvasSize(Dictionary<string, object> theme, out double cw, out double ch)
        {
            double sw = theme == null ? 0 : J.Num(theme, "width", 0);
            double sh = theme == null ? 0 : J.Num(theme, "height", 0);
            if (sw <= 0 || sh <= 0) { sw = 1920; sh = 462; }
            if (sw > 500 || sh > 500) { cw = sw / 2.0; ch = sh / 2.0; }
            else { cw = sw; ch = sh; }
        }

        /// <summary>
        /// 计算主题编辑页预览框（.preview-box）的显示尺寸：在最大 960×260 区域内严格保持主题宽高比。
        /// 对 1920×462 正好得到 960×231；对 480×480 得到 260×260；对 1480×720 得到约 534×260。
        /// </summary>
        public static void PreviewBoxSize(double screenW, double screenH, out double pw, out double ph)
        {
            if (screenW <= 0 || screenH <= 0) { screenW = 1920; screenH = 462; }
            double baseW = (screenW > 500 || screenH > 500) ? screenW / 2.0 : screenW;
            double baseH = (screenW > 500 || screenH > 500) ? screenH / 2.0 : screenH;
            double scale = Math.Min(1.0, Math.Min(960.0 / baseW, 260.0 / baseH));
            pw = Math.Round(baseW * scale);
            ph = Math.Round(baseH * scale);
        }

        private static int Gcd(int a, int b)
        {
            while (b != 0) { int t = a % b; a = b; b = t; }
            return a > 0 ? a : 1;
        }

        /// <summary>
        /// 推断当前设备的屏幕分辨率（用于按屏幕型号过滤主题与素材，与官方 themeConfigList(sn) 一致）。
        /// 优先读 devicesInfo 里的屏幕宽高/dpi，其次从当前使用主题的尺寸推断，默认 1920×462。
        /// </summary>
        public static void ResolveScreenSize(Dictionary<string, object> store, string activeThemeId,
                                             out int width, out int height, string targetSn = null)
        {
            width = 0;
            height = 0;
            Dictionary<string, object> devices = J.Get(store, "devicesInfo");
            if (devices != null)
            {
                if (!string.IsNullOrEmpty(targetSn) && devices.ContainsKey(targetSn))
                {
                    Dictionary<string, object> preferred = J.Obj(devices[targetSn]);
                    if (preferred != null && TryReadDeviceDpi(preferred, out width, out height)) return;
                }
                foreach (KeyValuePair<string, object> kv in devices)
                {
                    if (kv.Key.StartsWith("VID", StringComparison.Ordinal)) continue;
                    Dictionary<string, object> dev = J.Obj(kv.Value);
                    if (dev == null) continue;
                    if (TryReadDeviceDpi(dev, out width, out height)) return;
                }
            }

            List<object> themes = J.GetArr(store, "customizationTheme");
            if (themes != null && !string.IsNullOrEmpty(activeThemeId))
            {
                foreach (object o in themes)
                {
                    Dictionary<string, object> t = J.Obj(o);
                    if (t == null || J.Str(t, "id") != activeThemeId) continue;
                    int tw = (int)Math.Round(J.Num(t, "width", 0));
                    int th = (int)Math.Round(J.Num(t, "height", 0));
                    if (tw > 0 && th > 0) { width = tw; height = th; return; }
                }
            }

            width = 1920;
            height = 462;
        }

        private static bool TryReadDeviceDpi(Dictionary<string, object> dev, out int width, out int height)
        {
            width = 0;
            height = 0;
            Dictionary<string, object> cfg = J.Get(dev, "deviceConfig");
            if (cfg != null)
            {
                int cw = (int)Math.Round(J.Num(cfg, "screenWidth", 0));
                int ch = (int)Math.Round(J.Num(cfg, "screenHeight", 0));
                if (cw > 0 && ch > 0) { width = cw; height = ch; return true; }
            }
            string dpi = J.Str(dev, "dpi");
            if (TryParseDpi(dpi, out width, out height)) return true;
            // 从当前背景路径里的分辨率目录（如 \1920X462\）兜底识别
            string bg = J.Str(dev, "currentThemeBg");
            if (bg.Length > 0)
            {
                string[] segs = bg.Split('\\', '/');
                foreach (string seg in segs)
                    if (TryParseDpi(seg, out width, out height)) return true;
            }
            return false;
        }

        public static bool TryParseDpi(string text, out int width, out int height)
        {
            width = 0;
            height = 0;
            if (string.IsNullOrEmpty(text)) return false;
            int sep = text.IndexOf('X');
            if (sep < 0) sep = text.IndexOf('x');
            if (sep <= 0 || sep >= text.Length - 1) return false;
            int w, h;
            if (!int.TryParse(text.Substring(0, sep), NumberStyles.Integer, CultureInfo.InvariantCulture, out w)) return false;
            if (!int.TryParse(text.Substring(sep + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out h)) return false;
            if (w <= 0 || h <= 0) return false;
            width = w;
            height = h;
            return true;
        }

        /// <summary>主题是否匹配当前设备屏幕分辨率。</summary>
        public static bool MatchesScreen(Dictionary<string, object> theme, int screenW, int screenH)
        {
            if (theme == null) return false;
            if (screenW <= 0 || screenH <= 0) return true;
            int w = (int)Math.Round(J.Num(theme, "width", 0));
            int h = (int)Math.Round(J.Num(theme, "height", 0));
            if (w <= 0 || h <= 0) return true;
            return w == screenW && h == screenH;
        }

        /// <summary>返回匹配当前屏幕分辨率的主题在 customizationTheme 中的索引列表。</summary>
        public static List<int> VisibleIndices(List<object> themes, int screenW, int screenH)
        {
            List<int> result = new List<int>();
            if (themes == null) return result;
            for (int i = 0; i < themes.Count; i++)
            {
                Dictionary<string, object> t = J.Obj(themes[i]);
                if (t != null && MatchesScreen(t, screenW, screenH)) result.Add(i);
            }
            if (result.Count == 0)
            {
                for (int i = 0; i < themes.Count; i++)
                    if (J.Obj(themes[i]) != null) result.Add(i);
            }
            return result;
        }

        /// <summary>返回匹配当前屏分辨率的近期使用主题（最多 5 条，对应官方 recentUsedThemeConfigList）。</summary>
        public static List<Dictionary<string, object>> RecentThemes(Dictionary<string, object> store,
                                                                    List<object> themes,
                                                                    int screenW, int screenH)
        {
            List<Dictionary<string, object>> list = new List<Dictionary<string, object>>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            List<object> recent = J.GetArr(store, "recentUsedTheme");
            if (recent != null)
            {
                foreach (object o in recent)
                {
                    Dictionary<string, object> row = J.Obj(o);
                    if (row == null) continue;
                    string id = J.Str(row, "id");
                    // 优先取 customizationTheme 里的最新副本，确保改名/改控件后同步
                    Dictionary<string, object> live = FindById(themes, id) ?? row;
                    if (!MatchesScreen(live, screenW, screenH)) continue;
                    if (id.Length > 0 && !seen.Add(id)) continue;
                    list.Add(live);
                    if (list.Count >= 5) break;
                }
            }
            if (list.Count == 0 && themes != null)
            {
                foreach (int idx in VisibleIndices(themes, screenW, screenH))
                {
                    Dictionary<string, object> t = J.Obj(themes[idx]);
                    if (t != null) list.Add(t);
                    if (list.Count >= 5) break;
                }
            }
            return list;
        }

        public static Dictionary<string, object> FindById(List<object> themes, string id)
        {
            if (themes == null || string.IsNullOrEmpty(id)) return null;
            foreach (object o in themes)
            {
                Dictionary<string, object> t = J.Obj(o);
                if (t != null && J.Str(t, "id") == id) return t;
            }
            return null;
        }

        /// <summary>主题显示名：与官方 a.name || a.id 一致，绝不留空白行。</summary>
        public static string DisplayName(Dictionary<string, object> theme, string fallback = "自定义主题")
        {
            if (theme == null) return fallback;
            string name = J.Str(theme, "name").Trim();
            if (name.Length > 0) return name;
            string id = J.Str(theme, "id").Trim();
            if (id.Length > 0) return id;
            return fallback;
        }

        private static void StripPresetFlags(Dictionary<string, object> theme)
        {
            if (theme == null) return;
            theme.Remove("preset");
            if (string.Equals(J.Str(theme, "source"), "preset", StringComparison.OrdinalIgnoreCase))
                theme.Remove("source");
        }

        public static Dictionary<string, object> Clone(Dictionary<string, object> source,
                                                       List<object> themes, string name)
        {
            if (source == null || themes == null) return null;
            Dictionary<string, object> copy = Json.Parse(JsonOut.Write(source)) as Dictionary<string, object>;
            if (copy == null) return null;
            StripPresetFlags(copy);
            copy["id"] = NewId(themes);
            copy["name"] = name;
            themes.Add(copy);
            return copy;
        }

        /// <summary>从单个主题或整份 store 对象导入主题，自动分配新 id 与唯一名称；返回导入条数。</summary>
        public static int ImportFromRoot(Dictionary<string, object> root, List<object> targetThemes)
        {
            if (root == null || targetThemes == null) return 0;
            List<object> incoming = new List<object>();
            List<object> many = J.GetArr(root, "customizationTheme");
            if (many != null) incoming.AddRange(many);
            else incoming.Add(root);

            int added = 0;
            foreach (object o in incoming)
            {
                Dictionary<string, object> t = J.Obj(o);
                if (t == null || J.Get(t, "osd") == null) continue;
                Dictionary<string, object> copy = Json.Parse(JsonOut.Write(t)) as Dictionary<string, object>;
                if (copy == null) continue;
                StripPresetFlags(copy);
                copy["id"] = NewId(targetThemes);
                if (!copy.ContainsKey("name") || J.Str(copy, "name").Length == 0)
                    copy["name"] = "导入主题 " + (added + 1);
                copy["name"] = UniqueName(targetThemes, J.Str(copy, "name"), "自定义主题");
                targetThemes.Add(copy);
                added++;
            }
            return added;
        }

        /// <summary>
        /// 按官方主题包格式导出为 .zip：先写临时文件再原子换入，避免写盘中途失败破坏已有备份包。
        /// </summary>
        public static void ExportZip(Dictionary<string, object> theme, string zipPath)
        {
            if (theme == null) throw new ArgumentNullException(nameof(theme));
            if (string.IsNullOrEmpty(zipPath)) throw new ArgumentNullException(nameof(zipPath));

            string bgPath = J.Str(J.Get(theme, "background"), "path");
            string tmpZip = zipPath + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                using (ZipArchive zip = ZipFile.Open(tmpZip, ZipArchiveMode.Create))
                {
                    ZipArchiveEntry jsonEntry = zip.CreateEntry("theme.json", CompressionLevel.Optimal);
                    using (StreamWriter sw = new StreamWriter(jsonEntry.Open(), new UTF8Encoding(false)))
                    {
                        sw.Write(JsonOut.Write(theme));
                    }

                    if (bgPath.Length > 0 && File.Exists(bgPath))
                    {
                        string bgName = Path.GetFileName(bgPath);
                        if (!string.IsNullOrEmpty(bgName))
                        {
                            ZipArchiveEntry mediaEntry = zip.CreateEntry(bgName, CompressionLevel.NoCompression);
                            using (Stream src = File.OpenRead(bgPath))
                            using (Stream dst = mediaEntry.Open())
                            {
                                src.CopyTo(dst);
                            }
                        }
                    }
                }
                if (File.Exists(zipPath))
                    File.Replace(tmpZip, zipPath, null, true);
                else
                    File.Move(tmpZip, zipPath);
            }
            catch
            {
                try { if (File.Exists(tmpZip)) File.Delete(tmpZip); } catch (Exception) { }
                throw;
            }
        }

        /// <summary>
        /// 从官方或本客户端导出的 .zip 主题包导入：读取其中的 .json 主题定义，
        /// 并将随包附带的背景素材自动导入素材库、回写 background.path。
        /// </summary>
        public static int ImportZip(string zipPath, Dictionary<string, object> store,
                                    List<object> targetThemes, out string error, string mediaRoot = null)
        {
            error = null;
            if (string.IsNullOrEmpty(zipPath) || !File.Exists(zipPath))
            {
                error = "主题包不存在";
                return 0;
            }

            const int MaxZipEntries = 64;
            const long MaxJsonBytes = 10L * 1024 * 1024;
            const long MaxSingleMediaBytes = 50L * 1024 * 1024;
            const long MaxTotalExtractBytes = 100L * 1024 * 1024;

            string tempDir = Path.Combine(Path.GetTempPath(), "openAigo-import-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                string jsonText = null;
                List<(string OrigName, string LocalPath)> extractedMedia = new List<(string, string)>();
                using (ZipArchive zip = ZipFile.OpenRead(zipPath))
                {
                    if (zip.Entries.Count > MaxZipEntries)
                    {
                        error = "主题包条目数过多（超过安全上限）";
                        return 0;
                    }
                    long totalRead = 0;
                    // 第一遍：先找并校验 JSON，防止畸形/炸弹压缩包先写满临时目录。
                    foreach (ZipArchiveEntry entry in zip.Entries)
                    {
                        if (string.IsNullOrEmpty(entry.Name)) continue;
                        string ext = Path.GetExtension(entry.Name).ToLowerInvariant();
                        if (ext == ".json" && jsonText == null)
                        {
                            using (Stream src = entry.Open())
                            using (MemoryStream ms = new MemoryStream())
                            {
                                CopyStreamBounded(src, ms, MaxJsonBytes, ref totalRead, MaxTotalExtractBytes);
                                jsonText = Encoding.UTF8.GetString(ms.ToArray());
                            }
                            break;
                        }
                    }

                    if (string.IsNullOrEmpty(jsonText))
                    {
                        error = "主题包中未找到 JSON 配置";
                        return 0;
                    }

                    // 第二遍：再安全解压媒体文件（带字节上限与序号前缀防止跨目录同名覆盖）。
                    int mediaIdx = 0;
                    foreach (ZipArchiveEntry entry in zip.Entries)
                    {
                        if (string.IsNullOrEmpty(entry.Name)) continue;
                        string ext = Path.GetExtension(entry.Name).ToLowerInvariant();
                        if (ext == ".mp4" || ext == ".avi" || ext == ".gif"
                            || ext == ".png" || ext == ".jpg" || ext == ".jpeg")
                        {
                            // 防 Zip Slip：只取纯文件名落到临时目录，并用索引避免同名覆盖。
                            string safeName = Path.GetFileName(entry.Name);
                            if (string.IsNullOrEmpty(safeName)) continue;
                            string dest = Path.Combine(tempDir, (mediaIdx++).ToString(CultureInfo.InvariantCulture) + "_" + safeName);
                            using (Stream src = entry.Open())
                            using (FileStream dst = File.Create(dest))
                                CopyStreamBounded(src, dst, MaxSingleMediaBytes, ref totalRead, MaxTotalExtractBytes);
                            extractedMedia.Add((safeName, dest));
                        }
                    }
                }

                Dictionary<string, object> root = Json.Parse(jsonText) as Dictionary<string, object>;
                if (root == null)
                {
                    error = "主题 JSON 解析失败";
                    return 0;
                }

                int before = targetThemes.Count;
                int added = ImportFromRoot(root, targetThemes);
                if (added <= 0) return 0;

                for (int i = before; i < targetThemes.Count; i++)
                {
                    Dictionary<string, object> t = J.Obj(targetThemes[i]);
                    if (t == null) continue;
                    Dictionary<string, object> bg = J.Get(t, "background");
                    if (bg == null) { bg = new Dictionary<string, object>(); t["background"] = bg; }
                    string rawPath = J.Str(bg, "path");
                    string wantName = string.IsNullOrEmpty(rawPath) ? "" : Path.GetFileName(rawPath);
                    string chosen = null;
                    if (extractedMedia.Count > 0 && store != null)
                    {
                        if (!string.IsNullOrEmpty(wantName))
                        {
                            foreach (var m in extractedMedia)
                                if (string.Equals(m.OrigName, wantName, StringComparison.OrdinalIgnoreCase))
                                { chosen = m.LocalPath; break; }
                        }
                        if (chosen == null && added == 1) chosen = extractedMedia[0].LocalPath;
                    }
                    if (chosen != null && store != null)
                    {
                        string dpi = ((int)Math.Round(J.Num(t, "width", 1920))).ToString(CultureInfo.InvariantCulture)
                            + "X" + ((int)Math.Round(J.Num(t, "height", 462))).ToString(CultureInfo.InvariantCulture);
                        string ratio = J.Str(t, "ratio", RatioFor((int)Math.Round(J.Num(t, "width", 1920)),
                            (int)Math.Round(J.Num(t, "height", 462))));
                        string mediaErr;
                        MediaEntry imported = MediaLib.Import(store, chosen, dpi, ratio, out mediaErr, mediaRoot);
                        if (imported != null)
                        {
                            bg["path"] = imported.Path;
                            bg["type"] = imported.Type;
                            bg["pathData"] = "";
                            continue;
                        }
                    }
                    // 压缩包未附带对应背景或导入失败时清空导出端残留的本机绝对路径，避免脏路径泄漏。
                    bg["path"] = "";
                    bg["pathData"] = "";
                }
                return added;
            }
            catch (Exception e)
            {
                error = e.Message;
                return 0;
            }
            finally
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch (Exception) { }
            }
        }

        private static void CopyStreamBounded(Stream src, Stream dst, long entryLimit, ref long totalRead, long totalLimit)
        {
            byte[] buf = new byte[65536];
            long entryRead = 0;
            int n;
            while ((n = src.Read(buf, 0, buf.Length)) > 0)
            {
                entryRead += n;
                totalRead += n;
                if (entryRead > entryLimit || totalRead > totalLimit)
                    throw new InvalidDataException("主题包解压体积超出安全限制");
                dst.Write(buf, 0, n);
            }
        }

        /// <summary>读取 store.devicesInfo 中目标设备（或首个非 VID 设备）的当前主题 ID 与是否圆屏标记。</summary>
        public static void ReadDeviceState(Dictionary<string, object> store,
                                           out string activeThemeId, out bool roundScreen, string targetSn = null)
        {
            activeThemeId = "";
            roundScreen = false;
            Dictionary<string, object> devices = J.Get(store, "devicesInfo");
            if (devices == null) return;
            Dictionary<string, object> targetDev = null;
            if (!string.IsNullOrEmpty(targetSn) && devices.ContainsKey(targetSn))
                targetDev = J.Obj(devices[targetSn]);
            if (targetDev == null)
            {
                foreach (KeyValuePair<string, object> kv in devices)
                {
                    if (kv.Key.StartsWith("VID", StringComparison.Ordinal)) continue;
                    targetDev = J.Obj(kv.Value);
                    if (targetDev != null) break;
                }
            }
            if (targetDev == null) return;
            Dictionary<string, object> cfg = J.Get(targetDev, "deviceConfig");
            if (cfg != null && J.Str(cfg, "screenStatus") == "round") roundScreen = true;
            string id = J.Str(targetDev, "currentThemeId");
            if (id.Length > 0) activeThemeId = id;
        }

        /// <summary>把指定主题记为目标设备（或首个非 VID 设备）当前使用主题并更新最多 5 条的 recentUsedTheme，返回其 id。</summary>
        public static string RecordActive(Dictionary<string, object> store, Dictionary<string, object> theme, string targetSn = null)
        {
            if (store == null || theme == null) return "";
            string id = J.Str(theme, "id");
            string bg = J.Str(J.Get(theme, "background"), "path");

            Dictionary<string, object> devices = J.Get(store, "devicesInfo");
            if (devices == null && !string.IsNullOrEmpty(targetSn))
            {
                devices = new Dictionary<string, object>();
                store["devicesInfo"] = devices;
            }
            if (devices != null)
            {
                Dictionary<string, object> targetDev = null;
                if (!string.IsNullOrEmpty(targetSn))
                {
                    targetDev = J.Get(devices, targetSn);
                    if (targetDev == null)
                    {
                        targetDev = new Dictionary<string, object>();
                        targetDev["dpi"] = J.Num(theme, "width", 1920).ToString("0") + "X"
                            + J.Num(theme, "height", 462).ToString("0");
                        devices[targetSn] = targetDev;
                    }
                }
                else
                {
                    foreach (KeyValuePair<string, object> kv in devices)
                    {
                        if (kv.Key.StartsWith("VID", StringComparison.Ordinal)) continue;
                        targetDev = J.Obj(kv.Value);
                        if (targetDev != null) break;
                    }
                }
                if (targetDev != null)
                {
                    targetDev["currentThemeId"] = id;
                    targetDev["currentThemeBg"] = bg;
                }
            }

            List<object> recent = J.GetArr(store, "recentUsedTheme");
            if (recent == null)
            {
                recent = new List<object>();
                store["recentUsedTheme"] = recent;
            }
            for (int i = recent.Count - 1; i >= 0; i--)
            {
                Dictionary<string, object> row = J.Obj(recent[i]);
                if (row != null && J.Str(row, "id") == id) recent.RemoveAt(i);
            }
            Dictionary<string, object> copy = Json.Parse(JsonOut.Write(theme)) as Dictionary<string, object>;
            recent.Insert(0, copy == null ? (object)theme : copy);
            while (recent.Count > 5) recent.RemoveAt(recent.Count - 1);
            return id;
        }

        public static bool IsPreset(Dictionary<string, object> theme)
        {
            if (theme == null) return false;
            string id = J.Str(theme, "id");
            return (id != null && id.StartsWith("10000000000", StringComparison.Ordinal))
                || J.Bool(theme, "preset")
                || J.Str(theme, "source") == "preset";
        }

        public static bool IsRecent(Dictionary<string, object> store, Dictionary<string, object> theme)
        {
            if (theme == null || store == null) return false;
            string id = J.Str(theme, "id");
            if (id.Length == 0) return false;
            List<object> recent = J.GetArr(store, "recentUsedTheme");
            if (recent == null) return false;
            foreach (object o in recent)
            {
                Dictionary<string, object> row = J.Obj(o);
                if (row != null && J.Str(row, "id") == id) return true;
            }
            return false;
        }

        public static bool NameTaken(List<object> themes, string name)
        {
            if (themes == null) return false;
            foreach (object o in themes)
            {
                Dictionary<string, object> t = o as Dictionary<string, object>;
                if (t != null && J.Str(t, "name") == name) return true;
            }
            return false;
        }

        public static string UniqueName(List<object> themes, string name, string fallback)
        {
            if (string.IsNullOrEmpty(name)) name = fallback;
            if (!NameTaken(themes, name)) return name;
            int n = 2;
            while (NameTaken(themes, name + " " + n)) n++;
            return name + " " + n;
        }

        public static string NewId(List<object> themes)
        {
            // 使用 13 位 Unix 毫秒时间戳（<= JS Number.MAX_SAFE_INTEGER），与官方 Date.now() 语义一致。
            long id = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            string text = id.ToString(CultureInfo.InvariantCulture);
            if (themes == null) return text;
            bool clash = true;
            while (clash)
            {
                clash = false;
                foreach (object o in themes)
                {
                    Dictionary<string, object> t = J.Obj(o);
                    if (t != null && J.Str(t, "id") == text) { clash = true; break; }
                }
                if (clash) text = (++id).ToString(CultureInfo.InvariantCulture);
            }
            return text;
        }
    }
}

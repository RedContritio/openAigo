// OfficialMigrator —— 从官方 AIGO 客户端数据目录（%APPDATA%\aigo）单向只读导入主题、背景素材与偏好设置
// 到 openAigo 独立数据目录（%APPDATA%\openAigo）。
//
// 关键保障：
//   1. 绝不修改或删除官方 %APPDATA%\aigo；
//   2. 目标 store.json 统一通过 StoreFile.Read / StoreFile.Write 读写：主文件损坏时自动从 .bak 恢复，
//      无法恢复时拒绝写入，绝不覆盖破坏已有备份；
//   3. 把所有仍存在于磁盘的背景图/视频按 SHA-1 内容寻址深拷贝进 <targetDataRoot>\media\<dpi>\，
//      并写入 MediaLib 实际使用的 waterBlockScreenCustomMedia 集合与重写 theme.background.path；
//   4. 剥离全部预设标记（preset / source=preset / 10000000000 前缀 ID）并记录 migratedFromId 保证重复导入幂等。

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using OpenAigo.Core;

namespace OpenAigo.App
{
    public sealed class MigrationResult
    {
        public bool Success;
        public string Error;
        public int ImportedThemes;
        public int SkippedThemes;
        public int CopiedMedia;
        public int MissingMedia;
    }

    public sealed class OfficialStorePreview
    {
        public int TotalCount;
        public int MatchingCount;
        public List<string> SampleNames = new List<string>();
        public bool HasMoreNames;
    }

    public static class OfficialMigrator
    {
        /// <summary>检测官方 %APPDATA%\aigo\store.json 是否存在且至少包含 1 个主题。</summary>
        public static bool HasOfficialStore(string officialDir = null)
        {
            OfficialStorePreview p = InspectOfficialStore(0, 0, officialDir);
            return p != null && p.TotalCount > 0;
        }

        /// <summary>读取官方主题库摘要（总数量、适配当前屏幕数量与代表主题名称），供引导弹窗直观展示。</summary>
        public static OfficialStorePreview InspectOfficialStore(int screenW, int screenH, string officialDir = null)
        {
            string srcRoot = string.IsNullOrWhiteSpace(officialDir) ? MediaLib.OfficialAppDataRoot() : officialDir;
            string srcStore = Path.Combine(srcRoot, "store.json");
            if (!File.Exists(srcStore)) return null;
            try
            {
                Dictionary<string, object> root =
                    Json.Parse(File.ReadAllText(srcStore, Encoding.UTF8)) as Dictionary<string, object>;
                List<object> themes = J.GetArr(root, "customizationTheme");
                if (themes == null || themes.Count == 0) return null;

                OfficialStorePreview preview = new OfficialStorePreview();
                preview.TotalCount = themes.Count;

                List<string> matchingNames = new List<string>();
                List<string> allNames = new List<string>();
                HashSet<string> seenMatch = new HashSet<string>(StringComparer.Ordinal);
                HashSet<string> seenAll = new HashSet<string>(StringComparer.Ordinal);

                foreach (object item in themes)
                {
                    Dictionary<string, object> t = J.Obj(item);
                    if (t == null) continue;
                    string name = J.Str(t, "name").Trim();
                    int w = (int)Math.Round(J.Num(t, "width"));
                    int h = (int)Math.Round(J.Num(t, "height"));
                    bool match = screenW > 0 && screenH > 0 && w == screenW && h == screenH;
                    if (match)
                    {
                        preview.MatchingCount++;
                        if (name.Length > 0 && seenMatch.Add(name)) matchingNames.Add(name);
                    }
                    if (name.Length > 0 && seenAll.Add(name)) allNames.Add(name);
                }

                List<string> sourceNames = matchingNames.Count > 0 ? matchingNames : allNames;
                const int MaxNames = 5;
                for (int i = 0; i < sourceNames.Count && i < MaxNames; i++)
                    preview.SampleNames.Add(sourceNames[i]);
                preview.HasMoreNames = sourceNames.Count > MaxNames;
                return preview;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// 从官方数据目录导入主题、背景素材、兼容偏好设置与托管 ffmpeg 到 openAigo 独立数据目录。
        /// 指定 <paramref name="targetStorePath"/> 时（例如 --store 自定义路径），将主题写入该指定 store 文件。
        /// </summary>
        public static MigrationResult ImportFromOfficial(
            string officialDir = null,
            string targetDataRoot = null,
            string targetStorePath = null)
        {
            MigrationResult res = new MigrationResult();
            string srcRoot = string.IsNullOrWhiteSpace(officialDir) ? MediaLib.OfficialAppDataRoot() : officialDir;
            string dstRoot = string.IsNullOrWhiteSpace(targetDataRoot) ? MediaLib.AppDataRoot() : targetDataRoot;
            string srcStorePath = Path.Combine(srcRoot, "store.json");
            string dstStorePath = string.IsNullOrWhiteSpace(targetStorePath)
                ? Path.Combine(dstRoot, "store.json")
                : targetStorePath;

            if (!File.Exists(srcStorePath))
            {
                res.Error = Lang.T("install.errOfficialNotFound");
                return res;
            }

            try
            {
                Dictionary<string, object> srcStore =
                    Json.Parse(File.ReadAllText(srcStorePath, Encoding.UTF8)) as Dictionary<string, object>;
                if (srcStore == null)
                {
                    res.Error = Lang.T("install.errOfficialInvalid");
                    return res;
                }

                // 通过 StoreFile.Read 读取目标 store：损坏时自动从 .bak 恢复；不可恢复时直接拒绝覆盖，保护用户数据。
                StoreFile.Snapshot dstSnap = StoreFile.Read(dstStorePath);
                if (dstSnap.Error != null)
                {
                    res.Error = Lang.T("读不到 store.json：\n") + dstSnap.Error;
                    return res;
                }

                Directory.CreateDirectory(dstRoot);
                Dictionary<string, object> dstStore = dstSnap.Data ?? new Dictionary<string, object>();

                List<object> dstThemes = J.GetArr(dstStore, "customizationTheme");
                if (dstThemes == null)
                {
                    dstThemes = new List<object>();
                    dstStore["customizationTheme"] = dstThemes;
                }

                // 写入 MediaLib 实际读取的顶层 waterBlockScreenCustomMedia 集合，确保出现在「更换背景」并参与去重。
                List<object> dstMediaRows = MediaLib.Rows(dstStore);
                HashSet<string> existingThemeIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (object item in dstThemes)
                {
                    Dictionary<string, object> d = J.Obj(item);
                    if (d == null) continue;
                    string id = J.Str(d, "id");
                    if (id.Length > 0) existingThemeIds.Add(id);
                    string origId = J.Str(d, "migratedFromId");
                    if (origId.Length > 0) existingThemeIds.Add(origId);
                }

                List<object> srcThemes = J.GetArr(srcStore, "customizationTheme") ?? new List<object>();
                Dictionary<string, string> remappedIds = new Dictionary<string, string>(StringComparer.Ordinal);

                foreach (object raw in srcThemes)
                {
                    Dictionary<string, object> orig = J.Obj(raw);
                    if (orig == null) continue;
                    string origId = J.Str(orig, "id");
                    if (origId.Length > 0 && existingThemeIds.Contains(origId))
                    {
                        res.SkippedThemes++;
                        continue;
                    }

                    Dictionary<string, object> clone = Json.Parse(JsonOut.Write(orig)) as Dictionary<string, object>;
                    if (clone == null) continue;

                    // 完整剥离所有预设分类（preset / source=preset / 10000000000 前缀 ID），
                    // 让迁入主题可自由编辑与删除，同时记录 migratedFromId 保证重复导入幂等去重。
                    clone.Remove("preset");
                    if (string.Equals(J.Str(clone, "source"), "preset", StringComparison.OrdinalIgnoreCase))
                        clone.Remove("source");
                    if (origId.StartsWith("10000000000", StringComparison.Ordinal))
                    {
                        string freshIdStr = ThemeLibrary.NewId(dstThemes);
                        clone["id"] = freshIdStr;
                        clone["migratedFromId"] = origId;
                        remappedIds[origId] = freshIdStr;
                        existingThemeIds.Add(freshIdStr);
                    }

                    int w = (int)Math.Round(J.Num(clone, "width"));
                    int h = (int)Math.Round(J.Num(clone, "height"));
                    string dpi = (w > 0 && h > 0) ? (w + "X" + h) : "1920X462";
                    string ratio = J.Str(clone, "ratio");
                    if (ratio.Length == 0) ratio = (w > 0 && h > 0 && w == h) ? "1:1" : "320:77";

                    Dictionary<string, object> bg = J.Get(clone, "background");
                    if (bg != null)
                    {
                        string bgPath = J.Str(bg, "path");
                        if (bgPath.Length > 0)
                        {
                            if (File.Exists(bgPath))
                            {
                                string managedPath = CopyMediaFile(bgPath, dstRoot, dpi, ratio, dstMediaRows);
                                if (!string.IsNullOrEmpty(managedPath))
                                {
                                    bg["path"] = managedPath;
                                    res.CopiedMedia++;
                                }
                            }
                            else
                            {
                                bg["path"] = "";
                                res.MissingMedia++;
                            }
                        }
                    }

                    Dictionary<string, object> osd = J.Get(clone, "osd");
                    if (osd != null)
                    {
                        string osdPath = J.Str(osd, "path");
                        if (osdPath.Length > 0)
                        {
                            if (File.Exists(osdPath))
                            {
                                string copiedOsd = CopyThemePreview(osdPath, dstRoot);
                                osd["path"] = copiedOsd ?? "";
                            }
                            else
                            {
                                osd["path"] = "";
                            }
                        }
                    }

                    dstThemes.Add(clone);
                    if (origId.Length > 0) existingThemeIds.Add(origId);
                    res.ImportedThemes++;
                }

                // 若目标尚无设备信息，顺带迁入 devicesInfo 保持亮度/旋转/超时一致，并同步重映射的预设主题 ID。
                Dictionary<string, object> srcDev = J.Get(srcStore, "devicesInfo");
                Dictionary<string, object> dstDev = J.Get(dstStore, "devicesInfo");
                if (srcDev != null && srcDev.Count > 0 && (dstDev == null || dstDev.Count == 0))
                {
                    Dictionary<string, object> devClone = Json.Parse(JsonOut.Write(srcDev)) as Dictionary<string, object>;
                    if (devClone != null)
                    {
                        foreach (object dv in devClone.Values)
                        {
                            Dictionary<string, object> dev = J.Obj(dv);
                            if (dev == null) continue;
                            string curId = J.Str(dev, "currentThemeId");
                            string mapped;
                            if (curId.Length > 0 && remappedIds.TryGetValue(curId, out mapped))
                                dev["currentThemeId"] = mapped;
                        }
                        dstStore["devicesInfo"] = devClone;
                    }
                }

                string writeErr;
                if (!StoreFile.Write(dstSnap, dstStore, force: true, out writeErr))
                {
                    res.Error = writeErr ?? Lang.T("theme.saveError");
                    return res;
                }

                // 迁移偏好设置（仅当目标文件不存在时写入，避免覆盖用户在 openAigo 里已调好的配置）。
                MigrateSettingsIfAbsent(srcRoot, dstRoot);
                MigrateFileIfAbsent(Path.Combine(srcRoot, "editor.json"), Path.Combine(dstRoot, "editor.json"));
                MigrateFileIfAbsent(Path.Combine(srcRoot, "tools", "ffmpeg.exe"), Path.Combine(dstRoot, "tools", "ffmpeg.exe"));

                res.Success = true;
                Log.Info("migrate",
                    "从官方导入完成: imported=" + res.ImportedThemes
                    + ", skipped=" + res.SkippedThemes
                    + ", media=" + res.CopiedMedia
                    + ", missing=" + res.MissingMedia);
                return res;
            }
            catch (Exception ex)
            {
                res.Error = ex.Message;
                return res;
            }
        }

        private static string CopyMediaFile(string sourceFile, string dstRoot, string dpi, string ratio,
            List<object> dstMediaRows)
        {
            string normDpi = SanitizeToken(dpi);
            string mediaRoot = Path.Combine(dstRoot, "media");
            string dir = Path.Combine(mediaRoot, normDpi);
            Directory.CreateDirectory(dir);

            string hash = ComputeSha1(sourceFile);
            string ext = Path.GetExtension(sourceFile).ToLowerInvariant();
            string name = hash + ext;
            string target = Path.Combine(dir, name);
            if (!File.Exists(target)) File.Copy(sourceFile, target, true);

            string kind = (ext == ".mp4" || ext == ".mov" || ext == ".avi" || ext == ".webm" || ext == ".mkv")
                ? "MP4"
                : (ext == ".gif" ? "GIF" : "PNG");

            bool existsInRows = false;
            foreach (object o in dstMediaRows)
            {
                Dictionary<string, object> row = J.Obj(o);
                if (row == null) continue;
                if (string.Equals(J.Str(row, "hash"), hash, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(J.Str(row, "dpi"), normDpi, StringComparison.OrdinalIgnoreCase))
                {
                    row["path"] = target;
                    row["name"] = name;
                    existsInRows = true;
                    break;
                }
            }
            if (!existsInRows)
            {
                Dictionary<string, object> row = new Dictionary<string, object>();
                row["type"] = kind;
                row["path"] = target;
                row["name"] = name;
                row["hash"] = hash;
                row["ratio"] = ratio;
                row["dpi"] = normDpi;
                dstMediaRows.Add(row);
            }

            return target;
        }

        private static string CopyThemePreview(string sourceFile, string dstRoot)
        {
            try
            {
                string dir = Path.Combine(dstRoot, "media", "theme");
                Directory.CreateDirectory(dir);
                string hash = ComputeSha1(sourceFile);
                string ext = Path.GetExtension(sourceFile).ToLowerInvariant();
                if (string.IsNullOrEmpty(ext)) ext = ".png";
                string target = Path.Combine(dir, hash + ext);
                if (!File.Exists(target)) File.Copy(sourceFile, target, true);
                return target;
            }
            catch (Exception) { return null; }
        }

        private static void MigrateSettingsIfAbsent(string srcRoot, string dstRoot)
        {
            string dstPath = Path.Combine(dstRoot, "settings.json");
            if (File.Exists(dstPath)) return;
            string srcPath = Path.Combine(srcRoot, "settings.json");
            if (!File.Exists(srcPath)) return;
            try
            {
                Dictionary<string, object> src =
                    Json.Parse(File.ReadAllText(srcPath, Encoding.UTF8)) as Dictionary<string, object>;
                if (src == null) return;
                Dictionary<string, object> dst = new Dictionary<string, object>();
                string unit = J.Str(src, "temperature");
                if (unit.Length == 0) unit = J.Str(src, "tempUnit");
                if (unit.Length > 0) dst["temperature"] = Settings.ParseTempUnit(unit);
                dst["lockWindowTurnOffScreen"] = J.Bool(src, "lockWindowTurnOffScreen");
                string close = J.Str(src, "closeAction");
                if (close.Length > 0) dst["closeAction"] = close;
                dst["startupWithWindows"] = false;
                WriteJsonAtomic(dstPath, dst);
            }
            catch (Exception) { }
        }

        private static void MigrateFileIfAbsent(string srcFile, string dstFile)
        {
            if (File.Exists(dstFile) || !File.Exists(srcFile)) return;
            try
            {
                string dir = Path.GetDirectoryName(dstFile);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.Copy(srcFile, dstFile, false);
            }
            catch (Exception) { }
        }

        private static void WriteJsonAtomic(string path, Dictionary<string, object> data)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string tmp = path + "." + Process.GetCurrentProcess().Id + ".tmp";
            File.WriteAllText(tmp, JsonOut.Write(data), new UTF8Encoding(false));
            if (File.Exists(path))
                File.Replace(tmp, path, path + ".bak", true);
            else
                File.Move(tmp, path);
        }

        private static string ComputeSha1(string file)
        {
            using (FileStream fs = File.OpenRead(file))
            using (SHA1 sha = SHA1.Create())
                return BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
        }

        private static string SanitizeToken(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "1920X462";
            StringBuilder sb = new StringBuilder(raw.Length);
            foreach (char c in raw.Trim())
                if ((c >= '0' && c <= '9') || c == 'X' || c == 'x' || c == '_' || c == '-')
                    sb.Append(c);
            return sb.Length > 0 ? sb.ToString() : "1920X462";
        }
    }
}

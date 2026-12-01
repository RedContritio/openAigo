// Settings —— 官方客户端放在 `settings` 桥接组里的应用级选项（语言、温标、开机自启、
// 锁屏熄屏、日志导出）。
//
// 它们住在 %APPDATA%\aigo\settings.json，跟编辑器自己的语言文件相邻，所以这里出错也
// 污染不到客户端的 store.json。

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using OpenAigo.Render;
using OpenAigo.Transport;

using OpenAigo.Core;
using OpenAigo.Hardware;
namespace OpenAigo.App
{
    public static class Settings
    {
        /// <summary>"°C" 或 "°F"；与官方 settings.json / renderer 字面量一致（U+00B0 + C/F）。</summary>
        public static string TempUnit = "°C";

        /// <summary>把编辑器/推流器注册成随 Windows 启动。</summary>
        public static bool StartWithWindows;

        /// <summary>官方 closeAction：MinimizeWithTray 表示关窗收进托盘，Exit 表示直接退出。</summary>
        public static string CloseAction = "MinimizeWithTray";

        /// <summary>官方 lockWindowTurnOffScreen：系统锁屏时自动休眠屏幕、解锁时唤醒。</summary>
        public static bool LockWindowTurnOffScreen;

        /// <summary>应用界面主题："blue-white"（蓝白色，默认）或 "purple"（官方紫色）。</summary>
        public static string UiTheme = AppTheme.BlueWhite;

        public static DisplayMode StreamMode = DisplayMode.Realtime;

        public static DisplayMode ParseStreamMode(string value) =>
            value == "transport" ? DisplayMode.Transport : DisplayMode.Realtime;

        public static string StreamModeValue(DisplayMode mode) =>
            mode == DisplayMode.Transport ? "transport" : "realtime";

        /// <summary>
        /// 官方客户端的 settings.json 早就在这儿了，里面比我们碰的多得多（更新间隔、关闭行为、
        /// 快捷键、FAQ 文案……），所以每次写都是对同一个文件做读-改-写。绝不能从头重新生成它。
        /// </summary>
        private static string PathFile
        {
            get { return Path.Combine(MediaLib.AppDataRoot(), "settings.json"); }
        }

        private static Dictionary<string, object> ReadAll(out bool readFailed)
        {
            readFailed = false;
            try
            {
                if (!File.Exists(PathFile)) return new Dictionary<string, object>();
                Dictionary<string, object> d =
                    Json.Parse(File.ReadAllText(PathFile, Encoding.UTF8)) as Dictionary<string, object>;
                if (d == null) { readFailed = true; return new Dictionary<string, object>(); }
                return d;
            }
            catch (Exception)
            {
                readFailed = true;
                return new Dictionary<string, object>();
            }
        }

        /// <summary>把设置里的温标字面量（"°F" / "℉" / "°C" / "℃"）归一为官方符号 "°C" / "°F"。</summary>
        public static string ParseTempUnit(string raw)
        {
            return Metrics.NormalizeTempUnit(raw);
        }

        public static void Load()
        {
            bool failed;
            Dictionary<string, object> d = ReadAll(out failed);
            if (failed) return;
            string unit = J.Str(d, "temperature");
            if (unit.Length == 0) unit = J.Str(d, "tempUnit");
            if (unit.Length > 0) TempUnit = ParseTempUnit(unit);
            StreamMode = ParseStreamMode(J.Str(d, "streamMode"));
            StartWithWindows = J.Bool(d, "startupWithWindows");
            LockWindowTurnOffScreen = J.Bool(d, "lockWindowTurnOffScreen");
            string close = J.Str(d, "closeAction");
            if (close.Length > 0) CloseAction = close;
            string uiTheme = J.Str(d, "uiTheme");
            if (uiTheme.Length > 0) UiTheme = AppTheme.Normalize(uiTheme);
        }

        public static void Save()
        {
            try
            {
                Directory.CreateDirectory(MediaLib.AppDataRoot());
                bool failed;
                Dictionary<string, object> d = ReadAll(out failed);
                // 原文件存在却读失败时拒绝覆盖，避免把官方客户端的其他设置整份洗白。
                if (failed && File.Exists(PathFile)) return;
                d["temperature"] = Metrics.NormalizeTempUnit(TempUnit);
                d["startupWithWindows"] = StartWithWindows;
                d["lockWindowTurnOffScreen"] = LockWindowTurnOffScreen;
                d["closeAction"] = string.IsNullOrEmpty(CloseAction) ? "MinimizeWithTray" : CloseAction;
                d["streamMode"] = StreamModeValue(StreamMode);
                d["uiTheme"] = AppTheme.Normalize(UiTheme);
                string tmp = PathFile + "." + System.Diagnostics.Process.GetCurrentProcess().Id + ".tmp";
                File.WriteAllText(tmp, JsonOut.Write(d), new UTF8Encoding(false));
                if (File.Exists(PathFile))
                    File.Replace(tmp, PathFile, PathFile + ".bak", true);
                else
                    File.Move(tmp, PathFile);
            }
            catch (Exception) { }
        }

        /// <summary>当前设置推出来的推流器参数。</summary>
        public static string StreamArgs()
        {
            return Metrics.NormalizeTempUnit(TempUnit) == "°F" ? " --fahrenheit" : "";
        }

        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "AigoLive";
        private const string TaskName = "OpenAigo";

        public enum StartupTaskHealth
        {
            Missing,
            Disabled,
            StaleOrMismatch,
            Healthy
        }

        /// <summary>
        /// 离线解析 Windows 任务计划程序 XML：核对启用状态、可执行文件路径是否匹配、以及是否包含
        /// 无 72 小时强杀（PT0S）、不限电池与工作目录等加固字段。
        /// </summary>
        public static StartupTaskHealth InspectStartupTaskXml(string xml, string expectedExePath)
        {
            if (string.IsNullOrWhiteSpace(xml)) return StartupTaskHealth.Missing;
            try
            {
                System.Xml.Linq.XDocument doc = System.Xml.Linq.XDocument.Parse(xml);
                System.Xml.Linq.XElement root = doc.Root;
                if (root == null) return StartupTaskHealth.Missing;

                System.Xml.Linq.XElement settings = FindChild(root, "Settings");
                if (settings != null)
                {
                    string enabled = ChildText(settings, "Enabled");
                    if (string.Equals(enabled, "false", StringComparison.OrdinalIgnoreCase))
                        return StartupTaskHealth.Disabled;
                }

                System.Xml.Linq.XElement actions = FindChild(root, "Actions");
                System.Xml.Linq.XElement exec = actions != null ? FindChild(actions, "Exec") : null;
                string rawCmd = exec != null ? ChildText(exec, "Command") : "";
                string cmdPath = rawCmd.Trim().Trim('"');
                if (string.IsNullOrEmpty(cmdPath))
                    return StartupTaskHealth.StaleOrMismatch;

                if (!string.IsNullOrWhiteSpace(expectedExePath))
                {
                    string normActual = NormalizeFullPath(cmdPath);
                    string normExpected = NormalizeFullPath(expectedExePath.Trim().Trim('"'));
                    if (!string.Equals(normActual, normExpected, StringComparison.OrdinalIgnoreCase))
                        return StartupTaskHealth.StaleOrMismatch;
                }

                if (settings == null) return StartupTaskHealth.StaleOrMismatch;
                string timeLimit = ChildText(settings, "ExecutionTimeLimit");
                string disallowBattery = ChildText(settings, "DisallowStartIfOnBatteries");
                string stopBattery = ChildText(settings, "StopIfGoingOnBatteries");
                string workDir = exec != null ? ChildText(exec, "WorkingDirectory") : "";

                if (!string.Equals(timeLimit, "PT0S", StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(disallowBattery, "false", StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(stopBattery, "false", StringComparison.OrdinalIgnoreCase)
                    || string.IsNullOrWhiteSpace(workDir))
                {
                    return StartupTaskHealth.StaleOrMismatch;
                }

                return StartupTaskHealth.Healthy;
            }
            catch (Exception)
            {
                return StartupTaskHealth.StaleOrMismatch;
            }
        }

        private static System.Xml.Linq.XElement FindChild(System.Xml.Linq.XElement parent, string localName)
        {
            if (parent == null) return null;
            foreach (System.Xml.Linq.XElement el in parent.Elements())
                if (string.Equals(el.Name.LocalName, localName, StringComparison.OrdinalIgnoreCase))
                    return el;
            return null;
        }

        private static string ChildText(System.Xml.Linq.XElement parent, string localName)
        {
            System.Xml.Linq.XElement el = FindChild(parent, localName);
            return el != null ? (el.Value ?? "").Trim() : "";
        }

        private static string NormalizeFullPath(string path)
        {
            try { return Path.GetFullPath(path); }
            catch (Exception) { return path ?? ""; }
        }

        /// <summary>查询 Windows 任务计划程序中 \OpenAigo 的实际健康状态。</summary>
        public static StartupTaskHealth QueryStartupTaskHealth(string expectedExePath = null)
        {
            try
            {
                System.Diagnostics.ProcessStartInfo psi = new System.Diagnostics.ProcessStartInfo("schtasks.exe");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.ArgumentList.Add("/Query");
                psi.ArgumentList.Add("/TN");
                psi.ArgumentList.Add(TaskName);
                psi.ArgumentList.Add("/XML");
                using (System.Diagnostics.Process p = System.Diagnostics.Process.Start(psi))
                {
                    if (p == null) return StartupTaskHealth.Missing;
                    var outTask = p.StandardOutput.ReadToEndAsync();
                    var errTask = p.StandardError.ReadToEndAsync();
                    if (!p.WaitForExit(3000)) { try { p.Kill(); } catch (Exception) { } return StartupTaskHealth.Missing; }
                    string xml = "";
                    try
                    {
                        System.Threading.Tasks.Task.WaitAll(new System.Threading.Tasks.Task[] { outTask, errTask }, 500);
                        xml = outTask.Result ?? "";
                    }
                    catch (Exception) { }
                    if (p.ExitCode != 0) return StartupTaskHealth.Missing;
                    string target = string.IsNullOrEmpty(expectedExePath) ? Environment.ProcessPath : expectedExePath;
                    return InspectStartupTaskXml(xml, target);
                }
            }
            catch (Exception) { return StartupTaskHealth.Missing; }
        }

        /// <summary>查询 Windows 任务计划程序里是否已启用本程序的 OpenAigo 自启任务。</summary>
        public static bool IsStartupTaskRegistered()
        {
            StartupTaskHealth health = QueryStartupTaskHealth();
            return health == StartupTaskHealth.Healthy || health == StartupTaskHealth.StaleOrMismatch;
        }

        /// <summary>
        /// 巡检开机自启任务：
        /// 开机自启只允许绑定到系统安装目录（C:\Program Files\openAigo\openAigo.exe）：
        /// - 若当前正在安装目录运行且任务属于旧版/路径漂移配置，自动无感升级为最新 XML；
        /// - 若当前以便携/开发态运行，仅只读查询安装版任务是否健康，绝不把自启改写到临时路径。
        /// </summary>
        public static bool ReconcileStartupTaskIfNeeded(string exePath = null)
        {
            string target = string.IsNullOrEmpty(exePath) ? Environment.ProcessPath : exePath;
            string installedExe = AppInstaller.DefaultInstalledExePath;
            if (!AppInstaller.PathsEqual(target, installedExe))
            {
                if (!File.Exists(installedExe)) return false;
                return QueryStartupTaskHealth(installedExe) == StartupTaskHealth.Healthy;
            }
            StartupTaskHealth health = QueryStartupTaskHealth(target);
            if (health == StartupTaskHealth.Healthy) return true;
            if (health == StartupTaskHealth.StaleOrMismatch)
            {
                string err;
                if (ApplyStartup(true, target, out err))
                {
                    Log.Info("startup", "已自动升级开机自启计划任务（关闭 72h 强杀/电池限制并同步安装路径）");
                    return true;
                }
                Log.Warn("startup", "自动升级开机自启任务失败: " + (err ?? "unknown"));
                return true;
            }
            return false;
        }

        /// <summary>
        /// 生成开机自启计划任务 XML（显式关闭 72 小时强制超时与电池限流/断电强杀，并绑定交互登录用户）。
        /// </summary>
        public static string BuildStartupTaskXml(string exePath, string userId)
        {
            string rawPath = (exePath ?? "").Trim().Trim('"');
            string cmd = string.IsNullOrEmpty(rawPath)
                ? ""
                : "\"" + System.Security.SecurityElement.Escape(rawPath) + "\"";
            string workDir = "";
            try { workDir = Path.GetDirectoryName(rawPath) ?? ""; } catch (Exception) { }
            string escWorkDir = System.Security.SecurityElement.Escape(workDir);
            string escUser = System.Security.SecurityElement.Escape(userId ?? "");
            string triggerUser = string.IsNullOrEmpty(escUser) ? "" : "\r\n      <UserId>" + escUser + "</UserId>";
            string principalUser = string.IsNullOrEmpty(escUser) ? "" : "\r\n      <UserId>" + escUser + "</UserId>";
            string workDirNode = string.IsNullOrEmpty(escWorkDir) ? "" : "\r\n      <WorkingDirectory>" + escWorkDir + "</WorkingDirectory>";
            return "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n"
                + "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n"
                + "  <Triggers>\r\n"
                + "    <LogonTrigger>\r\n"
                + "      <Enabled>true</Enabled>" + triggerUser + "\r\n"
                + "    </LogonTrigger>\r\n"
                + "  </Triggers>\r\n"
                + "  <Principals>\r\n"
                + "    <Principal id=\"Author\">" + principalUser + "\r\n"
                + "      <LogonType>InteractiveToken</LogonType>\r\n"
                + "      <RunLevel>HighestAvailable</RunLevel>\r\n"
                + "    </Principal>\r\n"
                + "  </Principals>\r\n"
                + "  <Settings>\r\n"
                + "    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n"
                + "    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n"
                + "    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n"
                + "    <AllowHardTerminate>false</AllowHardTerminate>\r\n"
                + "    <StartWhenAvailable>true</StartWhenAvailable>\r\n"
                + "    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>\r\n"
                + "    <AllowStartOnDemand>true</AllowStartOnDemand>\r\n"
                + "    <Enabled>true</Enabled>\r\n"
                + "    <Hidden>false</Hidden>\r\n"
                + "    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\r\n"
                + "    <Priority>7</Priority>\r\n"
                + "  </Settings>\r\n"
                + "  <Actions Context=\"Author\">\r\n"
                + "    <Exec>\r\n"
                + "      <Command>" + cmd + "</Command>\r\n"
                + "      <Arguments>--tray</Arguments>" + workDirNode + "\r\n"
                + "    </Exec>\r\n"
                + "  </Actions>\r\n"
                + "</Task>\r\n";
        }

        /// <summary>
        /// 配置开机自启：由于 Aigo.exe 需要管理员权限，HKCU\...\Run 会被系统静默跳过，
        /// 因此通过 XML 模板注册当前用户登录触发的高权限计划任务（无限时长、不限电池），并清理历史残留的 Run 键。
        /// </summary>
        public static bool ApplyStartup(string exePath, out string error)
        {
            return ApplyStartup(StartWithWindows, exePath, out error);
        }

        public static bool ApplyStartup(bool enable, string exePath, out string error)
        {
            error = null;
            string tmpXml = null;
            try
            {
                // 清理旧版写进 HKCU\...\Run 的无效项
                try
                {
                    using (Microsoft.Win32.RegistryKey key =
                        Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey, true))
                    {
                        if (key != null) key.DeleteValue(ValueName, false);
                    }
                }
                catch (Exception) { }

                System.Diagnostics.ProcessStartInfo psi = new System.Diagnostics.ProcessStartInfo("schtasks.exe");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                if (enable)
                {
                    string target = string.IsNullOrEmpty(exePath) ? Environment.ProcessPath : exePath;
                    string userId = "";
                    try
                    {
                        using (System.Security.Principal.WindowsIdentity wi =
                            System.Security.Principal.WindowsIdentity.GetCurrent())
                            userId = wi != null ? wi.Name : "";
                    }
                    catch (Exception)
                    {
                        userId = Environment.UserDomainName + "\\" + Environment.UserName;
                    }
                    string xml = BuildStartupTaskXml(target, userId);
                    tmpXml = Path.Combine(Path.GetTempPath(),
                        "openaigo-task-" + Guid.NewGuid().ToString("N") + ".xml");
                    File.WriteAllText(tmpXml, xml, Encoding.Unicode);

                    psi.ArgumentList.Add("/Create");
                    psi.ArgumentList.Add("/TN");
                    psi.ArgumentList.Add(TaskName);
                    psi.ArgumentList.Add("/XML");
                    psi.ArgumentList.Add(tmpXml);
                    psi.ArgumentList.Add("/F");
                }
                else
                {
                    psi.ArgumentList.Add("/Delete");
                    psi.ArgumentList.Add("/TN");
                    psi.ArgumentList.Add(TaskName);
                    psi.ArgumentList.Add("/F");
                }

                using (System.Diagnostics.Process p = System.Diagnostics.Process.Start(psi))
                {
                    if (p == null) { error = Lang.T("无法启动 schtasks.exe"); return false; }
                    var outTask = p.StandardOutput.ReadToEndAsync();
                    var errTask = p.StandardError.ReadToEndAsync();
                    if (!p.WaitForExit(10000))
                    {
                        try { p.Kill(); } catch (Exception) { }
                        error = Lang.T("配置开机自启超时");
                        return false;
                    }
                    string stderr = "";
                    try { errTask.Wait(500); stderr = errTask.Result ?? ""; } catch (Exception) { }
                    try { outTask.Wait(200); } catch (Exception) { }
                    // 关闭自启时如果任务原本就不存在，Delete 返回非零也算清理完成。
                    if (enable && p.ExitCode != 0)
                    {
                        error = string.IsNullOrWhiteSpace(stderr)
                            ? Lang.T("创建开机自启任务失败") + " (exit " + p.ExitCode + ")"
                            : stderr.Trim();
                        return false;
                    }
                }
                return true;
            }
            catch (Exception e)
            {
                error = e.Message;
                return false;
            }
            finally
            {
                if (tmpXml != null) { try { File.Delete(tmpXml); } catch (Exception) { } }
            }
        }
    }
}

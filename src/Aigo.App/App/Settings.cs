// Settings —— 官方客户端放在 `settings` 桥接组里的应用级选项（语言、温标、开机自启、
// 锁屏熄屏、日志导出）。
//
// 它们住在 %APPDATA%\aigo\settings.json，跟编辑器自己的语言文件相邻，所以这里出错也
// 污染不到客户端的 store.json。

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Aigo.Render;
using Aigo.Transport;

using Aigo.Core;
using Aigo.Hardware;
namespace Aigo.App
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
            StartWithWindows = J.Bool(d, "startupWithWindows");
            LockWindowTurnOffScreen = J.Bool(d, "lockWindowTurnOffScreen");
            string close = J.Str(d, "closeAction");
            if (close.Length > 0) CloseAction = close;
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

        /// <summary>查询 Windows 任务计划程序里是否真实注册了本程序的 OpenAigo 自启任务。</summary>
        public static bool IsStartupTaskRegistered()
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
                using (System.Diagnostics.Process p = System.Diagnostics.Process.Start(psi))
                {
                    if (p == null) return false;
                    // 异步抽干双管道后再 WaitForExit，防止输出撑满缓冲区死锁。
                    var outTask = p.StandardOutput.ReadToEndAsync();
                    var errTask = p.StandardError.ReadToEndAsync();
                    if (!p.WaitForExit(3000)) { try { p.Kill(); } catch (Exception) { } return false; }
                    try { System.Threading.Tasks.Task.WaitAll(new System.Threading.Tasks.Task[] { outTask, errTask }, 500); } catch (Exception) { }
                    return p.ExitCode == 0;
                }
            }
            catch (Exception) { return false; }
        }

        /// <summary>
        /// 生成开机自启计划任务 XML（显式关闭 72 小时强制超时与电池限流/断电强杀，并绑定交互登录用户）。
        /// </summary>
        public static string BuildStartupTaskXml(string exePath, string userId)
        {
            string cmd = System.Security.SecurityElement.Escape(exePath ?? "");
            string workDir = "";
            try { workDir = Path.GetDirectoryName(exePath) ?? ""; } catch (Exception) { }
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

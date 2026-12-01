// AppInstaller —— 独立单文件自安装 / 覆盖更新 / 零残留卸载逻辑。
//
// 设计原则：
//   1. 固定安装目录：C:\Program Files\openAigo\openAigo.exe（文件名固定，版本升级不漂移路径）。
//   2. 开机自启、开始菜单快捷方式、Windows「应用和功能」卸载项均绑定该固定路径。
//   3. 卸载时默认保留 %APPDATA%\aigo 用户主题与设置，仅在用户显式勾选时一并删除；
//      退出自身后通过延迟 cmd 清理安装目录，做到真正 0 残留。

using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using Microsoft.Win32;

namespace OpenAigo.App
{
    public enum InstallState
    {
        /// <summary>当前进程本身正在系统安装目录运行。</summary>
        RunningInstalled,
        /// <summary>当前从外部路径便携运行，但系统目录里已有安装版。</summary>
        PortableWithExistingInstall,
        /// <summary>当前以便携方式运行，系统目录尚未安装。</summary>
        PortableNotInstalled
    }

    public sealed class InstallOptions
    {
        public bool CreateStartMenuShortcut = true;
        public bool CreateDesktopShortcut = false;
        public bool EnableStartup = true;
        public bool ImportOfficialData;
        /// <summary>覆盖更新时沿用现有快捷方式与开机自启配置，不覆盖用户原有偏好。</summary>
        public bool PreserveExistingOptions;
    }

    public sealed class InstallResult
    {
        public bool Success;
        public string Error;
        public string InstalledExePath;
        public string Warning;
    }

    public sealed class UninstallResult
    {
        public bool Success;
        public string Error;
        public bool NeedsDeferredSelfDelete;
        public string DeferredDeleteDir;
    }

    public static class AppInstaller
    {
        public const string AppDisplayName = "openAigo";
        public const string PublisherName = "openAigo";
        public const string InstalledExeName = "openAigo.exe";
        public const string UninstallRegSubKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\openAigo";

        /// <summary>当前程序语义版本号（供 Windows「已安装的应用」显示）。</summary>
        public static string AppVersion
        {
            get
            {
                try
                {
                    Assembly asm = typeof(AppInstaller).Assembly;
                    AssemblyInformationalVersionAttribute info =
                        asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>();
                    if (info != null && !string.IsNullOrWhiteSpace(info.InformationalVersion))
                    {
                        string v = info.InformationalVersion.Trim();
                        int plus = v.IndexOf('+');
                        if (plus > 0) v = v.Substring(0, plus);
                        return v;
                    }
                    Version ver = asm.GetName().Version;
                    if (ver != null) return ver.Major + "." + ver.Minor + "." + Math.Max(0, ver.Build);
                }
                catch (Exception) { }
                return "1.1.0";
            }
        }

        /// <summary>默认固定安装目录（C:\Program Files\openAigo）。</summary>
        public static string DefaultInstallDir
        {
            get
            {
                string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                if (string.IsNullOrWhiteSpace(pf)) pf = @"C:\Program Files";
                return Path.Combine(pf, "openAigo");
            }
        }

        /// <summary>默认固定安装可执行文件路径（C:\Program Files\openAigo\openAigo.exe）。</summary>
        public static string DefaultInstalledExePath
        {
            get { return Path.Combine(DefaultInstallDir, InstalledExeName); }
        }

        /// <summary>全用户开始菜单快捷方式路径。</summary>
        public static string StartMenuShortcutPath
        {
            get
            {
                string commonPrograms = Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms);
                if (string.IsNullOrWhiteSpace(commonPrograms))
                    commonPrograms = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
                return Path.Combine(commonPrograms, AppDisplayName + ".lnk");
            }
        }

        /// <summary>当前用户桌面快捷方式路径。</summary>
        public static string DesktopShortcutPath
        {
            get
            {
                string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                return Path.Combine(desktop, AppDisplayName + ".lnk");
            }
        }

        public static string NormalizePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            try { return Path.GetFullPath(path.Trim().Trim('"')).TrimEnd('\\', '/'); }
            catch (Exception) { return path.Trim().Trim('"').TrimEnd('\\', '/'); }
        }

        public static bool PathsEqual(string a, string b)
        {
            string na = NormalizePath(a);
            string nb = NormalizePath(b);
            return na.Length > 0 && string.Equals(na, nb, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>判断指定路径是否位于系统安装目录的目标可执行文件。</summary>
        public static bool IsInstalledPath(string exePath, string installDir = null)
        {
            string targetExe = Path.Combine(string.IsNullOrWhiteSpace(installDir) ? DefaultInstallDir : installDir, InstalledExeName);
            return PathsEqual(exePath, targetExe);
        }

        /// <summary>
        /// 判定给定 exe 是否为单文件发布形态：
        /// 若同级目录同时存在对应托管 .dll 与 .deps.json，则为开发/多文件目录构建，不可只拷单个 exe。
        /// </summary>
        public static bool IsSingleFileExecutable(string exePath)
        {
            if (string.IsNullOrWhiteSpace(exePath)) return false;
            string dir;
            string stem;
            try
            {
                string full = Path.GetFullPath(exePath);
                dir = Path.GetDirectoryName(full);
                stem = Path.GetFileNameWithoutExtension(full);
            }
            catch (Exception) { return false; }
            if (string.IsNullOrEmpty(dir)) return false;
            bool hasAigoMulti = File.Exists(Path.Combine(dir, "openAigo.dll"))
                && File.Exists(Path.Combine(dir, "openAigo.deps.json"));
            bool hasSelfMulti = !string.IsNullOrEmpty(stem)
                && File.Exists(Path.Combine(dir, stem + ".dll"))
                && File.Exists(Path.Combine(dir, stem + ".deps.json"));
            return !(hasAigoMulti || hasSelfMulti);
        }

        /// <summary>查询当前运行态对应的安装状态。</summary>
        public static InstallState GetState(string currentExePath = null, string installDir = null)
        {
            string cur = string.IsNullOrWhiteSpace(currentExePath) ? Environment.ProcessPath : currentExePath;
            string dir = string.IsNullOrWhiteSpace(installDir) ? DefaultInstallDir : installDir;
            string targetExe = Path.Combine(dir, InstalledExeName);
            if (PathsEqual(cur, targetExe)) return InstallState.RunningInstalled;
            if (File.Exists(targetExe)) return InstallState.PortableWithExistingInstall;
            return InstallState.PortableNotInstalled;
        }

        public static string BuildUninstallCommand(string installedExePath, bool quiet = false)
        {
            string quoted = "\"" + NormalizePath(installedExePath) + "\"";
            return quiet ? quoted + " --uninstall --quiet" : quoted + " --uninstall";
        }

        /// <summary>构造进程退出后延迟删除安装目录的 cmd 参数（仅限合法非根目录路径）。</summary>
        public static string BuildSelfDeleteArguments(string installDir)
        {
            string norm = NormalizePath(installDir);
            if (string.IsNullOrEmpty(norm) || IsProtectedRootPath(norm))
                throw new InvalidOperationException("Refusing to schedule deletion of protected directory: " + norm);
            return "/d /c ping 127.0.0.1 -n 3 >nul & rmdir /s /q \"" + norm + "\"";
        }

        public static bool IsProtectedRootPath(string path)
        {
            string norm = NormalizePath(path);
            if (string.IsNullOrEmpty(norm)) return true;
            // 拒绝盘符根目录（如 C:）或 Program Files / Windows / Users 本身
            if (norm.Length <= 3) return true;
            string[] forbidden = new string[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)
            };
            foreach (string f in forbidden)
            {
                if (!string.IsNullOrEmpty(f) && PathsEqual(norm, f)) return true;
            }
            return false;
        }

        /// <summary>将单个可执行文件原子复制到目标路径（支持原地覆盖升级）。</summary>
        public static void CopyExecutableAtomic(string sourceExePath, string targetExePath)
        {
            if (string.IsNullOrWhiteSpace(sourceExePath) || !File.Exists(sourceExePath))
                throw new FileNotFoundException("找不到源程序文件", sourceExePath);

            string targetDir = Path.GetDirectoryName(targetExePath);
            if (!string.IsNullOrEmpty(targetDir)) Directory.CreateDirectory(targetDir);

            if (PathsEqual(sourceExePath, targetExePath)) return;

            string tempPath = targetExePath + "." + Process.GetCurrentProcess().Id + ".tmp";
            string backupPath = targetExePath + ".old";
            try
            {
                File.Copy(sourceExePath, tempPath, true);
                if (File.Exists(targetExePath))
                {
                    try { File.Delete(backupPath); } catch (Exception) { }
                    File.Replace(tempPath, targetExePath, backupPath, true);
                    try { File.Delete(backupPath); } catch (Exception) { }
                }
                else
                {
                    File.Move(tempPath, targetExePath);
                }
            }
            finally
            {
                if (File.Exists(tempPath)) { try { File.Delete(tempPath); } catch (Exception) { } }
            }
        }

        /// <summary>执行完整系统安装/更新流程：复制单文件、建快捷方式、写卸载项、按需配置开机自启。</summary>
        public static InstallResult Install(string sourceExePath, InstallOptions options, bool stopExistingInstance)
        {
            InstallResult result = new InstallResult();
            options = options ?? new InstallOptions();

            string src = string.IsNullOrWhiteSpace(sourceExePath) ? Environment.ProcessPath : sourceExePath;
            if (string.IsNullOrWhiteSpace(src) || !File.Exists(src))
            {
                result.Error = Lang.T("install.errSourceMissing");
                return result;
            }

            if (!IsSingleFileExecutable(src))
            {
                result.Error = Lang.T("install.errNotSingleFile");
                return result;
            }

            string installDir = DefaultInstallDir;
            string targetExe = DefaultInstalledExePath;
            result.InstalledExePath = targetExe;

            try
            {
                if (stopExistingInstance)
                {
                    // 先优雅通知已运行的旧版退出并等待释放文件锁。
                    SingleInstance.SignalQuitAndWait(5000);
                    WaitForProcessesAtPathToExit(targetExe, 4000);
                }
                else if (!PathsEqual(src, targetExe))
                {
                    // GUI 内发起安装时，若目标目录恰好还有别的进程占锁，也等待释放。
                    WaitForProcessesAtPathToExit(targetExe, 3000);
                }

                CopyExecutableAtomic(src, targetExe);

                // 可选开始菜单快捷方式（更新模式仅在原快捷方式存在时刷新）
                bool writeStartMenu = options.PreserveExistingOptions
                    ? File.Exists(StartMenuShortcutPath)
                    : options.CreateStartMenuShortcut;
                if (writeStartMenu)
                {
                    try
                    {
                        ShellLink.Create(
                            StartMenuShortcutPath,
                            targetExe,
                            arguments: null,
                            workingDirectory: installDir,
                            description: AppDisplayName,
                            iconPath: targetExe,
                            iconIndex: 0);
                    }
                    catch (Exception ex)
                    {
                        Log.Warn("install", "创建开始菜单快捷方式失败: " + ex.Message);
                    }
                }

                // 可选桌面快捷方式（更新模式仅在原桌面快捷方式存在时刷新，不替用户重新创建）
                bool writeDesktop = options.PreserveExistingOptions
                    ? File.Exists(DesktopShortcutPath)
                    : options.CreateDesktopShortcut;
                if (writeDesktop)
                {
                    try
                    {
                        ShellLink.Create(
                            DesktopShortcutPath,
                            targetExe,
                            arguments: null,
                            workingDirectory: installDir,
                            description: AppDisplayName,
                            iconPath: targetExe,
                            iconIndex: 0);
                    }
                    catch (Exception ex)
                    {
                        Log.Warn("install", "创建桌面快捷方式失败: " + ex.Message);
                    }
                }

                // 写入 Windows「已安装的应用 / 卸载程序」注册表项
                WriteUninstallRegistry(installDir, targetExe);

                // 按需从官方 AIGO 目录（%APPDATA%\aigo）只读迁入主题与背景素材到 %APPDATA%\openAigo
                if (options.ImportOfficialData && OfficialMigrator.HasOfficialStore())
                {
                    MigrationResult mig = OfficialMigrator.ImportFromOfficial();
                    if (!mig.Success && !string.IsNullOrEmpty(mig.Error))
                    {
                        Log.Warn("install", "导入官方主题失败: " + mig.Error);
                    }
                    else if (mig.Success)
                    {
                        // 迁入官方 settings.json 后必须重读进内存（同时保留用户已选的界面主题），
                        // 防止紧接着保存开机自启状态时用旧内存默认值覆盖迁入的温标/锁屏休眠等偏好。
                        string keepUiTheme = Settings.UiTheme;
                        Settings.Load();
                        if (!string.IsNullOrEmpty(keepUiTheme)) Settings.UiTheme = keepUiTheme;
                    }
                }

                // 配置开机自启（更新模式下若原任务存在则无感刷新至固定路径，原未开启则保持关闭）
                string startupErr;
                if (options.PreserveExistingOptions)
                {
                    if (Settings.IsStartupTaskRegistered())
                    {
                        if (Settings.ApplyStartup(true, targetExe, out startupErr))
                        {
                            Settings.StartWithWindows = true;
                            Settings.Save();
                        }
                        else
                        {
                            result.Warning = startupErr;
                        }
                    }
                }
                else if (options.EnableStartup)
                {
                    if (Settings.ApplyStartup(true, targetExe, out startupErr))
                    {
                        Settings.StartWithWindows = true;
                        Settings.Save();
                    }
                    else
                    {
                        result.Warning = startupErr;
                    }
                }
                else if (Settings.IsStartupTaskRegistered())
                {
                    // 用户取消勾选时，不强行保留旧路径自启，与选择保持一致。
                    Settings.ApplyStartup(false, targetExe, out startupErr);
                    Settings.StartWithWindows = false;
                    Settings.Save();
                }

                Log.Info("install", "安装/更新完成: " + targetExe);
                result.Success = true;
                return result;
            }
            catch (UnauthorizedAccessException ex)
            {
                result.Error = Lang.T("install.errNoPermission") + "\n" + ex.Message;
                return result;
            }
            catch (IOException ex)
            {
                result.Error = Lang.T("install.errFileLocked") + "\n" + ex.Message;
                return result;
            }
            catch (Exception ex)
            {
                result.Error = ex.Message;
                return result;
            }
        }

        /// <summary>
        /// 执行零残留卸载流程：停止运行中实例（可选）、删计划任务、删快捷方式、删注册表项、
        /// 按需删用户数据目录；若当前进程本身位于安装目录，标记 NeedsDeferredSelfDelete 供退出前触发自删。
        /// </summary>
        public static UninstallResult Uninstall(bool deleteUserData, bool stopRunningInstance)
        {
            UninstallResult result = new UninstallResult();
            string installDir = DefaultInstallDir;
            string targetExe = DefaultInstalledExePath;
            string currentExe = Environment.ProcessPath;

            try
            {
                if (stopRunningInstance)
                {
                    SingleInstance.SignalQuitAndWait(5000);
                    WaitForProcessesAtPathToExit(targetExe, 4000);
                }

                // 1. 删除开机自启计划任务与历史 Run 键
                string startupErr;
                Settings.ApplyStartup(false, targetExe, out startupErr);
                Settings.StartWithWindows = false;
                if (!deleteUserData) Settings.Save();

                // 2. 删除开始菜单快捷方式
                TryDeleteShortcutIfMatches(StartMenuShortcutPath, installDir, deleteUnconditionally: true);

                // 3. 删除桌面快捷方式（仅当其确实指向本安装目录，避免误删用户自建快捷方式）
                TryDeleteShortcutIfMatches(DesktopShortcutPath, installDir, deleteUnconditionally: false);

                // 4. 删除 Windows 卸载程序注册表项
                DeleteUninstallRegistry();

                // 5. 仅在用户显式勾选时删除 %APPDATA%\aigo
                if (deleteUserData)
                {
                    string dataRoot = MediaLib.AppDataRoot();
                    if (!string.IsNullOrWhiteSpace(dataRoot) && Directory.Exists(dataRoot) && !IsProtectedRootPath(dataRoot))
                    {
                        try { Directory.Delete(dataRoot, true); }
                        catch (Exception ex) { Log.Warn("uninstall", "删除用户数据目录失败: " + ex.Message); }
                    }
                }

                // 6. 清理安装目录：若自身就在安装目录里，则交给退出前延迟删除；否则直接删除。
                bool selfInInstallDir = IsPathInsideDirectory(currentExe, installDir);
                if (selfInInstallDir)
                {
                    result.NeedsDeferredSelfDelete = true;
                    result.DeferredDeleteDir = installDir;
                }
                else if (Directory.Exists(installDir) && !IsProtectedRootPath(installDir))
                {
                    try
                    {
                        Directory.Delete(installDir, true);
                    }
                    catch (Exception)
                    {
                        // 偶发文件锁时退回延迟清理
                        result.NeedsDeferredSelfDelete = true;
                        result.DeferredDeleteDir = installDir;
                    }
                }

                result.Success = true;
                return result;
            }
            catch (UnauthorizedAccessException ex)
            {
                result.Error = Lang.T("install.errNoPermission") + "\n" + ex.Message;
                return result;
            }
            catch (Exception ex)
            {
                result.Error = ex.Message;
                return result;
            }
        }

        /// <summary>在进程即将退出前触发延迟目录删除，释放自身 exe 句柄后将安装目录清零。</summary>
        public static void ScheduleDeferredDirectoryDelete(string installDir)
        {
            if (string.IsNullOrWhiteSpace(installDir) || IsProtectedRootPath(installDir)) return;
            try
            {
                string cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
                ProcessStartInfo psi = new ProcessStartInfo(cmd, BuildSelfDeleteArguments(installDir));
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.WorkingDirectory = Path.GetTempPath();
                Process.Start(psi);
            }
            catch (Exception) { }
        }

        /// <summary>拉起已安装的程序（用于安装完成后从临时 exe 无缝移交）。</summary>
        public static void LaunchInstalled(string installedExePath, bool tray = false)
        {
            if (string.IsNullOrWhiteSpace(installedExePath) || !File.Exists(installedExePath)) return;
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(installedExePath);
                if (tray) psi.Arguments = "--tray";
                psi.WorkingDirectory = Path.GetDirectoryName(installedExePath) ?? "";
                psi.UseShellExecute = true;
                Process.Start(psi);
            }
            catch (Exception) { }
        }

        public static bool IsPathInsideDirectory(string filePath, string directoryPath)
        {
            string f = NormalizePath(filePath);
            string d = NormalizePath(directoryPath);
            if (string.IsNullOrEmpty(f) || string.IsNullOrEmpty(d)) return false;
            if (string.Equals(f, d, StringComparison.OrdinalIgnoreCase)) return true;
            return f.StartsWith(d + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }

        private static void WriteUninstallRegistry(string installDir, string installedExePath)
        {
            int sizeKb = 0;
            try
            {
                FileInfo fi = new FileInfo(installedExePath);
                if (fi.Exists) sizeKb = (int)Math.Max(1, (fi.Length + 1023) / 1024);
            }
            catch (Exception) { }

            using (RegistryKey key = Registry.LocalMachine.CreateSubKey(UninstallRegSubKey, true))
            {
                if (key == null) throw new UnauthorizedAccessException("无法写入卸载注册表项");
                key.SetValue("DisplayName", AppDisplayName, RegistryValueKind.String);
                key.SetValue("DisplayVersion", AppVersion, RegistryValueKind.String);
                key.SetValue("Publisher", PublisherName, RegistryValueKind.String);
                key.SetValue("InstallLocation", installDir, RegistryValueKind.String);
                key.SetValue("DisplayIcon", installedExePath + ",0", RegistryValueKind.String);
                key.SetValue("UninstallString", BuildUninstallCommand(installedExePath, false), RegistryValueKind.String);
                key.SetValue("QuietUninstallString", BuildUninstallCommand(installedExePath, true), RegistryValueKind.String);
                key.SetValue("URLInfoAbout", "https://github.com/RedContritio/openAigo", RegistryValueKind.String);
                key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                if (sizeKb > 0) key.SetValue("EstimatedSize", sizeKb, RegistryValueKind.DWord);
            }
        }

        private static void DeleteUninstallRegistry()
        {
            try { Registry.LocalMachine.DeleteSubKeyTree(UninstallRegSubKey, false); }
            catch (Exception) { }
            try { Registry.CurrentUser.DeleteSubKeyTree(UninstallRegSubKey, false); }
            catch (Exception) { }
        }

        private static void TryDeleteShortcutIfMatches(string linkPath, string installDir, bool deleteUnconditionally)
        {
            if (string.IsNullOrWhiteSpace(linkPath) || !File.Exists(linkPath)) return;
            try
            {
                if (!deleteUnconditionally)
                {
                    string target = ShellLink.ReadTarget(linkPath);
                    if (string.IsNullOrEmpty(target) || !IsPathInsideDirectory(target, installDir))
                        return;
                }
                File.Delete(linkPath);
            }
            catch (Exception) { }
        }

        private static void WaitForProcessesAtPathToExit(string targetExePath, int timeoutMs)
        {
            int selfPid = Process.GetCurrentProcess().Id;
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                bool anyFound = false;
                try
                {
                    foreach (Process p in Process.GetProcesses())
                    {
                        try
                        {
                            if (p.Id == selfPid) continue;
                            string fileName = p.MainModule != null ? p.MainModule.FileName : null;
                            if (PathsEqual(fileName, targetExePath))
                            {
                                anyFound = true;
                                break;
                            }
                        }
                        catch (Exception) { }
                        finally { p.Dispose(); }
                    }
                }
                catch (Exception) { break; }
                if (!anyFound) return;
                Thread.Sleep(150);
            }
        }
    }
}

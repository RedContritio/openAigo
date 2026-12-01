// ShellLink —— 使用标准 Win32 COM (IShellLinkW + IPersistFile) 创建与读取 .lnk 快捷方式，
// 不依赖 IWshRuntimeLibrary / wscript / PowerShell，零外部依赖、即时生效。

using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace OpenAigo.App
{
    public static class ShellLink
    {
        private const int MAX_PATH = 260;

        /// <summary>创建或覆盖一个 Windows 快捷方式 (.lnk)。</summary>
        public static void Create(string linkPath, string targetPath, string arguments = null,
            string workingDirectory = null, string description = null, string iconPath = null, int iconIndex = 0)
        {
            if (string.IsNullOrWhiteSpace(linkPath)) throw new ArgumentException("linkPath is empty", nameof(linkPath));
            if (string.IsNullOrWhiteSpace(targetPath)) throw new ArgumentException("targetPath is empty", nameof(targetPath));

            string dir = Path.GetDirectoryName(linkPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            IShellLinkW link = (IShellLinkW)new ShellLinkObject();
            try
            {
                link.SetPath(targetPath);
                if (!string.IsNullOrEmpty(arguments)) link.SetArguments(arguments);
                string workDir = !string.IsNullOrEmpty(workingDirectory)
                    ? workingDirectory
                    : Path.GetDirectoryName(targetPath);
                if (!string.IsNullOrEmpty(workDir)) link.SetWorkingDirectory(workDir);
                if (!string.IsNullOrEmpty(description)) link.SetDescription(description);
                string icon = !string.IsNullOrEmpty(iconPath) ? iconPath : targetPath;
                link.SetIconLocation(icon, iconIndex);

                IPersistFile file = (IPersistFile)link;
                file.Save(linkPath, false);
            }
            finally
            {
                Marshal.FinalReleaseComObject(link);
            }
        }

        /// <summary>读取现有 .lnk 的目标路径；文件不存在或解析失败返回 null。</summary>
        public static string ReadTarget(string linkPath)
        {
            if (string.IsNullOrWhiteSpace(linkPath) || !File.Exists(linkPath)) return null;
            IShellLinkW link = (IShellLinkW)new ShellLinkObject();
            try
            {
                IPersistFile file = (IPersistFile)link;
                file.Load(linkPath, 0);
                StringBuilder sb = new StringBuilder(MAX_PATH * 4);
                WIN32_FIND_DATAW data;
                link.GetPath(sb, sb.Capacity, out data, 0);
                string result = sb.ToString();
                return string.IsNullOrWhiteSpace(result) ? null : result;
            }
            catch (Exception)
            {
                return null;
            }
            finally
            {
                Marshal.FinalReleaseComObject(link);
            }
        }

        [ComImport]
        [Guid("00021401-0000-0000-C000-000000000046")]
        private class ShellLinkObject
        {
        }

        [ComImport]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        [Guid("000214F9-0000-0000-C000-000000000046")]
        private interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath,
                out WIN32_FIND_DATAW pfd, uint fFlags);
            void GetIDList(out IntPtr ppidl);
            void SetIDList(IntPtr pidl);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
            void GetHotkey(out short pwHotkey);
            void SetHotkey(short wHotkey);
            void GetShowCmd(out int piShowCmd);
            void SetShowCmd(int iShowCmd);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath,
                out int piIcon);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
            void Resolve(IntPtr hwnd, uint fFlags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
        }

        [ComImport]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        [Guid("0000010b-0000-0000-C000-000000000046")]
        private interface IPersistFile
        {
            void GetClassID(out Guid pClassID);
            [PreserveSig]
            int IsDirty();
            void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
            void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
            void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
            void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WIN32_FIND_DATAW
        {
            public uint dwFileAttributes;
            public long ftCreationTime;
            public long ftLastAccessTime;
            public long ftLastWriteTime;
            public uint nFileSizeHigh;
            public uint nFileSizeLow;
            public uint dwReserved0;
            public uint dwReserved1;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = MAX_PATH)]
            public string cFileName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)]
            public string cAlternateFileName;
        }
    }
}

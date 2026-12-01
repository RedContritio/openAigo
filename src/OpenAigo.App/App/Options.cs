using System;
using System.Collections.Generic;

namespace OpenAigo.App
{
    /// <summary>解析出来的命令行。</summary>
    public sealed class Options
    {
        /// <summary>store.json 的路径；默认 %APPDATA%\openAigo\store.json。</summary>
        public string Store;

        /// <summary>要打开的主题，按 id 或名字；null 表示打开上次用的那个。</summary>
        public string Theme;

        /// <summary>只在本次运行生效的语言标识（zh-cn、en、zh-tw、ko）。</summary>
        public string Language;

        /// <summary>隐藏启动、只留托盘；Run 注册表项用的就是这个。</summary>
        public bool Tray;

        /// <summary>让已经在跑的实例退出，然后自己退出。</summary>
        public bool Quit;

        /// <summary>把协议收发写进日志。</summary>
        public bool Trace;

        /// <summary>将当前单文件程序安装/更新到系统目录（C:\Program Files\openAigo）。</summary>
        public bool Install;

        /// <summary>卸载系统目录中的 openAigo（默认保留 %APPDATA%\openAigo）。</summary>
        public bool Uninstall;

        /// <summary>静默模式（配合 --install / --uninstall 使用，不弹交互窗口）。</summary>
        public bool Quiet;

        /// <summary>卸载时同时删除 %APPDATA%\openAigo 主题与配置（仅配合 --uninstall）。</summary>
        public bool DeleteData;

        /// <summary>安装时禁用开机自启（配合 --install --quiet）。</summary>
        public bool NoStartup;

        /// <summary>安装时不创建桌面快捷方式（配合 --install --quiet）。</summary>
        public bool NoDesktopShortcut;

        /// <summary>安装时从官方 AIGO 目录（%APPDATA%\aigo）导入主题与素材（配合 --install --quiet）。</summary>
        public bool ImportOfficial;

        private static readonly Dictionary<string, Action<Options, string>> Flags =
            new Dictionary<string, Action<Options, string>>
            {
                { "--store", (o, v) => o.Store = v },
                { "--theme", (o, v) => o.Theme = v },
                { "--lang", (o, v) => o.Language = v },
            };

        private static readonly Dictionary<string, Action<Options>> Switches =
            new Dictionary<string, Action<Options>>
            {
                { "--tray", o => o.Tray = true },
                { "--exit", o => o.Quit = true },
                { "--trace", o => o.Trace = true },
                { "--install", o => o.Install = true },
                { "--uninstall", o => o.Uninstall = true },
                { "--quiet", o => o.Quiet = true },
                { "--delete-data", o => o.DeleteData = true },
                { "--no-startup", o => o.NoStartup = true },
                { "--no-desktop-shortcut", o => o.NoDesktopShortcut = true },
                { "--import-official", o => o.ImportOfficial = true },
            };

        /// <summary>读 <paramref name="args"/>；不认识的参数只报出来，不当致命错误。</summary>
        public static Options Parse(string[] args)
        {
            Options options = new Options();
            for (int i = 0; i < args.Length; i++)
            {
                Action<Options, string> take;
                if (Flags.TryGetValue(args[i], out take))
                {
                    if (i + 1 < args.Length) take(options, args[++i]);
                    continue;
                }

                Action<Options> flip;
                if (Switches.TryGetValue(args[i], out flip)) { flip(options); continue; }

                Console.Error.WriteLine("未知参数：" + args[i]);
            }
            return options;
        }
    }
}

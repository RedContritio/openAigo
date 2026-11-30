using System;
using System.Collections.Generic;

namespace Aigo.App
{
    /// <summary>解析出来的命令行。</summary>
    public sealed class Options
    {
        /// <summary>store.json 的路径；默认 %APPDATA%\aigo\store.json。</summary>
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

// 官方客户端的文案表，键就是渲染器用的那套键。
//
// LangTable.cs 存的是表本身（由 `aigo-re lang gen` 从 tools/aigo-re 里的 data/i18n.json 生成）。
// 这个文件负责查表、持久化语言选择，以及语言切换后重刷整棵控件树。
//
// 调用点传的键，跟官方渲染器传给 `t()` 的点分键一模一样：
//
//     NameLabel.Text = Lang.T("theme.controlName");
//
// 还没有键的字符串照样能用：T() 回落到别名表，别名表把任意语言下的任何官方文案映射回它的键，
// 所以编辑器对那段文字仍然说官方的原话。

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OpenAigo.Hardware;
using OpenAigo.Render;
using OpenAigo.Transport;

using OpenAigo.Core;
namespace OpenAigo.App
{
    public static class Lang
    {
        /// <summary>官方的语言标识，与渲染器的 message 对象一致。</summary>
        public const string ZhCn = "zh-cn";
        public const string En = "en";
        public const string ZhTw = "zh-tw";
        public const string Ko = "ko";

        // 编辑器目前只有一个简/繁开关，旧名字继续可用。
        public const string Simplified = ZhCn;
        public const string Traditional = ZhTw;

        private static Dictionary<string, string[]> _table;
        private static Dictionary<string, string> _alias;
        private static string _mode = ZhCn;

        /// <summary>当前界面语言，取值为上面那几个语言常量之一。</summary>
        public static string Mode { get { return _mode; } }

        public static bool IsTraditional { get { return _mode == ZhTw; } }

        /// <summary>按表里列的顺序给出语言标识。</summary>
        public static IList<string> Locales { get { return Array.AsReadOnly(LangTable.Locales); } }

        /// <summary>语言标识的显示名。</summary>
        public static string LocaleName(string locale)
        {
            switch (locale)
            {
                case ZhCn: return "简体中文";
                case En: return "English";
                case ZhTw: return "繁體中文";
                case Ko: return "한국어";
                default: return locale;
            }
        }

        private static readonly object InitLock = new object();

        private static Dictionary<string, string[]> Table
        {
            get
            {
                if (_table == null) Build();
                return _table;
            }
        }

        private static Dictionary<string, string> Alias
        {
            get
            {
                if (_alias == null) Build();
                return _alias;
            }
        }

        private static void Build()
        {
            lock (InitLock)
            {
                if (_table != null) return;
                Dictionary<string, string[]> table = new Dictionary<string, string[]>(480);
                string[] lines = LangTable.Rows.Split('\n');
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i].TrimEnd('\r');
                    if (line.Length == 0) continue;
                    string[] cells = line.Split('\t');
                    if (cells.Length != LangTable.Locales.Length + 1) continue;
                    string key = Unescape(cells[0]);
                    string[] values = new string[cells.Length - 1];
                    for (int j = 0; j < values.Length; j++) values[j] = Unescape(cells[j + 1]);
                    table[key] = values;
                }

                Dictionary<string, string> alias = new Dictionary<string, string>(table.Count * 4);
                string[] aliasLines = LangTable.Aliases.Split('\n');
                for (int i = 0; i < aliasLines.Length; i++)
                {
                    string line = aliasLines[i].TrimEnd('\r');
                    int tab = line.IndexOf('\t');
                    if (tab <= 0) continue;
                    alias[Unescape(line.Substring(0, tab))] = Unescape(line.Substring(tab + 1));
                }
                _alias = alias;
                _table = table;
            }
        }

        private static string Unescape(string s)
        {
            return s.IndexOf("\\n", StringComparison.Ordinal) >= 0 ? s.Replace("\\n", "\n") : s;
        }

        /// <summary>
        /// 一个官方键在当前语言下的文字；也可以直接给任意语言下的官方原文。认不出来就原样返回。
        /// </summary>
        public static string T(string key)
        {
            if (string.IsNullOrEmpty(key)) return key;
            Dictionary<string, string[]> table = Table;
            string[] values;
            if (table.TryGetValue(key, out values)) return Column(values);
            string mapped;
            if (Alias.TryGetValue(key, out mapped) && table.TryGetValue(mapped, out values)) return Column(values);
            return key;
        }

        /// <summary>T(key) 之后再套一次 String.Format。</summary>
        public static string T(string key, params object[] args)
        {
            string text = T(key);
            return args == null || args.Length == 0 ? text : string.Format(text, args);
        }

        private static string Column(string[] values)
        {
            int i = Array.IndexOf(LangTable.Locales, _mode);
            if (i < 0) i = 0;
            return values[i];
        }

        /// <summary>
        /// 把一个已解析的窗口里所有认得出的文案换到当前语言。匹配走别名表，所以两个方向不需要
        /// 第二份事实来源。
        /// </summary>
        public static void Apply(DependencyObject root)
        {
            if (root == null) return;
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++) Apply(VisualTreeHelper.GetChild(root, i));

            TextBlock block = root as TextBlock;
            if (block != null) block.Text = Flip(block.Text);

            ContentControl content = root as ContentControl;
            if (content != null)
            {
                string text = content.Content as string;
                if (text != null) content.Content = Flip(text);
            }
        }

        private static string Flip(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            // 官方标记里面板标题写的是 `" " + t(key)`，所以一个标签可能带着字典里永远不会有的
            // 前导空格；保留空白，只翻中间那一段。
            string core = text.Trim();
            if (core.Length == 0) return text;
            string key;
            if (!Alias.TryGetValue(core, out key)) return text;
            string[] values;
            if (!Table.TryGetValue(key, out values)) return text;
            string translated = Column(values);
            if (core.Length == text.Length) return translated;
            int lead = text.Length - text.TrimStart().Length;
            int tail = text.Length - text.TrimEnd().Length;
            StringBuilder sb = new StringBuilder(text.Length + translated.Length);
            sb.Append(text, 0, lead).Append(translated).Append(text, text.Length - tail, tail);
            return sb.ToString();
        }

        private static string ConfigPath
        {
            get { return Path.Combine(MediaLib.AppDataRoot(), "editor.json"); }
        }

        /// <summary>读回上次保存的语言，没有就默认简体。</summary>
        public static void Load()
        {
            try
            {
                if (!File.Exists(ConfigPath)) return;
                Dictionary<string, object> config =
                    Json.Parse(File.ReadAllText(ConfigPath, Encoding.UTF8)) as Dictionary<string, object>;
                if (config == null) return;
                string saved = J.Str(config, "lang");
                if (Array.IndexOf(LangTable.Locales, saved) >= 0) _mode = saved;
            }
            catch (Exception)
            {
                // 配置坏了也不能把编辑器卡住：退回简体。
                _mode = ZhCn;
            }
        }

        public static void Save()
        {
            try
            {
                Directory.CreateDirectory(MediaLib.AppDataRoot());
                StringBuilder sb = new StringBuilder();
                sb.Append("{\n  \"lang\": \"").Append(_mode).Append("\"\n}\n");
                File.WriteAllText(ConfigPath, sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception) { }
        }

        /// <summary>强制切到某个语言；命令行和切换按钮都用它。</summary>
        public static void SetMode(string mode)
        {
            SetMode(mode, true);
        }

        /// <summary>
        /// 强制切到某个语言。命令行跑验证时 <paramref name="persist"/> 传 false，
        /// 免得一次核对把用户存下的选择改掉。
        /// </summary>
        public static void SetMode(string mode, bool persist)
        {
            _mode = Array.IndexOf(LangTable.Locales, mode) >= 0 ? mode : ZhCn;
            if (persist) Save();
        }

        /// <summary>按表里的顺序切到下一个语言。</summary>
        public static void Toggle()
        {
            int i = Array.IndexOf(LangTable.Locales, _mode);
            SetMode(LangTable.Locales[(i + 1) % LangTable.Locales.Length]);
        }
    }
}

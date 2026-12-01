// LangTable —— 官方客户端的文案表，原样搬过来。
//
// 两张表以 UTF-8 制表符分隔的文本放在本文件旁边：
//
//   strings.tsv   key <TAB> zh <TAB> en <TAB> zh-tw <TAB> ko
//   aliases.tsv   各语言下的措辞 <TAB> 规范的键
//
// 它们由 `aigo-re lang gen` 从 tools/aigo-re 里的 data/i18n.json 生成，而 i18n.json 是
// `aigo-re lang extract` 从官方 bundle 的 message 对象抽出来的。
// 不要手改这两张表，重跑生成器。
//
// 键就是官方渲染器传给 `t()` 的那套点分路径，所以调用点读的跟官方读的是同一个键。

using System;
using System.IO;
using System.Reflection;
using System.Text;

namespace OpenAigo.App
{
    public static class LangTable
    {
        /// <summary>按列顺序排列的语言标识。</summary>
        public static readonly string[] Locales = { "zh-cn", "en", "zh-tw", "ko" };

        /// <summary>制表符分隔的键表；列布局见文件头。</summary>
        public static string Rows { get { return _rows ?? (_rows = Read("strings.tsv")); } }

        /// <summary>各语言措辞到规范键的映射，一行一条。</summary>
        public static string Aliases { get { return _aliases ?? (_aliases = Read("aliases.tsv")); } }

        private static string _rows;
        private static string _aliases;

        private static string Read(string fileName)
        {
            Assembly asm = typeof(LangTable).Assembly;
            using (Stream s = asm.GetManifestResourceStream("OpenAigo.Lang." + fileName))
            {
                if (s == null) throw new InvalidOperationException(fileName + " 未嵌入");
                using (StreamReader r = new StreamReader(s, Encoding.UTF8))
                    return r.ReadToEnd();
            }
        }
    }
}

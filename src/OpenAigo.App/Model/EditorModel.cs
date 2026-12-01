// EditorModel —— store 的序列化，以及围着它转的几个小工具。
//
// 原来长在 3300 行的窗口文件里，拆出来是为了让持久化层（StoreFile）能脱离 WPF 单独构建和验证：
// JsonOut 把树写回去，Previews 重画主题缩略图，Kinds 把控件类型映射成它的标题。

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

using OpenAigo.Core;
using OpenAigo.Render;
using OpenAigo.Hardware;
using OpenAigo.Transport;
namespace OpenAigo.App
{
    public static class JsonOut
    {
        public static string Write(object value)
        {
            return Json.Write(value, indented: true);
        }
    }


    /// <summary>
    /// 主题缩略图。官方客户端给每个主题存一张渲染好的 PNG，路径在 `osd.path`、同一张图的
    /// base64 在 `osd.pathData`，它界面里的主题列表显示的就是这张图。只重写控件树的编辑会
    /// 把缩略图留在旧状态，所以保存时必须重画。
    /// </summary>
    public static class Previews
    {
        /// <summary>客户端存放生成缩略图的地方（过滤路径穿越与非法文件名字符）。</summary>
        public static string PathFor(string id)
        {
            string dir = Path.Combine(MediaLib.AppDataRoot(), "media", "theme");
            Directory.CreateDirectory(dir);
            string safe = SanitizeFileToken(id, "theme");
            string full = Path.GetFullPath(Path.Combine(dir, safe + ".png"));
            if (!MediaLib.IsInsideDirectory(full, dir))
                full = Path.Combine(dir, "theme.png");
            return full;
        }

        private static string SanitizeFileToken(string raw, string fallback)
        {
            if (string.IsNullOrWhiteSpace(raw)) return fallback;
            StringBuilder sb = new StringBuilder(raw.Length);
            foreach (char c in raw.Trim())
            {
                if ((c >= '0' && c <= '9') || (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z')
                    || c == '_' || c == '-')
                    sb.Append(c);
            }
            return sb.Length > 0 ? sb.ToString() : fallback;
        }

        /// <summary>重画一个主题的缩略图，返回它的路径；传入实时 <paramref name="metrics"/> 避免读数全是占位符。</summary>
        public static string Refresh(Dictionary<string, object> theme, Metrics metrics = null)
        {
            string id = J.Str(theme, "id");
            if (id.Length == 0) return null;
            string file = PathFor(id);
            using (System.Drawing.Bitmap bmp = Renderer.RenderTheme(theme, metrics ?? new Metrics()))
            {
                bmp.Save(file, System.Drawing.Imaging.ImageFormat.Png);
            }
            Dictionary<string, object> osd = J.Get(theme, "osd");
            if (osd == null) { osd = new Dictionary<string, object>(); theme["osd"] = osd; }
            osd["path"] = file;
            osd["pathData"] = "data:image/png;base64," +
                Convert.ToBase64String(File.ReadAllBytes(file));
            return file;
        }
    }

    /// <summary>官方编辑器注册的那七种形状，以及它们的默认值。</summary>
    public static class Kinds
    {
        public sealed class Kind
        {
            public string Type;
            public string Title;
            public string Shape;
        }

        public static readonly Kind[] All = new Kind[]
        {
            new Kind { Type = "text",  Title = Lang.T("theme.text"),  Shape = "text-node" },
            new Kind { Type = "data",  Title = Lang.T("theme.data"),  Shape = "number-text-node" },
            new Kind { Type = "arc",   Title = Lang.T("theme.arc"),   Shape = "doughnut-node" },
            new Kind { Type = "chart", Title = Lang.T("theme.chart"), Shape = "chart-node" },
            new Kind { Type = "bar",   Title = Lang.T("theme.bar"),   Shape = "process-bar-node" },
            new Kind { Type = "img",   Title = Lang.T("theme.img"),   Shape = "img-node" },
            new Kind { Type = "line",  Title = Lang.T("theme.line"),  Shape = "line-node" },
        };

        /// <summary>
        /// 新控件的默认属性，抄自随包发布的编辑器自己的模板（取法：`aigo-re js component <组件名>`）。
        /// </summary>
        public static Dictionary<string, object> Template(string type, int canvasW, int canvasH)
        {
            // 与官方默认值逐字段一致，取自 themeData-f850a538.js 末尾那几个对象字面量
            // （左列是压缩后的变量名，右列是它对应的控件种类）：
            //
            //   H 文本   J 数据   G 弧形条   X 状态条   K 图表   Q 图片   Y 分割线
            //
            // 数字 `type` 本身也是默认值的一部分，官方客户端有些逻辑按它走，所以这里一并带着。
            Dictionary<string, object> p = new Dictionary<string, object>();
            p["controlName"] = "";
            p["x"] = 10.0;
            p["y"] = 10.0;
            switch (type)
            {
                case "text":
                    p["content"] = "添加文本";
                    p["fontFamily"] = "Alibaba-PuHuiTi-Medium";
                    p["fontSize"] = 52.0;
                    p["textColor"] = "rgba(255, 255, 255, 1)";
                    p["italic"] = false;
                    p["writeMode"] = "horizontal-tb";
                    p["bold"] = false;
                    p["underline"] = false;
                    p["rotate"] = 0.0;
                    p["type"] = 0.0;
                    break;
                case "data":
                    p["source"] = "Time";
                    p["fontFamily"] = "Alibaba-PuHuiTi-Medium";
                    p["opacity"] = 1.0;
                    p["fontSize"] = 52.0;
                    p["textColor"] = "rgba(255, 255, 255, 1)";
                    p["writeMode"] = "horizontal-tb";
                    p["italic"] = false;
                    p["bold"] = false;
                    p["underline"] = false;
                    p["rotate"] = 0.0;
                    p["type"] = 1.0;
                    break;
                case "arc":
                    p["source"] = "CPU Temperature";
                    p["sizeWidth"] = 140.0;
                    p["sizeHeight"] = 140.0;
                    p["radius"] = 80.0;
                    p["width"] = 20.0;
                    p["angleStart"] = 0.0;
                    p["angleEnd"] = 360.0;
                    p["minValue"] = 0.0;
                    p["maxValue"] = 100.0;
                    p["startColor"] = "rgb(206, 19, 19)";
                    p["endColor"] = "rgb(206, 19, 19)";
                    p["bgColor"] = "#ccc";
                    p["type"] = 2.0;
                    p["cornerRadius"] = false;
                    break;
                case "bar":
                    p["source"] = "CPU Temperature";
                    p["cornerRadius"] = 0.0;
                    p["width"] = 100.0;
                    p["height"] = 20.0;
                    p["startColor"] = "rgb(206, 19, 19)";
                    p["endColor"] = "rgb(206, 19, 19)";
                    p["bgColor"] = "#ccc";
                    p["rotate"] = 0.0;
                    p["minValue"] = 0.0;
                    p["maxValue"] = 100.0;
                    p["type"] = 3.0;
                    p["italicAngle"] = 0.0;
                    break;
                case "chart":
                    p["source"] = "CPU Temperature";
                    p["width"] = 200.0;
                    p["height"] = 100.0;
                    p["lineColor"] = "rgba(0,0,0,1)";
                    p["rotate"] = 0.0;
                    p["chartType"] = "line";
                    p["maxTickCount"] = 10.0;
                    p["lineWidth"] = 2.0;
                    p["maxValue"] = 100.0;
                    p["showGrid"] = true;
                    p["type"] = 4.0;
                    break;
                case "img":
                    p["width"] = 100.0;
                    p["height"] = 100.0;
                    p["rotate"] = 0.0;
                    p["maxValue"] = 100.0;
                    p["base64"] = "";
                    p["opacity"] = 100.0;
                    p["type"] = 5.0;
                    break;
                case "line":
                    p["width"] = 100.0;
                    p["height"] = 2.0;
                    p["rotate"] = 0.0;
                    p["type"] = 6.0;
                    break;
            }
            p["enableMove"] = false;

            // 每个存下来的控件都带的记账字段（不属于默认模板）：它是画在多大的画布上的，
            // 以及拖动的边界。
            p["canvasProperties"] = Box(canvasW, canvasH);
            p["coordBoundary"] = Boundary(canvasW, canvasH);
            p["valueChangeType"] = "none";
            p["screenStatus"] = "butt";
            return p;
        }

        private static Dictionary<string, object> Box(int w, int h)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["width"] = (double)w;
            d["height"] = (double)h;
            return d;
        }

        private static Dictionary<string, object> Boundary(int w, int h)
        {
            Dictionary<string, object> max = new Dictionary<string, object>();
            max["x"] = (double)w;
            max["y"] = (double)h;
            Dictionary<string, object> min = new Dictionary<string, object>();
            min["x"] = 0.0;
            min["y"] = 0.0;
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["max"] = max;
            d["min"] = min;
            return d;
        }

        public static string Title(string type)
        {
            foreach (Kind k in All) if (k.Type == type) return k.Title;
            return type;
        }
    }
}

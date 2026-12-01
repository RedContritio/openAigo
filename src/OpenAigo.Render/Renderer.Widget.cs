// 文字对比度、进度条、图片与线条控件。

using OpenAigo.Core;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace OpenAigo.Render;

public static partial class Renderer
{
    /// <summary>
    /// 字形抗锯齿用的 GDI+ 文字对比度（gamma）。GDI+ 默认是 4；拿三帧抓图扫 0..12，
    /// 10 略微更好（两级以内的字形像素占 69.1%，默认值只有 68.1%），说明参考实现
    /// 的 gamma 曲线比 GDI+ 默认的稍陡。
    /// </summary>
    public static uint TextContrast = 10;

    [DllImport("gdiplus.dll", ExactSpelling = true)]
    private static extern int GdipSetTextContrast(IntPtr graphics, uint contrast);

    /// <summary><see cref="Graphics"/> 背后的 GpGraphics 指针：它是私有字段，没有公开取值途径。</summary>
    private static readonly FieldInfo NativeGraphicsField =
        typeof(Graphics).GetField("nativeGraphics", BindingFlags.Instance | BindingFlags.NonPublic);

    private static void SetTextContrast(Graphics g, uint contrast)
    {
        if (NativeGraphicsField == null) return;
        IntPtr native = (IntPtr)NativeGraphicsField.GetValue(g);
        if (native == IntPtr.Zero) return;
        GdipSetTextContrast(native, contrast);
    }

    // 存储里 type 既有形状名也有编号，两种写法都认，免得手写的主题静默画不出东西。
    public static string WidgetKind(string rawType)
    {
        string t = (rawType ?? "").Trim().ToLowerInvariant();
        switch (t)
        {
            case "text": case "text-node": case "0": return "text";
            case "data": case "number-text": case "number-text-node":
            case "numbertext": case "1": return "data";
            case "arc": case "doughnut": case "doughnut-node": case "2": return "arc";
            case "bar": case "process-bar": case "process-bar-node":
            case "processbar": case "3": return "bar";
            case "chart": case "chart-node": case "4": return "chart";
            case "img": case "image": case "img-node": case "5": return "img";
            case "line": case "rule": case "line-node": case "bgline": case "6": return "line";
            default: return t;
        }
    }

    private static string WidgetKind(Dictionary<string, object> w)
    {
        return WidgetKind(J.Str(w, "type"));
    }

    /// <summary>统一解析 0..1 小数或 0..100 百分比不透明度，返回 [0, 1]（确保 1.0 表示 100% 不透明）。</summary>
    public static float ReadOpacity(Dictionary<string, object> p)
    {
        if (p == null || !p.ContainsKey("opacity")) return 1f;
        float op = J.F(p, "opacity", 100f);
        if (float.IsNaN(op) || float.IsInfinity(op)) return 1f;
        if (op <= 0f) return 0f;
        if (op <= 1f) return op;
        return Math.Min(1f, op / 100f);
    }

    private static Color ApplyOpacity(Color c, float opacity)
    {
        if (opacity >= 0.999f) return c;
        return Color.FromArgb((int)Math.Round(c.A * Math.Max(0f, opacity)), c.R, c.G, c.B);
    }

    /// <summary>复刻官方的 `processBar` 控件（transform-origin: top left + 外轨圆角 Clip + 内层圆角填充）。</summary>
    private static void DrawProcessBar(Graphics g, Dictionary<string, object> p, Metrics m, float scale)
    {
        float w = J.F(p, "width", 100) * scale;
        float h = J.F(p, "height", 20) * scale;
        if (float.IsNaN(w) || float.IsInfinity(w) || float.IsNaN(h) || float.IsInfinity(h)
            || w <= 0 || h <= 0 || w > 16384 || h > 16384) return;
        float opacity = ReadOpacity(p);
        if (opacity <= 0f) return;
        float radius = J.F(p, "cornerRadius", 0) * scale;
        double vmin = J.Num(p, "minValue", 0);
        double vmax = J.Num(p, "maxValue", 100);
        double v = m.Value(J.Str(p, "source"));
        float frac = (vmax > vmin && !double.IsNaN(v) && !double.IsInfinity(v))
            ? (float)Math.Max(0, Math.Min(1, (v - vmin) / (vmax - vmin)))
            : 0f;
        float px = J.F(p, "x") * scale;
        float py = J.F(p, "y") * scale;
        float angle = Math.Max(-80f, Math.Min(80f, J.F(p, "italicAngle", 0)));
        float shear = (float)Math.Tan(angle * Math.PI / 180.0);
        if (float.IsNaN(shear) || float.IsInfinity(shear)) shear = 0f;

        using (Matrix saved = g.Transform)
        // 对齐官方 protocol.md §5c：transform-origin: top left，skewX(a) 映射 x' = x + tan(a)*y。
        using (Matrix skew = new Matrix(1, 0, shear, 1, px, py))
        {
            g.MultiplyTransform(skew);

            SmoothingMode savedMode = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            try
            {
                using (GraphicsPath box = RoundRect(0, 0, w, h, radius))
                {
                    using (SolidBrush bg = new SolidBrush(ApplyOpacity(J.Color(J.Str(p, "bgColor"), Color.Gray), opacity)))
                        g.FillPath(bg, box);

                    float fillW = w * frac;
                    if (fillW > 0.5f)
                    {
                        // 先按外轨圆角路径 Clip（等效官方 CSS overflow:hidden），防止低占比时内层小圆角顶出外轨大圆角。
                        using (Region savedClip = g.Clip)
                        {
                            try
                            {
                                g.SetClip(box, CombineMode.Intersect);
                                using (GraphicsPath fill = RoundRect(0, 0, fillW, h, radius))
                                using (LinearGradientBrush br = new LinearGradientBrush(
                                    new PointF(0, 0), new PointF(w, 0),
                                    ApplyOpacity(J.Color(J.Str(p, "startColor"), Color.Lime), opacity),
                                    ApplyOpacity(J.Color(J.Str(p, "endColor"), Color.Red), opacity)))
                                    g.FillPath(br, fill);
                            }
                            finally
                            {
                                g.Clip = savedClip;
                            }
                        }
                    }
                }
            }
            finally
            {
                g.SmoothingMode = savedMode;
                g.Transform = saved;
            }
        }
    }

    private static GraphicsPath RoundRect(float x, float y, float w, float h, float r)
    {
        GraphicsPath path = new GraphicsPath();
        if (r <= 0)
        {
            path.AddRectangle(new RectangleF(x, y, w, h));
            return path;
        }
        float d = Math.Min(r * 2, Math.Min(w, h));
        path.AddArc(x, y, d, d, 180, 90);
        path.AddArc(x + w - d, y, d, d, 270, 90);
        path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
        path.AddArc(x, y + h - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    // 键是 base64 负载的 SHA256；位图由渲染层自己持有并释放，受 ImageLock 保护。
    private static readonly object ImageLock = new object();
    private static readonly Dictionary<string, Bitmap> ImageCache =
        new Dictionary<string, Bitmap>(StringComparer.Ordinal);
    private static readonly Queue<string> ImageCacheOrder = new Queue<string>();

    private const int ImageCacheLimit = 48;

    /// <summary>在 <see cref="ImageLock"/> 内解码并缓存位图，按真正 FIFO 顺序淘汰，避免 Dictionary 0号槽抖动。</summary>
    private static Bitmap DecodeImageLocked(string base64)
    {
        string key;
        using (SHA256 sha = SHA256.Create())
            key = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(base64)));
        Bitmap cached;
        if (ImageCache.TryGetValue(key, out cached)) return cached;
        Bitmap bmp;
        try
        {
            int comma = base64.IndexOf(',');
            byte[] raw = Convert.FromBase64String(comma >= 0 ? base64.Substring(comma + 1) : base64);
            // GDI+ 要求流在 Bitmap 存活期间保持打开；先拷成独立内存位图再关流。
            using (MemoryStream stream = new MemoryStream(raw))
            using (Bitmap tmp = new Bitmap(stream))
                bmp = new Bitmap(tmp);
        }
        catch (Exception)
        {
            return null;
        }
        while (ImageCache.Count >= ImageCacheLimit && ImageCacheOrder.Count > 0)
        {
            string oldest = ImageCacheOrder.Dequeue();
            Bitmap dead;
            if (ImageCache.TryGetValue(oldest, out dead))
            {
                dead.Dispose();
                ImageCache.Remove(oldest);
            }
        }
        ImageCache[key] = bmp;
        ImageCacheOrder.Enqueue(key);
        return bmp;
    }

    /// <summary>复刻官方的 `img` 控件：一张 base64 图，按 `opacity` 百分比叠上去（0..100，不是 0..1）。</summary>
    private static void DrawImage(Graphics g, Dictionary<string, object> p, float scale)
    {
        string data = J.Str(p, "base64");
        float w = J.F(p, "width", 50) * scale;
        float h = J.F(p, "height", 50) * scale;
        if (string.IsNullOrEmpty(data) || float.IsNaN(w) || float.IsInfinity(w)
            || float.IsNaN(h) || float.IsInfinity(h) || w <= 0 || h <= 0 || w > 16384 || h > 16384) return;
        float opacity = ReadOpacity(p);
        if (opacity <= 0f) return;
        Rectangle dst = new Rectangle((int)(J.F(p, "x") * scale), (int)(J.F(p, "y") * scale), (int)w, (int)h);

        lock (ImageLock)
        {
            Bitmap bmp = DecodeImageLocked(data);
            if (bmp == null) return;
            using (ImageAttributes ia = new ImageAttributes())
            {
                if (opacity < 1f)
                    ia.SetColorMatrix(new ColorMatrix { Matrix33 = opacity });
                g.DrawImage(bmp, dst, 0, 0, bmp.Width, bmp.Height, GraphicsUnit.Pixel, ia);
            }
        }
    }

    /// <summary>复刻官方的 `bgLine` 控件：一条纯 azure 的横线，画在最底层。</summary>
    private static void DrawRule(Graphics g, Dictionary<string, object> p, float scale)
    {
        float w = J.F(p, "width", 100) * scale;
        float h = J.F(p, "height", 2) * scale;
        float opacity = ReadOpacity(p);
        if (float.IsNaN(w) || float.IsInfinity(w) || float.IsNaN(h) || float.IsInfinity(h)
            || w <= 0 || h <= 0 || w > 16384 || h > 16384 || opacity <= 0f) return;
        using (SolidBrush br = new SolidBrush(ApplyOpacity(Color.Azure, opacity)))
            g.FillRectangle(br, J.F(p, "x") * scale, J.F(p, "y") * scale, w, h);
    }
}

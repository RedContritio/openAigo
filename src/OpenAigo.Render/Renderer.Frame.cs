// 主题与单帧渲染入口、主题文件加载。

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
    /// <summary>把主题的 OSD 层画到一张透明位图上；返回的位图归调用方所有。</summary>
    public static Bitmap RenderTheme(Dictionary<string, object> theme, Metrics m)
    {
        return RenderTheme(theme, m, null);
    }

    /// <summary>
    /// 把主题的 OSD 层画到一张透明位图上；若传入的 <paramref name="reuse"/> 尺寸与像素格式匹配则直接复用，
    /// 避免推流线程每秒重复分配/释放 1920×462 非托管 GDI+ 位图。
    /// </summary>
    public static Bitmap RenderTheme(Dictionary<string, object> theme, Metrics m, Bitmap reuse)
    {
        int width = Math.Max(1, Math.Min(8192, (int)J.Num(theme, "width", 1920)));
        int height = Math.Max(1, Math.Min(8192, (int)J.Num(theme, "height", 462)));
        bool ownsBmp = reuse == null
            || reuse.Width != width
            || reuse.Height != height
            || reuse.PixelFormat != PixelFormat.Format32bppArgb;
        Bitmap bmp = ownsBmp ? new Bitmap(width, height, PixelFormat.Format32bppArgb) : reuse;
        try
        {
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextHint;
                try { SetTextContrast(g, TextContrast); }
                catch (Exception) { /* 拿不到原生 Graphics 就沿用 GDI+ 默认 gamma */ }
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;

                List<object> widgets = J.GetArr(J.Get(theme, "osd"), "widget");
                if (widgets == null) return bmp;

                // 绘制顺序：先按 layerIndex（缺失时按官方默认层级），再按声明顺序元组稳定排序（无 int 溢出）。
                List<(double Layer, int Order, Dictionary<string, object> Widget)> keyed =
                    new List<(double, int, Dictionary<string, object>)>(widgets.Count);
                int declOrder = 0;
                foreach (object rawW in widgets)
                {
                    Dictionary<string, object> w = J.Obj(rawW);
                    double layer = w != null && w.ContainsKey("layerIndex")
                        ? J.Num(w, "layerIndex")
                        : DefaultLayerFor(WidgetKind(w));
                    keyed.Add((layer, declOrder++, w));
                }
                keyed.Sort(delegate((double Layer, int Order, Dictionary<string, object> Widget) a,
                                    (double Layer, int Order, Dictionary<string, object> Widget) b)
                {
                    int cmp = a.Layer.CompareTo(b.Layer);
                    return cmp != 0 ? cmp : a.Order.CompareTo(b.Order);
                });
                List<Dictionary<string, object>> ordered = new List<Dictionary<string, object>>(keyed.Count);
                foreach (var kv in keyed) ordered.Add(kv.Widget);

                foreach (Dictionary<string, object> w in ordered)
                {
                    List<object> props = J.GetArr(w, "property");
                    if (props == null || props.Count == 0) continue;
                    Dictionary<string, object> p = J.Obj(props[0]);
                    if (p == null) continue;

                    Dictionary<string, object> canvas = J.Get(p, "canvasProperties");
                    float defCw = (width > 500 || height > 500) ? width / 2f : width;
                    float defCh = (width > 500 || height > 500) ? height / 2f : height;
                    float cw = J.F(canvas, "width", defCw);
                    float ch = J.F(canvas, "height", defCh);
                    if (cw <= 0) cw = defCw;
                    if (ch <= 0) ch = defCh;
                    float scaleX = width / cw;
                    float scaleY = height / ch;
                    float scale = Math.Min(scaleX, scaleY);

                    string type = WidgetKind(w);
                    float rot = J.F(p, "rotate", 0);

                    // 所有控件的旋转统一在此处按控件盒中心施加一次，各绘制方法不再重复旋转。
                    float boxW, boxH;
                    if (type == "bar")
                    {
                        boxW = J.F(p, "width", 100);
                        boxH = J.F(p, "height", 20);
                    }
                    else if (type == "chart")
                    {
                        boxW = J.F(p, "width", 200);
                        boxH = J.F(p, "height", 200);
                    }
                    else if (type == "img")
                    {
                        boxW = J.F(p, "width", 50);
                        boxH = J.F(p, "height", 50);
                    }
                    else if (type == "line")
                    {
                        boxW = J.F(p, "width", 100);
                        boxH = J.F(p, "height", 2);
                    }
                    else if (type == "arc")
                    {
                        float d = 2f * (J.F(p, "radius", 80) + J.F(p, "width", 20));
                        boxW = d;
                        boxH = d;
                    }
                    else
                    {
                        boxW = J.F(p, "sizeWidth", 0);
                        boxH = J.F(p, "sizeHeight", 0);
                        if (rot != 0 && (boxW <= 0 || boxH <= 0))
                        {
                            string sample = type == "data" ? m.Resolve(J.Str(p, "source")) : J.Str(p, "content");
                            double mw, mh;
                            MeasureWidget(p, sample, 1f, out mw, out mh);
                            if (boxW <= 0) boxW = (float)mw;
                            if (boxH <= 0) boxH = (float)mh;
                        }
                    }

                    using (Matrix saved = g.Transform)
                    {
                        try
                        {
                            // 若 canvasProperties 纵横比与主题不一致（如 480x480 放在 1920x462 上），
                            // 将控件锚点按独立 scaleX/scaleY 映射，防止 Y 坐标飞出画布。
                            if (Math.Abs(scaleX - scaleY) > 1e-4f)
                            {
                                float rawX = J.F(p, "x");
                                float rawY = J.F(p, "y");
                                g.TranslateTransform(rawX * (scaleX - scale), rawY * (scaleY - scale));
                            }
                            if (rot != 0 && !float.IsNaN(rot) && !float.IsInfinity(rot))
                            {
                                float cx = (J.F(p, "x") + boxW / 2) * scale;
                                float cy = (J.F(p, "y") + boxH / 2) * scale;
                                g.TranslateTransform(cx, cy);
                                g.RotateTransform(rot);
                                g.TranslateTransform(-cx, -cy);
                            }

                            switch (type)
                            {
                                case "text":
                                    DrawText(g, p, J.Str(p, "content"), scale);
                                    break;
                                case "data":
                                    DrawText(g, p, m.Resolve(J.Str(p, "source")), scale);
                                    break;
                                case "arc":
                                    DrawArc(g, p, m, scale);
                                    break;
                                case "chart":
                                    DrawChart(g, p, m, scale);
                                    break;
                                case "bar":
                                    DrawProcessBar(g, p, m, scale);
                                    break;
                                case "img":
                                    DrawImage(g, p, scale);
                                    break;
                                case "line":
                                    DrawRule(g, p, scale);
                                    break;
                            }
                        }
                        catch (Exception ex)
                        {
                            // 单控件异常隔离：坏参数或损坏图标只跳过当前控件，绝不击穿整帧渲染。
                            J.EmitWarn("widget render skipped (" + type + "): " + ex.Message);
                        }
                        finally
                        {
                            g.Transform = saved;
                        }
                    }
                }
            }
            return bmp;
        }
        catch
        {
            if (ownsBmp) bmp.Dispose();
            throw;
        }
    }

    /// <summary>
    /// 一整帧不透明画面：<paramref name="background"/> 垫在主题 OSD 层下面。
    ///
    /// 实时通道不传 alpha（protocol.md §8c），面板背后也不再合成任何东西，所以单推 OSD 层
    /// 到实时通道，设备上看到的就是黑底上的控件。传输通道正好相反：它只送透明的 OSD 层，
    /// 背景文件由设备自己留着。
    /// </summary>
    /// <param name="background">已经调到位的背景图；null 表示黑底。</param>
    /// <returns>32bpp 位图，归调用方所有。</returns>
    private static double DefaultLayerFor(string kind)
    {
        switch (kind)
        {
            case "line": return 0;
            case "arc": return 50;
            case "bar": return 90;
            default: return 100;
        }
    }

    public static Bitmap RenderFrame(Dictionary<string, object> theme, Metrics m, Bitmap background)
    {
        int width = Math.Max(1, Math.Min(8192, (int)J.Num(theme, "width", 1920)));
        int height = Math.Max(1, Math.Min(8192, (int)J.Num(theme, "height", 462)));
        Bitmap frame = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        try
        {
            using (Graphics g = Graphics.FromImage(frame))
            {
                g.Clear(Color.Black);
                if (background != null)
                    g.DrawImage(background, new Rectangle(0, 0, width, height),
                        0, 0, background.Width, background.Height, GraphicsUnit.Pixel);
                g.CompositingMode = CompositingMode.SourceOver;
                using (Bitmap osd = RenderTheme(theme, m)) g.DrawImageUnscaled(osd, 0, 0);
            }
            return frame;
        }
        catch
        {
            frame.Dispose();
            throw;
        }
    }

    /// <summary>读一个主题库文件，也接受单个裸主题对象；两者都不是就抛错。带共享读与退避重试，避免与编辑器保存发生文件锁冲突。</summary>
    public static List<Dictionary<string, object>> LoadThemes(string path)
    {
        string text = ReadTextSharedWithRetry(path);
        object root = Json.Parse(text);
        Dictionary<string, object> d = J.Obj(root);
        List<object> list = J.GetArr(d, "customizationTheme");
        List<Dictionary<string, object>> outList = new List<Dictionary<string, object>>();
        if (list != null)
        {
            foreach (object o in list)
            {
                Dictionary<string, object> t = J.Obj(o);
                if (t != null) outList.Add(t);
            }
            return outList;
        }
        if (d != null && d.ContainsKey("osd"))
        {
            outList.Add(d);
            return outList;
        }
        throw new InvalidDataException("no customizationTheme[] and not a theme object: " + path);
    }

    private static string ReadTextSharedWithRetry(string path)
    {
        const int MaxAttempts = 5;
        for (int attempt = 0; attempt < MaxAttempts; attempt++)
        {
            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete))
                using (StreamReader sr = new StreamReader(fs, Encoding.UTF8, true))
                {
                    return sr.ReadToEnd();
                }
            }
            catch (IOException) when (attempt + 1 < MaxAttempts)
            {
                System.Threading.Thread.Sleep(35 * (attempt + 1));
            }
        }
        throw new IOException("无法读取主题库（持续被占用）：" + path);
    }
}

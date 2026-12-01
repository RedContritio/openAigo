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
    private static readonly object FontLock = new object();
    private static HashSet<string> _installed;
    private static readonly Dictionary<string, string> _familyAlias =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    private static void EnsureInstalledLocked()
    {
        if (_installed != null) return;
        HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (FontFamily ff in FontFamily.Families)
        {
            using (ff)
            {
                string local = ff.Name;
                if (!string.IsNullOrEmpty(local))
                {
                    names.Add(local);
                    _familyAlias[local] = local;
                }
                // 中文 Windows 下 GDI+ ff.Name 返回“宋体/仿宋/楷体”，而 WPF 字体下拉保存的是英文名（SimSun/FangSong/KaiTi）；
                // 同时索引 en-US (0x0409) 族名并映射回当前系统 GDI+ 实名，避免选中的中文字体静默回退微软雅黑。
                try
                {
                    string en = ff.GetName(0x0409);
                    if (!string.IsNullOrEmpty(en))
                    {
                        names.Add(en);
                        if (!string.IsNullOrEmpty(local) && !_familyAlias.ContainsKey(en))
                            _familyAlias[en] = local;
                    }
                }
                catch (Exception) { }
            }
        }
        _installed = names;
    }

    private static bool IsInstalledLocked(string family)
    {
        EnsureInstalledLocked();
        return _installed.Contains(family);
    }

    // 字体按 族名/字号/样式 缓存，句柄由渲染层自己持有与释放，受 FontLock 保护；独立队列维护真正 FIFO 顺序。
    private static readonly Dictionary<string, Font> FontCache =
        new Dictionary<string, Font>(StringComparer.Ordinal);
    private static readonly Queue<string> FontCacheOrder = new Queue<string>();

    /// <summary>与图片缓存一样设上限：一个主题不能无限长句柄。</summary>
    private const int FontCacheLimit = 64;

    /// <summary>公开给测试验证系统字体族名（含中英文双语名）解析结果。</summary>
    public static string ResolveFontFamily(string raw)
    {
        lock (FontLock) return ResolveFamilyLocked(raw);
    }

    private static string ResolveFamilyLocked(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return FallbackFamily;
        string fam = raw.Trim();
        EnsureInstalledLocked();
        string mapped;
        if (_familyAlias.TryGetValue(fam, out mapped)) return mapped;
        if (IsInstalledLocked(fam)) return fam;
        if (fam.StartsWith("阿里巴巴普惠体", StringComparison.OrdinalIgnoreCase)
            || fam.StartsWith("Alibaba-PuHuiTi", StringComparison.OrdinalIgnoreCase)
            || fam.StartsWith("Alibaba PuHuiTi", StringComparison.OrdinalIgnoreCase))
        {
            bool wantMedium = fam.IndexOf("Medium", StringComparison.OrdinalIgnoreCase) >= 0;
            string[] candidates = wantMedium
                ? new string[] {
                    "Alibaba PuHuiTi 3.0 Medium", "Alibaba PuHuiTi 2.0 Medium", "Alibaba PuHuiTi M",
                    "阿里巴巴普惠体 3.0 Medium", "阿里巴巴普惠体 M",
                    "Alibaba PuHuiTi 3.0", "Alibaba PuHuiTi 2.0", "Alibaba PuHuiTi",
                    "阿里巴巴普惠体 3.0", "阿里巴巴普惠体 2.0", "阿里巴巴普惠体"
                }
                : new string[] {
                    "Alibaba PuHuiTi 3.0", "Alibaba PuHuiTi 2.0", "Alibaba PuHuiTi",
                    "阿里巴巴普惠体 3.0", "阿里巴巴普惠体 2.0", "阿里巴巴普惠体"
                };
            foreach (string c in candidates)
                if (IsInstalledLocked(c)) return c;
        }
        return FallbackFamily;
    }

    private static bool IsVertical(Dictionary<string, object> p)
    {
        string mode = J.Str(p, "writeMode");
        return mode.StartsWith("vertical", StringComparison.OrdinalIgnoreCase);
    }

    private static Font MakeFontLocked(Dictionary<string, object> p, float scale, float defSize)
    {
        string fam = ResolveFamilyLocked(J.Str(p, "fontFamily", FallbackFamily));
        float size = J.F(p, "fontSize", defSize) * scale;
        if (float.IsNaN(size) || float.IsInfinity(size) || size < 1f) size = Math.Max(1f, defSize * Math.Max(0.1f, scale));
        if (size > 2000f) size = 2000f;
        FontStyle st = FontStyle.Regular;
        if (J.Bool(p, "bold")) st |= FontStyle.Bold;
        if (J.Bool(p, "italic")) st |= FontStyle.Italic;
        if (J.Bool(p, "underline")) st |= FontStyle.Underline;

        string key = fam + "|" + size.ToString("R", CultureInfo.InvariantCulture) + "|" + (int)st;
        Font cached;
        if (FontCache.TryGetValue(key, out cached)) return cached;

        Font font;
        try { font = new Font(fam, size, st, GraphicsUnit.Pixel); }
        catch { font = new Font(FallbackFamily, size, st, GraphicsUnit.Pixel); }

        while (FontCache.Count >= FontCacheLimit && FontCacheOrder.Count > 0)
        {
            string oldest = FontCacheOrder.Dequeue();
            Font dead;
            if (FontCache.TryGetValue(oldest, out dead))
            {
                dead.Dispose();
                FontCache.Remove(oldest);
            }
        }
        FontCache[key] = font;
        FontCacheOrder.Enqueue(key);
        return font;
    }

    /// <summary>
    /// 量一个文字控件的内容尺寸，单位是画布像素。用渲染器实际绘制时的同一款字体量，
    /// 与选中框、命中测试共用同一套数字。
    /// </summary>
    public static void MeasureWidget(Dictionary<string, object> p, string content, float scale,
        out double width, out double height)
    {
        width = height = 0;
        if (p == null) return;
        lock (FontLock)
        {
            Font font = MakeFontLocked(p, scale, 20);
            if (font == null) return;
            // MeasureString 要一个 Graphics；1×1 的临时画布就够，比陪它跑一次渲染便宜得多。
            using (Bitmap scratch = new Bitmap(1, 1))
            using (Graphics g = Graphics.FromImage(scratch))
            using (StringFormat fmt = (StringFormat)StringFormat.GenericTypographic.Clone())
            {
                fmt.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
                if (IsVertical(p)) fmt.FormatFlags |= StringFormatFlags.DirectionVertical;
                SizeF size = g.MeasureString(content ?? "", font, PointF.Empty, fmt);
                width = size.Width;
                height = size.Height;
            }
        }
    }

    /// <summary>没装的字体在这台机器上被 Chromium 换成哪一款。</summary>
    private const string FallbackFamily = "Microsoft YaHei";

    /// <summary>
    /// 字形光栅化方式。纯 AntiAlias 与抓帧里 Chromium 的 DirectWrite 输出最接近：
    /// 两级以内匹配的字形像素占 68%，grid fitting 是 65%，ClearType 只有 56%——
    /// grid fitting 把笔杆吸附到整像素，而这里的 DirectWrite 恰恰不这么做。
    /// </summary>
    public static System.Drawing.Text.TextRenderingHint TextHint =
        System.Drawing.Text.TextRenderingHint.AntiAlias;

    public const int TextEngineGdiPlus = 0;
    public const int TextEngineDWrite = 1;

    /// <summary>
    /// 用哪套引擎做字形光栅化。默认 GDI+，因为它量得更准：三帧抓图里 `AntiAlias` 配
    /// contrast 10 有 69.1% 的字形像素落在两级以内，而 DirectWrite 自己的字形运行分析
    /// 最好也只有 65.6%（NATURAL_SYMMETRIC）、最差 62.7%（GDI_CLASSIC）。
    /// 也就是说参考实现并不是默认参数下的 DirectWrite，Chromium 的 canvas 文字路径
    /// （多半是 Skia 的 gamma）还有一层差异。DirectWrite 这条留着继续做实验。
    /// </summary>
    public static int TextEngine = TextEngineGdiPlus;

    public static int DwRenderingMode = DWrite.RenderingNaturalSymmetric;

    public static int DwMeasuringMode = DWrite.MeasuringNatural;


    private static void DrawText(Graphics g, Dictionary<string, object> p, string text, float scale)
    {
        if (string.IsNullOrEmpty(text)) return;
        float x = J.F(p, "x") * scale;
        float y = J.F(p, "y") * scale;
        float opacity = ReadOpacity(p);
        if (opacity <= 0f) return;
        Color colour = ApplyOpacity(J.Color(J.Str(p, "textColor"), Color.White), opacity);
        bool vertical = IsVertical(p);
        bool styled = J.Bool(p, "italic") || J.Bool(p, "underline");

        if (TextEngine == TextEngineDWrite && !vertical && !styled)
        {
            // 参考实现就是走 DirectWrite 光栅的，要落到同一份覆盖率只能问同一个 API。
            DWrite.Mask mask = DWrite.RenderMask(text, MakeFontFamily(p),
                J.F(p, "fontSize", 20) * scale, J.Bool(p, "bold") ? 800 : 500,
                DwRenderingMode, DwMeasuringMode);
            if (mask != null)
            {
                using (mask.Bitmap)
                {
                    ColorMatrix tint = new ColorMatrix(new float[][] {
                        new float[] { colour.R / 255f, 0, 0, 0, 0 },
                        new float[] { 0, colour.G / 255f, 0, 0, 0 },
                        new float[] { 0, 0, colour.B / 255f, 0, 0 },
                        new float[] { 0, 0, 0, colour.A / 255f, 0 },
                        new float[] { 0, 0, 0, 0, 1 } });
                    using (ImageAttributes ia = new ImageAttributes())
                    {
                        ia.SetColorMatrix(tint);
                        // 字形运行分析给的是基线位置，主题给的是 CSS 盒子的顶边
                        int left = (int)Math.Round(x + mask.OffsetX);
                        int top = (int)Math.Round(y + mask.Ascent + mask.OffsetY);
                        g.DrawImage(mask.Bitmap,
                            new Rectangle(left, top, mask.Bitmap.Width, mask.Bitmap.Height),
                            0, 0, mask.Bitmap.Width, mask.Bitmap.Height, GraphicsUnit.Pixel, ia);
                    }
                }
                return;
            }
            if (DWrite.Debug)
                Console.Error.WriteLine("dwrite: fell back to GDI+ for '" + text + "'");
        }

        lock (FontLock)
        {
            Font f = MakeFontLocked(p, scale, 20);
            if (f == null) return;
            using (SolidBrush br = new SolidBrush(colour))
            using (StringFormat fmt = (StringFormat)StringFormat.GenericTypographic.Clone())
            {
                if (vertical) fmt.FormatFlags |= StringFormatFlags.DirectionVertical;
                // GenericTypographic 去掉默认 StringFormat 给排版矩形留的 1/6 em 内缩；
                // 参考实现是一个普通 div，文字就从自己的左上角开始。
                g.DrawString(text, f, br, new PointF(x, y), fmt);
            }
        }
    }

    private static string MakeFontFamily(Dictionary<string, object> p)
    {
        lock (FontLock)
            return ResolveFamilyLocked(J.Str(p, "fontFamily", FallbackFamily));
    }
}


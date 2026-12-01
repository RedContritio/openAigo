// 扇形、圆角、渐变与平滑路径等几何基元。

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
    /// <summary>`strokeR - width/2` 到 `strokeR + width/2` 这段环带在某个角度区间上的轮廓，闭合成一个图形。</summary>
    /// <remarks>
    /// 参考实现用 Canvas2D 描边画；这里直接填出显式的圆环，覆盖面一致，而且不像 GDI+ 的圆弧描边
    /// 那样把平头端点往径向边后面漏半个像素——底下压着不透明底轨时看得出来。
    /// </remarks>
    private static GraphicsPath Sector(float cx, float cy, float strokeR, float width,
                                       double startDeg, double sweepDeg, bool round)
    {
        float outerR = strokeR + width / 2;
        float innerR = strokeR - width / 2;
        RectangleF outer = new RectangleF(cx - outerR, cy - outerR, outerR * 2, outerR * 2);
        RectangleF inner = new RectangleF(cx - innerR, cy - innerR, innerR * 2, innerR * 2);

        GraphicsPath path = new GraphicsPath();
        path.AddArc(outer, (float)startDeg, (float)sweepDeg);
        if (innerR > 0) path.AddArc(inner, (float)(startDeg + sweepDeg), (float)-sweepDeg);
        else
        {
            float rad = (float)((startDeg + sweepDeg) * Math.PI / 180);
            path.AddLine(cx, cy, cx + innerR * (float)Math.Cos(rad), cy + innerR * (float)Math.Sin(rad));
        }
        path.CloseFigure();

        if (round)
        {
            double a0 = startDeg * Math.PI / 180;
            double a1 = (startDeg + sweepDeg) * Math.PI / 180;
            AddCap(path, cx + strokeR * (float)Math.Cos(a0), cy + strokeR * (float)Math.Sin(a0), width);
            AddCap(path, cx + strokeR * (float)Math.Cos(a1), cy + strokeR * (float)Math.Sin(a1), width);
        }
        return path;
    }

    private static void AddCap(GraphicsPath path, float px, float py, float width)
    {
        GraphicsPath cap = new GraphicsPath();
        cap.AddEllipse(px - width / 2, py - width / 2, width, width);
        path.AddPath(cap, false);
        cap.Dispose();
    }

    /// <summary>用线性渐变填一层圆弧。</summary>
    /// <remarks>
    /// GDI+ 的两点 <see cref="LinearGradientBrush"/> 按锚点的轴对齐包围盒铺色，盒外直接平铺，
    /// 任何斜向渐变都会被悄悄弄歪，而半满的圆环恰好需要斜向渐变。所以这里把色带栅格化进一张
    /// 覆盖整个控件盒子的贴图，再拿它当填充笔刷，沿弧方向和跨带方向的渐变才对得上。
    /// </remarks>
    private static void Layer(Graphics g, float cx, float cy, float strokeR, float width, bool round,
                             double fromTurn, double toTurn, PointF a, PointF b,
                             double[] stopPos, Color[] stopCol, float originX, float originY)
    {
        float sweepDeg = (float)((toTurn - fromTurn) * 180);
        if (float.IsNaN(sweepDeg) || float.IsInfinity(sweepDeg) || Math.Abs(sweepDeg) < 0.01f) return;

        double vx = b.X - a.X, vy = b.Y - a.Y;
        double n2 = vx * vx + vy * vy;
        if (double.IsNaN(n2) || double.IsInfinity(n2) || n2 < 1e-9) return;

        int size = (int)Math.Ceiling(2 * (cx - originX)) + 2;
        if (size <= 0 || size > 8192) return;

        using (Bitmap ramp = new Bitmap(size, size, PixelFormat.Format32bppArgb))
        {
            BitmapData bd = ramp.LockBits(new Rectangle(0, 0, size, size),
                ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                int stride = bd.Stride;
                byte[] buf = new byte[stride * size];
                double invN2 = 1.0 / n2;
                double stepX = vx * invN2;
                for (int y = 0; y < size; y++)
                {
                    double wy = originY + y + 0.5;
                    double baseT = ((originX + 0.5 - a.X) * vx + (wy - a.Y) * vy) * invN2;
                    int row = y * stride;
                    for (int x = 0; x < size; x++)
                    {
                        double t = baseT + x * stepX;
                        if (t < 0) t = 0;
                        else if (t > 1) t = 1;
                        Color c = RampAt(stopPos, stopCol, t);
                        int o = row + x * 4;
                        buf[o + 0] = c.B;
                        buf[o + 1] = c.G;
                        buf[o + 2] = c.R;
                        buf[o + 3] = c.A;
                    }
                }
                Marshal.Copy(buf, 0, bd.Scan0, buf.Length);
            }
            finally
            {
                ramp.UnlockBits(bd);
            }

            using (TextureBrush tb = new TextureBrush(ramp))
            {
                tb.TranslateTransform(originX, originY);
                using (GraphicsPath path = Sector(cx, cy, strokeR, width,
                                                  fromTurn * 180, sweepDeg, round))
                {
                    g.FillPath(tb, path);
                }
            }
        }
    }

    private static Color RampAt(double[] stopPos, Color[] stopCol, double t)
    {
        for (int i = 0; i < stopPos.Length; i++)
        {
            if (t <= stopPos[i])
            {
                if (i == 0) return stopCol[0];
                double p0 = stopPos[i - 1], p1 = stopPos[i];
                double f = p1 > p0 ? (t - p0) / (p1 - p0) : 1;
                return Lerp(stopCol[i - 1], stopCol[i], f);
            }
        }
        return stopCol[stopCol.Length - 1];
    }

    private static Color Lerp(Color a, Color b, double f)
    {
        return Color.FromArgb(
            (int)Math.Round(a.A + (b.A - a.A) * f),
            (int)Math.Round(a.R + (b.R - a.R) * f),
            (int)Math.Round(a.G + (b.G - a.G) * f),
            (int)Math.Round(a.B + (b.B - a.B) * f));
    }

    private static float Snap(float v) { return (float)Math.Round(v); }

    private static double Round2(double v) { return Math.Round(v, 2, MidpointRounding.AwayFromZero); }

    /// <summary>逐通道混合（含 Alpha）后再取整，对齐 tinycolor.mix 的算法。</summary>
    private static Color MixHex(Color a, Color b, double amount)
    {
        int al = (int)Math.Floor((b.A - a.A) * amount + a.A + 0.5);
        int r = (int)Math.Floor((b.R - a.R) * amount + a.R + 0.5);
        int g = (int)Math.Floor((b.G - a.G) * amount + a.G + 0.5);
        int bl = (int)Math.Floor((b.B - a.B) * amount + a.B + 0.5);
        return Color.FromArgb(
            Math.Max(0, Math.Min(255, al)),
            Math.Max(0, Math.Min(255, r)),
            Math.Max(0, Math.Min(255, g)),
            Math.Max(0, Math.Min(255, bl)));
    }

    /// <summary>按 ECharts 的方式构造折线路径。</summary>
    /// <remarks>
    /// 移植自打包文件里的 `ec-polyline` 路径构造器（`index-921d588a.js` 的 `CS`）。每段用相邻的
    /// 点算出两个控制点，再各自夹进这一段的包围盒里——正是这一步让 `smooth` 的曲线不会冲过
    /// 自己的采样点。图表 option 里 `smooth: true` 解析成 0.3。
    /// </remarks>
    private static GraphicsPath SmoothPath(List<PointF> pts, float smooth)
    {
        GraphicsPath path = new GraphicsPath();
        int n = pts.Count;
        if (n == 0) return path;
        path.AddLine(pts[0], pts[0]);
        if (n < 3 || smooth <= 0)
        {
            for (int i = 1; i < n; i++) path.AddLine(pts[i - 1], pts[i]);
            return path;
        }

        float u = pts[0].X, h = pts[0].Y;      // 上一个点
        float c = u, p = h;                    // 当前的第一个控制点
        float cx = u, cy = h;                  // 当前路径点
        for (int g = 1; g < n; g++)
        {
            float v = pts[g].X, m = pts[g].Y;
            float dx = v - u, dy = m - h;
            if (dx * dx + dy * dy < 0.5f) continue;      // ECharts 会忽略亚像素级的移动

            int b = g + 1;
            while (b < n && pts[b].X == v && pts[b].Y == m) { g = b; b++; }

            float d, f, D, A;
            if (b >= n)
            {
                d = v; f = m; D = v; A = m;              // 最后一个点：直接连过去
            }
            else
            {
                float w = pts[b].X, S = pts[b].Y;
                float T = w - u, C = S - h;
                float k = v - u, P = m - h;
                float L = w - v, O = S - m;
                float R = (float)Math.Sqrt(k * k + P * P);
                float N = (float)Math.Sqrt(L * L + O * O);
                if (R <= 1e-6f || N <= 1e-6f)
                {
                    d = v; f = m; D = v; A = m;
                }
                else
                {
                    float I = N / (N + R);

                    D = v + T * smooth * I;
                    A = m + C * smooth * I;
                    D = Math.Max(D, Math.Min(w, v));
                    A = Math.Max(A, Math.Min(S, m));
                    D = Math.Min(D, Math.Max(w, v));
                    A = Math.Min(A, Math.Max(S, m));

                    C = A - m;
                    f = m - C * R / N;
                    T = D - v;
                    d = v - T * R / N;
                    d = Math.Max(d, Math.Min(u, v));
                    f = Math.Max(f, Math.Min(h, m));
                    d = Math.Min(d, Math.Max(u, v));
                    f = Math.Min(f, Math.Max(h, m));

                    T = v - d;
                    D = v + T * N / R;
                    C = m - f;
                    A = m + C * N / R;
                }
            }

            path.AddBezier(new PointF(cx, cy), new PointF(c, p), new PointF(d, f), new PointF(v, m));
            cx = v; cy = m;
            c = D; p = A;
            u = v; h = m;
        }
        return path;
    }
}

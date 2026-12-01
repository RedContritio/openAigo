// 弧形进度条。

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
    private static void DrawArc(Graphics g, Dictionary<string, object> p, Metrics m, float scale)
    {
        float ox = J.F(p, "x") * scale;
        float oy = J.F(p, "y") * scale;
        float radius = J.F(p, "radius", 80);
        float thick = J.F(p, "width", 20);
        if (float.IsNaN(ox) || float.IsInfinity(ox) || float.IsNaN(oy) || float.IsInfinity(oy)
            || float.IsNaN(radius) || float.IsInfinity(radius) || float.IsNaN(thick) || float.IsInfinity(thick)
            || radius + thick <= 0 || thick <= 0 || scale <= 0 || radius > 4096 || thick > 2048) return;

        // 官方控件不看 sizeWidth/sizeHeight，它按 radius + width 自己推盒子大小，
        // 所以控件原点是盒子的左上角。
        float center = (radius + thick) * scale;
        float cx = ox + center;
        float cy = oy + center;
        float strokeR = (radius + thick / 2) * scale;

        double l = J.F(p, "angleStart", 0) / 180.0 + 0.5;
        double h = J.F(p, "angleEnd", 360) / 180.0 + 0.5;
        if (double.IsNaN(l) || double.IsInfinity(l) || double.IsNaN(h) || double.IsInfinity(h)) return;
        double vmin = J.Num(p, "minValue", 0), vmax = J.Num(p, "maxValue", 100);
        double v = m.Value(J.Str(p, "source"));

        bool round = J.Bool(p, "cornerRadius");
        float strokeW = thick * scale;
        float opacity = ReadOpacity(p);
        if (opacity <= 0f) return;

        using (SolidBrush bg = new SolidBrush(ApplyOpacity(J.Color(J.Str(p, "bgColor"), Color.FromArgb(45, 0, 111, 255)), opacity)))
        using (GraphicsPath bgPath = Sector(cx, cy, strokeR, strokeW, l * 180, (h - l) * 180, round))
        {
            g.FillPath(bg, bgPath);
        }

        // 传感器读不到（NaN / Infinity）时只画底轨，不向 GDI+ 传非法角度。
        if (double.IsNaN(v) || double.IsInfinity(v) || vmax <= vmin) return;
        double frac = Math.Max(0.0, Math.Min(1.0, (v - vmin) / (vmax - vmin)));
        double sweep = frac * (h - l);
        if (double.IsNaN(sweep) || double.IsInfinity(sweep) || Math.Abs(sweep) < 1e-9) return;

        Color start = ApplyOpacity(J.Color(J.Str(p, "startColor"), Color.Blue), opacity);
        Color end = ApplyOpacity(J.Color(J.Str(p, "endColor"), Color.DeepSkyBlue), opacity);
        Color mid = MixHex(start, end, 0.5);
        float gradR = (radius + thick) * scale;

        if (h - l > 1.0)
        {
            // 这个点是把 sin/cos 写反了构造出来的，跟参考实现一模一样；对整圈的环来说它正好
            // 落在盒子的上边中点，前半圈的渐变因此是竖直的。
            PointF a = new PointF(
                ox + center + gradR * (float)Round2(Math.Cos(Math.PI * l)),
                oy + center + gradR * (float)Round2(Math.Sin(Math.PI * l)));
            double half = 0.5 * (h - l);
            PointF b = new PointF(
                ox + center + gradR * (float)Round2(Math.Sin(Math.PI * half)),
                oy + center + gradR * (float)Round2(Math.Cos(Math.PI * half)));

            if (frac < 0.5)
            {
                Layer(g, cx, cy, strokeR, strokeW, round, l, l + sweep, a, b,
                    new double[] { 0.0, 1.0 }, new Color[] { start, mid }, ox, oy);
            }
            else
            {
                PointF c = new PointF(
                    ox + center + gradR * (float)Round2(Math.Cos(Math.PI * h)),
                    oy + center + gradR * (float)Round2(Math.Sin(Math.PI * h)));
                Layer(g, cx, cy, strokeR, strokeW, round, l + half - 0.01, l + sweep, b, c,
                    new double[] { 0.25, 0.9 }, new Color[] { mid, end }, ox, oy);
                Layer(g, cx, cy, strokeR, strokeW, round, l, l + half, a, b,
                    new double[] { 0.1, 0.75 }, new Color[] { start, mid }, ox, oy);
            }
        }
        else
        {
            PointF a = new PointF(
                ox + center + gradR * (float)Round2(Math.Cos(Math.PI * l)),
                oy + center + gradR * (float)Round2(Math.Sin(Math.PI * l)));
            PointF c = new PointF(
                ox + center + gradR * (float)Round2(Math.Cos(Math.PI * h)),
                oy + center + gradR * (float)Round2(Math.Sin(Math.PI * h)));
            Layer(g, cx, cy, strokeR, strokeW, round, l, l + sweep, a, c,
                new double[] { 0.0, 1.0 }, new Color[] { start, end }, ox, oy);
        }
    }
}

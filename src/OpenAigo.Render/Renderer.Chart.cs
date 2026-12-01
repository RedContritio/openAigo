// 折线图。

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
    /// 官方的图表控件是一个 ECharts 实例，不是手绘：它挂上一份固定的 option 对象
    /// （见 docs/protocol.md §5g），每次更新喂一个采样点。下面就是把那份 option 用 GDI+ 复刻。
    /// </summary>
    private static void DrawChart(Graphics g, Dictionary<string, object> p, Metrics m, float scale)
    {
        float x = J.F(p, "x") * scale;
        float y = J.F(p, "y") * scale;
        float w = J.F(p, "width", 200) * scale;
        float h = J.F(p, "height", 200) * scale;
        float opacity = ReadOpacity(p);
        float rawTicks = J.F(p, "maxTickCount", 20);
        if (float.IsNaN(rawTicks) || float.IsInfinity(rawTicks)) rawTicks = 20;
        float ticks = Math.Max(1f, Math.Min(200f, rawTicks));
        double vmax = J.Num(p, "maxValue", 100);
        if (opacity <= 0f || double.IsNaN(vmax) || double.IsInfinity(vmax) || vmax <= 0
            || float.IsNaN(x) || float.IsInfinity(x) || float.IsNaN(y) || float.IsInfinity(y)
            || float.IsNaN(w) || float.IsInfinity(w) || float.IsNaN(h) || float.IsInfinity(h)
            || w <= 0 || h <= 0 || w > 16384 || h > 16384) return;

        double[] values = m.ChartSamples(J.Str(p, "source"), (int)ticks + 1);
        int n = values.Length;
        if (n <= 0) return;

        Color line = ApplyOpacity(J.Color(J.Str(p, "lineColor"), Color.MediumPurple), opacity);
        Color grid = ApplyOpacity(Color.FromArgb(26, 255, 255, 255), opacity);   // rgba(255,255,255,0.1)
        float lineW = J.F(p, "lineWidth", 2) * scale;
        bool bar = J.Str(p, "chartType", "line") != "line";

        float containerW = w + w / ticks;
        // 窗口填满后按一格整体滚动一次；ECharts 自己守着一套坐标系，外面那层负责平移。
        float shift = n > ticks ? w / ticks : 0f;
        float plotLeft = x - 0.01f * containerW - shift;
        float plotTop = y + 0.07f * h;
        float plotW = 1.01f * containerW;
        float plotH = 0.86f * h;
        float plotBottom = plotTop + plotH;
        float band = plotW / n;

        Region saved = g.Clip;
        g.SetClip(new RectangleF(x, y, w, h), CombineMode.Intersect);
        try
        {
            // 参考实现画进 SVG，每条与坐标轴平行的边都正好落在整设备像素上。这里也吸整，
            // 否则 GDI+ 会把一条 1 CSS px 的线抹成三行半透明像素。
            SmoothingMode savedMode = g.SmoothingMode;
            bool showGrid = !p.ContainsKey("showGrid") || J.Bool(p, "showGrid");
            if (showGrid)
            {
                g.SmoothingMode = SmoothingMode.None;
                using (Pen pen = new Pen(grid, Math.Max(1f, scale)))
                {
                    // 数值轴默认每 10 一格（maxValue=100 时为 10 格）；当 maxValue 很大（如 CPU 频率 5000）时
                    // 按 10 等分自适应步长，避免画几百条横线把整张图糊成白块。
                    double yStep = vmax > 100 ? vmax / 10.0 : 10.0;
                    if (yStep <= 0) yStep = vmax;
                    for (double v = 0; v <= vmax + 1e-9; v += yStep)
                    {
                        float yy = Snap(plotBottom - (float)(v / vmax) * plotH);
                        g.DrawLine(pen, Snap(plotLeft), yy, Snap(plotLeft + plotW), yy);
                    }
                    // 类目轴竖网格线：bar（boundaryGap:true）按 n 格边界切分；
                    // line（boundaryGap:false）按 n-1 格与采样点严格对齐。
                    if (bar)
                    {
                        for (int i = 1; i < n; i++)
                        {
                            float xx = Snap(plotLeft + i * band);
                            g.DrawLine(pen, xx, Snap(plotTop), xx, Snap(plotBottom));
                        }
                    }
                    else if (n > 1)
                    {
                        for (int i = 1; i < n - 1; i++)
                        {
                            float xx = Snap(plotLeft + plotW * i / (n - 1));
                            g.DrawLine(pen, xx, Snap(plotTop), xx, Snap(plotBottom));
                        }
                    }
                    g.DrawRectangle(pen, Snap(plotLeft), Snap(plotTop),
                        Snap(plotLeft + plotW) - Snap(plotLeft), Snap(plotBottom) - Snap(plotTop));
                }
                g.SmoothingMode = savedMode;
            }

            if (bar)
            {
                // ECharts：categoryGap 默认取 max(35 - 4*stackCount, 15) 百分比，
                // 单栈时柱子占掉剩下的那部分格子并居中（barGrid.ts）。
                float gapPct = Math.Max(35f - 4f * 1f, 15f) / 100f;
                float bw = band * (1f - gapPct);
                g.SmoothingMode = SmoothingMode.None;
                try
                {
                    using (SolidBrush br = new SolidBrush(line))
                    {
                        for (int i = 0; i < n; i++)
                        {
                            double raw = values[i];
                            if (double.IsNaN(raw) || double.IsInfinity(raw)) continue;
                            float v = (float)(raw / vmax);
                            if (v < 0) v = 0;
                            if (v > 10) v = 10;
                            float cx = plotLeft + (i + 0.5f) * band;
                            // 两条边各自吸整：只吸起点的话，73.2px 的柱子会撑到 74。
                            float left = Snap(cx - bw / 2);
                            float wide = Math.Max(1f, Snap(bw));
                            float top = Snap(plotBottom - v * plotH);
                            float bottom = Snap(plotBottom);
                            if (bottom > top)
                                g.FillRectangle(br, left, top, wide, bottom - top);
                        }
                    }
                }
                finally { g.SmoothingMode = savedMode; }
            }
            else
            {
                List<PointF> pts = new List<PointF>();
                for (int i = 0; i < n; i++)
                {
                    double raw = values[i];
                    if (double.IsNaN(raw) || double.IsInfinity(raw)) continue;
                    // boundaryGap:false：第一个点就压在坐标轴起点上
                    float px = n == 1 ? plotLeft + plotW / 2
                                      : plotLeft + plotW * i / (n - 1);
                    double ratio = Math.Max(-10.0, Math.Min(10.0, raw / vmax));
                    float py = plotBottom - (float)ratio * plotH;
                    pts.Add(new PointF(px, py));
                }
                if (pts.Count > 0)
                {
                    using (Pen pen = new Pen(line, Math.Max(1f, lineW)))
                    using (GraphicsPath path = SmoothPath(pts, 0.3f))
                    {
                        pen.LineJoin = LineJoin.Round;
                        pen.StartCap = LineCap.Round;
                        pen.EndCap = LineCap.Round;
                        g.DrawPath(pen, path);
                    }
                }
            }
        }
        finally
        {
            g.Clip = saved;
            saved.Dispose();
        }
    }
}

// StageInteraction —— 拖动、改大小和对齐吸附背后的那点数学。
//
// 鼠标管线留在窗口里，判断放在这里，这样不用动鼠标也能验：移动中的控件吸了多少、该画哪条
// 参考线、以及拖角改大小时每种控件各自怎么变（含各种下限）。

using System;
using System.Collections.Generic;

using OpenAigo.Core;
using OpenAigo.Render;
using OpenAigo.Hardware;
using OpenAigo.Transport;
namespace OpenAigo.App
{
    public static class StageInteraction
    {
        /// <summary>吸附容差，单位是屏幕像素（调用方负责换算成画布单位）。</summary>
        public const double SnapPixels = 5;

        /// <summary>
        /// 让被移动的盒子吸附到画布边/中线，也吸附到其它控件的边/中线。
        ///
        /// 返回调整后的位移；`guideX`/`guideY` 是被对上的那条线在画布坐标里的位置
        /// （什么都没对上时是 NaN）。
        /// </summary>
        public static void SnapMove(
            double left, double top, double width, double height,
            double canvasWidth, double canvasHeight,
            IList<StageGeometry.Bounds> others,
            double tolerance,
            ref double dx, ref double dy,
            out double guideX, out double guideY)
        {
            guideX = double.NaN;
            guideY = double.NaN;

            List<double> xs = new List<double>();
            xs.Add(0); xs.Add(canvasWidth / 2); xs.Add(canvasWidth);
            List<double> ys = new List<double>();
            ys.Add(0); ys.Add(canvasHeight / 2); ys.Add(canvasHeight);
            foreach (StageGeometry.Bounds b in others)
            {
                xs.Add(b.X); xs.Add(b.X + b.Width / 2); xs.Add(b.X + b.Width);
                ys.Add(b.Y); ys.Add(b.Y + b.Height / 2); ys.Add(b.Y + b.Height);
            }

            double moveX = left + dx, moveY = top + dy;

            double bestDx = 0, bestLineX = double.NaN, bestX = tolerance;
            foreach (double edge in new double[] { moveX, moveX + width / 2, moveX + width })
            {
                foreach (double line in xs)
                {
                    double d = Math.Abs(edge - line);
                    if (d < bestX) { bestX = d; bestDx = line - edge; bestLineX = line; }
                }
            }
            if (!double.IsNaN(bestLineX)) { dx += bestDx; guideX = bestLineX; }

            double bestDy = 0, bestLineY = double.NaN, bestY = tolerance;
            foreach (double edge in new double[] { moveY, moveY + height / 2, moveY + height })
            {
                foreach (double line in ys)
                {
                    double d = Math.Abs(edge - line);
                    if (d < bestY) { bestY = d; bestDy = line - edge; bestLineY = line; }
                }
            }
            if (!double.IsNaN(bestLineY)) { dy += bestDy; guideY = bestLineY; }
        }

        /// <summary>
        /// 把一次改大小的拖动应用到某个控件的属性块上。
        ///
        /// 圆弧按半径长，文字/数值按字号长，其余按宽高长——各自带参考客户端那边的下限。
        /// </summary>
        public static void Resize(Dictionary<string, object> p, string kind,
                                  double baseWidth, double baseHeight, double dx, double dy)
        {
            if (p == null) return;
            kind = Renderer.WidgetKind(kind);
            if (kind == "arc")
            {
                // 圆弧外框宽高 = 2*(radius+width)，因此半边位移对应半径增量 delta/2，支持水平/垂直双向缩放。
                double delta = Math.Abs(dx) >= Math.Abs(dy) ? dx : dy;
                double r = Math.Max(4, Math.Round(baseWidth + delta * 0.5));
                p["radius"] = r;
                p["sizeWidth"] = 2 * (r + J.Num(p, "width", 20));
                p["sizeHeight"] = 2 * (r + J.Num(p, "width", 20));
            }
            else if (kind == "text" || kind == "data")
            {
                p["fontSize"] = Math.Max(6, Math.Round(baseWidth + dy));
            }
            else
            {
                p["width"] = Math.Max(4, Math.Round(baseWidth + dx));
                p["height"] = Math.Max(2, Math.Round(baseHeight + dy));
            }
        }

        /// <summary>拖到 <paramref name="px"/>,<paramref name="py"/> 时对应的旋转角度。</summary>
        public static double RotateTo(double centreX, double centreY, double px, double py)
        {
            double angle = Math.Atan2(px - centreX, centreY - py) * 180.0 / Math.PI;
            return Math.Round(angle);
        }

        /// <summary>用键盘微调控件的位置。</summary>
        public static void Nudge(Dictionary<string, object> p, double dx, double dy)
        {
            if (p == null) return;
            p["x"] = Math.Round(J.Num(p, "x") + dx);
            p["y"] = Math.Round(J.Num(p, "y") + dy);
        }
    }
}

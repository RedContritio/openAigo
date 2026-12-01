// StageGeometry —— 控件在画布上的位置，用画布坐标表示。
//
// 舞台的命中测试、框选和选择框要回答的都是同一个问题："这个控件的矩形在哪儿"。它对控件树和
// 舞台缩放是一个纯函数，所以窗口直接调用它，不用靠点鼠标才能验。

using System;
using System.Collections.Generic;

using OpenAigo.Core;
using OpenAigo.Render;
using OpenAigo.Hardware;
using OpenAigo.Transport;
namespace OpenAigo.App
{
    public static class StageGeometry
    {
        /// <summary>控件的画布空间矩形。</summary>
        public struct Bounds
        {
            public double X, Y, Width, Height;

            public bool Contains(double px, double py)
            {
                return px >= X && px <= X + Width && py >= Y && py <= Y + Height;
            }

            public bool Intersects(double x0, double y0, double x1, double y1)
            {
                return X + Width >= x0 && X <= x1 && Y + Height >= y0 && Y <= y1;
            }
        }

        /// <summary>
        /// 一个控件在画布坐标系下的矩形（与 <paramref name="scale"/> 无关，供缩放前命中测试、对齐与选择框使用）。
        ///
        /// 文字和数值控件按 1:1 画布字号用渲染器自己的字体去量；其余种类的盒子直接写在属性里。
        /// </summary>
        public static bool Of(Dictionary<string, object> widget, double scale, out Bounds bounds, Metrics metrics = null)
        {
            bounds = new Bounds();
            if (widget == null) return false;
            Dictionary<string, object> p = Editor.FirstProp(widget);
            if (p == null) return false;
            string kind = Renderer.WidgetKind(J.Str(widget, "type"));
            bounds.X = J.Num(p, "x");
            bounds.Y = J.Num(p, "y");
            switch (kind)
            {
                case "arc":
                    bounds.Width = bounds.Height = 2 * (J.Num(p, "radius", 80) + J.Num(p, "width", 20));
                    break;
                case "chart":
                case "bar":
                case "img":
                case "line":
                    bounds.Width = J.Num(p, "width", 100);
                    bounds.Height = J.Num(p, "height", 20);
                    break;
                default:
                    string content;
                    if (kind == "data")
                    {
                        content = metrics != null ? metrics.Resolve(J.Str(p, "source")) : null;
                        if (string.IsNullOrEmpty(content)) content = "00:00:00";
                    }
                    else
                    {
                        content = J.Str(p, "content");
                    }
                    double size = J.Num(p, "fontSize", 20);
                    double mw, mh;
                    // 画布坐标系固定按 1.0 倍字号量取，避免调用方再乘 scale 时被放大两次。
                    Renderer.MeasureWidget(p, content, 1f, out mw, out mh);
                    bounds.Width = mw > 0 ? mw : Math.Max(size, content.Length * size * 0.6);
                    bounds.Height = mh > 0 ? mh : size * 1.35;
                    break;
            }
            return true;
        }

        private static double EffectiveLayer(Dictionary<string, object> w)
        {
            if (w != null && w.ContainsKey("layerIndex")) return J.Num(w, "layerIndex");
            switch (Renderer.WidgetKind(J.Str(w, "type")))
            {
                case "line": return 0;
                case "arc": return 50;
                case "bar": return 90;
                default: return 100;
            }
        }

        /// <summary>按渲染层叠顺序（layerIndex 降序，同层下标降序）命中盖住这一点的最上层控件；没有就返回 -1。</summary>
        public static int HitTest(List<object> widgets, double px, double py, double scale, Metrics metrics = null)
        {
            if (widgets == null || widgets.Count == 0 || scale <= 0) return -1;
            int bestIndex = -1;
            double bestLayer = double.NegativeInfinity;
            double cx = px / scale;
            double cy = py / scale;
            for (int i = 0; i < widgets.Count; i++)
            {
                Dictionary<string, object> w = widgets[i] as Dictionary<string, object>;
                Bounds b;
                if (!Of(w, scale, out b, metrics)) continue;
                if (!b.Contains(cx, cy)) continue;
                double layer = EffectiveLayer(w);
                if (bestIndex < 0 || layer > bestLayer || (layer == bestLayer && i > bestIndex))
                {
                    bestLayer = layer;
                    bestIndex = i;
                }
            }
            return bestIndex;
        }

        /// <summary>框选碰到的控件下标，按 z 序。</summary>
        public static List<int> Marquee(List<object> widgets, double x0, double y0, double x1, double y1,
                                        double scale, Metrics metrics = null)
        {
            List<int> inside = new List<int>();
            if (widgets == null) return inside;
            double cx0 = Math.Min(x0, x1) / scale, cx1 = Math.Max(x0, x1) / scale;
            double cy0 = Math.Min(y0, y1) / scale, cy1 = Math.Max(y0, y1) / scale;
            for (int i = 0; i < widgets.Count; i++)
            {
                Bounds b;
                if (!Of(widgets[i] as Dictionary<string, object>, scale, out b, metrics)) continue;
                if (b.Intersects(cx0, cy0, cx1, cy1)) inside.Add(i);
            }
            return inside;
        }
    }
}

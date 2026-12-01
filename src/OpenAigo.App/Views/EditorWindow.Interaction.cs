using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Path = System.IO.Path;
using System.Windows.Threading;
using OpenAigo.Hardware;
using OpenAigo.Render;
using OpenAigo.Transport;

using OpenAigo.Core;

namespace OpenAigo.App
{
    /// <summary>画布命中测试与拖拽。</summary>
    public sealed partial class Editor
    {
        private int HitTest(Point stagePoint)
        {
            return StageGeometry.HitTest(_widgets, stagePoint.X, stagePoint.Y, StageScale(), _metrics);
        }

        private void OverlayDown(object sender, MouseButtonEventArgs e)
        {
            if (_theme == null || _widgets == null) return;
            Point pt = e.GetPosition(Overlay);
            double k = StageScale();
            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;

            // 手柄属于主选中项，而且永远只作用于它自己。
            if (_sel >= 0 && !shift)
            {
                double x, y, w, h;
                if (WidgetRect(_widgets[_sel] as Dictionary<string, object>, out x, out y, out w, out h))
                {
                    Point corner = new Point((x + w) * k, (y + h) * k);
                    Point knob = new Point((x + w / 2) * k, y * k - 16);
                    if (Distance(pt, knob) < 16) { BeginDrag("rotate", pt); return; }
                    if (Distance(pt, corner) < 18) { BeginDrag("resize", pt); return; }
                }
            }

            int hit = HitTest(pt);
            if (hit < 0)
            {
                if (!shift) PickOnly(-1);
                _drag.Boxing = true;
                _drag.BoxFrom = _drag.BoxTo = pt;
                Overlay.CaptureMouse();
                DrawChrome();
                BuildInspector();
                return;
            }

            if (shift) PickToggle(hit);
            else if (!IsPicked(hit)) PickOnly(hit);
            else _sel = hit;                    // 保住整组，一起拖
            BuildInspector();
            BeginDrag("move", pt);
        }

        private static double Distance(Point a, Point b)
        {
            double dx = a.X - b.X, dy = a.Y - b.Y;
            return Math.Sqrt(dx * dx + dy * dy);
        }

        private void BeginDrag(string mode, Point from)
        {
            Dictionary<string, object> p = SelectedProp();
            if (p == null) return;
            // 延迟撤销提交：按下鼠标只拍现场不入栈，释放时若实际发生位移/缩放/旋转再提交，避免纯点选清空重做栈。
            _drag.BeforeSnapshot = _doc.CaptureSnapshot();
            _drag.Mode = mode;
            _drag.From = from;
            _drag.StartX = J.Num(p, "x");
            _drag.StartY = J.Num(p, "y");
            _drag.StartRot = J.Num(p, "rotate");

            _drag.StartPositions.Clear();
            if (mode == "move")
            {
                foreach (int index in _picked)
                {
                    Dictionary<string, object> q = FirstProp(_widgets[index] as Dictionary<string, object>);
                    if (q != null) _drag.StartPositions[index] = new Point(J.Num(q, "x"), J.Num(q, "y"));
                }
            }

            string kind = J.Str((_widgets[_sel] as Dictionary<string, object>), "type");
            if (kind == "arc")
            {
                _drag.StartW = J.Num(p, "radius", 80);
                _drag.StartH = J.Num(p, "width", 20);
            }
            else if (kind == "text" || kind == "data")
            {
                _drag.StartW = J.Num(p, "fontSize", 20);
                _drag.StartH = _drag.StartW;
            }
            else
            {
                _drag.StartW = J.Num(p, "width", 100);
                _drag.StartH = J.Num(p, "height", 20);
            }
            Overlay.CaptureMouse();
        }

        private void OverlayMove(object sender, MouseEventArgs e)
        {
            if (_drag.Boxing)
            {
                _drag.BoxTo = e.GetPosition(Overlay);
                DrawChrome();
                return;
            }
            if (!_drag.IsDragging) return;
            Dictionary<string, object> p = SelectedProp();
            if (p == null) return;
            Point pt = e.GetPosition(Overlay);
            double k = StageScale();
            double dx = (pt.X - _drag.From.X) / k;
            double dy = (pt.Y - _drag.From.Y) / k;
            string kind = J.Str(_widgets[_sel] as Dictionary<string, object>, "type");

            if (_drag.Mode == "move")
            {
                _drag.ClearGuides();
                Point start;
                if (_drag.StartPositions.TryGetValue(_sel, out start))
                {
                    double sx, sy, w0, h0;
                    if (WidgetRect(_widgets[_sel] as Dictionary<string, object>, out sx, out sy, out w0, out h0))
                        SnapMove(start, w0, h0, ref dx, ref dy);
                }
                foreach (KeyValuePair<int, Point> kv in _drag.StartPositions)
                {
                    if (kv.Key < 0 || kv.Key >= _widgets.Count) continue;
                    Dictionary<string, object> q = FirstProp(_widgets[kv.Key] as Dictionary<string, object>);
                    if (q == null) continue;
                    q["x"] = Math.Round(kv.Value.X + dx);
                    q["y"] = Math.Round(kv.Value.Y + dy);
                }
            }
            else if (_drag.Mode == "resize")
            {
                StageInteraction.Resize(p, kind, _drag.StartW, _drag.StartH, dx, dy);
            }
            else if (_drag.Mode == "rotate")
            {
                double x, y, w, h;
                if (WidgetRect(_widgets[_sel] as Dictionary<string, object>, out x, out y, out w, out h))
                    p["rotate"] = StageInteraction.RotateTo((x + w / 2) * k, (y + h / 2) * k, pt.X, pt.Y);
            }
            MarkDirty();
            Render();
        }

        private void OverlayUp(object sender, MouseButtonEventArgs e)
        {
            if (_drag.Boxing)
            {
                _drag.Boxing = false;
                Overlay.ReleaseMouseCapture();
                double k = StageScale();
                List<int> inside = StageGeometry.Marquee(_widgets,
                    _drag.BoxFrom.X, _drag.BoxFrom.Y, _drag.BoxTo.X, _drag.BoxTo.Y, k, _metrics);
                if (inside.Count > 0)
                {
                    if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0 && _picked.Count > 0)
                    {
                        List<int> merged = new List<int>(_picked);
                        foreach (int idx in inside)
                            if (!merged.Contains(idx)) merged.Add(idx);
                        PickSet(merged);
                    }
                    else
                    {
                        PickSet(inside);
                    }
                }
                DrawChrome();
                BuildInspector();
                return;
            }
            if (!_drag.IsDragging) return;
            string before = _drag.BeforeSnapshot;
            _drag.EndDrag();
            Overlay.ReleaseMouseCapture();
            if (_doc.CommitSnapshot(before))
            {
                MarkDirty();
                UpdateHistoryButtons();
            }
            Render();
            BuildInspector();
        }

        private void OverlayLostCapture(object sender, MouseEventArgs e)
        {
            if (_drag.Boxing)
            {
                _drag.Boxing = false;
                DrawChrome();
                return;
            }
            if (!_drag.IsDragging) return;
            string before = _drag.BeforeSnapshot;
            _drag.EndDrag();
            if (_doc.CommitSnapshot(before))
            {
                MarkDirty();
                UpdateHistoryButtons();
            }
            Render();
            BuildInspector();
        }

        /// <summary>
        /// 把被拖的这一组吸到画布和中线、以及其它控件的边上。命中规则和参考线坐标都来自
        /// StageInteraction，结果直接改进 <paramref name="dx"/>/<paramref name="dy"/>。
        /// </summary>
        /// <remarks>
        /// 起点用的是这一拖开始时的矩形，不是实时的那个：实时位置已经被原始位移挪过了，
        /// 拿它去吸附等于把控件钉在原地。
        /// </remarks>
        private void SnapMove(Point start, double w0, double h0, ref double dx, ref double dy)
        {
            Dictionary<string, object> p = SelectedProp();
            if (p == null) return;
            double defCw, defCh;
            ThemeLibrary.DefaultCanvasSize(_theme, out defCw, out defCh);
            double cw = J.F(J.Get(p, "canvasProperties"), "width", (float)defCw);
            double ch = J.F(J.Get(p, "canvasProperties"), "height", (float)defCh);
            if (cw <= 0) cw = defCw;
            if (ch <= 0) ch = defCh;

            List<StageGeometry.Bounds> others = new List<StageGeometry.Bounds>();
            for (int i = 0; i < _widgets.Count; i++)
            {
                if (IsPicked(i)) continue;
                StageGeometry.Bounds b;
                if (StageGeometry.Of(_widgets[i] as Dictionary<string, object>, StageScale(), out b, _metrics))
                    others.Add(b);
            }

            double guideX, guideY;
            StageInteraction.SnapMove(start.X, start.Y, w0, h0, cw, ch, others,
                StageInteraction.SnapPixels / StageScale(), ref dx, ref dy, out guideX, out guideY);
            _drag.GuideX = guideX;
            _drag.GuideY = guideY;
        }

    }
}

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
    /// <summary>对齐与分布。</summary>
    public sealed partial class Editor
    {
        /// <summary>
        /// 九宫格对齐，跟官方属性面板一致：`alignment` 事件在 3×3 网格上传 1..9 ——
        ///
        ///   1 2 3       1 = 左上   2 = 上     3 = 右上
        ///   4 5 6       4 = 左     5 = 居中   6 = 右
        ///   7 8 9       7 = 左下   8 = 下     9 = 右下
        ///
        /// 对每一个选中控件生效，各用各的画布尺寸。
        /// </summary>
        private void AlignSlot(int slot)
        {
            if (_widgets == null || _picked.Count == 0) return;
            Snapshot();
            foreach (int index in _picked)
            {
                Dictionary<string, object> widget = _widgets[index] as Dictionary<string, object>;
                Dictionary<string, object> p = FirstProp(widget);
                if (p == null) continue;
                double x, y, w, h;
                if (!WidgetRect(widget, out x, out y, out w, out h)) continue;
                double defCw, defCh;
                ThemeLibrary.DefaultCanvasSize(_theme, out defCw, out defCh);
                double cw = J.F(J.Get(p, "canvasProperties"), "width", (float)defCw);
                double ch = J.F(J.Get(p, "canvasProperties"), "height", (float)defCh);
                if (cw <= 0) cw = defCw;
                if (ch <= 0) ch = defCh;

                int col = (slot - 1) % 3;          // 0 左、1 中、2 右
                int row = (slot - 1) / 3;          // 0 上、1 中、2 下
                p["x"] = col == 0 ? 0.0 : col == 2 ? Math.Round(cw - w) : Math.Round((cw - w) / 2);
                p["y"] = row == 0 ? 0.0 : row == 2 ? Math.Round(ch - h) : Math.Round((ch - h) / 2);
            }
            MarkDirty();
            Render();
            BuildInspector();
        }

        /// <summary>单轴版本，供 --align 用（left/right/top/bottom/hcenter/vcenter）。</summary>
        private void Align(string mode)
        {
            if (_widgets == null || _picked.Count == 0) return;
            Snapshot();
            foreach (int index in _picked)
            {
                Dictionary<string, object> widget = _widgets[index] as Dictionary<string, object>;
                Dictionary<string, object> p = FirstProp(widget);
                if (p == null) continue;
                double x, y, w, h;
                if (!WidgetRect(widget, out x, out y, out w, out h)) continue;
                double defCw, defCh;
                ThemeLibrary.DefaultCanvasSize(_theme, out defCw, out defCh);
                double cw = J.F(J.Get(p, "canvasProperties"), "width", (float)defCw);
                double ch = J.F(J.Get(p, "canvasProperties"), "height", (float)defCh);
                if (cw <= 0) cw = defCw;
                if (ch <= 0) ch = defCh;
                switch (mode)
                {
                    case "left": p["x"] = 0.0; break;
                    case "right": p["x"] = Math.Round(cw - w); break;
                    case "hcenter": p["x"] = Math.Round((cw - w) / 2); break;
                    case "top": p["y"] = 0.0; break;
                    case "bottom": p["y"] = Math.Round(ch - h); break;
                    case "vcenter": p["y"] = Math.Round((ch - h) / 2); break;
                }
            }
            MarkDirty();
            Render();
            BuildInspector();
        }

        /// <summary>沿一个轴把选中的控件等距铺开，对应官方的「分布」。</summary>
        private void Distribute(bool horizontal)
        {
            if (_widgets == null || _picked.Count < 3) return;
            List<double[]> boxes = new List<double[]>();
            foreach (int index in _picked)
            {
                double x, y, w, h;
                if (WidgetRect(_widgets[index] as Dictionary<string, object>, out x, out y, out w, out h))
                    boxes.Add(new double[] { index, x, y, w, h });
            }
            if (boxes.Count < 3) return;
            Snapshot();
            int axis = horizontal ? 1 : 2;      // 下标：x 或 y
            int size = horizontal ? 3 : 4;      // 下标：w 或 h
            boxes.Sort(delegate(double[] a, double[] b) { return a[axis].CompareTo(b[axis]); });
            double first = boxes[0][axis];
            double last = boxes[boxes.Count - 1][axis] + boxes[boxes.Count - 1][size];
            double total = 0;
            foreach (double[] b in boxes) total += b[size];
            double gap = (last - first - total) / (boxes.Count - 1);
            double at = first;
            foreach (double[] b in boxes)
            {
                Dictionary<string, object> p = FirstProp(_widgets[(int)b[0]] as Dictionary<string, object>);
                if (p != null) p[horizontal ? "x" : "y"] = Math.Round(at);
                at += b[size] + gap;
            }
            MarkDirty();
            Render();
            BuildInspector();
        }

        private void WindowKeyDown(object sender, KeyEventArgs e)
        {
            if (_page != "theme") return;
            if (_drag.IsDragging || _drag.Boxing) return;
            if (e.OriginalSource is TextBox) return;
            if (e.Key == Key.Delete && _picked.Count > 0) { Delete(); e.Handled = true; return; }
            if (e.Key == Key.Escape && _picked.Count > 0) { PickOnly(-1); Render(); BuildInspector(); e.Handled = true; return; }
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.A)
            {
                List<int> all = new List<int>();
                for (int i = 0; i < (_widgets == null ? 0 : _widgets.Count); i++) all.Add(i);
                PickSet(all);
                Render();
                BuildInspector();
                e.Handled = true;
                return;
            }
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.C) { CopyWidget(); e.Handled = true; return; }
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.V) { PasteWidget(); e.Handled = true; return; }
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.D) { Duplicate(); e.Handled = true; return; }
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Z) { Undo(); e.Handled = true; return; }
            if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.Z)
            {
                Redo();
                e.Handled = true;
                return;
            }
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.S) { Save(true); e.Handled = true; }
        }

        private void CopyWidget()
        {
            if (_sel < 0 || _widgets == null) return;
            _clipboard = JsonOut.Write(_widgets[_sel]);
            ShowToast(Lang.T("theme.copy"));
        }

        private void PasteWidget()
        {
            if (_clipboard == null || _widgets == null) return;
            Dictionary<string, object> copy = Json.Parse(_clipboard) as Dictionary<string, object>;
            if (copy == null) return;
            Snapshot();
            copy["id"] = Guid.NewGuid().ToString();
            Dictionary<string, object> p = FirstProp(copy);
            if (p != null)
            {
                p["x"] = Math.Round(J.Num(p, "x") + 20);
                p["y"] = Math.Round(J.Num(p, "y") + 20);
            }
            _widgets.Add(copy);
            PickOnly(_widgets.Count - 1);
            MarkDirty();
            Render();
            BuildInspector();
        }

        /// <summary>文档的 JSON 跟已保存的基线不一样时，就是「脏」的。</summary>
        private void MarkDirty()
        {
            UpdateTitle();
        }

    }
}

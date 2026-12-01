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
    /// <summary>属性面板与数值规则。</summary>
    public sealed partial class Editor
    {
        private void BuildInspector()
        {
            Dictionary<string, object> p = SelectedProp();
            // 官方 .ops_right2--list 在未选中时是空的，没有占位文案。
            if (p == null) { InspectorHost.Show(null, null, this); return; }

            string kind = J.Str(_widgets[_sel] as Dictionary<string, object>, "type");
            InspectorHost.Show(p, Inspector.Fields(kind, p), this);
        }

        /// <summary>当前主题里已经用到的所有颜色，给取色器的预设用。</summary>
        private List<string> ThemeColors()
        {
            List<string> list = new List<string>();
            if (_widgets == null) return list;
            foreach (object o in _widgets)
            {
                Dictionary<string, object> w = J.Obj(o);
                Dictionary<string, object> p = FirstProp(w);
                if (p == null) continue;
                foreach (KeyValuePair<string, object> kv in p)
                {
                    if (!kv.Key.EndsWith("Color")) continue;
                    string css = kv.Value as string;
                    if (css == null || css.Length == 0) continue;
                    if (!list.Contains(css)) list.Add(css);
                }
            }
            return list;
        }

        // 各行通过 IInspectorHost 回调；撤销事务、取值范围规则和两个选择器仍然归窗口所有。

        void IInspectorHost.Edit(Action mutate) { Edit(mutate); }

        void IInspectorHost.Changed() { Changed(); }

        double IInspectorHost.ClampNumeric(Dictionary<string, object> properties, string key, double value)
        {
            return ClampNumeric(properties, key, value);
        }

        IList<string> IInspectorHost.ThemeColors() { return ThemeColors(); }

        string IInspectorHost.PickColor(string current, IList<string> presets)
        {
            return ColorPicker.Run(this, current, new List<string>(presets ?? new string[0]));
        }

        string IInspectorHost.PickIconFile() { return Dialogs.OpenIconFile(); }

        void IInspectorHost.AlignSlot(int slot) { AlignSlot(slot); }

        void IInspectorHost.RebuildInspector() { BuildInspector(); }

        /// <summary>
        /// 官方表单强制的取值范围（themeData-f850a538.js）：
        /// maxValue ≥ 1、minValue ≤ maxValue - 1、x/y 落在画布内。
        /// </summary>
        private double ClampNumeric(Dictionary<string, object> p, string key, double v)
        {
            if (double.IsNaN(v) || double.IsInfinity(v))
                return J.Num(p, key, 0);
            double defCw, defCh;
            ThemeLibrary.DefaultCanvasSize(_theme, out defCw, out defCh);
            double cw = J.F(J.Get(p, "canvasProperties"), "width", (float)defCw);
            double ch = J.F(J.Get(p, "canvasProperties"), "height", (float)defCh);
            if (cw <= 0) cw = defCw;
            if (ch <= 0) ch = defCh;
            switch (key)
            {
                case "x": return Math.Max(0, Math.Min(cw, v));
                case "y": return Math.Max(0, Math.Min(ch, v));
                case "maxValue":
                {
                    double min = p.ContainsKey("minValue") ? J.Num(p, "minValue", 0) : 0;
                    return Math.Max(Math.Max(1, min + 1), Math.Min(1e9, v));
                }
                case "minValue":
                {
                    double max = J.Num(p, "maxValue", 100);
                    return Math.Max(0, Math.Min(Math.Max(0, max - 1), v));
                }
                case "maxTickCount": return Math.Max(2, Math.Min(200, Math.Round(v)));
                case "fontSize": return Math.Max(1, Math.Min(500, v));
                case "opacity": return Math.Max(0, Math.Min(100, v));
                case "italicAngle": return Math.Max(-80, Math.Min(80, v));
                case "rotate": return Math.Max(-360, Math.Min(360, v));
                case "angleStart":
                case "angleEnd":
                    return Math.Max(-720, Math.Min(720, v));
                case "radius":
                case "width":
                case "height":
                    return Math.Max(0, Math.Min(8192, v));
                case "lineWidth":
                case "cornerRadius":
                    return Math.Max(0, Math.Min(2000, v));
                default: return Math.Max(-1e9, Math.Min(1e9, v));
            }
        }

        /// <summary>提交一次属性面板的修改：脏标记按基线重算。</summary>
        private void Changed()
        {
            RecomputeDirty();
            Render();
        }

        /// <summary>记下当前主题已保存的那份 JSON；脏标记就是跟它比。</summary>
        private void MarkBaseline()
        {
            _doc.MarkBaseline();
            UpdateTitle();
        }

        /// <summary>"脏"的含义是"跟已保存的基线不一样"，所以撤销回基线它就自己清了。</summary>
        private void RecomputeDirty()
        {
            UpdateTitle();
        }

        /// <summary>
        /// 主题内容唯一的编辑入口：先留底、再改、记一条撤销、然后提交。
        /// 改完 JSON 没变的，什么都不记。
        /// </summary>
        private void Edit(Action mutate)
        {
            if (!_doc.Edit(mutate)) return;      // 空写不记历史
            UpdateHistoryButtons();
            RecomputeDirty();
            RequestRender();
        }

        /// <summary>Put the open theme back to its saved content (真实回滚，不是只清标记).</summary>
        private void DiscardEdits()
        {
            if (!_doc.Discard()) return;
            UpdateHistoryButtons();
            RefreshBackdrop();
            Render();
            BuildInspector();
            UpdateTitle();
        }

        private void Snapshot()
        {
            _doc.PushUndo();
            UpdateHistoryButtons();
            MarkDirty();
        }

        private void UpdateHistoryButtons()
        {
            Button u = this.FindName("UndoButton") as Button;
            Button r = this.FindName("RedoButton") as Button;
            if (u != null) u.IsEnabled = _undo.Count > 0;
            if (r != null) r.IsEnabled = _redo.Count > 0;
        }

    }
}

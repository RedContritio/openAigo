// 控件面板（增删改）与主题树的直接操作。
//
// 这里所有东西都直接在解析好的主题树上改：选中控件就是往 `osd.widget` 里取下标，拖动就把它
// 自己的 `x`/`y` 写回属性字典，预览用的是推流器同一个 Renderer。没有第二份模型要同步。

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
    /// <summary>控件面板与增删改。</summary>
    public sealed partial class Editor
    {
        private void BuildPalette()
        {
            List<PaletteItem> rows = new List<PaletteItem>(PaletteEntries.Length);
            for (int i = 0; i < PaletteEntries.Length; i++)
                rows.Add(new PaletteItem(PaletteEntries[i][0], Lang.T(PaletteEntries[i][1]), AddWidget));
            PaletteHost.Show(rows);
        }

        /// <summary>确认之后把当前主题里的控件清空。</summary>
        private void ClearWidgets()
        {
            if (_widgets == null || _widgets.Count == 0) return;
            if (!Ui.Confirm(this, Lang.T("theme.tips"),
                Lang.T("theme.tips2") + " (" + _widgets.Count + ")")) return;
            Snapshot();
            _widgets.Clear();
            PickOnly(-1);
            MarkDirty();
            Render();
            BuildInspector();
        }

        private void AddWidget(string type)
        {
            if (_theme == null || _widgets == null) return;
            Snapshot();
            double defCw, defCh;
            ThemeLibrary.DefaultCanvasSize(_theme, out defCw, out defCh);
            int cw = (int)Math.Round(defCw), ch = (int)Math.Round(defCh);
            if (_widgets.Count > 0)
            {
                Dictionary<string, object> first = FirstProp(_widgets[0] as Dictionary<string, object>);
                if (first != null)
                {
                    cw = (int)Math.Round(J.F(J.Get(first, "canvasProperties"), "width", (float)defCw));
                    ch = (int)Math.Round(J.F(J.Get(first, "canvasProperties"), "height", (float)defCh));
                }
            }
            if (cw <= 0) cw = (int)Math.Round(defCw);
            if (ch <= 0) ch = (int)Math.Round(defCh);
            Dictionary<string, object> p = Kinds.Template(type, cw, ch);
            // 新控件按网格错开落位并限制在画布内：连加多个也不会掉出画布底边。
            int slot = _widgets.Count;
            double maxX = Math.Max(20, cw - 120);
            double maxY = Math.Max(18, ch - 50);
            p["x"] = Math.Min(maxX, 20.0 + (slot % 4) * 220.0);
            p["y"] = Math.Min(maxY, 18.0 + ((slot / 4) % 3) * 68.0);

            List<object> props = new List<object>();
            props.Add(p);
            Dictionary<string, object> w = new Dictionary<string, object>();
            w["id"] = Guid.NewGuid().ToString();
            w["type"] = type;
            w["layerIndex"] = 0.0;
            w["widgetContent"] = "";
            w["property"] = props;
            _widgets.Add(w);

            PickOnly(_widgets.Count - 1);
            Render();
            BuildInspector();
        }

        private void Delete()
        {
            if (_widgets == null || _picked.Count == 0) return;
            Snapshot();
            List<int> doomed = new List<int>(_picked);
            doomed.Sort();
            for (int i = doomed.Count - 1; i >= 0; i--) _widgets.RemoveAt(doomed[i]);
            int next = doomed[0] - 1;
            if (next < 0) next = _widgets.Count > 0 ? 0 : -1;
            if (next >= _widgets.Count) next = _widgets.Count - 1;
            PickOnly(next);
            Render();
            BuildInspector();
        }

        private void Duplicate()
        {
            if (_widgets == null || _picked.Count == 0) return;
            Snapshot();
            List<int> created = new List<int>();
            List<int> source = new List<int>(_picked);
            foreach (int index in source)
            {
                Dictionary<string, object> src = _widgets[index] as Dictionary<string, object>;
                object clone = Json.Parse(JsonOut.Write(src));
                Dictionary<string, object> copy = clone as Dictionary<string, object>;
                copy["id"] = Guid.NewGuid().ToString();
                Dictionary<string, object> p = FirstProp(copy);
                if (p != null)
                {
                    p["x"] = J.Num(p, "x") + 20;
                    p["y"] = J.Num(p, "y") + 20;
                }
                _widgets.Add(copy);
                created.Add(_widgets.Count - 1);
            }
            PickSet(created);
            Render();
            BuildInspector();
        }

        private void Reorder(int delta)
        {
            if (_widgets == null || _picked.Count == 0) return;
            Snapshot();
            foreach (int index in _picked)
            {
                Dictionary<string, object> w = _widgets[index] as Dictionary<string, object>;
                w["layerIndex"] = J.Num(w, "layerIndex") + delta * 0.1;
            }
            Render();
        }
    }
}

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
    /// <summary>控件列表与背景素材的同步。</summary>
    public sealed partial class Editor
    {
        /// <summary>
        /// 让控件列表跟画布保持一致。只有控件集合变了才重建行；仅仅是选中变化就只挪高亮，
        /// 因为每帧拖动都重建会把焦点抢走。
        /// </summary>
        private void SyncWidgetList()
        {
            if (WidgetList == null) return;
            StringBuilder sig = new StringBuilder();
            if (_widgets != null)
            {
                foreach (object o in _widgets)
                {
                    Dictionary<string, object> w = J.Obj(o);
                    Dictionary<string, object> p = FirstProp(w);
                    sig.Append(J.Str(w, "type")).Append(':')
                       .Append(p == null ? "" : J.Str(p, "controlName")).Append('|');
                }
            }
            string text = sig.ToString();
            _suppress = true;
            if (text != _widgetSig)
            {
                _widgetSig = text;
                WidgetList.Items.Clear();
                if (_widgets != null)
                {
                    for (int i = 0; i < _widgets.Count; i++)
                    {
                        Dictionary<string, object> w = J.Obj(_widgets[i]);
                        Dictionary<string, object> p = FirstProp(w);
                        string kind = J.Str(w, "type");
                        string name = p == null ? "" : J.Str(p, "controlName");
                        if (name.Length == 0) name = Lang.T(Kinds.Title(kind));
                        WidgetList.Items.Add(new WidgetRow {
                            Name = name,
                            Info = kind + " · " + Lang.T("层级") + " " + J.Num(w, "layerIndex").ToString("0.#"),
                            Tint = Tint(kind)
                        });
                    }
                }
            }
            WidgetList.SelectedItems.Clear();
            foreach (int index in _picked)
                if (index >= 0 && index < WidgetList.Items.Count)
                    WidgetList.SelectedItems.Add(WidgetList.Items[index]);
            _suppress = false;
        }

        private void WidgetListChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppress || _widgets == null) return;
            List<int> picked = new List<int>();
            foreach (object o in WidgetList.SelectedItems)
            {
                int index = WidgetList.Items.IndexOf(o);
                if (index >= 0) picked.Add(index);
            }
            PickSet(picked);
            Render();
            // 选中「当前控件」里的一行时，右侧「控件信息」必须跟着变，
            // 否则面板会一直停在「未选中」。
            BuildInspector();
        }

        /// <summary>主题列表里的一行；项模板绑的就是这几个属性。</summary>
        public sealed class ThemeRow
        {
            public int StoreIndex { get; set; }
            public string Name { get; set; }
            public string Size { get; set; }
            public ICommand Delete { get; set; }
            public Visibility DeleteVisibility { get; set; }
        }

        /// <summary>原始的 store 树，供往返校验用。</summary>
        public Dictionary<string, object> Store { get { return _store; } }

        /// <summary>编辑器当前打开的那个主题。</summary>
        public Dictionary<string, object> Theme { get { return _theme; } }

        /// <summary>按文件路径设置背景；自检用它。</summary>
        public void SetBackdrop(string path)
        {
            if (_theme == null) return;
            Dictionary<string, object> bg = J.Get(_theme, "background");
            if (bg == null) { bg = new Dictionary<string, object>(); _theme["background"] = bg; }
            bg["type"] = MediaLib.KindOf(path);
            bg["path"] = path;
            bg["pathData"] = "";
            RefreshBackdrop();
            Render();
        }
    }
}

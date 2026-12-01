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
    /// <summary>选中集合与按键。</summary>
    public sealed partial class Editor
    {
        /// <summary><paramref name="index"/> 这个控件被选中时为真。</summary>
        private bool IsPicked(int index) { return _picked.Contains(index); }

        /// <summary>只选中一个控件；传 -1 清空选中。</summary>
        private void PickOnly(int index)
        {
            _picked.Clear();
            if (index >= 0) _picked.Add(index);
            _sel = index;
        }

        /// <summary>加选或减选一个控件，不动其余的。</summary>
        private void PickToggle(int index)
        {
            if (index < 0) return;
            if (_picked.Remove(index))
            {
                if (_sel == index) _sel = _picked.Count > 0 ? _picked[_picked.Count - 1] : -1;
                return;
            }
            _picked.Add(index);
            _picked.Sort();
            _sel = index;
        }

        /// <summary>选中顺序会影响编辑，所以始终保持有序。</summary>
        private void PickSet(IEnumerable<int> indices)
        {
            _picked.Clear();
            foreach (int i in indices) _picked.Add(i);
            _picked.Sort();
            _sel = _picked.Count > 0 ? _picked[_picked.Count - 1] : -1;
        }

        internal static Dictionary<string, object> FirstProp(Dictionary<string, object> widget)
        {
            List<object> props = J.GetArr(widget, "property");
            if (props == null || props.Count == 0) return null;
            return J.Obj(props[0]);
        }

        private int CanvasWidth()
        {
            double defCw, defCh;
            ThemeLibrary.DefaultCanvasSize(_theme, out defCw, out defCh);
            Dictionary<string, object> p = _widgets != null && _sel >= 0 ? SelectedProp() : null;
            float cw = p == null ? (float)defCw : J.F(J.Get(p, "canvasProperties"), "width", (float)defCw);
            return (int)Math.Round(cw <= 0 ? defCw : cw);
        }

        private Dictionary<string, object> SelectedProp()
        {
            if (_widgets == null || _sel < 0 || _sel >= _widgets.Count) return null;
            return FirstProp(_widgets[_sel] as Dictionary<string, object>);
        }

        /// <summary>
        /// 官方的 settings.logExport 导出的是应用日志。我们有两份：编辑器的错误日志和
        /// 推流进程的会话日志，一起打包到用户选的目录里，文件名带时间戳。
        /// </summary>
        private static string ReadLogShared(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return "(empty)\n";
            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete))
                using (StreamReader sr = new StreamReader(fs, Encoding.UTF8, true))
                {
                    string text = sr.ReadToEnd();
                    return text.Length > 0 ? text : "(empty)\n";
                }
            }
            catch (Exception ex)
            {
                return "(read error: " + ex.Message + ")\n";
            }
        }

        private void ExportLog(Window owner)
        {
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            string target = Dialogs.SaveFile(Lang.T("setting.log"), "Log|*.log|*.*|*.*",
                "aigo-log-" + stamp + ".log", owner ?? this);
            if (target == null) return;
            try
            {
                System.Text.StringBuilder sb = new System.Text.StringBuilder();
                string editorLog = Log.Path_;
                string prevLog = editorLog + ".1";
                string errorLog = Path.Combine(Path.GetTempPath(), "aigo-error.log");
                sb.Append("=== editor ").Append(DateTime.Now.ToString("s")).Append(" ===\n");
                sb.Append(ReadLogShared(editorLog));
                if (File.Exists(prevLog))
                {
                    sb.Append("\n=== editor (previous) ===\n");
                    sb.Append(ReadLogShared(prevLog));
                }
                sb.Append("\n=== crash/error ===\n");
                sb.Append(ReadLogShared(errorLog));
                File.WriteAllText(target, sb.ToString(), new System.Text.UTF8Encoding(false));
                ShowToast(Lang.T("日志已导出"));
            }
            catch (Exception e)
            {
                Ui.Message(owner ?? this, Lang.T("theme.tips"), Lang.T("导出失败：") + e.Message);
            }
        }

        private static void Trace(string m)
        {
            // 纯诊断：没人显式打开的话 `Log.Debug` 是空操作，所以渲染路径不再每帧同步写一次文件。
            Log.Debug("render", m);
        }
    }
}

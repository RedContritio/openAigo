// 文档状态：store 树、主题列表、打开的主题及其控件、选区、撤销栈、脏标记基线、编辑事务。
// 窗口只保留 UI 接线与布局，并通过转发属性读写这里的内容，所以文档只有一个宿主。

using System;
using System.Collections.Generic;

using OpenAigo.Core;
using OpenAigo.Render;
using OpenAigo.Hardware;
using OpenAigo.Transport;
namespace OpenAigo.App
{
    public sealed class DocumentSession
    {
        public Dictionary<string, object> Store;
        /// <summary>store 里 `customizationTheme` 那一行。</summary>
        public List<object> Themes;
        public Dictionary<string, object> Theme;
        /// <summary>就是 <see cref="Theme"/> 里 osd.widget 的那个 list，不是副本。</summary>
        public List<object> Widgets;
        public int Index = -1;
        /// <summary>-1 表示没有主选中。</summary>
        public int Selection = -1;
        public readonly List<int> Picked = new List<int>();
        /// <summary>撤销/重做栈，元素是主题的序列化快照。</summary>
        public readonly List<string> Undo = new List<string>();
        public readonly List<string> Redo = new List<string>();
        /// <summary>打开主题保存时的 JSON；脏就是"和它不一样"。</summary>
        public string Baseline;
        /// <summary>读盘时的文件状态，用于检测外部改动。</summary>
        public StoreFile.Snapshot StoreSnapshot;

        public bool IsDirty
        {
            get { return Theme != null && Baseline != null && JsonOut.Write(Theme) != Baseline; }
        }

        public void MarkBaseline()
        {
            Baseline = Theme == null ? null : JsonOut.Write(Theme);
        }

        /// <summary>
        /// 跑一次编辑：先留现场，改，再决定要不要记历史。JSON 没变的写操作不记——
        /// 否则撤销栈里全是点了没反应的条目。
        /// </summary>
        public bool Edit(Action mutate)
        {
            if (Theme == null || mutate == null) return false;
            string before = JsonOut.Write(Theme);
            mutate();
            string after = JsonOut.Write(Theme);
            if (after == before) return false;
            Undo.Add(before);
            if (Undo.Count > 100) Undo.RemoveAt(0);
            Redo.Clear();
            return true;
        }

        /// <summary>捕获当前主题快照，供拖拽/缩放等持续手势在结束时按实际变更决定是否入撤销栈。</summary>
        public string CaptureSnapshot()
        {
            return Theme == null ? null : JsonOut.Write(Theme);
        }

        /// <summary>若当前主题相对 <paramref name="beforeJson"/> 发生实质变化，才提交历史并清空重做栈。</summary>
        public bool CommitSnapshot(string beforeJson)
        {
            if (Theme == null || beforeJson == null) return false;
            string after = JsonOut.Write(Theme);
            if (after == beforeJson) return false;
            Undo.Add(beforeJson);
            if (Undo.Count > 100) Undo.RemoveAt(0);
            Redo.Clear();
            return true;
        }

        /// <summary>拖拽这类"改动已经发生"的编辑走这里：只记历史，不再执行变更。</summary>
        public void PushUndo()
        {
            if (Theme == null) return;
            Undo.Add(JsonOut.Write(Theme));
            if (Undo.Count > 100) Undo.RemoveAt(0);
            Redo.Clear();
        }

        public bool CanUndo { get { return Undo.Count > 0; } }
        public bool CanRedo { get { return Redo.Count > 0; } }

        /// <summary>就地换掉打开主题的内容，<see cref="Theme"/> 这个字典对象本身不变。</summary>
        public void Restore(string json)
        {
            if (Theme == null || json == null) return;
            Dictionary<string, object> state = Json.Parse(json) as Dictionary<string, object>;
            if (state == null) return;
            Theme.Clear();
            foreach (KeyValuePair<string, object> kv in state) Theme[kv.Key] = kv.Value;
            Dictionary<string, object> osd = J.Get(Theme, "osd");
            if (osd != null && !(J.GetArr(osd, "widget") is List<object>))
                osd["widget"] = new List<object>();
            Widgets = osd == null ? null : J.GetArr(osd, "widget");
        }

        public bool UndoStep()
        {
            string state = PopUndo();
            if (state == null) return false;
            Restore(state);
            return true;
        }

        public bool RedoStep()
        {
            string state = PopRedo();
            if (state == null) return false;
            Restore(state);
            return true;
        }

        /// <summary>退一条历史拿回要恢复的 JSON；当前状态会被推进重做栈。</summary>
        public string PopUndo()
        {
            if (Undo.Count == 0 || Theme == null) return null;
            Redo.Add(JsonOut.Write(Theme));
            string state = Undo[Undo.Count - 1];
            Undo.RemoveAt(Undo.Count - 1);
            return state;
        }

        /// <summary>进一条历史拿回要恢复的 JSON；当前状态会被推回撤销栈。</summary>
        public string PopRedo()
        {
            if (Redo.Count == 0 || Theme == null) return null;
            Undo.Add(JsonOut.Write(Theme));
            string state = Redo[Redo.Count - 1];
            Redo.RemoveAt(Redo.Count - 1);
            return state;
        }

        public bool Discard()
        {
            if (Theme == null || Baseline == null) return false;
            Dictionary<string, object> saved = Json.Parse(Baseline) as Dictionary<string, object>;
            if (saved == null) return false;
            Theme.Clear();
            foreach (KeyValuePair<string, object> kv in saved) Theme[kv.Key] = kv.Value;
            Dictionary<string, object> osd = J.Get(Theme, "osd");
            if (osd != null && !(J.GetArr(osd, "widget") is List<object>))
                osd["widget"] = new List<object>();
            Widgets = osd == null ? null : J.GetArr(osd, "widget");
            Undo.Clear();
            Redo.Clear();
            return true;
        }

        public void OpenTheme(int index)
        {
            Theme = index >= 0 && Themes != null && index < Themes.Count
                ? Themes[index] as Dictionary<string, object> : null;
            Index = index;
            Selection = -1;
            Picked.Clear();
            Undo.Clear();
            Redo.Clear();
            if (Theme == null) { Widgets = null; Baseline = null; return; }
            Dictionary<string, object> osd = J.Get(Theme, "osd");
            if (osd == null) { osd = new Dictionary<string, object>(); Theme["osd"] = osd; }
            if (!(J.GetArr(osd, "widget") is List<object>)) osd["widget"] = new List<object>();
            Widgets = J.GetArr(osd, "widget");
            MarkBaseline();
        }
    }
}

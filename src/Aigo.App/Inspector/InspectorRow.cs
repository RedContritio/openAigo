// 控件信息面板里的一行 el-form-item，以数据形式存在。
// 行的长相在 InspectorView.xaml；这里只持值，并把改动交给宿主的事务入口。

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Input;
using System.Windows.Media;

using Aigo.Core;

namespace Aigo.App
{
    /// <summary>行需要宿主窗口提供的能力，由 Editor 实现。</summary>
    public interface IInspectorHost
    {
        /// <summary>在撤销事务里改主题。</summary>
        void Edit(Action mutate);

        void Changed();

        /// <summary>按官方表单允许的范围钳制数值。</summary>
        double ClampNumeric(Dictionary<string, object> properties, string key, double value);

        /// <summary>主题里已经用到的颜色，做取色器预设。</summary>
        IList<string> ThemeColors();

        /// <summary>开取色器；返回选中的 CSS 颜色，取消时返回 null。</summary>
        string PickColor(string current, IList<string> presets);

        /// <summary>选一个图标文件；取消时返回 null。</summary>
        string PickIconFile();

        void AlignSlot(int slot);

        void RebuildInspector();
    }

    public sealed class InspectorRow : INotifyPropertyChanged
    {
        private readonly IInspectorHost _host;
        private readonly Dictionary<string, object> _properties;
        private readonly Field _field;

        private string _text;
        private bool _checked;
        private Brush _swatch;
        private object _selected;
        private bool _quiet;

        public InspectorRow(IInspectorHost host, Dictionary<string, object> properties, Field field,
                            IList<object> choices)
        {
            _host = host;
            _properties = properties;
            _field = field;
            Choices = choices;
            AlignSlots = AlignCells;

            Label = Lang.T(field.Label);

            object value;
            properties.TryGetValue(field.Property, out value);
            switch (field.Kind)
            {
                case FieldKind.Check:
                    _checked = value is bool && (bool)value;
                    break;
                case FieldKind.Color:
                    _swatch = BrushFrom(Convert.ToString(value, CultureInfo.InvariantCulture));
                    break;
                case FieldKind.Select:
                    _selected = Match(value);
                    _text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
                    break;
                case FieldKind.Number:
                    double number = J.Num(properties, field.Property, 0);
                    _text = number.ToString("0.###", CultureInfo.InvariantCulture);
                    break;
                case FieldKind.Text:
                    _text = Convert.ToString(value, CultureInfo.InvariantCulture);
                    break;
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;

        /// <summary>九宫格，按阅读顺序从左到右、从上到下。</summary>
        public static readonly int[] AlignCells = new int[] { 1, 2, 3, 4, 5, 6, 7, 8, 9 };

        public string Label { get; private set; }

        public FieldKind Kind { get { return _field.Kind; } }

        public string Property { get { return _field.Property; } }

        /// <summary>下拉的候选项：数据源/图表类型是 SelectOption，字体是纯字符串。</summary>
        public IList<object> Choices { get; private set; }

        public IList<int> AlignSlots { get; private set; }

        /// <summary>el-input 的值；只有文本行和数字行需要双向绑定。</summary>
        public string Text
        {
            get { return _text; }
            set
            {
                if (_text == value) return;
                _text = value;
                Raise("Text");
                Raise("PlaceholderVisible");
                if (_quiet) return;
                if (Kind == FieldKind.Number) CommitNumber();
                else
                {
                    if (Kind == FieldKind.Select)
                    {
                        _selected = Match(value);
                        Raise("Selected");
                    }
                    CommitText();
                }
            }
        }

        /// <summary>只有控件名称那一行带占位提示。</summary>
        public bool PlaceholderVisible
        {
            get { return Property == "controlName" && string.IsNullOrEmpty(_text); }
        }

        public string Placeholder { get { return Lang.T("theme.inputControlName"); } }

        public bool Checked
        {
            get { return _checked; }
            set
            {
                if (_checked == value) return;
                _checked = value;
                Raise("Checked");
                bool on = value;
                _host.Edit(delegate { _properties[Property] = on; });
            }
        }

        public Brush Swatch
        {
            get { return _swatch; }
            private set { _swatch = value; Raise("Swatch"); }
        }

        public object Selected
        {
            get { return _selected; }
            set
            {
                if (Equals(_selected, value)) return;
                _selected = value;
                Raise("Selected");
                SelectOption option = value as SelectOption;
                string picked = option != null ? option.Value : value as string;
                if (picked == null) return;
                if (_text != picked)
                {
                    _quiet = true;
                    _text = picked;
                    Raise("Text");
                    _quiet = false;
                }
                string sel = picked;
                _host.Edit(delegate { _properties[Property] = sel; });
                if (Property == "chartType") _host.RebuildInspector();
            }
        }

        public ICommand CommitCommand
        {
            get
            {
                return new RelayCommand(delegate(object param)
                {
                    if (param is string s) _text = s;
                    if (Kind == FieldKind.Number) CommitNumber();
                    else CommitText();
                });
            }
        }

        public ICommand PickColorCommand
        {
            get
            {
                return new RelayCommand(delegate
                {
                    object raw;
                    string current = _properties.TryGetValue(Property, out raw)
                        ? Convert.ToString(raw, CultureInfo.InvariantCulture)
                        : "";
                    string picked = _host.PickColor(current, _host.ThemeColors());
                    if (picked == null) return;
                    string sel = picked;
                    _host.Edit(delegate { _properties[Property] = sel; });
                    Swatch = BrushFrom(picked);
                    _host.Changed();
                });
            }
        }

        /// <summary>选好图标后读成 data URL 存进 base64，主题因此自带图片。</summary>
        public ICommand PickIconCommand
        {
            get
            {
                return new RelayCommand(delegate
                {
                    string file = _host.PickIconFile();
                    if (file == null) return;
                    try
                    {
                        string ext = System.IO.Path.GetExtension(file).ToLowerInvariant();
                        if (ext == ".svg")
                        {
                            Ui.Message(null, Lang.T("theme.tips"), Lang.T("暂不支持 SVG 图标，请选择 PNG / JPG / GIF 图片。"));
                            return;
                        }
                        const long MaxIconBytes = 2L * 1024 * 1024;
                        System.IO.FileInfo fi = new System.IO.FileInfo(file);
                        if (!fi.Exists || fi.Length <= 0 || fi.Length > MaxIconBytes)
                        {
                            Ui.Message(null, Lang.T("theme.tips"), Lang.T("theme.importError") + "：<= 2 MB");
                            return;
                        }
                        byte[] raw = System.IO.File.ReadAllBytes(file);
                        // 校验图标确为可解码图片，防止误选大文件或非图片撑爆 store.json 与撤销栈。
                        using (System.IO.MemoryStream ms = new System.IO.MemoryStream(raw))
                        using (System.Drawing.Image img = System.Drawing.Image.FromStream(ms, true, true))
                        {
                            if (img.Width <= 0 || img.Height <= 0)
                                throw new System.IO.InvalidDataException("invalid image");
                        }
                        string mime = ext == ".png" ? "png"
                            : ext == ".gif" ? "gif"
                            : ext == ".ico" ? "x-icon"
                            : "jpeg";
                        string encoded = "data:image/" + mime + ";base64,"
                            + Convert.ToBase64String(raw);
                        _host.Edit(delegate { _properties[Property] = encoded; });
                        _host.Changed();
                    }
                    catch (Exception e)
                    {
                        Ui.Message(null, Lang.T("theme.tips"), Lang.T("theme.importError") + "：" + e.Message);
                    }
                });
            }
        }

        public ICommand AlignCommand
        {
            get
            {
                return new RelayCommand(delegate(object slot)
                {
                    _host.AlignSlot(Convert.ToInt32(slot, CultureInfo.InvariantCulture));
                });
            }
        }

        public string IconCaption { get { return Lang.T("theme.clickSelectImg"); } }

        private void CommitText()
        {
            string v = _text ?? "";
            _host.Edit(delegate { _properties[Property] = v; });
        }

        private void CommitNumber()
        {
            double parsed;
            if (!double.TryParse(_text, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed)
                || double.IsNaN(parsed) || double.IsInfinity(parsed))
            {
                string reverted = J.Num(_properties, Property, 0).ToString("0.###", CultureInfo.InvariantCulture);
                SyncClampedText(reverted);
                return;
            }
            double n = _host.ClampNumeric(_properties, Property, parsed);
            _host.Edit(delegate { _properties[Property] = n; });
            string formatted = n.ToString("0.###", CultureInfo.InvariantCulture);
            SyncClampedText(formatted);
            _host.Changed();
        }

        private void SyncClampedText(string formatted)
        {
            bool changed = _text != formatted;
            _quiet = true;
            _text = formatted;
            Raise("Text");
            _quiet = false;
            if (changed)
            {
                // WPF UpdateSource 期间同步触发的 PropertyChanged("Text") 会被防重入机制吞掉，
                // 异步以 DataBind 优先级补发一次确保 TextBox 界面立即可见钳制/回退后的数值。
                System.Windows.Threading.Dispatcher disp = System.Windows.Threading.Dispatcher.CurrentDispatcher;
                if (disp != null && !disp.HasShutdownStarted)
                {
                    disp.BeginInvoke(System.Windows.Threading.DispatcherPriority.DataBind,
                        new Action(delegate { Raise("Text"); }));
                }
            }
        }

        /// <summary>下拉里显示的是选项对象，所以要把存下来的值对到它上面。</summary>
        private object Match(object value)
        {
            string wanted = Convert.ToString(value, CultureInfo.InvariantCulture);
            if (Choices == null) return wanted;
            foreach (object entry in Choices)
            {
                SelectOption option = entry as SelectOption;
                if (option != null && option.Value == wanted) return option;
                string text = entry as string;
                if (text != null && text == wanted) return text;
            }
            return wanted;
        }

        private void Raise(string name)
        {
            PropertyChangedEventHandler handler = PropertyChanged;
            if (handler != null) handler(this, new PropertyChangedEventArgs(name));
        }

        /// <summary>由主题里的 CSS 颜色串做成一支 WPF 笔刷。</summary>
        public static Brush BrushFrom(string css)
        {
            System.Drawing.Color c = J.Color(css, System.Drawing.Color.Transparent);
            return new SolidColorBrush(Color.FromArgb(c.A, c.R, c.G, c.B));
        }
    }

    /// <summary>下拉里的一项：存下来的值，加上它的显示文字。</summary>
    public sealed class SelectOption
    {
        public SelectOption(string value, string label)
        {
            Value = value;
            Label = label;
        }

        public string Value { get; private set; }

        public string Label { get; private set; }

        public override string ToString() { return Label; }
    }

    /// <summary>最小的 ICommand 实现，好让标记直接绑到普通委托上。</summary>
    public sealed class RelayCommand : ICommand
    {
        private readonly Action<object> _run;
        private readonly object _pinned;

        public RelayCommand(Action<object> run) : this(run, null) { }

        /// <summary>固定参数版：永远把 <paramref name="pinned"/> 传进去，供给不出
        /// CommandParameter 的标记使用。</summary>
        public RelayCommand(Action<object> run, object pinned)
        {
            _run = run;
            _pinned = pinned;
        }

        /// <summary>这个视图里的命令从不把自己置为不可用。</summary>
        public event EventHandler CanExecuteChanged { add { } remove { } }

        public bool CanExecute(object parameter) { return true; }

        public void Execute(object parameter) { _run(_pinned ?? parameter); }
    }
}

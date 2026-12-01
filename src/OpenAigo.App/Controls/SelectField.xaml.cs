// SelectField —— 收起状态的 el-select。结构在 SelectField.xaml 里；这个文件只管选项列表和
// 当前选中的下标。

using System;
using System.Collections.Generic;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace OpenAigo.App
{
    /// <summary>下拉里的一项。</summary>
    public sealed class SelectOptionItem
    {
        public SelectOptionItem(SelectField owner, int index, string label, bool enabled, bool selected)
        {
            Label = label;
            Enabled = enabled;
            Selected = selected;
            Foreground = selected ? Look.Pink : Look.Dim;
            Opacity = enabled ? 1.0 : 0.35;
            Note = enabled ? null : Lang.T("本编辑器尚未支持这一项。");
            Cursor = enabled ? Cursors.Hand : Cursors.Arrow;
            Pick = new RelayCommand(delegate { owner.Choose(index); }, index);
        }

        public string Label { get; private set; }

        public bool Enabled { get; private set; }

        public bool Selected { get; private set; }

        public Brush Foreground { get; private set; }

        public double Opacity { get; private set; }

        public string Note { get; private set; }

        public Cursor Cursor { get; private set; }

        public ICommand Pick { get; private set; }
    }

    /// <summary>设置页那些行用的下拉控件。</summary>
    public partial class SelectField : UserControl
    {
        private string[] _labels = new string[0];
        private bool[] _enabled;
        private int _index;
        private Action<int> _changed;

        public SelectField()
        {
            InitializeComponent();
        }

        public int Index { get { return _index; } }

        /// <summary>装好选项；<paramref name="enabled"/> 传 null 表示全部可用。</summary>
        public void Configure(string[] labels, bool[] enabled, int index, Action<int> changed)
        {
            _labels = labels ?? new string[0];
            _enabled = enabled;
            _changed = changed;
            if (_labels.Length == 0)
            {
                _index = -1;
                ValueText.Text = "";
                OptionHost.ItemsSource = null;
                return;
            }
            if (index < 0 || index >= _labels.Length) index = 0;
            _index = index;

            ValueText.Text = _labels[index];

            List<SelectOptionItem> options = new List<SelectOptionItem>(_labels.Length);
            for (int i = 0; i < _labels.Length; i++)
                options.Add(new SelectOptionItem(this, i, _labels[i],
                    enabled == null || (i < enabled.Length && enabled[i]), i == index));
            OptionHost.ItemsSource = options;
        }

        public void SetIndex(int index)
        {
            if (index < 0 || index >= _labels.Length) return;
            _index = index;
            ValueText.Text = _labels[index];
            Configure(_labels, _enabled, index, _changed);
        }

        /// <summary>由某个选项行来调；禁用的行会被忽略。</summary>
        internal void Choose(int index)
        {
            if (_enabled != null && (index < 0 || index >= _enabled.Length || !_enabled[index])) return;
            Menu.IsOpen = false;
            SetIndex(index);
            Action<int> handler = _changed;
            if (handler != null) handler(index);
        }
    }
}

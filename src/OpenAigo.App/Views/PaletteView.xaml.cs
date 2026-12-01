// PaletteView —— 添加控件用的那个列表。行是数据，版式在 PaletteView.xaml 里。

using System;
using System.Collections.Generic;
using System.Windows.Input;

namespace OpenAigo.App
{
    /// <summary>编辑器可以添加的一种控件类型。</summary>
    public sealed class PaletteItem
    {
        public PaletteItem(string type, string label, Action<string> add)
        {
            Type = type;
            Label = label;
            Add = new RelayCommand(delegate(object unused) { add(Type); });
        }

        /// <summary>主题 JSON 里存的那个 `type` 值。</summary>
        public string Type { get; private set; }

        /// <summary>这种控件的官方措辞。</summary>
        public string Label { get; private set; }

        /// <summary>往当前主题末尾追加一个这种控件。</summary>
        public ICommand Add { get; private set; }
    }

    /// <summary>承载可添加控件类型的列表。</summary>
    public partial class PaletteView : System.Windows.Controls.UserControl
    {
        public PaletteView()
        {
            InitializeComponent();
        }

        /// <summary>启动时装一次行。</summary>
        public void Show(IList<PaletteItem> items)
        {
            ItemHost.ItemsSource = items;
        }
    }
}

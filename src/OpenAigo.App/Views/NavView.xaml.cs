// NavView —— 左侧导航条。行是数据，版式在 NavView.xaml 里。

using System.Collections.Generic;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OpenAigo.App
{
    /// <summary>导航条上的一页。</summary>
    public sealed class NavItem : System.ComponentModel.INotifyPropertyChanged
    {
        private bool _active;
        private string _label;

        public NavItem(string key, string labelKey, string label, string iconFile)
        {
            Key = key;
            LabelKey = labelKey;
            _label = label;
            IconFile = iconFile;
        }

        public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;

        public string Key { get; private set; }

        public string LabelKey { get; private set; }

        /// <summary>这一页的官方措辞。</summary>
        public string Label
        {
            get { return _label; }
            set
            {
                if (_label == value) return;
                _label = value;
                var handler = PropertyChanged;
                if (handler != null) handler(this, new System.ComponentModel.PropertyChangedEventArgs("Label"));
            }
        }

        /// <summary>嵌在标签左边的图标资源名。</summary>
        public string IconFile { get; private set; }

        public ImageSource Icon { get { return AppTheme.Icon(IconFile, _active); } }

        /// <summary>主题切换后强制刷新绑定图标。</summary>
        public void RefreshIcon()
        {
            var handler = PropertyChanged;
            if (handler != null) handler(this, new System.ComponentModel.PropertyChangedEventArgs("Icon"));
        }

        /// <summary>把窗口切到这一页。</summary>
        public System.Windows.Input.ICommand Select { get; set; }

        public bool Active
        {
            get { return _active; }
            set
            {
                if (_active == value) return;
                _active = value;
                var handler = PropertyChanged;
                if (handler != null)
                {
                    handler(this, new System.ComponentModel.PropertyChangedEventArgs("Active"));
                    handler(this, new System.ComponentModel.PropertyChangedEventArgs("Icon"));
                }
            }
        }
    }

    /// <summary>承载页面列表，并给选中的那行上色。</summary>
    public partial class NavView : System.Windows.Controls.UserControl
    {
        private IList<NavItem> _items = new List<NavItem>();

        public NavView()
        {
            InitializeComponent();
        }

        /// <summary>启动时装一次页面列表：前四项贴顶，「设置」照官方 flex-grow 贴底。</summary>
        public void Show(IList<NavItem> items)
        {
            _items = items ?? new List<NavItem>();
            List<NavItem> top = new List<NavItem>();
            List<NavItem> bottom = new List<NavItem>();
            for (int i = 0; i < _items.Count; i++)
            {
                if (_items[i].Key == "setting") bottom.Add(_items[i]);
                else top.Add(_items[i]);
            }
            ItemHost.ItemsSource = top;
            BottomHost.ItemsSource = bottom;
        }

        /// <summary>把高亮挪到指定那一页。</summary>
        public void Highlight(string page)
        {
            for (int i = 0; i < _items.Count; i++)
                _items[i].Active = _items[i].Key == page;
        }

        /// <summary>切换语言后刷新全部导航标签。</summary>
        public void Relocalize()
        {
            for (int i = 0; i < _items.Count; i++)
                _items[i].Label = Lang.T(_items[i].LabelKey);
        }

        /// <summary>切换界面主题后刷新全部导航图标着色。</summary>
        public void RefreshIcons()
        {
            for (int i = 0; i < _items.Count; i++)
                _items[i].RefreshIcon();
        }
    }
}

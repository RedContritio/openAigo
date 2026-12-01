// InspectorView —— 控件信息表单。本身不含版式：每一行都是数据，行的样子在
// InspectorView.xaml 里。

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace OpenAigo.App
{
    /// <summary>某个控件的字段列表，由 <see cref="InspectorView"/> 渲染出来。</summary>
    public partial class InspectorView : System.Windows.Controls.UserControl
    {
        private static string[] _fontNames;

        public InspectorView()
        {
            InitializeComponent();
        }

        private void OnNumberKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Up && e.Key != Key.Down) return;
            TextBox box = sender as TextBox;
            InspectorRow row = box != null ? box.DataContext as InspectorRow : null;
            if (row == null) return;
            double delta = e.Key == Key.Up ? 1.0 : -1.0;
            if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) delta *= 10.0;
            row.StepBy(delta);
            e.Handled = true;
        }

        private void OnNumberWheel(object sender, MouseWheelEventArgs e)
        {
            TextBox box = sender as TextBox;
            if (box == null || !box.IsKeyboardFocused) return;
            InspectorRow row = box.DataContext as InspectorRow;
            if (row == null || e.Delta == 0) return;
            double delta = e.Delta > 0 ? 1.0 : -1.0;
            if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) delta *= 10.0;
            row.StepBy(delta);
            e.Handled = true;
        }

        /// <summary>
        /// 换掉整张表单。属性包为 null 就清空——官方面板在没选中任何控件时就是这个样子：
        /// 一个空列表，没有占位文案。
        /// </summary>
        public void Show(Dictionary<string, object> properties, Field[] fields, IInspectorHost host)
        {
            if (properties == null || fields == null || fields.Length == 0)
            {
                RowHost.ItemsSource = null;
                return;
            }

            List<InspectorRow> rows = new List<InspectorRow>(fields.Length);
            for (int i = 0; i < fields.Length; i++)
                rows.Add(new InspectorRow(host, properties, fields[i], ChoicesFor(fields[i], properties)));
            RowHost.ItemsSource = rows;
        }

        /// <summary>下拉行给的选项；其它种类都是空列表。</summary>
        private static IList<object> ChoicesFor(Field field, Dictionary<string, object> properties)
        {
            List<object> list = new List<object>();
            if (field.Kind != FieldKind.Select) return list;

            if (field.Property == "source")
            {
                Source[] sources = Inspector.Sources;
                for (int i = 0; i < sources.Length; i++)
                    list.Add(new SelectOption(sources[i].Value, Lang.T(sources[i].Key)));
            }
            else if (field.Property == "chartType")
            {
                // 官方两个 el-option：value 是 "line"/"bar"
                list.Add(new SelectOption("line", Lang.T("theme.lineChart")));
                list.Add(new SelectOption("bar", Lang.T("theme.barChart")));
            }
            else
            {
                string current = properties == null ? "" : OpenAigo.Core.J.Str(properties, field.Property).Trim();
                string[] fonts = FontFamilies();
                if (current.Length > 0 && Array.IndexOf(fonts, current) < 0)
                    list.Add(current);
                for (int i = 0; i < fonts.Length; i++) list.Add(fonts[i]);
            }
            return list;
        }

        /// <summary>
        /// 字体下拉的选项：官方先塞入 themeData-f850a538.js 里写死的五个，随后把
        /// themeCreator.getFontList() 的结果追加进来。渲染时找不到的字体名会静默回退，
        /// 所以这里再补上系统真正装了的。
        /// </summary>
        private static string[] FontFamilies()
        {
            if (_fontNames != null) return _fontNames;
            List<string> names = new List<string>(Inspector.Fonts);
            foreach (System.Windows.Media.FontFamily f in System.Windows.Media.Fonts.SystemFontFamilies)
            {
                string n = f.Source;
                if (n.Length > 0 && !names.Contains(n)) names.Add(n);
            }
            _fontNames = names.ToArray();
            return _fontNames;
        }
    }

    /// <summary>把 "align-03.png" 变成这个资源名的嵌入位图。</summary>
    public sealed class UiImageConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            int slot = System.Convert.ToInt32(value, CultureInfo.InvariantCulture);
            return AppTheme.Icon("align-0" + slot.ToString(CultureInfo.InvariantCulture) + ".png");
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }
}

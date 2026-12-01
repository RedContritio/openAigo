// Dialogs —— 编辑器要用的那几个模态窗口。
//
// 跟主窗口一样全是编译期 XAML，模板从 Program 装进应用程序资源的那份 styles.xaml 里取，
// 所以模态框不会跟它背后的编辑器长得不一样。
//
// 挑背景那个做成类而不是方法，是为了让自检能构造同一个窗口、离屏排好版再光栅化，
// 不必真跑一个模态循环。

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Markup;

using OpenAigo.Core;
using OpenAigo.Render;
using OpenAigo.Hardware;
using OpenAigo.Transport;
namespace OpenAigo.App
{
    /// <summary>从嵌入的 XAML 资源里载入一个窗口。</summary>
    public static class Ui
    {

        /// <summary>
        /// 官方 ElMessageBox：一个「确定」的提示框，标题 18px、正文 14px、白面板。
        /// </summary>
        public static void Message(Window owner, string title, string body)
        {
            ShowBox(owner, title, body, false);
        }

        /// <summary>官方 ElMessageBox.confirm：「取消 / 确定」，返回是否点了确定。</summary>
        public static bool Confirm(Window owner, string title, string body)
        {
            return ShowBox(owner, title, body, true);
        }

        /// <summary>为模态框兜底解析 Owner，避免未显式传入或尚未加载时出现无宿主浮窗。</summary>
        public static Window ResolveOwner(Window owner)
        {
            if (owner != null && owner.IsLoaded) return owner;
            Application app = Application.Current;
            if (app == null) return null;
            foreach (Window w in app.Windows)
                if (w != null && w.IsActive && w.IsLoaded) return w;
            if (app.MainWindow != null && app.MainWindow.IsLoaded) return app.MainWindow;
            return null;
        }

        private static bool ShowBox(Window owner, string title, string body, bool confirm)
        {
            MessageDialog dlg = new MessageDialog();
            Lang.Apply(dlg);
            dlg.TitleText.Text = title;
            Window resolved = ResolveOwner(owner);
            if (resolved != null) dlg.Owner = resolved;
            dlg.Title = title;
            dlg.Body.Text = body;
            dlg.OkButton.Content = Lang.T("theme.comfirm");
            Button cancel = dlg.CancelButton;
            cancel.Content = Lang.T("theme.cancel");
            cancel.Visibility = confirm ? Visibility.Visible : Visibility.Collapsed;
            dlg.Frame.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
            {
                if (e.ChangedButton == MouseButton.Left) { try { dlg.DragMove(); } catch (InvalidOperationException) { } }
            };
            bool ok = false;
            dlg.OkButton.Click += delegate { ok = true; dlg.Close(); };
            cancel.Click += delegate { ok = false; dlg.Close(); };
            dlg.PreviewKeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Key == Key.Escape) { ok = false; e.Handled = true; dlg.Close(); }
            };
            dlg.ShowDialog();
            return ok;
        }


        /// <summary>把一张嵌入的 PNG（来自 <c>src/AigoEdit/assets</c>）载成冻结的图源。</summary>
        public static BitmapImage Image(string fileName)
        {
            Assembly asm = Assembly.GetExecutingAssembly();
            string name = "OpenAigo.Assets." + fileName;
            using (Stream s = asm.GetManifestResourceStream(name))
            {
                if (s == null) throw new InvalidOperationException(name + " 未嵌入");
                BitmapImage bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.StreamSource = s;
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
        }
    }

    /// <summary>背景选择器里的一行。</summary>
    public sealed class MediaRow : INotifyPropertyChanged
    {
        public MediaEntry Entry;
        public string Name { get; set; }
        public string Info { get; set; }
        public string DeleteLabel { get; set; } = Lang.T("theme.delete");
        public double ItemWidth { get; set; } = double.NaN;
        public double ItemHeight { get; set; } = double.NaN;
        public Thickness ItemMargin { get; set; } = new Thickness(0, 0, 0, 20);
        public ICommand Delete { get; set; }

        public ImageSource Thumb
        {
            get { return _thumb; }
            set
            {
                _thumb = value;
                PropertyChangedEventHandler h = PropertyChanged;
                if (h != null) h(this, new PropertyChangedEventArgs("Thumb"));
            }
        }

        private ImageSource _thumb;

        public event PropertyChangedEventHandler PropertyChanged;
    }

    public static class Dialogs
    {
        /// <summary>问一行文字。取消时返回 null。</summary>
        public static string Prompt(Window owner, string title, string label, string value)
        {
            NameDialog dlg = new NameDialog();
            Lang.Apply(dlg);
            dlg.Title = title;
            Window resolved = Ui.ResolveOwner(owner);
            if (resolved != null) dlg.Owner = resolved;
            dlg.Prompt.Text = label;
            dlg.OkButton.Content = Lang.T("theme.comfirm");
            dlg.CancelButton.Content = Lang.T("theme.cancel");
            dlg.Frame.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
            {
                if (e.ChangedButton == MouseButton.Left) { try { dlg.DragMove(); } catch (InvalidOperationException) { } }
            };
            TextBox box = dlg.ValueBox;
            box.Text = value ?? "";
            dlg.Loaded += delegate
            {
                box.Focus();
                box.SelectAll();
            };

            string result = null;
            dlg.OkButton.Click += delegate
            {
                result = box.Text.Trim();
                dlg.Close();
            };
            dlg.CancelButton.Click += delegate { dlg.Close(); };
            box.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Key != Key.Enter) return;
                result = box.Text.Trim();
                dlg.Close();
            };
            dlg.ShowDialog();
            return result;
        }

        /// <summary>
        /// 从素材库里挑一个背景，顺带可以上传新文件。
        /// 返回选中的那一项；返回 null 且 <paramref name="cleared"/> 为真表示“不要背景”，
        /// 返回 null 而它为假表示用户取消了。
        /// </summary>
        public static MediaEntry PickBackdrop(Window owner, Dictionary<string, object> store,
                                              string dpi, string ratio, string current,
                                              out bool cleared)
        {
            BackdropPicker picker = new BackdropPicker(owner, store, dpi, ratio, current);
            picker.Window.ShowDialog();
            cleared = picker.Cleared;
            return picker.Picked;
        }

        internal static MediaRow MakeRow(MediaEntry e)
        {
            MediaRow row = new MediaRow();
            row.Entry = e;
            row.Name = e.Name;
            string size = "";
            try
            {
                if (e.Exists)
                {
                    long len = new FileInfo(e.Path).Length;
                    size = len >= 1048576
                        ? (len / 1048576.0).ToString("0.0") + " MB"
                        : (len / 1024.0).ToString("0") + " KB";
                }
                else size = Lang.T("文件已丢失");
            }
            catch (Exception) { }
            row.Info = e.Type + " · " + e.Dpi + (size.Length > 0 ? " · " + size : "");
            return row;
        }

        /// <summary>直接弹出文件选择 → 裁剪 → 入库（对应官方「上传背景」按钮）。</summary>
        public static MediaEntry UploadBackdrop(Window owner, Dictionary<string, object> store,
                                                string dpi, string ratio)
        {
            string file = OpenMediaFile(owner);
            if (file == null) return null;
            if (new FileInfo(file).Length >= 20L * 1024 * 1024)
            {
                Ui.Message(owner, Lang.T("theme.tips"), Lang.T("upload.materialTipsContent"));
                return null;
            }
            double[] size = BackdropPicker.ParseSize(dpi);
            double aspect = BackdropPicker.ParseRatio(ratio);
            string cropped;
            try
            {
                cropped = Crop.Run(owner, file, aspect, (int)size[0], (int)size[1]);
            }
            catch (Exception ex)
            {
                Ui.Message(owner, Lang.T("theme.tips"), Lang.T("上传失败：\n") + ex.Message);
                return null;
            }
            if (cropped == null) return null;
            string error;
            MediaEntry added = MediaLib.Import(store, cropped, dpi, ratio, out error);
            try { File.Delete(cropped); } catch (Exception) { }
            if (added == null)
            {
                Ui.Message(owner, Lang.T("theme.tips"), Lang.T("上传失败：\n") + error);
                return null;
            }
            return added;
        }

        public static string OpenMediaFile(Window owner = null)
        {
            Microsoft.Win32.OpenFileDialog dlg = new Microsoft.Win32.OpenFileDialog();
            dlg.Title = Lang.T("theme.addbackground");
            dlg.Filter = "背景素材|*.png;*.jpg;*.jpeg;*.mp4;*.gif;*.avi|PNG 图片|*.png"
                + "|JPG 图片|*.jpg;*.jpeg|MP4 / GIF / AVI|*.mp4;*.gif;*.avi";
            dlg.CheckFileExists = true;
            Window resolved = Ui.ResolveOwner(owner);
            return (resolved != null ? dlg.ShowDialog(resolved) : dlg.ShowDialog()) == true ? dlg.FileName : null;
        }

        public static string OpenIconFile(Window owner = null)
        {
            Microsoft.Win32.OpenFileDialog dlg = new Microsoft.Win32.OpenFileDialog();
            dlg.Title = Lang.T("theme.selectImg");
            dlg.Filter = "图片|*.png;*.jpg;*.jpeg;*.gif|所有文件|*.*";
            dlg.CheckFileExists = true;
            Window resolved = Ui.ResolveOwner(owner);
            return (resolved != null ? dlg.ShowDialog(resolved) : dlg.ShowDialog()) == true ? dlg.FileName : null;
        }

        public static string SaveFile(string title, string filter, string name, Window owner = null)
        {
            Microsoft.Win32.SaveFileDialog dlg = new Microsoft.Win32.SaveFileDialog();
            dlg.Title = title;
            dlg.Filter = filter;
            dlg.FileName = name;
            Window resolved = Ui.ResolveOwner(owner);
            return (resolved != null ? dlg.ShowDialog(resolved) : dlg.ShowDialog()) == true ? dlg.FileName : null;
        }

        public static string OpenFile(string title, string filter, Window owner = null)
        {
            Microsoft.Win32.OpenFileDialog dlg = new Microsoft.Win32.OpenFileDialog();
            dlg.Title = title;
            dlg.Filter = filter;
            dlg.CheckFileExists = true;
            Window resolved = Ui.ResolveOwner(owner);
            return (resolved != null ? dlg.ShowDialog(resolved) : dlg.ShowDialog()) == true ? dlg.FileName : null;
        }
    }

    /// <summary>背景选择器窗口及其行为。</summary>
    public sealed class BackdropPicker
    {
        public readonly Window Window;
        public MediaEntry Picked;
        public bool Cleared;
        public readonly List<MediaRow> Rows = new List<MediaRow>();

        private readonly bool _squareGrid;

        public BackdropPicker(Window owner, Dictionary<string, object> store,
                              string dpi, string ratio, string current)
        {
            _squareGrid = string.Equals((ratio ?? "").Trim(), "1:1", StringComparison.Ordinal);
            Window = new BackdropDialog();
            Lang.Apply(Window);
            BackdropDialog dlg = (BackdropDialog)Window;
            Window.Title = Lang.T("theme.bgMedia");
            dlg.UploadButton.Content = Lang.T("theme.addbackground");
            dlg.CancelButton.Content = Lang.T("theme.cancel");
            dlg.OkButton.Content = Lang.T("theme.comfirm");
            Window resolvedOwner = Ui.ResolveOwner(owner);
            if (resolvedOwner != null) Window.Owner = resolvedOwner;
            ListBox list = dlg.MediaList;
            if (_squareGrid)
            {
                // 官方 1:1 屏幕背景库：flex-wrap:wrap, gap:20px, item 220×220 双列排布（无尾边距，220+20+220=460 <= 468）。
                FrameworkElementFactory wrap = new FrameworkElementFactory(typeof(GapWrapPanel));
                wrap.SetValue(GapWrapPanel.HorizontalGapProperty, 20.0);
                wrap.SetValue(GapWrapPanel.VerticalGapProperty, 20.0);
                list.ItemsPanel = new ItemsPanelTemplate(wrap);
            }
            int selected = -1;

            // 按当前屏幕分辨率过滤素材（与官方 defaultMedia(sn) + media(sn) 一致），避免混入其它型号屏幕素材。
            List<MediaEntry> entries = MediaLib.Entries(store, dpi);
            for (int i = 0; i < entries.Count; i++)
            {
                MediaRow row = BuildRow(entries[i], store, list);
                // 视频行交给下面的 LoadVideoThumbs 后台抽帧，避免打开对话框时在 UI 线程同步卡住。
                if (!MediaLib.IsVideo(entries[i].Path))
                    row.Thumb = MediaLib.Preview(entries[i].Path, 640);
                Rows.Add(row);
                if (entries[i].Path == current) selected = i;
            }
            Reload(list, Rows, selected);
            LoadVideoThumbs(Rows, Window);

            list.MouseDoubleClick += delegate(object s, MouseButtonEventArgs e)
            {
                // 只响应真正点在 ListBoxItem 内容上的双击，忽略删除按钮或滚动条双击。
                DependencyObject dep = e.OriginalSource as DependencyObject;
                bool hitItem = false;
                while (dep != null)
                {
                    if (dep is Button || dep is System.Windows.Controls.Primitives.ScrollBar) return;
                    if (dep is ListBoxItem) { hitItem = true; break; }
                    dep = System.Windows.Media.VisualTreeHelper.GetParent(dep);
                }
                if (!hitItem) return;
                int index = list.SelectedIndex;
                if (index < 0 || index >= Rows.Count) return;
                Picked = Rows[index].Entry;
                Window.Close();
            };

            ((BackdropDialog)Window).UploadButton.Click += delegate
            {
                MediaEntry added = Dialogs.UploadBackdrop(Window, store, dpi, ratio);
                if (added == null) return;
                // 重复上传同哈希素材时先移除旧卡片再置顶，避免列表出现重复条目。
                for (int i = Rows.Count - 1; i >= 0; i--)
                {
                    if (ReferenceEquals(Rows[i].Entry.Node, added.Node)
                        || string.Equals(Rows[i].Entry.Path, added.Path, StringComparison.OrdinalIgnoreCase))
                        Rows.RemoveAt(i);
                }
                MediaRow row = BuildRow(added, store, list);
                if (!MediaLib.IsVideo(added.Path))
                    row.Thumb = MediaLib.Preview(added.Path, 640);
                Rows.Insert(0, row);
                Reload(list, Rows, 0);
                LoadVideoThumbs(Rows, Window);
            };

            ((BackdropDialog)Window).OkButton.Click += delegate
            {
                int index = list.SelectedIndex;
                if (index < 0 || index >= Rows.Count) { Window.Close(); return; }
                Picked = Rows[index].Entry;
                Window.Close();
            };
            ((BackdropDialog)Window).CancelButton.Click += delegate
            {
                Picked = null;
                Cleared = false;
                Window.Close();
            };
        }

        private MediaRow BuildRow(MediaEntry entry, Dictionary<string, object> store, ListBox list)
        {
            MediaRow row = Dialogs.MakeRow(entry);
            row.DeleteLabel = Lang.T("theme.delete");
            if (_squareGrid)
            {
                row.ItemWidth = 220;
                row.ItemHeight = 220;
                row.ItemMargin = new Thickness(0);
            }
            row.Delete = new RelayCommand(delegate { DeleteRow(row, store, list); }, null);
            return row;
        }

        private void DeleteRow(MediaRow row, Dictionary<string, object> store, ListBox list)
        {
            int index = Rows.IndexOf(row);
            if (index < 0) return;
            MediaEntry entry = row.Entry;
            int users = MediaLib.Users(store, entry.Path);
            if (users > 0)
            {
                Ui.Message(Window, Lang.T("theme.tips"), Lang.T("theme.dialogTitle.mediaIsUsed") + " (" + users + ")");
                return;
            }
            string confirmBody = IsHexHashName(entry.Name)
                ? Lang.T("theme.deleteBgTips")
                : Lang.T("theme.deleteBgTips") + "\n\n" + entry.Name;
            if (!Ui.Confirm(Window, Lang.T("theme.tips"), confirmBody)) return;
            // 先删物理文件（若在受管素材目录内），删盘失败则保留库引用，防止留下孤儿文件。
            if (entry.Exists)
            {
                if (MediaLib.IsInsideMediaRoot(entry.Path))
                {
                    try { File.Delete(entry.Path); }
                    catch (Exception e)
                    {
                        Ui.Message(Window, Lang.T("theme.tips"), Lang.T("theme.deleteError") + "：\n" + e.Message);
                        return;
                    }
                }
                else
                {
                    Log.Warn("media", "已拒绝删除素材目录外的文件（仅移除库引用）: " + entry.Path);
                }
            }
            MediaLib.Rows(store).Remove(entry.Node);
            Rows.RemoveAt(index);
            Reload(list, Rows, Math.Min(index, Rows.Count - 1));
        }

        private static bool IsHexHashName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            string stem = Path.GetFileNameWithoutExtension(name);
            if (stem.Length < 32) return false;
            for (int i = 0; i < stem.Length; i++)
            {
                char c = stem[i];
                bool hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!hex) return false;
            }
            return true;
        }

        /// <summary>"1920X462" → {1920, 462}。</summary>
        internal static double[] ParseSize(string dpi)
        {
            double[] fallback = new double[] { 1920, 462 };
            if (string.IsNullOrEmpty(dpi)) return fallback;
            string[] parts = dpi.ToUpperInvariant().Split('X');
            if (parts.Length != 2) return fallback;
            double w, h;
            if (!double.TryParse(parts[0], out w) || !double.TryParse(parts[1], out h)) return fallback;
            if (w <= 0 || h <= 0) return fallback;
            return new double[] { w, h };
        }

        /// <summary>"320:77" → 4.1558…；即 Cropper.js 的 aspectRatio。</summary>
        internal static double ParseRatio(string ratio)
        {
            if (string.IsNullOrEmpty(ratio)) return 320.0 / 77.0;
            string[] parts = ratio.Split(':');
            if (parts.Length != 2) return 320.0 / 77.0;
            double w, h;
            if (!double.TryParse(parts[0], out w) || !double.TryParse(parts[1], out h)) return 320.0 / 77.0;
            if (w <= 0 || h <= 0) return 320.0 / 77.0;
            return w / h;
        }

        private static void Reload(ListBox list, List<MediaRow> rows, int select)
        {
            list.ItemsSource = null;
            list.ItemsSource = rows;
            if (select >= 0 && select < rows.Count) list.SelectedIndex = select;
            if (select >= 0 && list.SelectedItem != null)
                list.ScrollIntoView(list.SelectedItem);
        }

        /// <summary>
        /// 视频行的缩略图放到 UI 线程之外去做：每个 MP4 都要起一次 ffmpeg，一个三十段视频的素材库
        /// 会把对话框整个首轮冻住。结果会缓存到磁盘，所以之后再打开就是瞬开。
        /// </summary>
        private static void LoadVideoThumbs(List<MediaRow> rows, Window dlg)
        {
            List<MediaRow> pending = new List<MediaRow>();
            foreach (MediaRow row in rows)
            {
                if (row.Thumb == null && MediaLib.IsVideo(row.Entry.Path))
                    pending.Add(row);
            }
            if (pending.Count == 0) return;

            bool closed = false;
            dlg.Closed += delegate { closed = true; };
            // 单后台工位顺序抽帧，避免一次性拉起几十个并发 ffmpeg 子进程，关闭对话框即刻中止。
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                foreach (MediaRow captured in pending)
                {
                    if (closed) return;
                    BitmapSource thumb = MediaLib.Preview(captured.Entry.Path, 256);
                    if (thumb == null || closed) continue;
                    try
                    {
                        dlg.Dispatcher.BeginInvoke(new Action(delegate
                        {
                            if (!closed) captured.Thumb = thumb;
                        }));
                    }
                    catch (Exception) { return; }
                }
            });
        }
    }
}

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
    /// <summary>新建 / 保存 / 删除 / 导入导出主题。</summary>
    public sealed partial class Editor
    {
        private void NewTheme()
        {
            if (_theme != null && _dirty && !ConfirmDiscard()) return;
            if (_theme != null && _dirty) DiscardEdits();

            ThemeLibrary.CreateBlank(_themes, _screenW, _screenH);
            int storeIndex = _themes.Count - 1;
            SelectTheme(storeIndex);
            RefreshThemeList();
            SyncThemeListSelection();
            // 对齐官方创建主题流程：新建后直接引导选背景。
            ChooseBackdrop();
        }

        private bool NameTaken(string name)
        {
            return ThemeLibrary.NameTaken(_themes, name);
        }

        /// <summary>把当前主题复制成一个新名字的新行（对应 Lang.T("另存为")）。</summary>
        private void SaveAs()
        {
            if (_theme == null) return;
            string name = Dialogs.Prompt(this, Lang.T("theme.saveAs"), Lang.T("theme.themeName"),
                UniqueName(J.Str(_theme, "name") + " " + Lang.T("theme.copy")));
            if (name == null || name.Length == 0) return;
            if (ThemeLibrary.Clone(_theme, _themes, name) == null) return;
            int storeIndex = _themes.Count - 1;
            SelectTheme(storeIndex);
            RefreshThemeList();
            SyncThemeListSelection();
            MarkBaseline();
        }

        private void Rename()
        {
            if (_theme == null) return;
            string name = Dialogs.Prompt(this, Lang.T("theme.themeName"), Lang.T("theme.themeName"), J.Str(_theme, "name"));
            if (name == null || name.Length == 0) return;
            _theme["name"] = name;
            MarkDirty();
            UpdateTitle();
            RefreshThemeList();
            SyncThemeListSelection();
        }

        /// <summary>
        /// 删主题。判断顺序与文案照官方主题页（Index-aa8e0017.js / index-ed981a3e.js）：
        ///   预设 → undeletable；当前正在用 → inUseundeletable；其余确认后删除并落盘。
        /// </summary>
        private void DeleteTheme()
        {
            DeleteThemeAt(_currentIndex);
        }

        private void DeleteThemeAt(int storeIndex)
        {
            if (ThemePopup != null) ThemePopup.IsOpen = false;
            if (_themes == null || storeIndex < 0 || storeIndex >= _themes.Count) return;
            Dictionary<string, object> target = J.Obj(_themes[storeIndex]);
            if (target == null) return;
            if (ThemeLibrary.IsPreset(target))
            {
                Ui.Message(this, Lang.T("theme.tips"), Lang.T("theme.dialogTitle.undeletable"));
                return;
            }
            if (IsActiveTheme(target))
            {
                Ui.Message(this, Lang.T("theme.tips"), Lang.T("theme.dialogTitle.inUseundeletable"));
                return;
            }
            string label = ThemeLibrary.DisplayName(target, Lang.T("theme.customTheme"));
            if (!Ui.Confirm(this, Lang.T("theme.tips"),
                Lang.T("theme.dialogTitle.whetherToDeleteTheme") + "\n\n" + label)) return;

            bool deletingCurrent = storeIndex == _currentIndex;
            _themes.RemoveAt(storeIndex);
            if (!deletingCurrent && storeIndex < _currentIndex) _currentIndex--;

            RefreshThemeList();
            if (deletingCurrent)
            {
                _currentIndex = -1;
                if (_visibleThemeIndices.Count > 0)
                {
                    SelectTheme(_visibleThemeIndices[0]);
                    RefreshThemeList();
                    SyncThemeListSelection();
                }
                else
                {
                    _theme = null;
                    _widgets = null;
                    Preview.Source = null;
                    Backdrop.Source = null;
                    ClearSelectionUi();
                }
            }
            else
            {
                SyncThemeListSelection();
            }
            Save();
            RefreshHome();
        }

        private void ClearSelectionUi()
        {
            Overlay.Children.Clear();
            ThemeTitle.Text = "";
            InspectorHost.Show(null, null, this);
            BackdropLabel.Text = Lang.T("theme.saveErrorMsg");
        }

        /// <summary>导入一个主题包（官方 .zip 或单个/整份 .json）。</summary>
        private void ImportTheme()
        {
            string file = Dialogs.OpenFile(Lang.T("theme.importTheme"),
                "主题包|*.zip;*.json|ZIP 主题包|*.zip|JSON 主题|*.json|所有文件|*.*");
            if (file == null) return;

            int added = 0;
            string ext = Path.GetExtension(file).ToLowerInvariant();
            if (ext == ".zip")
            {
                string zipErr;
                added = ThemeLibrary.ImportZip(file, _store, _themes, out zipErr);
                if (added == 0)
                {
                    Ui.Message(this, Lang.T("theme.tips"),
                        string.IsNullOrEmpty(zipErr)
                            ? Lang.T("theme.importErrorMsg")
                            : Lang.T("theme.importError") + "：\n" + zipErr);
                    return;
                }
            }
            else
            {
                Dictionary<string, object> root;
                try
                {
                    root = Json.Parse(File.ReadAllText(file, System.Text.Encoding.UTF8)) as Dictionary<string, object>;
                }
                catch (Exception e)
                {
                    Ui.Message(this, Lang.T("theme.tips"), Lang.T("theme.importError") + "：\n" + e.Message);
                    return;
                }
                if (root == null) { Ui.Message(this, Lang.T("theme.tips"), Lang.T("theme.importErrorMsg")); return; }
                added = ThemeLibrary.ImportFromRoot(root, _themes);
                if (added == 0) { Ui.Message(this, Lang.T("theme.tips"), Lang.T("theme.importErrorMsg")); return; }
            }

            int storeIndex = _themes.Count - 1;
            SelectTheme(storeIndex);
            RefreshThemeList();
            SyncThemeListSelection();
            Save();
            RefreshHome();
            if (added > 1)
                ShowToast(string.Format(Lang.T("theme.importBatchDone"), added));
        }

        private void ExportTheme() { ExportTheme(_theme); }

        private void ExportTheme(Dictionary<string, object> target)
        {
            if (target == null)
            {
                Ui.Message(this, Lang.T("theme.tips"), Lang.T("theme.dialogTitle.chooseATheme"));
                return;
            }
            string name = J.Str(target, "name");
            if (name.Length == 0) name = "theme";
            foreach (char bad in Path.GetInvalidFileNameChars()) name = name.Replace(bad, '_');
            string file = Dialogs.SaveFile(Lang.T("theme.exportTheme"),
                "ZIP 主题包|*.zip|JSON 主题|*.json", name + ".zip");
            if (file == null) return;
            try
            {
                if (Path.GetExtension(file).Equals(".json", StringComparison.OrdinalIgnoreCase))
                    File.WriteAllText(file, JsonOut.Write(target), new System.Text.UTF8Encoding(false));
                else
                    ThemeLibrary.ExportZip(target, file);
            }
            catch (Exception e)
            {
                Ui.Message(this, Lang.T("theme.tips"), Lang.T("theme.exportTheme") + " " + Lang.T("theme.deleteError") + "\n" + e.Message);
            }
        }

        private string UniqueName(string name)
        {
            return ThemeLibrary.UniqueName(_themes, name, Lang.T("theme.customTheme"));
        }

        private bool ConfirmDiscard()
        {
            return Ui.Confirm(this, Lang.T("theme.tips"), Lang.T("theme.nosaveTips"));
        }

        /// <summary>把用户刚点、但后来又放弃的那次列表选择撤回去。</summary>
        private void RevertSelection()
        {
            SyncThemeListSelection();
        }

        private string _videoPath;

        private static bool IsPlayableVideo(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            string ext = Path.GetExtension(path).ToLowerInvariant();
            return ext == ".mp4" || ext == ".mov" || ext == ".m4v" || ext == ".avi";
        }

        private bool _videoOpened;
        private bool _videoFading;
        private DispatcherTimer _videoRevealTimer;
        private int _videoRevealTicks;

        private void WireBackdropVideo()
        {
            if (BackdropVideo == null) return;
            BackdropVideo.MediaOpened += delegate
            {
                if (_videoPath == null || _page != "theme" || !IsUiVisible) return;
                _videoOpened = true;
                // WMP 的 MediaOpened 在容器头解析完即触发，此时首帧尚未解码送入 D3D9 表面，立刻 Opacity=1 会闪一帧黑屏；
                // 轮询等待播放时钟真正推进 >= 60ms（说明至少 2 帧已解码上屏）再平滑淡入视频层。
                StartVideoRevealWatch();
            };
            BackdropVideo.MediaEnded += delegate
            {
                if (_videoPath == null || !_videoOpened || _page != "theme" || !IsUiVisible) return;
                try
                {
                    BackdropVideo.Position = TimeSpan.FromMilliseconds(1);
                    BackdropVideo.Play();
                }
                catch (Exception) { }
            };
            BackdropVideo.MediaFailed += delegate(object s, ExceptionRoutedEventArgs e)
            {
                Log.Warn("media", "视频背景预览播放失败，已回退静态首帧: "
                    + (_videoPath ?? "") + (e.ErrorException != null ? " (" + e.ErrorException.Message + ")" : ""));
                StopBackdropVideo(true);
            };
        }

        private void StartVideoRevealWatch()
        {
            StopVideoRevealWatch();
            _videoRevealTicks = 0;
            _videoRevealTimer = new DispatcherTimer(DispatcherPriority.Render);
            _videoRevealTimer.Interval = TimeSpan.FromMilliseconds(25);
            _videoRevealTimer.Tick += delegate
            {
                if (BackdropVideo == null || !_videoOpened || _videoPath == null || _page != "theme" || !IsUiVisible)
                {
                    StopVideoRevealWatch();
                    return;
                }
                _videoRevealTicks++;
                bool frameReady = false;
                try { frameReady = BackdropVideo.Position >= TimeSpan.FromMilliseconds(60); }
                catch (Exception) { }
                if (!frameReady)
                {
                    // 超过 ~1 秒仍未推进说明解码器卡住/缺解码器：停掉轮询并保持 Opacity=0，展示清晰的静态底图而非黑框。
                    if (_videoRevealTicks >= 40) StopVideoRevealWatch();
                    return;
                }

                StopVideoRevealWatch();
                _videoFading = true;
                System.Windows.Media.Animation.DoubleAnimation fade =
                    new System.Windows.Media.Animation.DoubleAnimation(0.0, 1.0,
                        new Duration(TimeSpan.FromMilliseconds(120)));
                fade.FillBehavior = System.Windows.Media.Animation.FillBehavior.HoldEnd;
                fade.Completed += delegate { _videoFading = false; };
                BackdropVideo.BeginAnimation(UIElement.OpacityProperty, fade);
            };
            _videoRevealTimer.Start();
        }

        private void StopVideoRevealWatch()
        {
            if (_videoRevealTimer != null)
            {
                _videoRevealTimer.Stop();
                _videoRevealTimer = null;
            }
        }

        private void StopBackdropVideo(bool clearSource)
        {
            StopVideoRevealWatch();
            _videoFading = false;
            if (BackdropVideo == null) return;
            _videoOpened = false;
            BackdropVideo.BeginAnimation(UIElement.OpacityProperty, null);
            BackdropVideo.Opacity = 0;
            try { BackdropVideo.Stop(); } catch (Exception) { }
            try { BackdropVideo.Close(); } catch (Exception) { }
            try { BackdropVideo.Source = null; } catch (Exception) { }
            BackdropVideo.Visibility = Visibility.Collapsed;
            if (clearSource) _videoPath = null;
        }

        private void SyncBackdropVideoPlayback()
        {
            if (BackdropVideo == null) return;
            bool shouldPlay = _videoPath != null && _page == "theme" && IsUiVisible;
            if (shouldPlay)
            {
                if (BackdropVideo.Source == null)
                {
                    if (!File.Exists(_videoPath)) return;
                    _videoOpened = false;
                    _videoFading = false;
                    StopVideoRevealWatch();
                    BackdropVideo.BeginAnimation(UIElement.OpacityProperty, null);
                    BackdropVideo.Opacity = 0;
                    BackdropVideo.Visibility = Visibility.Visible;
                    try
                    {
                        BackdropVideo.Source = new Uri(_videoPath, UriKind.Absolute);
                        BackdropVideo.Play();
                    }
                    catch (Exception)
                    {
                        StopBackdropVideo(true);
                    }
                }
                else
                {
                    BackdropVideo.Visibility = Visibility.Visible;
                    if (_videoOpened && !_videoFading && _videoRevealTimer == null && BackdropVideo.Opacity < 1)
                        StartVideoRevealWatch();
                    try { BackdropVideo.Play(); } catch (Exception) { }
                }
            }
            else
            {
                // 离页或收进托盘时彻底卸载媒体管线（保留 _videoPath 与底层静态首帧），释放 ~100MB 内存与解码线程。
                StopBackdropVideo(false);
            }
        }

        private void RefreshBackdrop()
        {
            Dictionary<string, object> bg = _theme == null ? null : J.Get(_theme, "background");
            string path = J.Str(bg, "path");
            if (path.Length == 0)
            {
                StopBackdropVideo(true);
                Backdrop.Source = null;
                if (PreviewBox != null) PreviewBox.Background = Brushes.White;
                BackdropLabel.Text = Lang.T("背景未选择");
                return;
            }
            if (PreviewBox != null) PreviewBox.Background = Brushes.Black;
            Backdrop.Source = MediaLib.Preview(path, (int)Stage.Width);
            Backdrop.Width = Stage.Width;
            Backdrop.Height = Stage.Height;
            BackdropLabel.Text = Lang.T("theme.BgImgSet") + " · " + MediaLib.KindOf(path) + " · " + Path.GetFileName(path);

            if (BackdropVideo != null && IsPlayableVideo(path) && File.Exists(path))
            {
                BackdropVideo.Width = Stage.Width;
                BackdropVideo.Height = Stage.Height;
                if (!string.Equals(_videoPath, path, StringComparison.OrdinalIgnoreCase))
                {
                    StopBackdropVideo(false);
                    _videoPath = path;
                }
                SyncBackdropVideoPlayback();
            }
            else
            {
                StopBackdropVideo(true);
            }
        }

        private bool ChooseBackdrop(Dictionary<string, object> target = null)
        {
            target ??= _theme;
            if (target == null) return false;
            Dictionary<string, object> bg = J.Get(target, "background");
            string currentPath = J.Str(bg, "path");
            string dpi = J.Num(target, "width", _screenW).ToString("0") + "X"
                + J.Num(target, "height", _screenH).ToString("0");
            MediaEntry picked = Dialogs.PickBackdrop(this, _store, dpi, J.Str(target, "ratio", "320:77"),
                currentPath, out bool cleared);
            if (picked == null && !cleared) return false;
            string nextPath = cleared ? "" : picked.Path;
            if (string.Equals(currentPath, nextPath, StringComparison.OrdinalIgnoreCase)) return false;
            if (target != _theme)
            {
                int index = _themes?.IndexOf(target) ?? -1;
                if (index < 0) return false;
                SelectTheme(index);
                if (_theme != target) return false;
            }

            Snapshot();
            if (bg == null) { bg = new Dictionary<string, object>(); target["background"] = bg; }
            bg["type"] = cleared ? "PNG" : picked.Type;
            bg["path"] = nextPath;
            bg["pathData"] = "";
            MarkDirty();
            RefreshBackdrop();
            Render();
            return true;
        }

        /// <summary>对应官方「上传背景」按钮：直接打开文件选择 → 裁剪 → 入库并应用为当前背景。</summary>
        private void UploadBackdrop()
        {
            if (_theme == null) return;
            Dictionary<string, object> bg = J.Get(_theme, "background");
            if (bg == null) { bg = new Dictionary<string, object>(); _theme["background"] = bg; }
            string dpi = J.Num(_theme, "width", _screenW).ToString("0") + "X"
                + J.Num(_theme, "height", _screenH).ToString("0");
            MediaEntry added = Dialogs.UploadBackdrop(this, _store, dpi, J.Str(_theme, "ratio", "320:77"));
            if (added == null) return;

            Snapshot();
            bg["type"] = added.Type;
            bg["path"] = added.Path;
            bg["pathData"] = "";
            MarkDirty();
            RefreshBackdrop();
            Render();
        }

    }
}

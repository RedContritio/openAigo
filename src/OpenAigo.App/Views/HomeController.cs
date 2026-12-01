// HomeController —— 独立托管主题页（HomeView）的卡片条滑动、主题抽屉、缩略图缓存与预览。

using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenAigo.Core;

namespace OpenAigo.App
{
    public sealed class HomeController
    {
        private readonly Func<List<Dictionary<string, object>>> _getRecentThemes;
        private readonly Func<List<Dictionary<string, object>>> _getDrawerThemes;
        private readonly Func<Dictionary<string, object>> _getActiveTheme;
        private readonly Func<bool> _isRoundScreen;
        private readonly Func<Dictionary<string, object>, BitmapSource> _renderTheme;
        private readonly Action<Dictionary<string, object>> _onUseTheme;
        private readonly Action _onSwitchBackdrop;
        private readonly Action<Dictionary<string, object>> _onDeleteTheme;
        private readonly Action _onImportTheme;
        private readonly Action<Dictionary<string, object>> _onExportTheme;
        private readonly Action<Dictionary<string, object>> _onEditTheme;

        private readonly List<ScaleTransform> _scales = new List<ScaleTransform>();
        private readonly Dictionary<string, BitmapSource> _thumbs = new Dictionary<string, BitmapSource>();
        private List<Dictionary<string, object>> _recent = new List<Dictionary<string, object>>();

        private HomeView _view;
        private Canvas _stripeClip;
        private Canvas _stripeInner;
        private Border _activeFrame;
        private Border _drawer;
        private StackPanel _drawerList;
        private Image _bgImage;
        private Image _shotImage;

        private double _offset;
        private int _index;
        private bool _dragging;
        private bool _dragged;
        private bool _positioned;
        private double _dragX;

        public HomeController(
            Func<List<Dictionary<string, object>>> getRecentThemes,
            Func<List<Dictionary<string, object>>> getDrawerThemes,
            Func<Dictionary<string, object>> getActiveTheme,
            Func<bool> isRoundScreen,
            Func<Dictionary<string, object>, BitmapSource> renderTheme,
            Action<Dictionary<string, object>> onUseTheme,
            Action onSwitchBackdrop,
            Action<Dictionary<string, object>> onDeleteTheme,
            Action onImportTheme,
            Action<Dictionary<string, object>> onExportTheme,
            Action<Dictionary<string, object>> onEditTheme)
        {
            _getRecentThemes = getRecentThemes;
            _getDrawerThemes = getDrawerThemes;
            _getActiveTheme = getActiveTheme;
            _isRoundScreen = isRoundScreen;
            _renderTheme = renderTheme;
            _onUseTheme = onUseTheme;
            _onSwitchBackdrop = onSwitchBackdrop;
            _onDeleteTheme = onDeleteTheme;
            _onImportTheme = onImportTheme;
            _onExportTheme = onExportTheme;
            _onEditTheme = onEditTheme;
        }

        public HomeView BuildView()
        {
            HomeView home = new HomeView();
            _view = home;
            _stripeClip = home.StripeClip;
            _stripeInner = home.StripeInner;
            _activeFrame = home.ActiveFrame;
            _bgImage = home.BackdropImage;
            _shotImage = home.ShotImage;
            _drawer = home.ThemeDrawer;
            _drawerList = home.DrawerList;

            home.StepRequested += Step;
            home.SwitchBackdropRequested += delegate { _onSwitchBackdrop(); };
            home.UseThemeRequested += delegate { _onUseTheme(SelectedRecent()); };
            home.DeleteThemeRequested += delegate { _onDeleteTheme(SelectedRecent()); };
            home.ImportThemeRequested += delegate { _onImportTheme(); };
            home.ExportThemeRequested += delegate { _onExportTheme(SelectedRecent()); };
            home.EditThemeRequested += delegate { _onEditTheme(SelectedRecent()); };
            home.ChooseThemeRequested += ToggleDrawer;
            home.StripeDown += StripDown;
            home.StripeMove += StripMove;
            home.StripeUp += StripUp;
            _stripeClip.LostMouseCapture += delegate { _dragging = false; };
            home.ApplyScreenShape(_isRoundScreen());
            return home;
        }

        private Dictionary<string, object> SelectedRecent()
        {
            if (_recent == null || _index < 0 || _index >= _recent.Count) return null;
            return _recent[_index];
        }

        public void Refresh()
        {
            if (_stripeInner == null) return;
            _recent = _getRecentThemes() ?? new List<Dictionary<string, object>>();
            int count = _recent.Count;
            bool round = _isRoundScreen();

            _stripeInner.Children.Clear();
            _scales.Clear();
            _stripeInner.Width = 160 * (count + 1);
            for (int i = 0; i < count; i++)
            {
                Dictionary<string, object> t = _recent[i];
                RoundedClipBorder card = new RoundedClipBorder();
                card.Width = 88;
                card.Height = 88;
                card.SetResourceReference(Border.BackgroundProperty, "HomeCardBg");
                card.CornerRadius = round ? new CornerRadius(44) : new CornerRadius(0);
                card.IsCircular = round;
                card.Opacity = 0.6;
                card.Cursor = Cursors.Hand;
                card.RenderTransformOrigin = new Point(0.5, 0.5);
                ScaleTransform scale = new ScaleTransform(1, 1);
                card.RenderTransform = scale;
                _scales.Add(scale);

                // 背景图与 OSD 层采用一致的 Uniform 比例，避免宽屏背景裁切导致与 OSD 错位。
                Grid layers = new Grid();
                string bgPath = J.Str(J.Get(t, "background"), "path");
                if (bgPath.Length > 0)
                {
                    Image bgImg = new Image();
                    bgImg.Stretch = Stretch.Uniform;
                    bgImg.Source = MediaLib.Preview(bgPath, 240);
                    layers.Children.Add(bgImg);
                }
                Image thumb = new Image();
                thumb.Stretch = Stretch.Uniform;
                thumb.Source = Thumbnail(t);
                layers.Children.Add(thumb);
                card.Child = layers;

                card.Tag = i;
                Canvas.SetLeft(card, 160 * (i + 1) + 36);
                Canvas.SetTop(card, 16);
                _stripeInner.Children.Add(card);
            }
            if (_index >= count) _index = Math.Max(0, count - 1);
            if (!_positioned && count > 0)
            {
                Dictionary<string, object> active = _getActiveTheme();
                string id = active == null ? "" : J.Str(active, "id");
                if (id.Length > 0)
                {
                    for (int i = 0; i < count; i++)
                    {
                        Dictionary<string, object> t = _recent[i];
                        if (t != null && J.Str(t, "id") == id) { _index = i; break; }
                    }
                }
                _positioned = true;
            }
            Snap();
            RefreshPreview();
            if (_drawer != null && _drawer.Visibility == Visibility.Visible) RefreshDrawer();
        }

        public void RefreshPreview()
        {
            if (_activeFrame == null) return;
            Dictionary<string, object> theme = _getActiveTheme();
            double w, h;
            CanvasSize(theme, out w, out h);
            _activeFrame.Width = w;
            _activeFrame.Height = h;
            bool round = _isRoundScreen();
            _activeFrame.CornerRadius = round
                ? new CornerRadius(Math.Max(w, h) / 2)
                : new CornerRadius(0);
            _activeFrame.Clip = round
                ? new EllipseGeometry(new Point(w / 2.0, h / 2.0), w / 2.0, h / 2.0)
                : null;

            Dictionary<string, object> bg = theme == null ? null : J.Get(theme, "background");
            string path = J.Str(bg, "path");
            _bgImage.Width = w;
            _bgImage.Height = h;
            _bgImage.Source = path.Length == 0 ? null : MediaLib.Preview(path, (int)w * 2);
            _shotImage.Width = w;
            _shotImage.Height = h;
            _shotImage.Source = Thumbnail(theme);
        }

        public void SelectIndex(int index)
        {
            int count = _recent == null ? 0 : _recent.Count;
            if (count == 0) return;
            if (index < 0) index = 0;
            if (index > count - 1) index = count - 1;
            _index = index;
            Snap();
        }

        public void SetDrawerOpen(bool open)
        {
            if (_drawer == null) return;
            _drawer.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            Window hostWin = Window.GetWindow(_drawer);
            if (hostWin != null && hostWin.ResizeMode == ResizeMode.NoResize && Math.Abs(hostWin.Height - 850) < 2)
                hostWin.Width = open ? 855 : 630;
            if (open) RefreshDrawer();
        }

        public void InvalidateThumbnail(string themeId)
        {
            if (!string.IsNullOrEmpty(themeId)) _thumbs.Remove(themeId);
        }

        /// <summary>隐藏至托盘时清空缩略图缓存，再次打开主题页按需重建。</summary>
        public void ClearCache()
        {
            _thumbs.Clear();
        }

        private void ToggleDrawer()
        {
            if (_drawer == null) return;
            SetDrawerOpen(_drawer.Visibility != Visibility.Visible);
        }

        private void Step(int delta)
        {
            int count = _recent == null ? 0 : _recent.Count;
            if (count == 0) return;
            int next = _index + delta;
            if (next < 0 || next > count - 1) return;
            _index = next;
            Snap();
        }

        private void Snap()
        {
            SetOffset(_index == 0 ? 0 : -160 * _index);
            for (int i = 0; i < _scales.Count; i++)
            {
                _scales[i].ScaleX = _scales[i].ScaleY = 1;
                if (_stripeInner != null && i < _stripeInner.Children.Count)
                    _stripeInner.Children[i].Opacity = (i == _index) ? 1.0 : 0.6;
            }
            ApplyScale(_index, 1.36);
        }

        private void SetOffset(double value)
        {
            _offset = value;
            TranslateTransform shift = _stripeInner == null ? null : _stripeInner.RenderTransform as TranslateTransform;
            if (shift != null) shift.X = value;
        }

        private void ApplyScale(int index, double scale)
        {
            if (index < 0 || index >= _scales.Count) return;
            ScaleTransform t = _scales[index];
            t.ScaleX = scale;
            t.ScaleY = scale;
        }

        private void RefreshDrawer()
        {
            if (_drawerList == null) return;
            _drawerList.Children.Clear();
            List<Dictionary<string, object>> themes = _getDrawerThemes();
            if (themes == null) return;
            bool round = _isRoundScreen();
            for (int i = 0; i < themes.Count; i++)
            {
                Dictionary<string, object> t = themes[i];
                RoundedClipBorder item = new RoundedClipBorder();
                item.Width = 134;
                if (round) item.Height = 134;
                item.IsCircular = round;
                item.CornerRadius = round ? new CornerRadius(67) : new CornerRadius(8);
                item.Margin = new Thickness(0, 8, 0, 8);
                item.HorizontalAlignment = HorizontalAlignment.Center;
                item.Background = Brushes.Transparent;
                item.Cursor = Cursors.Hand;

                Grid layers = new Grid();
                Dictionary<string, object> bgTheme = J.Get(t, "background");
                string bgPath = J.Str(bgTheme, "path");
                if (bgPath.Length > 0)
                {
                    Image back = new Image();
                    back.Stretch = Stretch.Uniform;
                    back.Opacity = 0.85;
                    back.Source = MediaLib.Preview(bgPath, 268);
                    layers.Children.Add(back);
                }
                Image shot = new Image();
                shot.Stretch = Stretch.Uniform;
                shot.Source = Thumbnail(t);
                layers.Children.Add(shot);
                item.Child = layers;

                Dictionary<string, object> captured = t;
                item.MouseLeftButtonUp += delegate
                {
                    _onUseTheme(captured);
                };
                _drawerList.Children.Add(item);
            }
        }

        private void StripDown(object sender, MouseButtonEventArgs e)
        {
            _dragging = true;
            _dragged = false;
            _dragX = e.GetPosition(_stripeClip).X;
            _stripeClip.CaptureMouse();
        }

        private void StripMove(object sender, MouseEventArgs e)
        {
            if (!_dragging) return;
            double x = e.GetPosition(_stripeClip).X;
            if (Math.Abs(x - _dragX) > 3) _dragged = true;
            SetOffset(_offset + 1.2 * (x - _dragX));
            _dragX = x;

            double slot = -Math.Floor(_offset / 160);
            double part = (_offset + 160 * slot) / 160;
            for (int i = 0; i < _scales.Count; i++)
                _scales[i].ScaleX = _scales[i].ScaleY = 1;
            ApplyScale((int)slot - 1, 0.36 * part + 1);
            ApplyScale((int)slot, 0.36 * (1 - part) + 1);
            e.Handled = true;
        }

        private void StripUp(object sender, MouseButtonEventArgs e)
        {
            if (!_dragging) return;
            _dragging = false;
            _stripeClip.ReleaseMouseCapture();

            int count = _recent == null ? 0 : _recent.Count;
            if (count == 0) return;
            int target = (int)Math.Round(_offset / 160);
            if (target < -(count - 1)) target = -(count - 1);
            if (target > 0) target = 0;
            _index = Math.Abs(target);
            Snap();

            if (_dragged) return;
            double x = e.GetPosition(_stripeClip).X - _offset;
            int hit = (int)Math.Floor(x / 160) - 1;
            if (hit >= 0 && hit < count) _onUseTheme(_recent[hit]);
        }

        private BitmapSource Thumbnail(Dictionary<string, object> theme)
        {
            if (theme == null) return null;
            string key = J.Str(theme, "id");
            if (key.Length == 0) key = "@" + theme.GetHashCode().ToString();
            BitmapSource cached;
            if (_thumbs.TryGetValue(key, out cached)) return cached;
            cached = _renderTheme(theme);
            if (cached != null) _thumbs[key] = cached;
            return cached;
        }

        private static void CanvasSize(Dictionary<string, object> theme, out double w, out double h)
        {
            double sw = theme == null ? 0 : J.Num(theme, "width", 0);
            double sh = theme == null ? 0 : J.Num(theme, "height", 0);
            if (sw <= 0 || sh <= 0) { sw = 1920; sh = 462; }
            if (J.Str(theme, "ratio") == "1:1") { w = 480; h = 480; return; }
            if (sw > 1000 || sh > 1000) { w = sw / 4; h = sh / 4; return; }
            if (sw > 500 || sh > 500) { w = sw / 2; h = sh / 2; return; }
            w = sw;
            h = sh;
        }
    }
}

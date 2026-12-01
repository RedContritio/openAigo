// Crop —— 素材裁剪对话框，以及它产出新文件的两种方式。
//
// 对应官方上传组件用 Cropper.js 做的事：
//
//   viewMode 1 / 0      ← 是 / 否 那个开关（Lang.T("是否限制裁剪框在素材范围内")）
//   dragMode "none"     ← 图永远不动，只有裁剪框动
//   movable false
//   autoCropArea 0.8    ← 初始框是图的 80%
//   aspectRatio         ← 主题比例，即 "320:77" 的 parseInt(w) / parseInt(h)
//
// 确认后产出一个主题屏幕尺寸的文件：
//
//   image  → 位图上先 Clip，再缩放画进 screenW × screenH
//            （官方走 getCroppedCanvas().toBlob() → mediaImageAdd PNG）
//   video  → 用 ffmpeg 裁 + 缩放，因为官方那条路是让**设备**去裁（mediaVideoCropAdd），
//            而编辑器必须能离线用。
//
// 产物是临时文件，之后由 MediaLib.Import 复制进素材库。

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Path = System.IO.Path;

using OpenAigo.Core;
using OpenAigo.Render;
using OpenAigo.Hardware;
using OpenAigo.Transport;
namespace OpenAigo.App
{
    public sealed partial class Crop
    {
        public readonly Window Window;

        /// <summary>同一个窗口，换成具体类型以便取到标记里的字段。</summary>
        private CropDialog Dlg { get { return (CropDialog)Window; } }

        private readonly Canvas _field;
        private readonly Image _photo;
        private readonly CheckBox _constrain;
        private readonly TextBlock _info;

        private readonly string _source;
        private readonly bool _video;
        private readonly double _ratio;
        private readonly int _screenW, _screenH;

        private double _imgW, _imgH;            // 图片在屏幕上的尺寸
        private double _imgLeft, _imgTop;
        private Rect _box;                      // 裁剪框，画布坐标
        private Rect _normBox;                  // 相对图片的归一化选区（0..1），窗口缩放时保持选区不变
        private bool _hasNormBox;
        private bool _dragMove;
        private Point _dragFrom;
        private Rect _dragBox;
        private string _handle;                 // null、"nw"、"ne"、"sw"、"se"、"n"、"s"、"w"、"e"

        public string ResultPath;

        public Crop(Window owner, string source, double ratio, int screenW, int screenH)
        {
            _source = source;
            _ratio = ratio <= 0 ? 320.0 / 77.0 : ratio;
            _screenW = screenW <= 0 ? 1920 : screenW;
            _screenH = screenH <= 0 ? 462 : screenH;
            _video = MediaLib.IsVideo(source);

            Window = new CropDialog();
            Lang.Apply(Window);
            Window.Title = Lang.T("素材裁剪");
            Dlg.ConstrainLabel.Text = Lang.T("是否限制裁剪框在素材范围内");
            Dlg.Hint.Text = Lang.T("拖动框内移动，拖四角或四边缩放；比例锁定主题比例");
            Dlg.CancelButton.Content = Lang.T("theme.cancel");
            Dlg.OkButton.Content = Lang.T("theme.comfirm");
            Window resolvedOwner = Ui.ResolveOwner(owner);
            if (resolvedOwner != null) Window.Owner = resolvedOwner;
            _field = Dlg.Field;
            _photo = Dlg.Photo;
            _constrain = Dlg.Constrain;
            _info = Dlg.Info;

            BitmapSource picture = MediaLib.Preview(source, 0);
            if (picture == null) throw new InvalidOperationException(Lang.T("读不到素材：") + source);
            _photo.Source = picture;

            Window.Loaded += delegate { Layout(); };
            _field.SizeChanged += delegate { Layout(); };
            _field.MouseLeftButtonDown += Down;
            _field.MouseMove += Move;
            _field.MouseLeftButtonUp += Up;
            _field.LostMouseCapture += delegate { _handle = null; _dragMove = false; };
            _constrain.Checked += delegate { ClampBoxToImage(); };

            Dlg.OkButton.Click += delegate { Confirm(); };
            Dlg.CancelButton.Click += delegate { Window.Close(); };
        }

        /// <summary>跑一次对话框，返回产出的文件；取消时返回 null。</summary>
        public static string Run(Window owner, string source, double ratio, int screenW, int screenH)
        {
            Crop crop = new Crop(owner, source, ratio, screenW, screenH);
            crop.Window.ShowDialog();
            return crop.ResultPath;
        }

        private void Layout()
        {
            double fw = _field.ActualWidth;
            double fh = _field.ActualHeight;
            if (fw <= 0 || fh <= 0 || _photo.Source == null) return;

            double iw = _photo.Source.Width;
            double ih = _photo.Source.Height;
            double scale = Math.Min(fw / iw, fh / ih);
            _imgW = iw * scale;
            _imgH = ih * scale;
            _imgLeft = (fw - _imgW) / 2;
            _imgTop = (fh - _imgH) / 2;

            _photo.Width = _imgW;
            _photo.Height = _imgH;
            Canvas.SetLeft(_photo, _imgLeft);
            Canvas.SetTop(_photo, _imgTop);

            if (!_hasNormBox) ResetBox();
            else
            {
                _box = ProjectFromNormalized(_normBox, _imgLeft, _imgTop, _imgW, _imgH);
                Draw();
            }
        }

        /// <summary>把画布像素矩形换算为相对图片区域 [0..1] 的归一化坐标。</summary>
        public static Rect NormalizeRect(Rect box, double imgLeft, double imgTop, double imgW, double imgH)
        {
            if (imgW <= 0 || imgH <= 0) return Rect.Empty;
            return new Rect(
                (box.X - imgLeft) / imgW,
                (box.Y - imgTop) / imgH,
                box.Width / imgW,
                box.Height / imgH);
        }

        /// <summary>将相对图片区域的归一化矩形投影回当前画布坐标（缩放窗口时选区严格随图联动）。</summary>
        public static Rect ProjectFromNormalized(Rect norm, double imgLeft, double imgTop, double imgW, double imgH)
        {
            return new Rect(
                imgLeft + norm.X * imgW,
                imgTop + norm.Y * imgH,
                Math.Max(1, norm.Width * imgW),
                Math.Max(1, norm.Height * imgH));
        }

        private void SyncNormFromBox()
        {
            if (_imgW > 0 && _imgH > 0 && _box.Width > 0 && _box.Height > 0)
            {
                _normBox = NormalizeRect(_box, _imgLeft, _imgTop, _imgW, _imgH);
                _hasNormBox = true;
            }
        }

        private void ClampBoxToImage()
        {
            if (!_hasNormBox || _imgW <= 0 || _imgH <= 0) return;
            double w = _box.Width;
            double h = _box.Height;
            if (w > _imgW) { w = _imgW; h = w / _ratio; }
            if (h > _imgH) { h = _imgH; w = h * _ratio; }
            double left = Math.Max(_imgLeft, Math.Min(_box.X, _imgLeft + _imgW - w));
            double top = Math.Max(_imgTop, Math.Min(_box.Y, _imgTop + _imgH - h));
            _box = new Rect(left, top, w, h);
            SyncNormFromBox();
            Draw();
        }

        /// <summary>autoCropArea 0.8、居中、按主题比例。</summary>
        private void ResetBox()
        {
            double w = _imgW * 0.8;
            double h = w / _ratio;
            if (h > _imgH * 0.8) { h = _imgH * 0.8; w = h * _ratio; }
            _box = new Rect(_imgLeft + (_imgW - w) / 2, _imgTop + (_imgH - h) / 2, w, h);
            SyncNormFromBox();
            Draw();
        }

        private void Draw()
        {
            _field.Children.Clear();
            _field.Children.Add(_photo);

            // 框外全部压暗。
            AddMask(0, 0, _field.ActualWidth, _box.Y);
            AddMask(0, _box.Y + _box.Height, _field.ActualWidth,
                Math.Max(0, _field.ActualHeight - _box.Y - _box.Height));
            AddMask(0, _box.Y, _box.X, _box.Height);
            AddMask(_box.X + _box.Width, _box.Y,
                Math.Max(0, _field.ActualWidth - _box.X - _box.Width), _box.Height);

            // 裁剪框按 Cropper.js 1.6.2 的样式画（官方用的就是它，index-45e22d3e.css）：
            //   .cropper-view-box  outline 1px #3399ffbf
            //   .cropper-dashed    1/3 与 2/3 处的虚线，#eee、opacity .5
            //   .cropper-center    中心十字：7×1 与 1×7、#eee、opacity .75
            //   .cropper-line      四边 5px 的 #39f 实心条，inset -3px
            //   .cropper-point     8 个 5×5 的 #39f 方块（四角 + 四边中点），offset -3
            Rectangle frame = new Rectangle();
            frame.Width = _box.Width;
            frame.Height = _box.Height;
            frame.Stroke = new SolidColorBrush(Color.FromArgb(0xbf, 0x33, 0x99, 0xff));
            frame.StrokeThickness = 1;
            Canvas.SetLeft(frame, _box.X);
            Canvas.SetTop(frame, _box.Y);
            _field.Children.Add(frame);

            // 三分虚线
            SolidColorBrush dash = new SolidColorBrush(Color.FromArgb(0x80, 0xee, 0xee, 0xee));
            for (int i = 1; i < 3; i++)
            {
                Line v = new Line();
                v.X1 = v.X2 = _box.X + _box.Width * i / 3;
                v.Y1 = _box.Y;
                v.Y2 = _box.Y + _box.Height;
                v.Stroke = dash;
                v.StrokeThickness = 1;
                v.StrokeDashArray = new DoubleCollection(new double[] { 3, 3 });
                _field.Children.Add(v);
                Line h = new Line();
                h.Y1 = h.Y2 = _box.Y + _box.Height * i / 3;
                h.X1 = _box.X;
                h.X2 = _box.X + _box.Width;
                h.Stroke = dash;
                h.StrokeThickness = 1;
                h.StrokeDashArray = new DoubleCollection(new double[] { 3, 3 });
                _field.Children.Add(h);
            }

            // 中心十字
            SolidColorBrush cross = new SolidColorBrush(Color.FromArgb(0xbf, 0xee, 0xee, 0xee));
            double cx = _box.X + _box.Width / 2;
            double cy = _box.Y + _box.Height / 2;
            AddBar(cx - 3, cy, 7, 1, cross);
            AddBar(cx, cy - 3, 1, 7, cross);

            // 四边 5px 长条（inset -3px）
            SolidColorBrush handle = new SolidColorBrush(Color.FromArgb(0xff, 0x33, 0x99, 0xff));
            AddBar(_box.X - 3, _box.Y, 5, _box.Height, handle);
            AddBar(_box.X + _box.Width - 2, _box.Y, 5, _box.Height, handle);
            AddBar(_box.X, _box.Y - 3, _box.Width, 5, handle);
            AddBar(_box.X, _box.Y + _box.Height - 2, _box.Width, 5, handle);

            // 八个 5×5 方块（四角 + 四边中点）
            SolidColorBrush point = new SolidColorBrush(Color.FromArgb(0xbf, 0x33, 0x99, 0xff));
            double[] xs = new double[] { _box.X, cx, _box.X + _box.Width };
            double[] ys = new double[] { _box.Y, cy, _box.Y + _box.Height };
            for (int i = 0; i < 3; i++)
            {
                for (int j = 0; j < 3; j++)
                {
                    if (i == 1 && j == 1) continue;       // 中心只画十字
                    AddBar(xs[i] - 3, ys[j] - 3, 5, 5, point);
                }
            }

            double sx = (_box.Width / Math.Max(1, _imgW)) * ((BitmapSource)_photo.Source).PixelWidth;
            double sy = (_box.Height / Math.Max(1, _imgH)) * ((BitmapSource)_photo.Source).PixelHeight;
            _info.Text = string.Format(CultureInfo.InvariantCulture,
                Lang.T("选区 {0:0}×{1:0} 像素 → 输出 {2}×{3}"), sx, sy, _screenW, _screenH);
        }

        private void AddMask(double x, double y, double w, double h)
        {
            if (w <= 0 || h <= 0) return;
            Rectangle mask = new Rectangle();
            mask.Width = w;
            mask.Height = h;
            // .cropper-modal{background-color:#000;opacity:.5}
            mask.Fill = new SolidColorBrush(Color.FromArgb(0x80, 0x00, 0x00, 0x00));
            Canvas.SetLeft(mask, x);
            Canvas.SetTop(mask, y);
            _field.Children.Add(mask);
        }

        /// <summary>一块实心矩形，用于 Cropper.js 的 line / point / 十字。</summary>
        private void AddBar(double x, double y, double w, double h, Brush fill)
        {
            Rectangle bar = new Rectangle();
            bar.Width = w;
            bar.Height = h;
            bar.Fill = fill;
            Canvas.SetLeft(bar, x);
            Canvas.SetTop(bar, y);
            _field.Children.Add(bar);
        }

        private Point HandlePoint(string name)
        {
            double cx = _box.X + _box.Width / 2;
            double cy = _box.Y + _box.Height / 2;
            switch (name)
            {
                case "nw": return new Point(_box.X, _box.Y);
                case "ne": return new Point(_box.X + _box.Width, _box.Y);
                case "sw": return new Point(_box.X, _box.Y + _box.Height);
                case "se": return new Point(_box.X + _box.Width, _box.Y + _box.Height);
                case "n": return new Point(cx, _box.Y);
                case "s": return new Point(cx, _box.Y + _box.Height);
                case "w": return new Point(_box.X, cy);
                default: return new Point(_box.X + _box.Width, cy);
            }
        }

        private void Down(object sender, MouseButtonEventArgs e)
        {
            Point pt = e.GetPosition(_field);
            _dragFrom = pt;
            _dragBox = _box;
            _handle = null;
            foreach (string h in new string[] { "nw", "ne", "sw", "se", "n", "s", "w", "e" })
            {
                Point at = HandlePoint(h);
                double dx = pt.X - at.X, dy = pt.Y - at.Y;
                if (Math.Sqrt(dx * dx + dy * dy) < 16) { _handle = h; break; }
            }
            _dragMove = _handle == null && _box.Contains(pt);
            if (_handle == null && !_dragMove) return;
            _field.CaptureMouse();
        }

        private void Move(object sender, MouseEventArgs e)
        {
            if (_handle == null && !_dragMove) return;
            Point pt = e.GetPosition(_field);
            double dx = pt.X - _dragFrom.X;
            double dy = pt.Y - _dragFrom.Y;

            if (_dragMove)
            {
                double left = _dragBox.X + dx;
                double top = _dragBox.Y + dy;
                if (_constrain.IsChecked == true)
                {
                    left = Math.Max(_imgLeft, Math.Min(left, _imgLeft + _imgW - _box.Width));
                    top = Math.Max(_imgTop, Math.Min(top, _imgTop + _imgH - _box.Height));
                }
                _box = new Rect(left, top, _box.Width, _box.Height);
                SyncNormFromBox();
                Draw();
                return;
            }

            // 8 手柄缩放（四角 + 四边中点），始终保持主题宽高比且越界时锚定对侧边不漂移。
            double width, newH, newLeft, newTop;
            if (_handle == "n" || _handle == "s")
            {
                newH = Math.Max(24 / _ratio, _dragBox.Height + (_handle == "n" ? -dy : dy));
                width = newH * _ratio;
                newLeft = _dragBox.X + (_dragBox.Width - width) / 2.0;
                newTop = _handle == "n" ? _dragBox.Bottom - newH : _dragBox.Y;
            }
            else if (_handle == "w" || _handle == "e")
            {
                width = Math.Max(24, _dragBox.Width + (_handle == "w" ? -dx : dx));
                newH = width / _ratio;
                newLeft = _handle == "w" ? _dragBox.Right - width : _dragBox.X;
                newTop = _dragBox.Y + (_dragBox.Height - newH) / 2.0;
            }
            else
            {
                bool west = _handle == "nw" || _handle == "sw";
                bool north = _handle == "nw" || _handle == "ne";
                width = _dragBox.Width + (west ? -dx : dx);
                double heightByWidth = width / _ratio;
                double height = _dragBox.Height + (north ? -dy : dy);
                if (Math.Abs(height - _dragBox.Height) > Math.Abs(heightByWidth - _dragBox.Height))
                    width = height * _ratio;
                width = Math.Max(24, width);
                newH = width / _ratio;
                newLeft = west ? _dragBox.Right - width : _dragBox.X;
                newTop = north ? _dragBox.Bottom - newH : _dragBox.Y;
            }

            if (_constrain.IsChecked == true)
            {
                Rect clamped = ClampConstrainedResize(_dragBox, _handle, width, newH, _ratio, _imgLeft, _imgTop, _imgW, _imgH);
                newLeft = clamped.X;
                newTop = clamped.Y;
                width = clamped.Width;
                newH = clamped.Height;
            }
            if (width < 24 - 1e-6 || newH < 24 / _ratio - 1e-6) return;
            _box = new Rect(newLeft, newTop, width, newH);
            SyncNormFromBox();
            Draw();
        }

        /// <summary>按手柄类型锚定对侧边，把缩放后的选区限制在图片区域内并保持宽高比。</summary>
        public static Rect ClampConstrainedResize(Rect dragBox, string handle, double width, double newH,
            double ratio, double imgLeft, double imgTop, double imgW, double imgH)
        {
            double imgRight = imgLeft + imgW;
            double imgBottom = imgTop + imgH;
            double maxW = imgW;
            double maxH = imgH;

            if (handle == "n" || handle == "s")
            {
                double cx = dragBox.X + dragBox.Width / 2.0;
                maxW = Math.Min(imgW, 2.0 * Math.Min(cx - imgLeft, imgRight - cx));
                maxH = handle == "n" ? (dragBox.Bottom - imgTop) : (imgBottom - dragBox.Y);
                double capW = Math.Max(0, Math.Min(maxW, maxH * ratio));
                width = Math.Min(width, capW);
                newH = width / ratio;
                double left = Math.Max(imgLeft, Math.Min(cx - width / 2.0, imgRight - width));
                double top = handle == "n" ? dragBox.Bottom - newH : dragBox.Y;
                return new Rect(left, top, Math.Max(0, width), Math.Max(0, newH));
            }
            if (handle == "w" || handle == "e")
            {
                double cy = dragBox.Y + dragBox.Height / 2.0;
                maxH = Math.Min(imgH, 2.0 * Math.Min(cy - imgTop, imgBottom - cy));
                maxW = handle == "w" ? (dragBox.Right - imgLeft) : (imgRight - dragBox.X);
                double capW = Math.Max(0, Math.Min(maxW, maxH * ratio));
                width = Math.Min(width, capW);
                newH = width / ratio;
                double left = handle == "w" ? dragBox.Right - width : dragBox.X;
                double top = Math.Max(imgTop, Math.Min(cy - newH / 2.0, imgBottom - newH));
                return new Rect(left, top, Math.Max(0, width), Math.Max(0, newH));
            }
            bool west = handle == "nw" || handle == "sw";
            bool north = handle == "nw" || handle == "ne";
            maxW = west ? (dragBox.Right - imgLeft) : (imgRight - dragBox.X);
            maxH = north ? (dragBox.Bottom - imgTop) : (imgBottom - dragBox.Y);
            double cornerCapW = Math.Max(0, Math.Min(maxW, maxH * ratio));
            width = Math.Min(width, cornerCapW);
            newH = width / ratio;
            double cLeft = west ? dragBox.Right - width : dragBox.X;
            double cTop = north ? dragBox.Bottom - newH : dragBox.Y;
            return new Rect(cLeft, cTop, Math.Max(0, width), Math.Max(0, newH));
        }

        private void Up(object sender, MouseButtonEventArgs e)
        {
            _handle = null;
            _dragMove = false;
            _field.ReleaseMouseCapture();
        }
    }
}

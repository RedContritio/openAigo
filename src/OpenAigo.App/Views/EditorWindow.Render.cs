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
    /// <summary>舞台渲染与窗口装饰。</summary>
    public sealed partial class Editor
    {
        /// <summary>控件的画布空间盒子；算法在 StageGeometry 里。</summary>
        private bool WidgetRect(Dictionary<string, object> widget, out double x, out double y,
                                out double w, out double h)
        {
            StageGeometry.Bounds b;
            bool ok = StageGeometry.Of(widget, StageScale(), out b, _metrics);
            x = b.X; y = b.Y; w = b.Width; h = b.Height;
            return ok;
        }

        private double StageScale()
        {
            double defCw, defCh;
            ThemeLibrary.DefaultCanvasSize(_theme, out defCw, out defCh);
            double cw = defCw;
            if (_widgets != null)
            {
                foreach (object o in _widgets)
                {
                    Dictionary<string, object> p = FirstProp(o as Dictionary<string, object>);
                    if (p != null) { cw = J.F(J.Get(p, "canvasProperties"), "width", (float)defCw); break; }
                }
            }
            if (cw <= 0) cw = defCw;
            return Stage.Width / cw;
        }

        private string _renderedHash;          // 当前画面的 主题+指标 指纹
        private bool _renderQueued;
        private byte[] _previewBytes;          // 复用 3.55MB 像素拷入缓冲，消除每秒 LOH 分配且避开 WriteableBitmap 与 MediaElement 的 D3D9 竞争

        /// <summary>
        /// 排队渲染，不就地渲染。
        ///
        /// 属性编辑是一串一串来的（一次拖动、一条滑杆、一次取色），每来一次都跑一遍完整渲染加
        /// 画面上传太贵，所以按 Dispatcher 优先级只排一次。
        /// </summary>
        private void RequestRender()
        {
            if (_renderQueued) return;
            _renderQueued = true;
            if (this == null) { _renderQueued = false; Render(); return; }
            this.Dispatcher.BeginInvoke(new Action(delegate
            {
                _renderQueued = false;
                Render();
            }), System.Windows.Threading.DispatcherPriority.Render);
        }

        private void Render()
        {
            if (_theme == null) { Preview.Source = null; Overlay.Children.Clear(); _renderedHash = null; return; }
            Stopwatch sw = Stopwatch.StartNew();
            try
            {
                string fingerprint = JsonOut.Write(_theme) + "|" + _metrics.Fingerprint();
                if (fingerprint != _renderedHash)
                {
                    using (System.Drawing.Bitmap bmp = Renderer.RenderTheme(_theme, _metrics))
                    {
                        Preview.Source = UpdatePreviewBuffer(bmp);
                        Preview.Width = Stage.Width;
                        Preview.Height = Stage.Height;
                    }
                    _renderedHash = fingerprint;
                }
            }
            catch (Exception e)
            {
                Log.Error("render", "render failed", e);
                ShowToast(Lang.T("渲染失败：") + e.Message, 5);
                return;
            }
            sw.Stop();
            // 官方面板上没有常驻状态行：渲染统计只写日志，不占版式。
            Trace(string.Format("{0} 个控件 · 渲染 {1:0.0} ms · {2:0}×{3:0}",
                _widgets == null ? 0 : _widgets.Count, sw.Elapsed.TotalMilliseconds,
                Stage.Width, Stage.Height));
            SyncWidgetList();
            DrawChrome();
        }

        /// <summary>
        /// 复用像素缓冲生成冻结的不可变 BitmapSource：既消除每秒 3.55MB LOH 托管大数组分配，
        /// 又避免可变 WriteableBitmap.WritePixels 与底层 MediaElement 在 D3D9 合成时产生闪烁或偏色。
        /// </summary>
        private BitmapSource UpdatePreviewBuffer(System.Drawing.Bitmap bmp)
        {
            System.Drawing.Rectangle rect = new System.Drawing.Rectangle(0, 0, bmp.Width, bmp.Height);
            System.Drawing.Imaging.BitmapData data = bmp.LockBits(rect,
                System.Drawing.Imaging.ImageLockMode.ReadOnly,
                System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            try
            {
                int stride = data.Stride;
                int bytes = stride * bmp.Height;
                if (_previewBytes == null || _previewBytes.Length != bytes)
                    _previewBytes = new byte[bytes];
                System.Runtime.InteropServices.Marshal.Copy(data.Scan0, _previewBytes, 0, bytes);
                BitmapSource src = BitmapSource.Create(bmp.Width, bmp.Height, 96, 96,
                    PixelFormats.Bgra32, null, _previewBytes, stride);
                src.Freeze();
                return src;
            }
            finally
            {
                bmp.UnlockBits(data);
            }
        }

        /// <summary>收进托盘时释放 1920×462 预览缓冲，恢复显示后按需重建。</summary>
        private void ReleasePreviewBuffer()
        {
            _previewBytes = null;
            _renderedHash = null;
            if (Preview != null) Preview.Source = null;
        }

        /// <summary>
        /// 把渲染出来的像素按最大宽度等比缩放后拷成冻结 BitmapSource（用于首页缩略图，避免 1920×462 原图常驻缓存）。
        /// </summary>
        private static BitmapSource ToSourceScaled(System.Drawing.Bitmap bmp, int maxWidth)
        {
            if (bmp == null) return null;
            if (maxWidth <= 0 || bmp.Width <= maxWidth) return ToSource(bmp);
            int targetW = maxWidth;
            int targetH = Math.Max(1, (int)Math.Round(bmp.Height * (targetW / (double)bmp.Width)));
            using (System.Drawing.Bitmap scaled = new System.Drawing.Bitmap(targetW, targetH,
                System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                using (System.Drawing.Graphics g = System.Drawing.Graphics.FromImage(scaled))
                {
                    g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.HighQuality;
                    g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                    g.DrawImage(bmp, 0, 0, targetW, targetH);
                }
                return ToSource(scaled);
            }
        }

        /// <summary>
        /// 把渲染出来的像素拷成一张冻结的 BitmapSource。
        ///
        /// 直接拷 BGRA 跟走一趟 PNG 编解码结果一样，但省掉了编解码器。
        /// </summary>
        private static BitmapSource ToSource(System.Drawing.Bitmap bmp)
        {
            System.Drawing.Rectangle rect = new System.Drawing.Rectangle(0, 0, bmp.Width, bmp.Height);
            System.Drawing.Imaging.BitmapData data = bmp.LockBits(rect,
                System.Drawing.Imaging.ImageLockMode.ReadOnly,
                System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            try
            {
                int stride = data.Stride;
                int bytes = stride * bmp.Height;
                byte[] buffer = new byte[bytes];
                System.Runtime.InteropServices.Marshal.Copy(data.Scan0, buffer, 0, bytes);
                BitmapSource src = BitmapSource.Create(bmp.Width, bmp.Height, 96, 96,
                    PixelFormats.Bgra32, null, buffer, stride);
                src.Freeze();
                return src;
            }
            finally
            {
                bmp.UnlockBits(data);
            }
        }

        private void DrawChrome()
        {
            Overlay.Children.Clear();
            if (_widgets == null) return;
            double k = StageScale();

            for (int i = 0; i < _widgets.Count; i++)
            {
                double x, y, w, h;
                if (!WidgetRect(_widgets[i] as Dictionary<string, object>, out x, out y, out w, out h)) continue;
                bool picked = IsPicked(i);
                bool primary = i == _sel;
                Rectangle box = new Rectangle();
                box.Width = Math.Max(2, w * k);
                box.Height = Math.Max(2, h * k);
                box.Stroke = picked ? new SolidColorBrush(Color.FromRgb(0x4c, 0x8d, 0xff))
                                    : new SolidColorBrush(Color.FromArgb(0x55, 0xff, 0xff, 0xff));
                box.StrokeThickness = picked ? 2 : 1;
                box.StrokeDashArray = picked ? null : new DoubleCollection(new double[] { 4, 4 });
                if (picked) box.Fill = new SolidColorBrush(
                    Color.FromArgb((byte)(primary ? 0x14 : 0x0a), 0x4c, 0x8d, 0xff));
                Canvas.SetLeft(box, x * k);
                Canvas.SetTop(box, y * k);
                Overlay.Children.Add(box);

                if (!primary) continue;

                Ellipse handle = new Ellipse();
                handle.Width = handle.Height = 12;
                handle.Fill = Brushes.White;
                handle.Stroke = box.Stroke;
                handle.StrokeThickness = 2;
                Canvas.SetLeft(handle, (x + w) * k - 6);
                Canvas.SetTop(handle, (y + h) * k - 6);
                Overlay.Children.Add(handle);

                Ellipse knob = new Ellipse();
                knob.Width = knob.Height = 11;
                knob.Fill = new SolidColorBrush(Color.FromRgb(0x4c, 0x8d, 0xff));
                Canvas.SetLeft(knob, (x + w / 2) * k - 5.5);
                Canvas.SetTop(knob, y * k - 22);
                Overlay.Children.Add(knob);

                Line stem = new Line();
                stem.X1 = (x + w / 2) * k;
                stem.Y1 = y * k;
                stem.X2 = stem.X1;
                stem.Y2 = y * k - 16;
                stem.Stroke = knob.Fill;
                stem.StrokeThickness = 1.5;
                Overlay.Children.Add(stem);
            }

            // 参考线：被拖的那条边落到的位置。
            SolidColorBrush guideBrush = new SolidColorBrush(Color.FromRgb(0xff, 0x6b, 0xd6));
            if (!double.IsNaN(_drag.GuideX))
            {
                Line v = new Line();
                v.X1 = v.X2 = _drag.GuideX * k;
                v.Y1 = 0;
                v.Y2 = Stage.Height;
                v.Stroke = guideBrush;
                v.StrokeThickness = 1;
                v.StrokeDashArray = new DoubleCollection(new double[] { 6, 4 });
                Overlay.Children.Add(v);
            }
            if (!double.IsNaN(_drag.GuideY))
            {
                Line hline = new Line();
                hline.Y1 = hline.Y2 = _drag.GuideY * k;
                hline.X1 = 0;
                hline.X2 = Stage.Width;
                hline.Stroke = guideBrush;
                hline.StrokeThickness = 1;
                hline.StrokeDashArray = new DoubleCollection(new double[] { 6, 4 });
                Overlay.Children.Add(hline);
            }

            if (_drag.Boxing)
            {
                Rectangle marquee = new Rectangle();
                marquee.Width = Math.Abs(_drag.BoxTo.X - _drag.BoxFrom.X);
                marquee.Height = Math.Abs(_drag.BoxTo.Y - _drag.BoxFrom.Y);
                marquee.Stroke = new SolidColorBrush(Color.FromRgb(0x4c, 0x8d, 0xff));
                marquee.StrokeThickness = 1;
                marquee.Fill = new SolidColorBrush(Color.FromArgb(0x18, 0x4c, 0x8d, 0xff));
                Canvas.SetLeft(marquee, Math.Min(_drag.BoxFrom.X, _drag.BoxTo.X));
                Canvas.SetTop(marquee, Math.Min(_drag.BoxFrom.Y, _drag.BoxTo.Y));
                Overlay.Children.Add(marquee);
            }
        }

    }
}

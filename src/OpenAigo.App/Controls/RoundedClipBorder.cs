using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace OpenAigo.App
{
    /// <summary>
    /// 按自身 ActualWidth/ActualHeight 与 CornerRadius 实时生成 RectangleGeometry Clip 的 Border，
    /// 解决 WPF 标准 Border 仅靠 ClipToBounds=True 无法按圆角裁剪图片/视频子元素的问题，
    /// 同时避免用黑色 mask + OpacityMask 产生的黑底渗色。
    /// </summary>
    public class RoundedClipBorder : Border
    {
        public static readonly DependencyProperty IsCircularProperty = DependencyProperty.Register(
            "IsCircular", typeof(bool), typeof(RoundedClipBorder),
            new FrameworkPropertyMetadata(false, OnClipGeometryChanged));

        public bool IsCircular
        {
            get { return (bool)GetValue(IsCircularProperty); }
            set { SetValue(IsCircularProperty, value); }
        }

        static RoundedClipBorder()
        {
            CornerRadiusProperty.OverrideMetadata(typeof(RoundedClipBorder),
                new FrameworkPropertyMetadata(new CornerRadius(0), OnClipGeometryChanged));
        }

        private static void OnClipGeometryChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            RoundedClipBorder b = d as RoundedClipBorder;
            if (b != null) b.UpdateClip();
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            Size arranged = base.ArrangeOverride(finalSize);
            UpdateClip(arranged.Width, arranged.Height);
            return arranged;
        }

        protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
        {
            base.OnRenderSizeChanged(sizeInfo);
            UpdateClip(ActualWidth, ActualHeight);
        }

        private void UpdateClip()
        {
            UpdateClip(ActualWidth, ActualHeight);
        }

        private void UpdateClip(double w, double h)
        {
            if (w <= 0 || h <= 0)
            {
                Clip = null;
                return;
            }
            if (IsCircular)
            {
                double rx = w * 0.5;
                double ry = h * 0.5;
                Clip = new EllipseGeometry(new Point(rx, ry), rx, ry);
                return;
            }
            CornerRadius cr = CornerRadius;
            double r = Math.Max(Math.Max(cr.TopLeft, cr.TopRight), Math.Max(cr.BottomLeft, cr.BottomRight));
            if (r <= 0)
            {
                Clip = new RectangleGeometry(new Rect(0, 0, w, h));
                return;
            }
            double clamped = Math.Min(r, Math.Min(w, h) * 0.5);
            Clip = new RectangleGeometry(new Rect(0, 0, w, h), clamped, clamped);
        }
    }
}

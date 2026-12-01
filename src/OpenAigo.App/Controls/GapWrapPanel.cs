using System;
using System.Windows;
using System.Windows.Controls;

namespace OpenAigo.App
{
    /// <summary>
    /// 支持行/列间隙（CSS gap 语义）的水平流式换行容器：
    /// 仅在相邻子项之间插入 HorizontalGap / VerticalGap，行末与末行不产生多余尾边距。
    /// </summary>
    public class GapWrapPanel : Panel
    {
        public static readonly DependencyProperty HorizontalGapProperty = DependencyProperty.Register(
            "HorizontalGap", typeof(double), typeof(GapWrapPanel),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

        public static readonly DependencyProperty VerticalGapProperty = DependencyProperty.Register(
            "VerticalGap", typeof(double), typeof(GapWrapPanel),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

        public double HorizontalGap
        {
            get { return (double)GetValue(HorizontalGapProperty); }
            set { SetValue(HorizontalGapProperty, value); }
        }

        public double VerticalGap
        {
            get { return (double)GetValue(VerticalGapProperty); }
            set { SetValue(VerticalGapProperty, value); }
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            double hGap = Math.Max(0, HorizontalGap);
            double vGap = Math.Max(0, VerticalGap);
            double maxW = double.IsInfinity(availableSize.Width) ? double.MaxValue : availableSize.Width;

            double curX = 0;
            double curLineH = 0;
            double totalW = 0;
            double totalH = 0;
            bool firstInLine = true;
            bool hasLines = false;

            Size childConstraint = new Size(availableSize.Width, double.PositiveInfinity);
            foreach (UIElement child in InternalChildren)
            {
                if (child == null || child.Visibility == Visibility.Collapsed) continue;
                child.Measure(childConstraint);
                Size sz = child.DesiredSize;
                double nextX = firstInLine ? sz.Width : curX + hGap + sz.Width;

                if (!firstInLine && nextX > maxW)
                {
                    if (hasLines) totalH += vGap;
                    totalH += curLineH;
                    totalW = Math.Max(totalW, curX);
                    hasLines = true;

                    curX = sz.Width;
                    curLineH = sz.Height;
                    firstInLine = false;
                }
                else
                {
                    curX = nextX;
                    curLineH = Math.Max(curLineH, sz.Height);
                    firstInLine = false;
                }
            }

            if (!firstInLine)
            {
                if (hasLines) totalH += vGap;
                totalH += curLineH;
                totalW = Math.Max(totalW, curX);
            }

            return new Size(totalW, totalH);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            double hGap = Math.Max(0, HorizontalGap);
            double vGap = Math.Max(0, VerticalGap);
            double maxW = finalSize.Width;

            double curX = 0;
            double curY = 0;
            double curLineH = 0;
            bool firstInLine = true;

            foreach (UIElement child in InternalChildren)
            {
                if (child == null || child.Visibility == Visibility.Collapsed) continue;
                Size sz = child.DesiredSize;
                double nextX = firstInLine ? sz.Width : curX + hGap + sz.Width;

                if (!firstInLine && nextX > maxW)
                {
                    curY += curLineH + vGap;
                    curX = 0;
                    curLineH = 0;
                    firstInLine = true;
                }

                double x = firstInLine ? 0 : curX + hGap;
                child.Arrange(new Rect(x, curY, sz.Width, sz.Height));
                curX = x + sz.Width;
                curLineH = Math.Max(curLineH, sz.Height);
                firstInLine = false;
            }

            return finalSize;
        }
    }
}

// StageDragSession —— 画布拖拽、缩放、旋转、框选与对齐参考线的交互状态封装。

using System.Collections.Generic;
using System.Windows;

namespace OpenAigo.App
{
    public sealed class StageDragSession
    {
        public string Mode;
        public string BeforeSnapshot;
        public Point From;
        public double StartX;
        public double StartY;
        public double StartW;
        public double StartH;
        public double StartRot;
        public readonly Dictionary<int, Point> StartPositions = new Dictionary<int, Point>();

        public bool Boxing;
        public Point BoxFrom;
        public Point BoxTo;

        public double GuideX = double.NaN;
        public double GuideY = double.NaN;

        public bool IsDragging { get { return Mode != null; } }

        public void ClearGuides()
        {
            GuideX = double.NaN;
            GuideY = double.NaN;
        }

        public void EndDrag()
        {
            Mode = null;
            BeforeSnapshot = null;
            ClearGuides();
        }
    }
}

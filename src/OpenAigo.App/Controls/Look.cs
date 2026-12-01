// 官方面板反复用到的几个小控件。数值直接来自随包的样式表：
//
//   .setting-root .dot      { width:13px;height:13px;border-radius:13px;background:#2e303e }
//   .setting-root .button   { min-width:86px;height:29px;line-height:29px;background:#10111d;
//                             border-radius:14px;border:1px solid #2e303e;padding:0 10px;
//                             text-align:center;color:#b3b3b3;font-size:13px }
//   .el-input__wrapper       { background:#000;border-radius:50px;padding:1px 11px;height:32px }
//   .el-select               { display:inline-block;line-height:32px }

using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;

using OpenAigo.Core;
using OpenAigo.Render;
using OpenAigo.Hardware;
using OpenAigo.Transport;
namespace OpenAigo.App
{
    public static class Look
    {
        private static readonly Brush DefaultStroke = Brush(0x2E, 0x30, 0x3E);
        private static readonly Brush DefaultDim = Brush(0xB3, 0xB3, 0xB3);
        private static readonly Brush DefaultPink = Brush(0xFE, 0x01, 0xCE);

        public static Brush Stroke { get { return AppTheme.Brush("BorderSubtle", DefaultStroke); } }
        public static Brush Dim { get { return AppTheme.Brush("TextSecondary", DefaultDim); } }
        public static Brush Ink { get { return AppTheme.Brush("TextPrimary", Brushes.White); } }
        public static Brush Pink { get { return AppTheme.Brush("AccentSecondary", DefaultPink); } }

        public static SolidColorBrush Brush(byte r, byte g, byte b)
        {
            SolidColorBrush br = new SolidColorBrush(Color.FromRgb(r, g, b));
            br.Freeze();
            return br;
        }

        public static TextBlock Text(string text, double size, Brush foreground)
        {
            TextBlock t = new TextBlock();
            t.Text = text;
            t.FontSize = size;
            t.Foreground = foreground;
            t.TextWrapping = TextWrapping.NoWrap;
            t.TextTrimming = TextTrimming.CharacterEllipsis;
            return t;
        }

        public static Border Dot()
        {
            Border b = new Border();
            b.Width = 13;
            b.Height = 13;
            b.CornerRadius = new CornerRadius(13);
            b.Background = Stroke;
            b.Margin = new Thickness(0, 0, 9, 0);
            b.VerticalAlignment = VerticalAlignment.Center;
            return b;
        }


    }
}


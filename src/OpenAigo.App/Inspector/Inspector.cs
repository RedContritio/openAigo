// 官方控件信息面板给每种控件显示的表单字段。
//
// 从 themeData-f850a538.js 的 render 函数逐条抄来：每种控件有自己的表单组件，都是
// label-position="top" 的 el-form，el-form-item 的顺序固定。下面的 label 就是那些
// item 传给 t() 的原键，所以面板用的是官方措辞。
//
// 属性名用的是设备 schema 里的名字（见 themeData-f850a538.js 里随包发布的默认表单
// 对象，以及导出主题里的 `property` 数组）。

using System;
using System.Collections.Generic;

using OpenAigo.Core;
using OpenAigo.Render;
using OpenAigo.Hardware;
using OpenAigo.Transport;
namespace OpenAigo.App
{
    public enum FieldKind
    {
        /// <summary>el-input，占满宽度。</summary>
        Text,
        /// <summary>el-input type=number，style="width:100px"。</summary>
        Number,
        /// <summary>el-select，占满宽度。</summary>
        Select,
        /// <summary>el-color-picker，外面套 .colorlabel。</summary>
        Color,
        /// <summary>el-checkbox，外面套 .colorlabel.width-15。</summary>
        Check,
        /// <summary>3x3 的 .alignBox。</summary>
        Align,
        /// <summary>图标控件用的 inputFile 标签（"选择"）。</summary>
        Icon,
    }

    public struct Field
    {
        public readonly string Label;
        public readonly string Property;
        public readonly FieldKind Kind;

        public Field(string label, string property, FieldKind kind)
        {
            Label = label;
            Property = property;
            Kind = kind;
        }
    }

    /// <summary>官方数据源下拉里的一项。</summary>
    public struct Source
    {
        /// <summary>存进主题 `source` 属性的值。</summary>
        public readonly string Value;
        /// <summary>放显示名的 `theme.dataSource.*` 键。</summary>
        public readonly string Key;

        public Source(string value, string key)
        {
            Value = value;
            Key = key;
        }
    }

    public static class Inspector
    {
        private const FieldKind T = FieldKind.Text;
        private const FieldKind N = FieldKind.Number;
        private const FieldKind S = FieldKind.Select;
        private const FieldKind C = FieldKind.Color;
        private const FieldKind K = FieldKind.Check;

        // 每个表单都以对齐九宫格收尾。
        private static readonly Field Align = new Field("theme.align", "", FieldKind.Align);

        private static readonly Field[] TextFields = new Field[]
        {
            new Field("theme.controlName", "controlName", T),
            new Field("theme.text", "content", T),
            new Field("theme.xCoord", "x", N),
            new Field("theme.yCoord", "y", N),
            new Field("theme.typeface", "fontFamily", S),
            new Field("theme.fontSize", "fontSize", N),
            new Field("theme.color", "textColor", C),
            new Field("theme.underline", "underline", K),
            new Field("theme.italic", "italic", K),
            new Field("theme.bold", "bold", K),
            Align,
        };

        private static readonly Field[] DataFields = new Field[]
        {
            new Field("theme.controlName", "controlName", T),
            new Field("theme.dataSource.dataSource", "source", S),
            new Field("theme.xCoord", "x", N),
            new Field("theme.yCoord", "y", N),
            new Field("theme.typeface", "fontFamily", S),
            new Field("theme.fontSize", "fontSize", N),
            new Field("theme.color", "textColor", C),
            new Field("theme.underline", "underline", K),
            new Field("theme.italic", "italic", K),
            new Field("theme.bold", "bold", K),
            Align,
        };

        private static readonly Field[] ArcFields = new Field[]
        {
            new Field("theme.controlName", "controlName", T),
            new Field("theme.dataSource.dataSource", "source", S),
            new Field("theme.xCoord", "x", N),
            new Field("theme.yCoord", "y", N),
            new Field("theme.radius", "radius", N),
            new Field("theme.arcWidth", "width", N),
            new Field("theme.initialAngle", "angleStart", N),
            new Field("theme.endAngle", "angleEnd", N),
            new Field("theme.startColor", "startColor", C),
            new Field("theme.endColor", "endColor", C),
            new Field("theme.bgColor", "bgColor", C),
            new Field("theme.max", "maxValue", N),
            new Field("theme.min", "minValue", N),
            new Field("theme.filletedCorner", "cornerRadius", K),
            Align,
        };

        private static readonly Field[] BarFields = new Field[]
        {
            new Field("theme.controlName", "controlName", T),
            new Field("theme.dataSource.dataSource", "source", S),
            new Field("theme.xCoord", "x", N),
            new Field("theme.yCoord", "y", N),
            new Field("theme.width", "width", N),
            new Field("theme.height", "height", N),
            new Field("theme.filletedCorner", "cornerRadius", N),
            new Field("theme.startColor", "startColor", C),
            new Field("theme.endColor", "endColor", C),
            new Field("theme.bgColor", "bgColor", C),
            new Field("theme.rotationAngle", "rotate", N),
            new Field("theme.italicAngle", "italicAngle", N),
            new Field("theme.max", "maxValue", N),
            new Field("theme.min", "minValue", N),
            Align,
        };

        private static readonly Field[] ChartFields = new Field[]
        {
            new Field("theme.controlName", "controlName", T),
            new Field("theme.dataSource.dataSource", "source", S),
            new Field("theme.chartType", "chartType", S),
            new Field("theme.xCoord", "x", N),
            new Field("theme.yCoord", "y", N),
            new Field("theme.width", "width", N),
            new Field("theme.height", "height", N),
            new Field("theme.lineWidth", "lineWidth", N),
            new Field("theme.maxTickCount", "maxTickCount", N),
            new Field("theme.lineColor", "lineColor", C),
            new Field("theme.max", "maxValue", N),
            Align,
        };

        private static readonly Field[] ImgFields = new Field[]
        {
            new Field("theme.controlName", "controlName", T),
            new Field("theme.selectImg", "base64", FieldKind.Icon),
            new Field("theme.xCoord", "x", N),
            new Field("theme.yCoord", "y", N),
            new Field("theme.width", "width", N),
            new Field("theme.height", "height", N),
            new Field("theme.rotationAngle", "rotate", N),
            Align,
        };

        /// <summary>
        /// 某种控件在官方面板上显示的表单。没有表单的类型（`line` 节点）就什么都不显示——
        /// 官方的 switch 也只覆盖这六种。
        /// </summary>
        public static Field[] Fields(string kind, Dictionary<string, object> properties = null)
        {
            switch (OpenAigo.Render.Renderer.WidgetKind(kind))
            {
                case "text": return TextFields;
                case "data": return DataFields;
                case "arc": return ArcFields;
                case "bar": return BarFields;
                case "chart":
                {
                    // 官方 chartForm: v-show="chartType === 'line'"，柱状图隐藏线段宽度。
                    bool isLine = properties == null || OpenAigo.Core.J.Str(properties, "chartType", "line") == "line";
                    if (isLine) return ChartFields;
                    List<Field> filtered = new List<Field>(ChartFields.Length);
                    for (int i = 0; i < ChartFields.Length; i++)
                        if (ChartFields[i].Property != "lineWidth") filtered.Add(ChartFields[i]);
                    return filtered.ToArray();
                }
                case "img": return ImgFields;
                default: return new Field[0];
            }
        }

        /// <summary>
        /// 数据源下拉的选项，顺序照主进程的那份字符串表（随包的主 bundle）。
        /// 盘符 A: 到 Z: 排在最后，渲染层就是这样拼 `...hi` 的。
        /// </summary>
        public static readonly Source[] Sources = BuildSources();

        private static Source[] BuildSources()
        {
            string[] pairs = new string[]
            {
                "CPU Temperature", "cpuTemp",
                "GPU Temperature", "gpuTemp",
                "CPU Frequency", "cpuHz",
                "GPU Frequency", "gpuHz",
                "CPU Usage", "cpuRate",
                "GPU Usage", "gpuRate",
                "CPU Power", "cpuPower",
                "GPU Power", "gpuPower",
                "CPU Fan Speed", "cpuFansSpeed",
                "GPU Fan Speed", "gpuFansSpeed",
                "Pump Speed", "waterPumpSpeed",
                "Memory Usage", "RAMRate",
                "Memory Total", "RAMSize",
                "Memory Used", "UsedRAM",
                "Memory Free", "availableRAM",
                "Main HardDisk Usage", "primaryDiskRate",
                "Main HardDisk Total", "primaryDiskSize",
                "Main HardDisk Used", "UsedPrimaryDisk",
                "Main HardDisk Free", "availablePrimaryDisk",
                "Upload Speed", "uploadSpeed",
                "Download Speed", "downloadSpeed",
                "Time", "time",
                "Time2", "time2",
                "Week", "week",
                "Week2", "week2",
                "Date", "date",
                "GPU Hot Spot Temperature", "gpuHotSpotTemp",
                "CPU Name", "cpuName",
                "GPU Name", "gpuName",
                "Motherboard Name", "motherboard",
                "Disk Name", "diskName",
                "Disk Temperature", "diskTemp",
                "Volume", "volume",
                "FPS", "framerate",
            };
            List<Source> list = new List<Source>(pairs.Length / 2 + 26);
            for (int i = 0; i + 1 < pairs.Length; i += 2)
                list.Add(new Source(pairs[i], "theme.dataSource." + pairs[i + 1]));
            for (char c = 'A'; c <= 'Z'; c++)
                list.Add(new Source(c + ":", "theme.dataSource." + c + ":"));
            return list.ToArray();
        }

        /// <summary>
        /// 机器自带字体列表到达之前，官方下拉先给的那几个（themeData-f850a538.js 里的字面量）。
        /// </summary>
        public static readonly string[] Fonts = new string[]
        {
            "阿里巴巴普惠体",
            "阿里巴巴普惠体 Medium",
            "DS-Digital",
            "Arial",
            "Times New Roman",
            "Verdana",
        };
    }
}

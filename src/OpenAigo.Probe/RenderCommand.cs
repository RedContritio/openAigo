// 渲染命令行：列出主题、单帧光栅化、批量导出。

using System;
using System.Collections.Generic;
using System.Text;
using System.IO;
using System.Globalization;
using System.Drawing;
using System.Drawing.Imaging;
using OpenAigo.Core;
using OpenAigo.Render;

using OpenAigo.Hardware;
using OpenAigo.Transport;
namespace OpenAigo.Probe;

public static class RenderCommand
{
    // 入口由 AigoProbe.Main 分发过来：渲染类动词不需要设备，所以在那台设备枚举之前就分流。
    internal static int Run(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (args.Length == 0) { Usage(); return 1; }

        try
        {
            switch (args[0])
            {
                case "list": return List(args);
                case "render": return Render(args);
                case "all": return All(args);
                default: Usage(); return 1;
            }
        }
        catch (Exception e)
        {
            Console.WriteLine("ERROR " + e.Message);
            return 1;
        }
    }

    private static void Usage()
    {
        Console.WriteLine("AigoRender list   <store.json>");
        Console.WriteLine("AigoRender render <store.json> <theme name|id> <out.png> [overrides]");
        Console.WriteLine("  overrides: --cpu= --gpu= --cpuusage= --gpuusage= --cpufreq= --gpufreq=");
        Console.WriteLine("             --cpupower= --gpupower= --cpuname= --gpuname= --at=\"yyyy-MM-dd HH:mm:ss\"");
        Console.WriteLine("AigoRender all    <store.json> <outdir>");
    }

    /// <summary>读 `--name=value` 形式的指标覆盖项。</summary>
    /// <remarks>
    /// 把控件可能绑到的每个值都钉死，抓下来的图才能逐像素比：不钉的话实时数字各不相同，
    /// 会盖住字形、字距、颜色上真正的差异。
    /// </remarks>
    private static Metrics MetricsFromArgs(string[] args)
    {
        Metrics m = Metrics.Demo();
        foreach (string a in args)
        {
            if (a.StartsWith("--cpu=")) m.CpuTemp = double.Parse(a.Substring(6), CultureInfo.InvariantCulture);
            else if (a.StartsWith("--gpu=")) m.GpuTemp = double.Parse(a.Substring(6), CultureInfo.InvariantCulture);
            else if (a.StartsWith("--cpuusage=")) m.CpuUsage = double.Parse(a.Substring(11), CultureInfo.InvariantCulture);
            else if (a.StartsWith("--gpuusage=")) m.GpuUsage = double.Parse(a.Substring(11), CultureInfo.InvariantCulture);
            else if (a.StartsWith("--cpufreq=")) m.CpuFreq = double.Parse(a.Substring(10), CultureInfo.InvariantCulture);
            else if (a.StartsWith("--gpufreq=")) m.GpuFreq = double.Parse(a.Substring(10), CultureInfo.InvariantCulture);
            else if (a == "--fahrenheit") m.TempUnit = "℉";
            else if (a.StartsWith("--cpupower=")) m.CpuPower = double.Parse(a.Substring(11), CultureInfo.InvariantCulture);
            else if (a.StartsWith("--gpupower=")) m.GpuPower = double.Parse(a.Substring(11), CultureInfo.InvariantCulture);
            else if (a.StartsWith("--history="))
            {
                string[] parts = a.Substring(10).Split(',');
                List<double> hs = new List<double>();
                foreach (string part in parts)
                {
                    double dv;
                    if (double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out dv))
                        hs.Add(dv);
                }
                m.ForcedHistory = hs.ToArray();
            }
            else if (a.StartsWith("--cpuname=")) m.CpuName = a.Substring(10);
            else if (a.StartsWith("--gpuname=")) m.GpuName = a.Substring(10);
            // 控件上的文字是从真帧里抓的，所以时钟也得钉住：--at="2026-11-12 02:14:10"
            else if (a.StartsWith("--texthint="))
            {
                string v = a.Substring(11);
                if (v == "antialias") Renderer.TextHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
                else if (v == "gridfit") Renderer.TextHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                else if (v == "cleartype") Renderer.TextHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
                else if (v == "none") Renderer.TextHint = System.Drawing.Text.TextRenderingHint.SingleBitPerPixel;
            }
            else if (a.StartsWith("--textengine="))
                Renderer.TextEngine = a.Substring(13) == "gdiplus"
                    ? Renderer.TextEngineGdiPlus : Renderer.TextEngineDWrite;
            else if (a == "--dwdebug") DWrite.Debug = true;
            else if (a.StartsWith("--dwmode="))
                Renderer.DwRenderingMode = int.Parse(a.Substring(9), CultureInfo.InvariantCulture);
            else if (a.StartsWith("--dwmeasure="))
                Renderer.DwMeasuringMode = int.Parse(a.Substring(12), CultureInfo.InvariantCulture);
            else if (a.StartsWith("--textcontrast="))
                Renderer.TextContrast = uint.Parse(a.Substring(15), CultureInfo.InvariantCulture);
            else if (a.StartsWith("--at="))
                m.Now = DateTime.ParseExact(a.Substring(5).Trim('"'), "yyyy-MM-dd HH:mm:ss",
                    CultureInfo.InvariantCulture);
        }
        return m;
    }

    private static int List(string[] args)
    {
        List<Dictionary<string, object>> themes = Renderer.LoadThemes(args[1]);
        Console.WriteLine(themes.Count + " themes");
        if (themes.Count > 0)
        {
            Console.WriteLine("  keys: " + string.Join(", ", new List<string>(themes[0].Keys).ToArray()));
            object wv = themes[0].ContainsKey("width") ? themes[0]["width"] : null;
            Console.WriteLine("  width value=" + (wv == null ? "<null>" : wv.ToString())
                + " type=" + (wv == null ? "<null>" : wv.GetType().Name)
                + " asNum=" + J.Num(themes[0], "width").ToString(CultureInfo.InvariantCulture));
        }
        foreach (Dictionary<string, object> t in themes)
        {
            Dictionary<string, object> osd = J.Get(t, "osd");
            int n = J.GetArr(osd, "widget") == null ? 0 : J.GetArr(osd, "widget").Count;
            Console.WriteLine(string.Format("{0,-16} {1,-10} {2}x{3} widgets={4} bg={5}",
                J.Str(t, "id"), J.Str(t, "name"),
                J.Num(t, "width"), J.Num(t, "height"), n,
                J.Str(J.Get(t, "background"), "type", "?")));
        }
        return 0;
    }

    private static Dictionary<string, object> Pick(List<Dictionary<string, object>> themes, string key)
    {
        foreach (Dictionary<string, object> t in themes)
            if (J.Str(t, "id") == key || J.Str(t, "name") == key) return t;
        return null;
    }

    private static int Render(string[] args)
    {
        if (args.Length < 4) { Usage(); return 1; }
        List<Dictionary<string, object>> themes = Renderer.LoadThemes(args[1]);
        Dictionary<string, object> theme = Pick(themes, args[2]);
        if (theme == null) { Console.WriteLine("theme not found: " + args[2]); return 1; }

        Metrics m = MetricsFromArgs(args);
        if (DWrite.Debug) DWrite.Probe();
        using (Bitmap bmp = Renderer.RenderTheme(theme, m))
        {
            bmp.Save(args[3], ImageFormat.Png);
            FileInfo fi = new FileInfo(args[3]);
            Console.WriteLine(string.Format("rendered {0} -> {1} ({2}x{3}, {4} bytes)",
                J.Str(theme, "name"), args[3], bmp.Width, bmp.Height, fi.Length));
        }
        return 0;
    }

    private static int All(string[] args)
    {
        if (args.Length < 3) { Usage(); return 1; }
        Directory.CreateDirectory(args[2]);
        List<Dictionary<string, object>> themes = Renderer.LoadThemes(args[1]);
        Metrics m = MetricsFromArgs(args);
        foreach (Dictionary<string, object> t in themes)
        {
            string safe = J.Str(t, "name");
            foreach (char c in Path.GetInvalidFileNameChars()) safe = safe.Replace(c, '_');
            string outPath = Path.Combine(args[2], J.Str(t, "id") + "_" + safe + ".png");
            using (Bitmap bmp = Renderer.RenderTheme(t, m)) bmp.Save(outPath, ImageFormat.Png);
            Console.WriteLine("  " + outPath);
        }
        Console.WriteLine(themes.Count + " themes rendered");
        return 0;
    }
}
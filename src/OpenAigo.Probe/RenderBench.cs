using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using OpenAigo.Core;
using OpenAigo.Render;
using OpenAigo.Hardware;
using OpenAigo.Transport;


public static class Bench
{
    private static Bitmap Render(int cpu, int gpu, int mem, DateTime now)
    {
        Bitmap bmp = new Bitmap(1920, 462, PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

            DrawArc(g, 60, 90, 300, cpu, Color.FromArgb(25, 0, 255), Color.FromArgb(0, 136, 255));
            DrawArc(g, 1560, 90, 300, gpu, Color.FromArgb(25, 0, 255), Color.FromArgb(0, 136, 255));

            using (Font fPct = new Font("Alibaba PuHuiTi", 46, FontStyle.Bold, GraphicsUnit.Pixel))
            using (Font fName = new Font("Microsoft YaHei", 22, FontStyle.Bold, GraphicsUnit.Pixel))
            using (Font fSmall = new Font("Microsoft YaHei", 18, FontStyle.Regular, GraphicsUnit.Pixel))
            using (SolidBrush br = new SolidBrush(Color.FromArgb(0, 136, 255)))
            using (SolidBrush blk = new SolidBrush(Color.FromArgb(20, 20, 20)))
            {
                StringFormat sf = new StringFormat();
                sf.Alignment = StringAlignment.Center;
                g.DrawString(cpu + "%", fPct, br, new RectangleF(60, 190, 300, 60), sf);
                g.DrawString(gpu + "%", fPct, br, new RectangleF(1560, 190, 300, 60), sf);
                g.DrawString("AMD Ryzen 9 9950X3D", fName, br, new PointF(30, 400));
                g.DrawString("NVIDIA GeForce RTX 5070 Ti", fName, br, new PointF(1400, 400));
                g.DrawString(now.ToString("yyyy-MM-dd HH:mm:ss"), fSmall, blk, new PointF(820, 210));
                g.DrawString("MEM " + mem + "%", fSmall, blk, new PointF(880, 260));
            }
        }
        return bmp;
    }

    private static void DrawArc(Graphics g, float x, float y, float size, int pct, Color c1, Color c2)
    {
        using (Pen bg = new Pen(Color.FromArgb(45, 111, 255, 255), 22))
            g.DrawArc(bg, x, y, size, size, -90, 360);
        using (Pen fg = new Pen(new LinearGradientBrush(new Rectangle((int)x, (int)y, (int)size, (int)size), c1, c2, 45f), 22))
        {
            fg.StartCap = LineCap.Round;
            fg.EndCap = LineCap.Round;
            float sweep = 360f * Math.Max(0, Math.Min(100, pct)) / 100f;
            if (sweep > 0.5f) g.DrawArc(fg, x, y, size, size, -90, sweep);
        }
    }

    private static void Main()
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        Process p = Process.GetCurrentProcess();
        int rounds = 40;

        // 预热
        for (int i = 0; i < 5; i++)
        {
            using (Bitmap b = Render(10, 10, 10, DateTime.Now))
            using (MemoryStream ms = new MemoryStream())
                b.Save(ms, ImageFormat.Png);
        }

        long renderTicks = 0, encTicks = 0, totalBytes = 0;
        long cpu0 = p.TotalProcessorTime.Ticks;
        Stopwatch sw = new Stopwatch();
        for (int i = 0; i < rounds; i++)
        {
            sw.Restart();
            Bitmap b = Render(30 + i % 40, 20 + i % 30, 55 + i % 10, DateTime.Now);
            sw.Stop();
            renderTicks += sw.ElapsedTicks;

            sw.Restart();
            using (MemoryStream ms = new MemoryStream())
            {
                b.Save(ms, ImageFormat.Png);
                totalBytes += ms.Length;
            }
            sw.Stop();
            encTicks += sw.ElapsedTicks;
            b.Dispose();
        }
        long cpu1 = p.TotalProcessorTime.Ticks;

        double renderMs = renderTicks * 1000.0 / Stopwatch.Frequency / rounds;
        double encMs = encTicks * 1000.0 / Stopwatch.Frequency / rounds;
        double cpuMs = (cpu1 - cpu0) * 1000.0 / Stopwatch.Frequency / rounds;
        p.Refresh();

        Console.WriteLine("=== 每帧开销（" + rounds + " 帧平均）===");
        Console.WriteLine("  渲染(GDI+)      : {0:F2} ms", renderMs);
        Console.WriteLine("  PNG 编码        : {0:F2} ms", encMs);
        Console.WriteLine("  每帧合计        : {0:F2} ms", renderMs + encMs);
        Console.WriteLine("  进程 CPU 合计   : {0:F2} ms/帧", cpuMs);
        Console.WriteLine("=== 帧大小 ===");
        Console.WriteLine("  平均 PNG        : {0:F1} KB", totalBytes / 1024.0 / rounds);
        Console.WriteLine("  折合 1fps 带宽  : {0:F1} KB/s", totalBytes / 1024.0 / rounds);
        Console.WriteLine("=== 进程资源 ===");
        Console.WriteLine("  工作集          : {0:F1} MB", p.WorkingSet64 / 1024.0 / 1024.0);
        Console.WriteLine("  私有内存        : {0:F1} MB", p.PrivateMemorySize64 / 1024.0 / 1024.0);
        Console.WriteLine("  线程数          : {0}", p.Threads.Count);

        // 折算 1fps 常驻占用（单核百分比）
        double cpuPct1fps = (renderMs + encMs) / 1000.0 * 100.0;
        Console.WriteLine("=== 折算 ===");
        Console.WriteLine("  1 fps 推送时 CPU: {0:F2}% 单核", cpuPct1fps);
        Console.WriteLine("  静止时(0 帧)    : ~0%");
    }
}

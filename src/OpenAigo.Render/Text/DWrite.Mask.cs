// 字形栅格化：布局、光栅化与覆盖率位图。

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace OpenAigo.Render;

public static partial class DWrite
{
    public sealed class Mask
    {
        /// <summary>直通 alpha 的覆盖率：RGB 全白，alpha 即覆盖率。</summary>
        public Bitmap Bitmap;
        /// <summary>从笔位置到遮罩左上角的偏移。</summary>
        public int OffsetX;
        public int OffsetY;
        /// <summary>基线距遮罩顶边的高。</summary>
        public float Ascent;
    }

    /// <summary>用 DirectWrite 把 `text` 栅格化成 `size` 个设备像素高的覆盖率遮罩，可直接上色贴图。</summary>
    /// <param name="size">em 尺寸，单位是设备像素。</param>
    /// <param name="weight">CSS 字重，1..999。</param>
    /// <param name="renderingMode">一个 DWRITE_RENDERING_MODE 常量。</param>
    /// <param name="measuringMode">一个 DWRITE_MEASURING_MODE 常量。</param>
    /// <returns>覆盖率遮罩；用不了 DirectWrite 时返回 null。</returns>
    public static Mask RenderMask(string text, string family, float size, int weight,
                                    int renderingMode, int measuringMode)
    {
        if (string.IsNullOrEmpty(text) || float.IsNaN(size) || float.IsInfinity(size) || size <= 0f)
            return null;

        lock (Sync)
        {
            Face face = GetFaceLocked(family, weight);
            if (face == null) return null;

            if (face.Metrics.DesignUnitsPerEm == 0)
            {
                if (Debug) Console.Error.WriteLine("dwrite: DesignUnitsPerEm is zero for " + family);
                return null;
            }
            float scale = size / face.Metrics.DesignUnitsPerEm;

            List<uint> cps = new List<uint>(text.Length);
            for (int i = 0; i < text.Length; i++)
            {
                if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    cps.Add((uint)char.ConvertToUtf32(text[i], text[i + 1]));
                    i++;
                }
                else
                {
                    cps.Add(text[i]);
                }
            }
            int count = cps.Count;
            if (count == 0) return null;
            uint[] codePoints = cps.ToArray();
            ushort[] glyphs = new ushort[count];
            int hr = face.FontFace.GetGlyphIndices(codePoints, (uint)count, glyphs);
            if (hr < 0) { Fail("GetGlyphIndices", hr); return null; }

            GlyphMetrics[] gm = new GlyphMetrics[count];
            hr = face.FontFace.GetDesignGlyphMetrics(glyphs, (uint)count, gm, 0);
            if (hr < 0) { Fail("GetDesignGlyphMetrics", hr); return null; }

            float[] advances = new float[count];
            for (int i = 0; i < count; i++) advances[i] = gm[i].AdvanceWidth * scale;
            if (Debug)
                Console.Error.WriteLine("dwrite: em=" + face.Metrics.DesignUnitsPerEm
                    + " ascent=" + face.Metrics.Ascent + " scale=" + scale.ToString("0.###")
                    + " glyphs=" + string.Join(",", Array.ConvertAll(glyphs, delegate(ushort g) { return g.ToString(); }))
                    + " adv=" + string.Join(",", Array.ConvertAll(advances, delegate(float a) { return a.ToString("0.##"); })));
            GlyphOffset[] offsets = new GlyphOffset[count];

            GCHandle hGlyphs = GCHandle.Alloc(glyphs, GCHandleType.Pinned);
            GCHandle hAdvances = GCHandle.Alloc(advances, GCHandleType.Pinned);
            GCHandle hOffsets = GCHandle.Alloc(offsets, GCHandleType.Pinned);
            IntPtr analysisPtr = IntPtr.Zero;
            IDWriteGlyphRunAnalysis analysis = null;
            Mask result = null;
            try
            {
                GlyphRun run = new GlyphRun();
                run.FontFace = face.Pointer;
                run.FontEmSize = size;
                run.GlyphCount = (uint)count;
                run.GlyphIndices = hGlyphs.AddrOfPinnedObject();
                run.GlyphAdvances = hAdvances.AddrOfPinnedObject();
                run.GlyphOffsets = hOffsets.AddrOfPinnedObject();

                hr = _factory.CreateGlyphRunAnalysis(ref run, 1.0f, IntPtr.Zero, renderingMode,
                    measuringMode, 0f, 0f, out analysisPtr);
                GC.KeepAlive(face.FontFace);
                if (hr < 0 || analysisPtr == IntPtr.Zero)
                {
                    Fail("CreateGlyphRunAnalysis", hr);
                    return null;
                }

                analysis = (IDWriteGlyphRunAnalysis)Marshal.GetObjectForIUnknown(analysisPtr);

                // 灰度渲染给的是 8 位遮罩；ClearType 各模式只暴露三个子像素通道，所以两种都问一次再降维。
                Rect bounds;
                int textureType = TextureAliased1x1;
                hr = analysis.GetAlphaTextureBounds(TextureAliased1x1, out bounds);
                if (hr < 0 || bounds.Right - bounds.Left <= 0 || bounds.Bottom - bounds.Top <= 0)
                {
                    textureType = TextureClearType3x1;
                    hr = analysis.GetAlphaTextureBounds(TextureClearType3x1, out bounds);
                    if (hr < 0) { Fail("GetAlphaTextureBounds", hr); return null; }
                }
                int w = bounds.Right - bounds.Left;
                int h = bounds.Bottom - bounds.Top;
                if (w <= 0 || h <= 0) { Fail("empty bounds", 0); return null; }

                long byteLen = (long)w * h * (textureType == TextureClearType3x1 ? 3 : 1);
                if (byteLen <= 0 || byteLen > 64L * 1024 * 1024) { Fail("bounds too large", 0); return null; }

                byte[] alpha = new byte[byteLen];
                hr = analysis.CreateAlphaTexture(textureType, ref bounds, alpha, (uint)alpha.Length);
                if (hr < 0) { Fail("CreateAlphaTexture", hr); return null; }
                if (textureType == TextureClearType3x1) alpha = ToGrayscale(alpha, w * h);

                result = new Mask();
                result.Bitmap = ToBitmap(alpha, w, h);
                result.OffsetX = bounds.Left;
                result.OffsetY = bounds.Top;
                result.Ascent = face.Metrics.Ascent * scale;
            }
            finally
            {
                if (analysis != null) Marshal.ReleaseComObject(analysis);
                if (analysisPtr != IntPtr.Zero) Marshal.Release(analysisPtr);
                hGlyphs.Free();
                hAdvances.Free();
                hOffsets.Free();
            }
            return result;
        }
    }

    /// <summary>把三通道的 ClearType 覆盖率缓冲压成一个像素一个 alpha。</summary>
    /// <remarks>
    /// 每个子像素通道各带一份覆盖率，取平均就能还原参考实现里 canvas 在透明表面上画文字时的灰度覆盖率。
    /// </remarks>
    private static byte[] ToGrayscale(byte[] rgb, int pixels)
    {
        byte[] gray = new byte[pixels];
        for (int i = 0; i < pixels; i++)
        {
            int sum = rgb[i * 3] + rgb[i * 3 + 1] + rgb[i * 3 + 2];
            gray[i] = (byte)((sum + 1) / 3);
        }
        return gray;
    }

    /// <summary>把覆盖率缓冲变成一张白底位图，alpha 就是覆盖率。</summary>
    private static Bitmap ToBitmap(byte[] alpha, int w, int h)
    {
        Bitmap bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        try
        {
            BitmapData bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly,
                PixelFormat.Format32bppArgb);
            try
            {
                byte[] pixels = new byte[bd.Stride * h];
                for (int y = 0; y < h; y++)
                {
                    int row = y * bd.Stride;
                    int src = y * w;
                    for (int x = 0; x < w; x++)
                    {
                        int o = row + x * 4;
                        // 直通 alpha：RGB 保持白色，合成结果才是 颜色×覆盖率 而不是 颜色×覆盖率²
                        pixels[o + 0] = 255;
                        pixels[o + 1] = 255;
                        pixels[o + 2] = 255;
                        pixels[o + 3] = alpha[src + x];
                    }
                }
                Marshal.Copy(pixels, 0, bd.Scan0, pixels.Length);
            }
            finally
            {
                bmp.UnlockBits(bd);
            }
            return bmp;
        }
        catch
        {
            bmp.Dispose();
            throw;
        }
    }
}

// COM 互操作声明、字体度量与几何结构、工厂与适配器缓存。

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace OpenAigo.Render;

public static partial class DWrite
{
    private const uint FactoryShared = 0;

    // DWRITE_RENDERING_MODE
    public const int RenderingAliased = 1;
    public const int RenderingGdiClassic = 2;
    public const int RenderingGdiNatural = 3;
    public const int RenderingNatural = 4;
    public const int RenderingNaturalSymmetric = 5;

    // DWRITE_MEASURING_MODE
    public const int MeasuringNatural = 0;
    public const int MeasuringGdiClassic = 1;
    public const int MeasuringGdiNatural = 2;

    // DWRITE_TEXTURE_TYPE
    private const int TextureAliased1x1 = 0;
    private const int TextureClearType3x1 = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct GlyphOffset
    {
        public float AdvanceOffset;
        public float AscenderOffset;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GlyphRun
    {
        public IntPtr FontFace;
        public float FontEmSize;
        public uint GlyphCount;
        public IntPtr GlyphIndices;
        public IntPtr GlyphAdvances;
        public IntPtr GlyphOffsets;
        public int IsSideways;
        public uint BidiLevel;
    }

    // 这些字段由 DirectWrite 自己填，编译器看不出这一点，所以关掉“未赋值”告警。
#pragma warning disable 0649
    public struct FontMetrics
    {
        public ushort DesignUnitsPerEm;
        public ushort Ascent;
        public ushort Descent;
        public short LineGap;
        public ushort CapHeight;
        public ushort XHeight;
        public short UnderlinePosition;
        public ushort UnderlineThickness;
        public short StrikethroughPosition;
        public ushort StrikethroughThickness;
    }
#pragma warning restore 0649

    [StructLayout(LayoutKind.Sequential)]
    private struct GlyphMetrics
    {
        public int LeftSideBearing;
        public uint AdvanceWidth;
        public uint RightSideBearing;
        public uint TopSideBearing;
        public uint AdvanceHeight;
        public uint BottomSideBearing;
        public int VerticalOriginY;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    /// <summary>IDWriteFactory：二十一个方法，按 dwrite.h 的声明顺序排。</summary>
    /// <remarks>
    /// 对照 `%ProgramFiles(x86)%\Windows Kits\10\Include\10.0.26100.0\um\dwrite.h` 核过
    /// （`aigo-re verify dwrite` 会拿 SDK 头文件核对顺序）。写错一个顺序后面全部错位：少了三个
    /// rendering-params 方法、又多编出三个 font-loader 方法时，`GetGdiInterop` 实际派发进
    /// `CreateTextLayout`，返回 E_INVALIDARG。
    /// </remarks>
    [ComImport, Guid("b859ee5a-d838-4b5b-a2e8-1adc7d93db48"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDWriteFactory
    {
        [PreserveSig] int GetSystemFontCollection(out IntPtr collection, int checkForUpdates);
        [PreserveSig] int CreateCustomFontCollection(IntPtr loader, IntPtr key, uint keySize, out IntPtr collection);
        [PreserveSig] int RegisterFontCollectionLoader(IntPtr loader);
        [PreserveSig] int UnregisterFontCollectionLoader(IntPtr loader);
        [PreserveSig] int CreateFontFileReference([MarshalAs(UnmanagedType.LPWStr)] string path,
            IntPtr lastWriteTime, out IntPtr fontFile);
        [PreserveSig] int CreateCustomFontFileReference(IntPtr key, uint keySize, IntPtr loader,
            out IntPtr fontFile);
        [PreserveSig] int CreateFontFace(int faceType, uint fileCount, IntPtr fontFiles,
            uint faceIndex, int simulations, out IntPtr fontFace);
        [PreserveSig] int CreateRenderingParams(out IntPtr renderingParams);
        [PreserveSig] int CreateMonitorRenderingParams(IntPtr monitor, out IntPtr renderingParams);
        [PreserveSig] int CreateCustomRenderingParams(float gamma, float enhancedContrast,
            float clearTypeLevel, int pixelGeometry, int renderingMode, out IntPtr renderingParams);
        [PreserveSig] int RegisterFontFileLoader(IntPtr loader);
        [PreserveSig] int UnregisterFontFileLoader(IntPtr loader);
        [PreserveSig] int CreateTextFormat([MarshalAs(UnmanagedType.LPWStr)] string family,
            IntPtr collection, int weight, int style, int stretch, float size,
            [MarshalAs(UnmanagedType.LPWStr)] string locale, out IntPtr format);
        [PreserveSig] int CreateTypography(out IntPtr typography);
        [PreserveSig] int GetGdiInterop(out IntPtr gdiInterop);
        [PreserveSig] int CreateTextLayout(IntPtr text, uint length, IntPtr format,
            float maxWidth, float maxHeight, out IntPtr layout);
        [PreserveSig] int CreateGdiCompatibleTextLayout(IntPtr text, uint length, IntPtr format,
            float maxWidth, float maxHeight, float pixelsPerDip, IntPtr transform,
            int useGdiNatural, out IntPtr layout);
        [PreserveSig] int CreateEllipsisTrimmingSign(IntPtr format, out IntPtr trimmingSign);
        [PreserveSig] int CreateTextAnalyzer(out IntPtr analyzer);
        [PreserveSig] int CreateNumberSubstitution(int method,
            [MarshalAs(UnmanagedType.LPWStr)] string locale, int ignoreUserOverride,
            out IntPtr substitution);
        [PreserveSig] int CreateGlyphRunAnalysis(ref GlyphRun glyphRun, float pixelsPerDip,
            IntPtr transform, int renderingMode, int measuringMode, float baselineX, float baselineY,
            out IntPtr analysis);
    }

    [ComImport, Guid("a84cee02-3eea-4eee-a827-87c1a02a0fcc"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDWriteFontCollection
    {
        [PreserveSig] int GetFontFamilyCount();
        [PreserveSig] int GetFontFamily(uint index, out IntPtr family);
        [PreserveSig] int FindFamilyName([MarshalAs(UnmanagedType.LPWStr)] string name,
            out uint index, out int exists);
        [PreserveSig] int GetFontFromFontFace(IntPtr fontFace, out IntPtr font);
    }

    [ComImport, Guid("da20d8ef-812a-4c43-9802-62ec4abd7add"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDWriteFontFamily
    {
        [PreserveSig] int GetFontCollection(out IntPtr collection);
        [PreserveSig] int GetFontCount();
        [PreserveSig] int GetFont(uint index, out IntPtr font);
        [PreserveSig] int GetFamilyNames(out IntPtr names);
        [PreserveSig] int GetFirstMatchingFont(int weight, int stretch, int style, out IntPtr font);
        [PreserveSig] int GetMatchingFonts(int weight, int stretch, int style, out IntPtr fonts);
    }

    [ComImport, Guid("acd16696-8c14-4f5d-877e-fe3fc1d32737"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDWriteFont
    {
        [PreserveSig] int GetFontFamily(out IntPtr family);
        [PreserveSig] int GetWeight();
        [PreserveSig] int GetStretch();
        [PreserveSig] int GetStyle();
        [PreserveSig] int IsSymbolFont();
        [PreserveSig] int GetFaceNames(out IntPtr names);
        [PreserveSig] int GetInformationalStrings(int stringId, out IntPtr strings, out int exists);
        [PreserveSig] int GetSimulations();
        [PreserveSig] int GetMetrics(out FontMetrics metrics);
        [PreserveSig] int HasCharacter(uint codePoint, out int exists);
        [PreserveSig] int CreateFontFace(out IntPtr fontFace);
    }

    [ComImport, Guid("5f49804d-7024-4d43-bfa9-d25984f53849"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDWriteFontFace
    {
        [PreserveSig] int GetType();
        [PreserveSig] int GetFiles(out uint count, out IntPtr files);
        [PreserveSig] int GetIndex();
        [PreserveSig] int GetSimulations();
        [PreserveSig] int IsSymbolFont();
        [PreserveSig] int GetMetrics(out FontMetrics metrics);
        [PreserveSig] int GetGlyphCount();
        [PreserveSig] int GetDesignGlyphMetrics(
            [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] ushort[] glyphIndices,
            uint glyphCount,
            [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] GlyphMetrics[] glyphMetrics,
            int isSideways);
        [PreserveSig] int GetGlyphIndices(
            [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] uint[] codePoints,
            uint count,
            [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] ushort[] glyphIndices);
    }

    [ComImport, Guid("7d97dbf7-e085-42d4-81e3-6a883bded118"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDWriteGlyphRunAnalysis
    {
        [PreserveSig] int GetAlphaTextureBounds(int textureType, out Rect bounds);
        [PreserveSig] int CreateAlphaTexture(int textureType, ref Rect bounds,
            [MarshalAs(UnmanagedType.LPArray)] byte[] alphaValues, uint bufferSize);
        [PreserveSig] int GetAlphaBlendParams(IntPtr renderingParams, out float blendGamma,
            out float blendEnhancedContrast, out float blendClearTypeLevel);
    }

    [DllImport("dwrite.dll", ExactSpelling = true)]
    private static extern int DWriteCreateFactory(uint factoryType, ref Guid iid, out IntPtr factory);

    private sealed class Face
    {
        public IDWriteFontFace FontFace;
        public IntPtr Pointer;
        public FontMetrics Metrics;
    }

    /// <summary>置真则把失败原因打到 stderr。</summary>
    public static bool Debug;

    private static void Fail(string stage, int hr)
    {
        if (Debug) Console.Error.WriteLine("dwrite: " + stage + " hr=0x" + hr.ToString("X8"));
    }

    private static readonly object Sync = new object();
    private static bool _tried;
    private static IDWriteFactory _factory;
    private static IDWriteFontCollection _collection;
    private static readonly Dictionary<string, Face> Faces = new Dictionary<string, Face>();

    public static bool EnsureInit()
    {
        lock (Sync)
        {
            if (_tried) return _collection != null;
            _tried = true;
            IntPtr factoryPtr = IntPtr.Zero;
            IntPtr collectionPtr = IntPtr.Zero;
            try
            {
                Guid iid = new Guid("b859ee5a-d838-4b5b-a2e8-1adc7d93db48");
                int hr = DWriteCreateFactory(FactoryShared, ref iid, out factoryPtr);
                if (hr < 0 || factoryPtr == IntPtr.Zero) { Fail("DWriteCreateFactory", hr); return false; }
                _factory = (IDWriteFactory)Marshal.GetObjectForIUnknown(factoryPtr);
                hr = _factory.GetSystemFontCollection(out collectionPtr, 0);
                if (hr < 0 || collectionPtr == IntPtr.Zero) { Fail("GetSystemFontCollection", hr); return false; }
                _collection = (IDWriteFontCollection)Marshal.GetObjectForIUnknown(collectionPtr);
                return true;
            }
            catch (Exception e)
            {
                Fail("init threw " + e.GetType().Name + ": " + e.Message, 0);
                _factory = null;
                _collection = null;
                return false;
            }
            finally
            {
                if (collectionPtr != IntPtr.Zero) Marshal.Release(collectionPtr);
                if (factoryPtr != IntPtr.Zero) Marshal.Release(factoryPtr);
            }
        }
    }

    /// <summary>逐个调用只回传指针的方法，用来核对 vtable 顺序。</summary>
    public static void Probe()
    {
        if (!EnsureInit()) { Console.Error.WriteLine("dwrite: init failed"); return; }
        lock (Sync)
        {
            IntPtr p;
            int hr = _factory.CreateTypography(out p);
            Console.Error.WriteLine("dwrite: CreateTypography      hr=0x" + hr.ToString("X8") + " ptr=" + p);
            if (p != IntPtr.Zero) Marshal.Release(p);
            hr = _factory.GetGdiInterop(out p);
            Console.Error.WriteLine("dwrite: GetGdiInterop         hr=0x" + hr.ToString("X8") + " ptr=" + p);
            if (p != IntPtr.Zero) Marshal.Release(p);
            IntPtr fmt;
            hr = _factory.CreateTextFormat("Segoe UI", IntPtr.Zero, 400, 0, 5, 20f, "en-us", out fmt);
            Console.Error.WriteLine("dwrite: CreateTextFormat      hr=0x" + hr.ToString("X8") + " ptr=" + fmt);
            if (fmt != IntPtr.Zero) Marshal.Release(fmt);
        }
    }

    /// <summary>在 <see cref="Sync"/> 内查找并缓存字体面。</summary>
    private static Face GetFaceLocked(string family, int weight)
    {
        string key = family + "|" + weight;
        Face cached;
        if (Faces.TryGetValue(key, out cached)) return cached;
        if (!EnsureInit()) return null;

        Face face = null;
        IntPtr familyPtr = IntPtr.Zero;
        IntPtr fontPtr = IntPtr.Zero;
        IntPtr facePtr = IntPtr.Zero;
        try
        {
            uint index;
            int exists;
            int hr = _collection.FindFamilyName(family, out index, out exists);
            if (hr < 0) Fail("FindFamilyName(" + family + ")", hr);
            else if (exists == 0) Fail("family not installed: " + family, 0);
            else
            {
                hr = _collection.GetFontFamily(index, out familyPtr);
                if (hr < 0 || familyPtr == IntPtr.Zero) Fail("GetFontFamily", hr);
                else
                {
                    IDWriteFontFamily fam = (IDWriteFontFamily)Marshal.GetObjectForIUnknown(familyPtr);
                    hr = fam.GetFirstMatchingFont(weight, 5, 0, out fontPtr);
                    if (hr < 0 || fontPtr == IntPtr.Zero) Fail("GetFirstMatchingFont", hr);
                    else
                    {
                        IDWriteFont font = (IDWriteFont)Marshal.GetObjectForIUnknown(fontPtr);
                        hr = font.CreateFontFace(out facePtr);
                        if (hr < 0 || facePtr == IntPtr.Zero) Fail("CreateFontFace", hr);
                        else
                        {
                            face = new Face();
                            face.FontFace = (IDWriteFontFace)Marshal.GetObjectForIUnknown(facePtr);
                            face.Pointer = facePtr;
                            face.FontFace.GetMetrics(out face.Metrics);
                        }
                    }
                }
            }
        }
        catch (Exception e)
        {
            Fail("GetFace threw " + e.GetType().Name + ": " + e.Message, 0);
            face = null;
        }
        finally
        {
            // GetObjectForIUnknown 已为 RCW AddRef，释放原始出参引用，避免 COM 引用计数永不归零。
            if (facePtr != IntPtr.Zero) Marshal.Release(facePtr);
            if (fontPtr != IntPtr.Zero) Marshal.Release(fontPtr);
            if (familyPtr != IntPtr.Zero) Marshal.Release(familyPtr);
        }
        Faces[key] = face;
        return face;
    }
}

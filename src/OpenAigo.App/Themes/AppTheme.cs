// AppTheme —— 应用界面主题管理器（官方紫色 / 蓝白色）。
//
// 通过切换 Application.Current.Resources.MergedDictionaries 末尾的语义色板字典，
// 让所有使用 DynamicResource 的页面、控件与弹层即时无重启换肤；
// 同时提供单色 PNG 图标按主题重着色与带缓存的画刷查询接口。

using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OpenAigo.App
{
    public static class AppTheme
    {
        public const string Purple = "purple";
        public const string BlueWhite = "blue-white";

        private static string _current = BlueWhite;
        private static ResourceDictionary _activeDictionary;
        private static readonly Dictionary<string, BitmapSource> _tintedCache =
            new Dictionary<string, BitmapSource>(StringComparer.Ordinal);

        /// <summary>主题切换后触发，供代码后置图标或画刷同步刷新。</summary>
        public static event Action Changed;

        /// <summary>当前生效的主题标识（"purple" 或 "blue-white"）。</summary>
        public static string Current
        {
            get { return _current; }
        }

        /// <summary>当前是否处于蓝白色浅色主题。</summary>
        public static bool IsBlueWhite
        {
            get { return string.Equals(_current, BlueWhite, StringComparison.Ordinal); }
        }

        /// <summary>将任意配置值归一为合法主题标识，未知或空值回落至默认蓝白色。</summary>
        public static string Normalize(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return BlueWhite;
            string s = raw.Trim().ToLowerInvariant();
            if (s == Purple || s == "dark")
                return Purple;
            if (s == BlueWhite || s == "bluewhite" || s == "blue" || s == "light")
                return BlueWhite;
            return BlueWhite;
        }

        /// <summary>即时应用指定主题并广播 Changed 事件。</summary>
        public static void Apply(string themeName)
        {
            string normalized = Normalize(themeName);
            _current = normalized;

            Application app = Application.Current;
            if (app != null)
            {
                string uri = normalized == BlueWhite
                    ? "/openAigo;component/Themes/ThemeBlueWhite.xaml"
                    : "/openAigo;component/Themes/ThemePurple.xaml";
                ResourceDictionary next = new ResourceDictionary
                {
                    Source = new Uri(uri, UriKind.Relative)
                };
                if (_activeDictionary != null)
                    app.Resources.MergedDictionaries.Remove(_activeDictionary);
                app.Resources.MergedDictionaries.Add(next);
                _activeDictionary = next;
            }

            Action handler = Changed;
            if (handler != null) handler();
        }

        /// <summary>从当前应用资源读取主题画刷（找不到时使用回退画刷）。</summary>
        public static Brush Brush(string key, Brush fallback = null)
        {
            Application app = Application.Current;
            if (app != null)
            {
                Brush found = app.TryFindResource(key) as Brush;
                if (found != null) return found;
            }
            return fallback ?? Brushes.White;
        }

        /// <summary>
        /// 按当前主题返回合适的图标位图：
        /// 官方紫色主题原样返回嵌入素材；蓝白色主题下将单色紫/粉图标重着色为蓝白语义色（保留原始 Alpha 通道）。
        /// </summary>
        public static ImageSource Icon(string fileName, bool active = false)
        {
            if (!IsBlueWhite) return Ui.Image(fileName);
            if (string.IsNullOrEmpty(fileName)) return null;

            Color tint;
            if (fileName.StartsWith("nav-", StringComparison.OrdinalIgnoreCase))
                tint = active ? Colors.White : Color.FromRgb(0x25, 0x63, 0xEB);
            else if (fileName.StartsWith("chrome-", StringComparison.OrdinalIgnoreCase))
                tint = Color.FromRgb(0x33, 0x41, 0x55);
            else if (fileName.StartsWith("align-", StringComparison.OrdinalIgnoreCase))
                tint = Color.FromRgb(0x25, 0x63, 0xEB);
            else if (string.Equals(fileName, "bg-dashboard.png", StringComparison.OrdinalIgnoreCase))
                tint = Color.FromRgb(0x38, 0xBD, 0xF8);
            else
                return Ui.Image(fileName);

            string cacheKey = fileName + "|" + tint.R + "," + tint.G + "," + tint.B;
            BitmapSource cached;
            if (_tintedCache.TryGetValue(cacheKey, out cached)) return cached;

            BitmapSource tinted = TintAlpha(Ui.Image(fileName), tint);
            _tintedCache[cacheKey] = tinted;
            return tinted;
        }

        private static BitmapSource TintAlpha(BitmapSource source, Color tint)
        {
            FormatConvertedBitmap bgra = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            int w = bgra.PixelWidth;
            int h = bgra.PixelHeight;
            int stride = w * 4;
            byte[] pixels = new byte[stride * h];
            bgra.CopyPixels(pixels, stride, 0);
            for (int i = 0; i < pixels.Length; i += 4)
            {
                byte a = pixels[i + 3];
                if (a == 0) continue;
                pixels[i] = tint.B;
                pixels[i + 1] = tint.G;
                pixels[i + 2] = tint.R;
            }
            WriteableBitmap wb = new WriteableBitmap(w, h, source.DpiX, source.DpiY, PixelFormats.Bgra32, null);
            wb.WritePixels(new Int32Rect(0, 0, w, h), pixels, stride, 0);
            wb.Freeze();
            return wb;
        }
    }
}

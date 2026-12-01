// 每一层共用的 JSON 解析、序列化与取值器（底层基于 System.Text.Json）。

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace OpenAigo.Core;

public static class Json
{
    private const int MaxDepth = 64;

    private static readonly JsonDocumentOptions ParseOptions = new JsonDocumentOptions
    {
        MaxDepth = MaxDepth
    };

    /// <summary>解析 JSON 文本为 Dictionary / List / string / double / bool / null 树；格式非法抛 FormatException。</summary>
    public static object Parse(string text)
    {
        if (text == null) throw new FormatException("json: null input");
        try
        {
            using (JsonDocument doc = JsonDocument.Parse(text, ParseOptions))
                return ConvertElement(doc.RootElement);
        }
        catch (JsonException e)
        {
            throw new FormatException(e.Message, e);
        }
        catch (ArgumentException e)
        {
            throw new FormatException(e.Message, e);
        }
    }

    private static object ConvertElement(JsonElement el)
    {
        switch (el.ValueKind)
        {
            case JsonValueKind.Object:
            {
                Dictionary<string, object> d = new Dictionary<string, object>();
                foreach (JsonProperty prop in el.EnumerateObject())
                    d[prop.Name] = ConvertElement(prop.Value);
                return d;
            }
            case JsonValueKind.Array:
            {
                List<object> a = new List<object>();
                foreach (JsonElement item in el.EnumerateArray())
                    a.Add(ConvertElement(item));
                return a;
            }
            case JsonValueKind.String:
                return el.GetString();
            case JsonValueKind.Number:
            {
                double v = el.GetDouble();
                if (double.IsNaN(v) || double.IsInfinity(v))
                    throw new FormatException("invalid non-finite number");
                return v;
            }
            case JsonValueKind.True:
                return true;
            case JsonValueKind.False:
                return false;
            case JsonValueKind.Null:
            default:
                return null;
        }
    }

    /// <summary>
    /// 序列化对象树为 UTF-8 JSON 字符串；保留中文与路径可读，遇到 NaN/Infinity 记警告并回退为 0。
    /// </summary>
    public static string Write(object value, bool indented = true)
    {
        JsonWriterOptions opts = new JsonWriterOptions
        {
            Indented = indented,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };
        using (MemoryStream ms = new MemoryStream())
        {
            using (Utf8JsonWriter w = new Utf8JsonWriter(ms, opts))
            {
                WriteValue(w, value);
            }
            string text = Encoding.UTF8.GetString(ms.ToArray());
            return indented ? text + "\n" : text;
        }
    }

    /// <summary>创建统一配置的 Utf8JsonWriter（保留中文可读、避免手拼字符串漏转义）。</summary>
    public static Utf8JsonWriter CreateWriter(Stream stream, bool indented = false)
    {
        return new Utf8JsonWriter(stream, new JsonWriterOptions
        {
            Indented = indented,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
    }

    private static void WriteValue(Utf8JsonWriter w, object v)
    {
        if (v == null) { w.WriteNullValue(); return; }
        Dictionary<string, object> d = v as Dictionary<string, object>;
        if (d != null)
        {
            w.WriteStartObject();
            foreach (KeyValuePair<string, object> kv in d)
            {
                w.WritePropertyName(kv.Key);
                WriteValue(w, kv.Value);
            }
            w.WriteEndObject();
            return;
        }
        List<object> a = v as List<object>;
        if (a != null)
        {
            w.WriteStartArray();
            for (int i = 0; i < a.Count; i++) WriteValue(w, a[i]);
            w.WriteEndArray();
            return;
        }
        if (v is bool) { w.WriteBooleanValue((bool)v); return; }
        if (v is string) { w.WriteStringValue((string)v); return; }

        double n = Convert.ToDouble(v, CultureInfo.InvariantCulture);
        if (double.IsNaN(n) || double.IsInfinity(n))
        {
            J.EmitWarn("序列化遇到非有限数值（" + n + "），已回退为 0");
            w.WriteNumberValue(0);
            return;
        }
        if (n == Math.Floor(n) && Math.Abs(n) < 1e15)
            w.WriteNumberValue((long)n);
        else
            w.WriteNumberValue(n);
    }
}

public static class J
{
    /// <summary>解析容错回退到默认值时的警告输出钩子；宿主应用可改接到结构化日志。</summary>
    public static Action<string> Warn = delegate(string msg) { Console.Error.WriteLine("[warn] " + msg); };

    public static void EmitWarn(string msg)
    {
        Action<string> h = Warn;
        if (h != null)
        {
            try { h(msg); } catch (Exception) { }
        }
    }

    public static Dictionary<string, object> Obj(object o) { return o as Dictionary<string, object>; }
    public static List<object> Arr(object o) { return o as List<object>; }

    public static Dictionary<string, object> Get(Dictionary<string, object> d, string k)
    {
        object v;
        return d != null && d.TryGetValue(k, out v) ? v as Dictionary<string, object> : null;
    }

    public static List<object> GetArr(Dictionary<string, object> d, string k)
    {
        object v;
        return d != null && d.TryGetValue(k, out v) ? v as List<object> : null;
    }

    public static string Str(Dictionary<string, object> d, string k, string def = "")
    {
        object v;
        if (d == null || !d.TryGetValue(k, out v) || v == null) return def;
        return v as string ?? Convert.ToString(v, CultureInfo.InvariantCulture);
    }

    public static double Num(Dictionary<string, object> d, string k, double def = 0)
    {
        object v;
        if (d == null || !d.TryGetValue(k, out v) || v == null) return def;
        if (v is double)
        {
            double dv = (double)v;
            return (double.IsNaN(dv) || double.IsInfinity(dv)) ? def : dv;
        }
        if (v is int) return (int)v;
        if (v is long) return (long)v;
        if (v is float)
        {
            float fv = (float)v;
            return (float.IsNaN(fv) || float.IsInfinity(fv)) ? def : fv;
        }
        // electron-store 会把某些数值字段存成字符串（"width": "1920"）；拒绝 "NaN"/"Infinity" 穿透。
        string s = v as string;
        double parsed;
        if (s != null && double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out parsed)
            && !double.IsNaN(parsed) && !double.IsInfinity(parsed))
            return parsed;
        return def;
    }

    public static float F(Dictionary<string, object> d, string k, float def = 0)
    {
        float f = (float)Num(d, k, def);
        return (float.IsNaN(f) || float.IsInfinity(f)) ? def : f;
    }

    public static bool Bool(Dictionary<string, object> d, string k, bool def = false)
    {
        object v;
        if (d == null || !d.TryGetValue(k, out v) || v == null) return def;
        return v is bool ? (bool)v : def;
    }

    /// <summary>解析 "rgba(r, g, b, a)"、"#rgb"、"#rrggbb" 或 "#rrggbbaa"；非法输入记录警告并回退默认值。</summary>
    public static Color Color(string s, Color def)
    {
        if (string.IsNullOrEmpty(s)) return def;
        s = s.Trim();
        if (s.Length == 0) return def;
        if (s.StartsWith("#", StringComparison.Ordinal))
        {
            string h = s.Substring(1);
            if (h.Length == 3 || h.Length == 4)
            {
                // CSS 简写：每个半字节翻一倍，所以 #ccc 就是 #cccccc。
                StringBuilder wide = new StringBuilder(h.Length * 2);
                foreach (char c in h) wide.Append(c).Append(c);
                h = wide.ToString();
            }
            int r, g, b, a = 255;
            if (h.Length == 6
                && TryHexByte(h, 0, out r) && TryHexByte(h, 2, out g) && TryHexByte(h, 4, out b))
                return System.Drawing.Color.FromArgb(255, r, g, b);
            if (h.Length == 8
                && TryHexByte(h, 0, out r) && TryHexByte(h, 2, out g)
                && TryHexByte(h, 4, out b) && TryHexByte(h, 6, out a))
                return System.Drawing.Color.FromArgb(a, r, g, b);
            EmitWarn("颜色解析失败（已回退默认值）: " + s);
            return def;
        }

        int lp = s.IndexOf('(');
        int rp = s.LastIndexOf(')');
        if (lp < 0 || rp <= lp)
        {
            EmitWarn("颜色格式不完整（已回退默认值）: " + s);
            return def;
        }
        string[] parts = s.Substring(lp + 1, rp - lp - 1).Split(',');
        if (parts.Length < 3)
        {
            EmitWarn("颜色通道不足（已回退默认值）: " + s);
            return def;
        }
        double rd, gd, bd, ad = 1.0;
        if (!double.TryParse(parts[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out rd)
            || !double.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out gd)
            || !double.TryParse(parts[2].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out bd)
            || (parts.Length > 3 && !double.TryParse(parts[3].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out ad))
            || double.IsNaN(rd) || double.IsInfinity(rd)
            || double.IsNaN(gd) || double.IsInfinity(gd)
            || double.IsNaN(bd) || double.IsInfinity(bd)
            || double.IsNaN(ad) || double.IsInfinity(ad))
        {
            EmitWarn("颜色数值非法（已回退默认值）: " + s);
            return def;
        }
        if (rd < 0 || rd > 255 || gd < 0 || gd > 255 || bd < 0 || bd > 255 || ad < 0 || ad > 1)
            EmitWarn("颜色通道越界（已钳制到合法范围）: " + s);
        int cr = ClampByte(rd);
        int cg = ClampByte(gd);
        int cb = ClampByte(bd);
        int ca = ClampByte(Math.Round(ad * 255.0));
        return System.Drawing.Color.FromArgb(ca, cr, cg, cb);
    }

    private static bool TryHexByte(string hex, int offset, out int value)
    {
        return int.TryParse(hex.Substring(offset, 2), NumberStyles.HexNumber,
            CultureInfo.InvariantCulture, out value);
    }

    private static int ClampByte(double v)
    {
        if (v < 0) return 0;
        if (v > 255) return 255;
        return (int)v;
    }
}

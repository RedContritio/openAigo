// 5A 帧的构造与解析、分块布局、传输结果。

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using OpenAigo.Hardware;
using OpenAigo.Render;
using OpenAigo.Core;
using System.Threading;

namespace OpenAigo.Transport
{
    public static class Proto
    {
        public const int ReportSize = 1025;
        public const int DataPerBlock = 1000;
        public const int BlockHeader = 25;

        /// <summary>块有效长度加上它，就是帧里第 2~3 字节的大端长度字段。</summary>
        public const int PayloadBias = 21;

        /// <summary>
        /// 给请求负载套上帧头帧尾：5A | lenHi | lenLo | escape(payload + checksum) | 5A。
        /// 载荷与校验字节中的 0x5A / 0x5B 按协议转义为 5B 01 / 5B 02（与 Unescape 对称）。
        /// </summary>
        public static byte[] BuildFrame(byte[] payload)
        {
            if (payload == null) payload = Array.Empty<byte>();
            int total = payload.Length + 5;
            int sum = 0;
            foreach (byte b in payload) sum += b;
            byte lenHi = (byte)((total >> 8) & 0xFF);
            byte lenLo = (byte)(total & 0xFF);
            byte checksum = (byte)((sum + lenHi + lenLo) & 0xFF);

            List<byte> frame = new List<byte>(total + 8);
            frame.Add(0x5A);
            frame.Add(lenHi);
            frame.Add(lenLo);
            for (int i = 0; i < payload.Length; i++)
                AppendEscaped(frame, payload[i]);
            AppendEscaped(frame, checksum);
            frame.Add(0x5A);
            return frame.ToArray();
        }

        private static void AppendEscaped(List<byte> dst, byte b)
        {
            if (b == 0x5A || b == 0x5B)
            {
                dst.Add(0x5B);
                dst.Add((byte)(b - 0x59));
            }
            else
            {
                dst.Add(b);
            }
        }

        /// <summary>拼成一包 1025 字节的 HID 报告：首位报告 ID，随后是帧，其余补零；超 1024B 帧显式拒绝。</summary>
        public static byte[] ToReport(byte[] frame)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            if (frame.Length > ReportSize - 1)
                throw new ArgumentException(
                    "DataFrameTLV buffer len (" + frame.Length + ") is greater than " + (ReportSize - 1), nameof(frame));
            byte[] r = new byte[ReportSize];
            r[0] = 0x00;
            Array.Copy(frame, 0, r, 1, frame.Length);
            return r;
        }

        public static byte[] BuildPost(string cmd, string json, long seq)
        {
            return BuildRequest("POST", cmd, json, seq);
        }

        /// <summary>
        /// 官方心跳用 `STATE all {"heartbeat":1}`（protocol.md §6）：方法行换成 STATE，
        /// 其余头部与 POST 完全相同。
        /// </summary>
        public static byte[] BuildState(string cmd, string json, long seq)
        {
            return BuildRequest("STATE", cmd, json, seq);
        }

        public static byte[] BuildRequest(string method, string cmd, string json, long seq)
        {
            byte[] body = json == null ? new byte[0] : Encoding.UTF8.GetBytes(json);
            // 无 body 的请求只有 SeqNumber 和 Date：官方写的是
            // `POST conn 1\r\nSeqNumber=0\r\nDate=<ms>\r\n\r\n`（48 字节），
            // 完全不带 ContentType/ContentLength。
            string hdr = method + " " + cmd + " 1\r\n"
                       + "SeqNumber=" + seq + "\r\n"
                       + "Date=" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + "\r\n"
                       + (body.Length == 0 ? "" : "ContentType=json\r\nContentLength=" + body.Length + "\r\n")
                       + "\r\n";
            byte[] hb = Encoding.ASCII.GetBytes(hdr);
            byte[] p = new byte[hb.Length + body.Length];
            Array.Copy(hb, p, hb.Length);
            Array.Copy(body, 0, p, hb.Length, body.Length);
            return p;
        }

        /// <summary>
        /// 还原应答转义：负载里的 0x5A 和 0x5B 会变成两字节 `5B (值 - 0x59)`，
        /// 即 `5A -> 5B 01`、`5B -> 5B 02`（protocol.md §2b）。不做这一步 body 会变短，
        /// 序列号里每个 `Z` 都会变成 `[`。
        /// </summary>
        public static byte[] Unescape(byte[] raw, int start, int count)
        {
            if (raw == null || start < 0 || count <= 0 || start >= raw.Length)
                return Array.Empty<byte>();
            int limit = Math.Min(raw.Length, start + count);
            List<byte> outBytes = new List<byte>(limit - start);
            for (int i = start; i < limit; i++)
            {
                byte b = raw[i];
                if (b == 0x5B && i + 1 < limit)
                {
                    outBytes.Add((byte)(raw[i + 1] + 0x59));
                    i++;
                }
                else outBytes.Add(b);
            }
            return outBytes.ToArray();
        }

        public static byte[] ReplyPayloadBytes(byte[] report, int len)
        {
            if (report == null || len <= 0) return new byte[0];
            if (len > report.Length) len = report.Length;
            int magicAt = report[0] == 0x5A ? 0 : (len > 1 && report[1] == 0x5A ? 1 : -1);
            if (magicAt < 0) return new byte[0];
            int start = magicAt + 3;
            if (len <= start) return new byte[0];
            int end = len;
            while (end > start && report[end - 1] == 0) end--;      // 尾部补零
            if (end > start && report[end - 1] == 0x5A) end--;      // 帧尾 5A
            if (end <= start) return new byte[0];
            // 校验字节本身也可能被转义成两字节（5B 01 / 5B 02），必须先反转义再剥掉末尾 1 字节校验和。
            byte[] unescaped = Unescape(report, start, end - start);
            if (unescaped.Length <= 1) return new byte[0];
            byte[] payload = new byte[unescaped.Length - 1];
            Array.Copy(unescaped, 0, payload, 0, payload.Length);
            return payload;
        }

        public static string ReplyPayload(byte[] report, int len)
        {
            byte[] payload = ReplyPayloadBytes(report, len);
            return payload.Length == 0 ? "" : Encoding.UTF8.GetString(payload);
        }

        public static string ReplyBody(byte[] report, int len)
        {
            byte[] payload = ReplyPayloadBytes(report, len);
            if (payload.Length == 0) return "";
            int sep = FindHeaderEnd(payload);
            if (sep < 0) return "";
            string head = Encoding.ASCII.GetString(payload, 0, sep);
            int bodyStart = sep + 4;
            int bodyBytes = payload.Length - bodyStart;
            int cl = head.IndexOf("ContentLength=", StringComparison.Ordinal);
            if (cl >= 0)
            {
                int e = head.IndexOf("\r\n", cl, StringComparison.Ordinal);
                string n = e < 0 ? head.Substring(cl + 14) : head.Substring(cl + 14, e - cl - 14);
                int count;
                // ContentLength 单位是 UTF-8 字节数，按字节切片避免非 ASCII 字符偏移错位。
                if (int.TryParse(n.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out count)
                    && count >= 0 && count <= bodyBytes)
                {
                    bodyBytes = count;
                }
            }
            return bodyBytes <= 0 ? "" : Encoding.UTF8.GetString(payload, bodyStart, bodyBytes);
        }

        private static int FindHeaderEnd(ReadOnlySpan<byte> bytes)
        {
            for (int i = 0; i <= bytes.Length - 4; i++)
            {
                if (bytes[i] == 0x0D && bytes[i + 1] == 0x0A
                    && bytes[i + 2] == 0x0D && bytes[i + 3] == 0x0A)
                    return i;
            }
            return -1;
        }

        public static string ReplyStatus(byte[] report, int len)
        {
            if (report == null || len <= 0) return "";
            if (len > report.Length) len = report.Length;
            int magicAt = report[0] == 0x5A ? 0 : (len > 1 && report[1] == 0x5A ? 1 : -1);
            if (magicAt < 0) return "";
            int start = magicAt + 3;
            if (len <= start) return "";
            int count = Math.Min(len - start, 60);
            string text = Encoding.UTF8.GetString(Unescape(report, start, count));
            int e = text.IndexOf("\r\n", StringComparison.Ordinal);
            return e > 0 ? text.Substring(0, e) : text;
        }

        internal readonly record struct Reply(long Ack, string Status, int Code, string Body);

        internal static bool TryParseReply(byte[] report, int length, out Reply reply)
        {
            reply = default;
            if (report == null) return false;
            length = Math.Min(length, report.Length);
            if (length < 5) return false;
            int start = report[0] == 0x5A ? 0 : 1;
            if (report[start] != 0x5A) return false;
            int hi = report[start + 1], lo = report[start + 2];
            int size = (hi << 8) + lo - 5;
            if (size < 0 || size > length - start - 5) return false;
            var content = new byte[size + 1];
            int offset = start + 3;
            int sum = hi + lo;
            for (int i = 0; i < content.Length; i++)
            {
                if (offset >= length) return false;
                byte value = report[offset++];
                if (value == 0x5A) return false;
                if (value == 0x5B)
                {
                    if (offset >= length || report[offset] is not (1 or 2)) return false;
                    value = (byte)(0x59 + report[offset++]);
                }
                content[i] = value;
                if (i < size) sum += value;
            }
            if (offset >= length || report[offset] != 0x5A || (byte)sum != content[size]) return false;

            int separator = FindHeaderEnd(content.AsSpan(0, size));
            if (separator < 0) return false;
            string[] lines = Encoding.ASCII.GetString(content, 0, separator).Split("\r\n", StringSplitOptions.None);
            int code = StatusCode(lines[0]);
            if (code == 0) return false;
            int bodySize = size - separator - 4;
            long ack = -1;
            for (int i = 1; i < lines.Length; i++)
            {
                string line = lines[i];
                if (line.StartsWith("AckNumber=", StringComparison.Ordinal)
                    && (ack >= 0 || !long.TryParse(line.AsSpan(10), NumberStyles.None, CultureInfo.InvariantCulture, out ack)))
                    return false;
                if (line.StartsWith("ContentLength=", StringComparison.Ordinal)
                    && (!int.TryParse(line.AsSpan(14), NumberStyles.None, CultureInfo.InvariantCulture, out int count)
                        || count != bodySize))
                    return false;
            }
            reply = new Reply(ack, lines[0], code, Encoding.UTF8.GetString(content, separator + 4, bodySize));
            return true;
        }

        public static int StatusCode(string status)
        {
            if (status == null || status.Length < 5 || !status.StartsWith("1 ", StringComparison.Ordinal)
                || (status.Length > 5 && status[5] != ' '))
                return 0;
            return int.TryParse(status.AsSpan(2, 3), NumberStyles.None, CultureInfo.InvariantCulture, out int code)
                ? code : 0;
        }

        public const int MaxFileBytes = ushort.MaxValue * DataPerBlock;
        public const byte VideoFlag = 0x00;
        public const byte OsdFlag = 0x01;
        public const byte ImageFlag = 0x02;

        public static byte BackgroundFlag(string path)
        {
            string ext = System.IO.Path.GetExtension(path);
            return string.Equals(ext, ".png", StringComparison.OrdinalIgnoreCase)
                || string.Equals(ext, ".jpg", StringComparison.OrdinalIgnoreCase)
                || string.Equals(ext, ".jpeg", StringComparison.OrdinalIgnoreCase) ? ImageFlag : VideoFlag;
        }

        /// <summary>
        /// 应答里的 AckNumber。块写入的应答固定带 `AckNumber=0`，永远匹配不上任何请求，
        /// 所以可以用它把真正的命令应答和流式噪声区分开。
        /// </summary>
        public static long ReplyAck(byte[] report, int len)
        {
            if (report == null || len <= 0) return -1;
            if (len > report.Length) len = report.Length;
            int magicAt = report[0] == 0x5A ? 0 : (len > 1 && report[1] == 0x5A ? 1 : -1);
            if (magicAt < 0) return -1;
            int start = magicAt + 3;
            if (len <= start) return -1;
            string text = Encoding.UTF8.GetString(Unescape(report, start, Math.Min(len - start, 120)));
            int i = text.IndexOf("AckNumber=", StringComparison.Ordinal);
            if (i < 0) return -1;
            i += 10;
            int e = i;
            while (e < text.Length && char.IsDigit(text[e])) e++;
            long v;
            return long.TryParse(text.Substring(i, e - i), NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : -1;
        }

        /// <summary>
        /// 把最后那个不满的块补满成完整的 1025 字节报告。
        ///
        /// 官方客户端这一包只写 25 + n 字节，但 Windows 的 overlapped HID 写拒绝短包，
        /// 报 ERROR_INVALID_PARAMETER (87)，于是流水线里的短报告根本到不了设备，整次传输作废。
        /// 报告自身的长度字段（第 2~3 字节 = n + 21）仍然告诉接收方这块有多少负载，
        /// 所以补零在协议上是兼容的。
        /// </summary>
        public static bool PadLastBlock = true;

        // total 字段按 256 递增：块号只有一个字节，每过 256 块就归零重来，
        // 所以每个 chunk 的起始 total 是“总块数扣掉前面整 chunk 之后的余数”。
        public static List<byte[]> BuildBlocks(byte[] data, ushort transferSeq, byte payloadFlag)
        {
            if (data.Length > MaxFileBytes) throw new ArgumentOutOfRangeException(nameof(data));
            int totalBlocks = (data.Length + DataPerBlock - 1) / DataPerBlock;
            if (totalBlocks == 0) totalBlocks = 1;
            int chunks = (totalBlocks + 255) / 256;
            int baseTotal = totalBlocks - 256 * (chunks - 1);

            List<byte[]> blocks = new List<byte[]>(totalBlocks);
            for (int i = 0; i < totalBlocks; i++)
            {
                int chunk = i / 256;
                int idx = i % 256;
                int off = i * DataPerBlock;
                int n = Math.Min(DataPerBlock, data.Length - off);
                if (n < 0) n = 0;

                // 最后一块只带 n 字节负载，其余每块都是完整的 1025 字节报告。
                // （官方抓包：每帧 15569 个满包加一个 25+n 的短包，见 docs/protocol.md §4。）
                int declared = BlockHeader + (i == totalBlocks - 1 ? n : DataPerBlock);
                byte[] r = new byte[PadLastBlock ? ReportSize : declared];
                r[0] = 0x00;
                r[1] = 0x5C;
                // 第 2~3 字节是大端的（有效长度 + 21）：满块是 0x03 0xFD（1021），
                // 最后的不满块按自己的长度算。
                int used = n + PayloadBias;
                r[2] = (byte)(used >> 8);
                r[3] = (byte)(used & 0xFF);
                r[4] = (byte)(transferSeq & 0xFF);
                r[5] = (byte)((transferSeq >> 8) & 0xFF);
                int totalField = baseTotal + 256 * chunk;
                r[6] = (byte)(totalField & 0xFF);
                r[7] = (byte)((totalField >> 8) & 0xFF);
                r[8] = (byte)idx;
                r[9] = payloadFlag;
                Array.Copy(data, off, r, BlockHeader, n);
                blocks.Add(r);
            }
            return blocks;
        }

        /// <summary>转义字符串中的 JSON 特殊字符，避免文件名或镜像字段破坏拼装出的 JSON。</summary>
        public static string EscapeJson(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            StringBuilder sb = new StringBuilder(s.Length);
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.ToString();
        }
    }

    /// <summary>
    /// 一次 `transport` → blocks → `transported` 事务的结果。
    ///
    /// Ok 要求 200 和明确的 JSON success。Unverified 表示空正文 200。
    /// </summary>
    public enum TransferKind { Background, Osd }

    public struct TransferResult
    {
        public bool Ok;
        public bool Unverified;
        public bool TransportBroken;
        public string Stage;      // "transport" | "blocks" | "commit"
        public string Status;
        public string Body;
        public Link.ReplyError Error;
        public int Failures;
        public int LastError;     // 最后一次块写入失败的 win32 错误码

        public string Message
        {
            get
            {
                if (Ok) return "ok";
                if (Unverified) return "unverified (empty response body, stage " + Stage + ")";
                return (Stage ?? "?") + ": " + (Status ?? Error.ToString())
                    + (string.IsNullOrEmpty(Body) ? "" : " " + Body)
                    + (Failures > 0 ? ", " + Failures + " block write failure(s)"
                        + (LastError != 0 ? " win32 " + LastError : "") : "");
            }
        }
    }
}

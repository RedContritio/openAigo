// AIC.FW 固件镜像解析、IEEE CRC32 校验与刷写流程（可供 GUI 进程内与 CLI 共用）。

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using OpenAigo.Core;

namespace OpenAigo.Transport
{
    public sealed class FirmwareComponent
    {
        public string Name;
        public uint Offset;
        public uint Size;
        public uint Crc;
        public uint ActualCrc;
        public uint Ram;
        public string Attributes;
    }

    public sealed class FirmwareImage
    {
        public string Path = "";
        public long Length;
        public string Platform = "", Product = "", Version = "", MediaType = "", MediaId = "";
        public uint MetaOffset, MetaSize, FileOffset, FileSize;
        public List<FirmwareComponent> Components = new List<FirmwareComponent>();
        public List<string> Problems = new List<string>();
        public bool Valid { get { return Problems.Count == 0; } }
    }

    public static class Firmware
    {
        private static readonly uint[] Crc32Table = BuildCrc32Table();

        private static uint[] BuildCrc32Table()
        {
            uint[] table = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                uint c = i;
                for (int bit = 0; bit < 8; bit++)
                    c = (c & 1) != 0 ? (0xEDB88320u ^ (c >> 1)) : (c >> 1);
                table[i] = c;
            }
            return table;
        }

        /// <summary>标准 IEEE 802.3 CRC32（与厂商 upgcmd 及 zlib.crc32 一致）。</summary>
        public static uint Crc32(byte[] data, int offset, int count)
        {
            uint crc = 0xFFFFFFFFu;
            int end = offset + count;
            for (int i = offset; i < end; i++)
                crc = Crc32Table[(crc ^ data[i]) & 0xFF] ^ (crc >> 8);
            return crc ^ 0xFFFFFFFFu;
        }

        public static FirmwareImage Parse(string path)
        {
            byte[] raw = File.ReadAllBytes(path);
            return ParseBytes(raw, path);
        }

        public static FirmwareImage ParseBytes(byte[] raw, string path = "")
        {
            FirmwareImage img = new FirmwareImage();
            img.Path = path ?? "";
            img.Length = raw == null ? 0 : raw.Length;

            if (raw == null || raw.Length < 0x160)
            {
                img.Problems.Add("镜像过小（不足 0x160 字节），不是有效的 AIC.FW 容器");
                return img;
            }
            if (Encoding.ASCII.GetString(raw, 0, 6) != "AIC.FW")
            {
                img.Problems.Add("缺少 AIC.FW 魔数头");
                return img;
            }

            img.Platform = Field(raw, 0x008, 64);
            img.Product = Field(raw, 0x048, 64);
            img.Version = Field(raw, 0x088, 64);
            img.MediaType = Field(raw, 0x0C8, 64);
            img.MediaId = Field(raw, 0x108, 64);
            img.MetaOffset = U32(raw, 0x14C);
            img.MetaSize = U32(raw, 0x150);
            img.FileOffset = U32(raw, 0x154);
            img.FileSize = U32(raw, 0x158);

            long metaEnd = (long)img.MetaOffset + img.MetaSize;
            if (img.MetaOffset == 0 || img.MetaSize == 0 || metaEnd > raw.Length)
            {
                img.Problems.Add(string.Format(CultureInfo.InvariantCulture,
                    "META 表范围越界（off 0x{0:X} + size 0x{1:X} > 文件长度 0x{2:X}）",
                    img.MetaOffset, img.MetaSize, raw.Length));
            }
            long payloadEnd = (long)img.FileOffset + img.FileSize;
            if (img.FileSize == 0 || payloadEnd > raw.Length)
            {
                img.Problems.Add(string.Format(CultureInfo.InvariantCulture,
                    "载荷区范围越界（off 0x{0:X} + size 0x{1:X} > 文件长度 0x{2:X}）",
                    img.FileOffset, img.FileSize, raw.Length));
            }

            long limit = Math.Min(metaEnd, raw.Length);
            for (long at = img.MetaOffset; at >= 0 && at + 0x200 <= limit; at += 0x200)
            {
                if (Encoding.ASCII.GetString(raw, (int)at, 4) != "META") continue;
                FirmwareComponent c = new FirmwareComponent();
                c.Name = Field(raw, (int)at + 0x08, 64);
                c.Offset = U32(raw, (int)at + 0x88);
                c.Size = U32(raw, (int)at + 0x8C);
                c.Crc = U32(raw, (int)at + 0x90);
                c.Ram = U32(raw, (int)at + 0x94);
                c.Attributes = Field(raw, (int)at + 0x98, 32);

                long compEnd = (long)c.Offset + c.Size;
                if (c.Size == 0 || compEnd > raw.Length)
                {
                    img.Problems.Add(string.Format(CultureInfo.InvariantCulture,
                        "组件 {0} 数据越界（off 0x{1:X} + size 0x{2:X} > 0x{3:X}）",
                        c.Name, c.Offset, c.Size, raw.Length));
                }
                else
                {
                    c.ActualCrc = Crc32(raw, (int)c.Offset, (int)c.Size);
                    if (c.ActualCrc != c.Crc)
                    {
                        img.Problems.Add(string.Format(CultureInfo.InvariantCulture,
                            "组件 {0} CRC32 不匹配（头 0x{1:X8}，实算 0x{2:X8}）",
                            c.Name, c.Crc, c.ActualCrc));
                    }
                }
                img.Components.Add(c);
            }

            if (img.Components.Count == 0)
                img.Problems.Add("镜像中没有任何 META 组件");

            return img;
        }

        public static string ToInfoJson(FirmwareImage img)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                using (Utf8JsonWriter w = Json.CreateWriter(ms))
                {
                    w.WriteStartObject();
                    w.WriteBoolean("valid", img.Valid);
                    w.WriteString("platform", img.Platform ?? "");
                    w.WriteString("product", img.Product ?? "");
                    w.WriteString("version", img.Version ?? "");
                    w.WriteString("media", img.MediaType ?? "");
                    w.WriteNumber("bytes", img.Length);
                    w.WriteStartArray("components");
                    foreach (FirmwareComponent c in img.Components)
                    {
                        w.WriteStartObject();
                        w.WriteString("name", c.Name ?? "");
                        w.WriteNumber("size", c.Size);
                        w.WriteEndObject();
                    }
                    w.WriteEndArray();
                    w.WriteStartArray("problems");
                    foreach (string p in img.Problems) w.WriteStringValue(p ?? "");
                    w.WriteEndArray();
                    w.WriteEndObject();
                }
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }

        public static int WriteInfo(string path, string jsonOut, Action<string> log = null)
        {
            Action<string> emit = log ?? Console.WriteLine;
            if (!File.Exists(path)) { emit("image not found: " + path); return 1; }
            FirmwareImage img = Parse(path);
            emit("image      : " + Path.GetFileName(img.Path) + "  (" + img.Length + " bytes)");
            emit("valid      : " + (img.Valid ? "true" : "false"));
            emit("platform   : " + img.Platform);
            emit("product    : " + img.Product);
            emit("version    : " + img.Version);
            emit("media      : " + img.MediaType + (img.MediaId.Length > 0 ? " / " + img.MediaId : ""));
            emit(string.Format("meta       : off 0x{0:X} size 0x{1:X}", img.MetaOffset, img.MetaSize));
            emit(string.Format("payload    : off 0x{0:X} size 0x{1:X}", img.FileOffset, img.FileSize));
            foreach (FirmwareComponent c in img.Components)
                emit(string.Format("  {0,-22} off 0x{1:X8} size 0x{2:X6} crc 0x{3:X8} ram 0x{4:X8} {5}",
                    c.Name, c.Offset, c.Size, c.Crc, c.Ram, c.Attributes));
            foreach (string problem in img.Problems)
                emit("problem    : " + problem);

            if (jsonOut != null)
                File.WriteAllText(jsonOut, ToInfoJson(img), new UTF8Encoding(false));
            return img.Valid ? 0 : 1;
        }

        /// <summary>烧写 AIC.FW 镜像；GUI 与 CLI 共用同一条校验与刷写路径。</summary>
        public static int Upgrade(string imagePath, bool confirmed, Action<string> log = null)
        {
            Action<string> emit = log ?? Console.WriteLine;
            FirmwareImage img = Parse(imagePath);
            if (!img.Valid)
            {
                emit("镜像未通过校验，拒绝升级：");
                foreach (string problem in img.Problems) emit("  - " + problem);
                return 1;
            }

            emit("固件烧录已禁用：ArtInChip 芯片烧录工具（upgcmd.exe）为闭源组件，本项目不调用闭源刷写工具。");
            return 2;
        }

        private static string Field(byte[] raw, int offset, int width)
        {
            if (offset >= raw.Length) return "";
            int end = offset;
            while (end < offset + width && end < raw.Length && raw[end] != 0) end++;
            return Encoding.UTF8.GetString(raw, offset, end - offset);
        }

        private static uint U32(byte[] raw, int offset)
        {
            if (offset + 4 > raw.Length) return 0;
            return (uint)(raw[offset] | (raw[offset + 1] << 8) | (raw[offset + 2] << 16) | (raw[offset + 3] << 24));
        }
    }
}

// 屏幕控制命令映射与进程内一次性收发（供 GUI 无会话回退与 CLI 共用）。

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using OpenAigo.Core;

namespace OpenAigo.Transport
{
    public static class Control
    {
        /// <summary>设备正文当成一个 JSON 值用；解不出来的正文记警告并返回 null。</summary>
        public static string SafeJson(string body)
        {
            if (string.IsNullOrEmpty(body)) return "null";
            try
            {
                Json.Parse(body);
                return body;
            }
            catch (Exception e)
            {
                J.EmitWarn("SafeJson: 设备回包不是合法 JSON（已回退 null）: " + e.Message);
                return "null";
            }
        }

        /// <summary>"brightness=60" → ("brightness", "60")。</summary>
        public static void Split(string pair, out string key, out string value)
        {
            int at = pair.IndexOf('=');
            if (at < 0) { key = pair.Trim(); value = ""; return; }
            key = pair.Substring(0, at).Trim();
            value = pair.Substring(at + 1).Trim();
        }

        /// <summary>命令行的键 → 协议里的命令名。</summary>
        public static string CmdFor(string key)
        {
            if (key == "osd") return "osdState";
            if (key == "realtime") return "realtimeDisplay";
            return key;
        }

        /// <summary>按键构造协议载荷 JSON。</summary>
        public static string PayloadFor(string key, string value)
        {
            bool on = value != "0" && !string.Equals(value, "false", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(value, "off", StringComparison.OrdinalIgnoreCase);
            switch (key)
            {
                case "brightness":
                case "timeout":
                case "mode":
                case "sleepClockId":
                case "suspendId":
                case "bootFinish":
                case "resumeShowLogo":
                    return NumberPayload("value", value);
                case "rotate":
                case "calculateDegree":
                    return NumberPayload("degree", value);
                case "presetThemeId":
                case "mcuPresetThemeId":
                    return NumberPayload("index", value);
                case "osd":
                case "osdState":
                case "realtime":
                case "realtimeDisplay":
                case "recovery":
                case "softwareRotate":
                case "displayInSleep":
                case "screenDisplay":
                case "zoom":
                case "reboot":
                    return "{\"enable\":" + (on ? "true" : "false") + "}";
                case "power":
                    return StringPayload("event", value);
                default:
                    return value.Length == 0 ? null : value;
            }
        }

        public static CommandResult SendDirect(string cmd, string payload, int timeoutMs, string serial = null,
            bool anyAck = false, string method = "POST")
        {
            try
            {
                using var link = new Link();
                link.Open(Streamer.DefaultVid, Streamer.DefaultPid);
                if (cmd != "conn" && !string.IsNullOrEmpty(serial))
                {
                    CommandResult conn = link.Execute("conn", null, 1500);
                    if (!conn.Ok) return conn;
                    if (!string.Equals(serial, DeviceSerial(Json.Parse(conn.Body) as Dictionary<string, object>),
                        StringComparison.OrdinalIgnoreCase))
                        return new CommandResult(null, null, Link.ReplyError.ProtocolError);
                }
                return link.Execute(cmd, payload, timeoutMs, anyAck, method);
            }
            catch (Exception)
            {
                return new CommandResult(null, null, Link.ReplyError.ReadClosed);
            }
        }

        public static string DeviceSerial(Dictionary<string, object> state)
        {
            string serial = J.Str(state, "sn");
            if (serial.Length == 0) serial = J.Str(state, "serial");
            return serial.Length == 0 ? "AIGO-USB" : serial;
        }

        private static string NumberPayload(string prop, string raw)
        {
            long iv;
            if (long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out iv))
                return "{\"" + prop + "\":" + iv.ToString(CultureInfo.InvariantCulture) + "}";
            double dv;
            if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out dv)
                && !double.IsNaN(dv) && !double.IsInfinity(dv))
                return "{\"" + prop + "\":" + dv.ToString("R", CultureInfo.InvariantCulture) + "}";
            J.EmitWarn("Control.PayloadFor: 非法数值 \"" + raw + "\"，已回退为 0");
            return "{\"" + prop + "\":0}";
        }

        private static string StringPayload(string prop, string val)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                using (Utf8JsonWriter w = Json.CreateWriter(ms))
                {
                    w.WriteStartObject();
                    w.WriteString(prop, val ?? "");
                    w.WriteEndObject();
                }
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }
    }
}

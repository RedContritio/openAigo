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

        /// <summary>
        /// 进程内一次性打开 HID 执行控制命令并读回设备状态；无需另起外部子进程。
        /// </summary>
        public static Dictionary<string, object> SendDirect(string[] sets, out bool ok, out string error)
        {
            ok = false;
            error = null;
            try
            {
                using (Link ctl = new Link())
                {
                    ctl.Open(Streamer.DefaultVid, Streamer.DefaultPid);
                    string before = ctl.Command("conn", null, 1500);
                    if (before == null)
                    {
                        error = "设备未响应";
                        return null;
                    }

                    bool allOk = true;
                    if (sets != null)
                    {
                        foreach (string set in sets)
                        {
                            string key, value;
                            Split(set, out key, out value);
                            string cmd = CmdFor(key);
                            string payload = PayloadFor(key, value);
                            string reply = cmd == "all"
                                ? ctl.CommandMethod("STATE", "all", payload, 3000, true)
                                : ctl.Command(cmd, payload, 3000,
                                    cmd == "devStateGet" || cmd == "mediaDelete");
                            if (reply == null || ctl.LastStatus != "1 200") allOk = false;
                        }
                    }

                    string after = (sets != null && sets.Length > 0) ? ctl.Command("conn", null, 1500) : before;
                    if (string.IsNullOrEmpty(after))
                    {
                        error = "设备未响应";
                        return null;
                    }
                    Dictionary<string, object> parsed = Json.Parse(after) as Dictionary<string, object>;
                    if (parsed == null)
                    {
                        error = "设备状态格式无效";
                        return null;
                    }
                    ok = allOk;
                    return parsed;
                }
            }
            catch (Exception e)
            {
                error = e.Message;
                return null;
            }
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

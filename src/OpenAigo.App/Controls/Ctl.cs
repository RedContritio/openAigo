using System;
using System.Collections.Generic;
using OpenAigo.Core;
using OpenAigo.Transport;

namespace OpenAigo.App
{
    public static class Ctl
    {
        public static CommandResult Send(string key, string value, string serial)
        {
            string cmd = Control.CmdFor(key);
            string payload = Control.PayloadFor(key, value);
            return Execute(cmd, payload, 1500, serial);
        }

        public static Dictionary<string, object> ReadState()
        {
            CommandResult result = Execute("conn", null, 1500, null);
            if (!result.Ok || string.IsNullOrEmpty(result.Body)) return null;
            try { return Json.Parse(result.Body) as Dictionary<string, object>; }
            catch (Exception) { return null; }
        }

        public static string ErrorText(CommandResult result)
        {
            return result.Error == Link.ReplyError.Timeout || result.Error == Link.ReplyError.ReadClosed
                ? Lang.T("theme.dialogTitle.reqTimeOut")
                : Lang.T("发送失败：") + result.Message;
        }

        private static CommandResult Execute(string cmd, string payload, int timeout, string serial)
        {
            Streamer session = Device.Session;
            string method = cmd == "all" ? "STATE" : "POST";
            bool anyAck = cmd == "devStateGet" || cmd == "mediaDelete";
            return session == null ? Control.SendDirect(cmd, payload, timeout, serial, anyAck, method)
                : session.Execute(cmd, payload, timeout, serial, anyAck, method);
        }
    }
}

// Ctl —— 发给面板的控制面流量（全部进程内执行，不依赖外部 OpenAigo.Transport.exe 子进程）。

using System;
using System.Collections.Generic;
using OpenAigo.Core;
using OpenAigo.Transport;

namespace OpenAigo.App
{
    public static class Ctl
    {
        /// <summary>
        /// 应用一组控制命令，返回之后的设备状态；面板没应答时返回 null。
        /// 有进程内推流会话时复用其串行化链路；没有会话时直接进程内走 Control.SendDirect。
        /// </summary>
        public static Dictionary<string, object> Send(string[] sets, out bool ok, out string error)
        {
            ok = false;
            error = null;

            Streamer session = Device.Session;
            if (session != null)
            {
                if (sets != null)
                {
                    foreach (string set in sets)
                    {
                        string key, value;
                        Control.Split(set, out key, out value);
                        string reply = session.Command(Control.CmdFor(key), Control.PayloadFor(key, value), 3000);
                        if (reply == null)
                        {
                            error = Lang.T("theme.dialogTitle.reqTimeOut");
                            return null;
                        }
                    }
                }
                string state = session.Command("conn", null, 1500);
                if (string.IsNullOrEmpty(state))
                {
                    error = Lang.T("theme.dialogTitle.reqTimeOut");
                    return null;
                }
                try
                {
                    Dictionary<string, object> parsed = Json.Parse(state) as Dictionary<string, object>;
                    if (parsed == null)
                    {
                        error = Lang.T("theme.dialogTitle.reqTimeOut");
                        return null;
                    }
                    ok = true;
                    return parsed;
                }
                catch (Exception e)
                {
                    error = Lang.T("发送失败：") + e.Message;
                    return null;
                }
            }

            Dictionary<string, object> direct = Control.SendDirect(sets, out ok, out error);
            if (direct == null && string.IsNullOrEmpty(error))
                error = Lang.T("theme.dialogTitle.reqTimeOut");
            return direct;
        }
    }
}

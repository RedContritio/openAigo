using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

using OpenAigo.Core;
using OpenAigo.Hardware;
using OpenAigo.Render;

namespace OpenAigo.Transport
{
    public static partial class Program
    {
        private const int VID = 0x1D6B, PID = 0x0103;

        private static int Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;

            ProgramOptions o = ProgramOptions.Parse(args);
            if (o == null) { Usage(); return 1; }

            if (o.FirmwarePath != null) return FirmwareVerb(o);
            if (o.StatusWatch) return LocalTelemetryVerb(o);
            if (o.TelemetrySeconds > 0 || o.SeqReuse) return DeviceTelemetryVerb(o);
            if (o.StatusOnly || o.Controls.Count > 0 || o.ControlOut != null) return ControlVerb(o);

            if (o.Store == null) { Usage(); return 1; }

            if (o.RunTheme != null) return RunVerb(o);
            if (o.PushFile != null)
                return PushFile(o.PushFile, o.Frames, o.Window, o.DryRun, o.PushFlag, o.SendPower, o.DumpBlocks);
            return StreamVerb(o);
        }

        /// <summary>固件镜像：先报内容，带上 --upgrade 才真的烧录。</summary>
        private static int FirmwareVerb(ProgramOptions o)
        {
            if (Firmware.WriteInfo(o.FirmwarePath, o.ControlOut) != 0) return 1;
            if (!o.Upgrade) return 0;
            return Firmware.Upgrade(o.FirmwarePath, o.UpgradeConfirmed);
        }

        /// <summary>本地遥测（官方 sysInfoStatus:all 同构），不碰设备。</summary>
        private static int LocalTelemetryVerb(ProgramOptions o)
        {
            if (o.DetailsOnly)
            {
                Console.WriteLine(SysInfo.Details());
                return 0;
            }
            if (o.SpecOnly)
            {
                string cpu = "", gpu = "";
                try
                {
                    Dictionary<string, object> st = J.Obj(Json.Parse(File.ReadAllText(o.Store, Encoding.UTF8)));
                    cpu = J.Str(st, "specCPU");
                    gpu = J.Str(st, "specGPU");
                }
                catch (Exception) { }
                Console.WriteLine(SysInfo.Spec(o.Metrics, cpu, gpu));
                return 0;
            }
            Console.WriteLine(SysInfo.Snapshot(o.Metrics));
            return 0;
        }

        /// <summary>
        /// 真机联调：遥测上行 `all` 与 `STATE all {"heartbeat":1}` 心跳。
        /// 官方约每秒发一次全量遥测；这里按秒发，逐条打印 ack 与设备回执。
        /// </summary>
        private static int DeviceTelemetryVerb(ProgramOptions o)
        {
            using (Link link = new Link())
            {
                link.Open(VID, PID);
                Console.WriteLine("device : " + link.DevicePath);
                Console.WriteLine("conn   : " + (link.Command("conn", null, 1500) ?? "<no reply>"));

                if (o.SeqReuse)
                {
                    // 官方一组帧复用同一个 seq（同一次传输的多块），验证设备是否照常回 ack。
                    long seq = link.NextSeq;
                    string first = link.CommandWithSeq("conn", null, seq, 1500, true);
                    Console.WriteLine("seq#reuse a: " + (link.LastStatus ?? "TIMEOUT") + " " + (first ?? "<none>"));
                    string second = link.CommandWithSeq("conn", null, seq, 1500, true);
                    Console.WriteLine("seq#reuse b: " + (link.LastStatus ?? "TIMEOUT") + " " + (second ?? "<none>"));
                }

                if (o.TelemetrySeconds > 0)
                {
                    string beat = link.CommandMethod("STATE", "all", "{\"heartbeat\":1}", 1500, true);
                    Console.WriteLine("state  : " + (link.LastStatus ?? "TIMEOUT") + " " + (beat ?? "<none>"));

                    for (int i = 0; i < o.TelemetrySeconds; i++)
                    {
                        string json = SysInfo.Snapshot(o.Metrics);
                        string body = link.Command("all", json, 1500, true);
                        Console.WriteLine("all[" + i + "] " + (link.LastStatus ?? "TIMEOUT") + " " + (body ?? "<none>"));
                        Thread.Sleep(1000);
                    }
                }

                Console.WriteLine("conn   : " + (link.Command("conn", null, 1500) ?? "<no reply>"));
            }
            return 0;
        }

        /// <summary>
        /// 屏幕控制：把状态行读回来，调用方才能分清“设备收了”和“超时了”。
        /// </summary>
        private static int ControlVerb(ProgramOptions o)
        {
            if (o.DryRun)
            {
                foreach (string set in o.Controls)
                {
                    string key, value;
                    Control.Split(set, out key, out value);
                    Console.WriteLine("ctl    : " + Control.CmdFor(key) + " " + (Control.PayloadFor(key, value) ?? "<none>"));
                }
                return 0;
            }

            using (Link ctl = new Link())
            {
                ctl.Open(VID, PID);
                ctl.Window = o.Window;
                Console.WriteLine("device : " + ctl.DevicePath);
                string before = ctl.Command("conn", null, 1500);
                Console.WriteLine("before : " + (before == null || before.Length == 0 ? "<no reply>" : before));

                List<string> results = new List<string>();
                foreach (string set in o.Controls)
                {
                    string key, value;
                    Control.Split(set, out key, out value);
                    string cmd = Control.CmdFor(key);
                    string payload = Control.PayloadFor(key, value);
                    string body = ctl.Command(cmd, payload, 3000,
                        cmd == "devStateGet" || cmd == "all" || cmd == "mediaDelete");
                    string status = ctl.LastStatus;
                    results.Add("{\"cmd\":\"" + Proto.EscapeJson(cmd) + "\",\"status\":\""
                        + Proto.EscapeJson(status ?? "") + "\",\"body\":" + Control.SafeJson(body) + "}");
                    if (!string.IsNullOrEmpty(body))
                        Console.WriteLine("body   : " + body.Replace("\r", " ").Replace("\n", " "));
                    Console.WriteLine(string.Format("set    : {0} {1} -> {2}",
                        cmd, payload ?? "<none>", status ?? "TIMEOUT"));
                }

                string after = o.Controls.Count > 0 ? ctl.Command("conn", null, 1500) : before;
                if (o.Controls.Count > 0)
                    Console.WriteLine("after  : " + (after == null || after.Length == 0 ? "<no reply>" : after));

                // 写文件而不是接管道：重定向的子进程管道又多一个会坏的地方，而调用方只要最后那份 JSON。
                if (o.ControlOut != null)
                {
                    string json = "{\"before\":" + Control.SafeJson(before)
                        + ",\"after\":" + Control.SafeJson(after)
                        + ",\"results\":[" + string.Join(",", results.ToArray()) + "]}";
                    File.WriteAllText(o.ControlOut, json, new UTF8Encoding(false));
                    Console.WriteLine("out    : " + o.ControlOut);
                }
            }
            return 0;
        }

        /// <summary>跑一个主题直到被打断；每 2 秒打印一次会话状态。</summary>
        private static int RunVerb(ProgramOptions o)
        {
            using (Streamer s = new Streamer(o.Store, o.Fps))
            {
                s.ApplyTheme(o.RunTheme);
                Console.WriteLine("run    : " + o.RunTheme + " (ctrl+c to stop)");
                while (true)
                {
                    Thread.Sleep(2000);
                    Console.WriteLine("status : " + s.Status);
                }
            }
        }
    }
}

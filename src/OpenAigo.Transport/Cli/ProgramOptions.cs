using System;
using System.Collections.Generic;
using System.Globalization;

using OpenAigo.Core;

namespace OpenAigo.Transport
{
    /// <summary>流水线入口解析出来的命令行。</summary>
    public sealed class ProgramOptions
    {
        public string Store;
        public string ThemeName;

        /// <summary>每秒帧数；0 表示“面板撑得住多少就多少”。</summary>
        public int Fps;

        /// <summary>帧数；负数表示一直跑到被打断。</summary>
        public int Frames = -1;

        public int Window = 32;
        public bool Background;
        public bool DryRun;
        public bool UseSensors = true;
        public bool StatusOnly;
        public bool SimulateLock;
        public bool StatusWatch;
        public int TelemetrySeconds;
        public bool SeqReuse;
        public bool SpecOnly;
        public bool DetailsOnly;
        public bool LockSleep = true;
        public readonly List<string> Controls = new List<string>();
        public string ControlOut;
        public string FirmwarePath;
        public bool Upgrade;
        public bool UpgradeConfirmed;
        public string PushFile;
        public string DumpBlocks;
        public string DumpFrame;
        public string RunTheme;

        /// <summary>"transport" or "realtime".</summary>
        public string Mode = "transport";

        public byte PushFlag = 0x01;
        public bool SendPower;
        public int Warmup;
        public readonly Metrics Metrics = new Metrics();

        /// <summary>
        /// 解析 argv。遇到不认识的参数就打印用法摘要后返回 null——打错一个字不能变成
        /// 静默跑默认会话。
        /// </summary>
        public static ProgramOptions Parse(string[] args)
        {
            ProgramOptions o = new ProgramOptions();
            o.LockSleep = Program.LockSleepEnabled();

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                string value = null;
                bool needsValue = a != "--background" && a != "--dry-run" && a != "--no-sensors"
                    && a != "--debug" && a != "--fahrenheit" && a != "--simulate-lock"
                    && a != "--sysinfo" && a != "--sysspec" && a != "--sysdetails"
                    && a != "--no-lock-sleep" && a != "--status" && a != "--seq-reuse"
                    && a != "--yes" && a != "--power";
                if (needsValue)
                {
                    if (i + 1 >= args.Length)
                    {
                        Console.WriteLine("missing value for " + a);
                        return null;
                    }
                    value = args[++i];
                }

                switch (a)
                {
                    case "--store": o.Store = value; break;
                    case "--theme": o.ThemeName = value; break;
                    case "--fps": o.Fps = Int(value); break;
                    case "--frames": o.Frames = Int(value); break;
                    case "--window": o.Window = Int(value); break;
                    case "--background": o.Background = true; break;
                    case "--dry-run": o.DryRun = true; break;
                    case "--no-sensors": o.UseSensors = false; break;
                    case "--debug": Link.Debug = true; break;
                    case "--fahrenheit": o.Metrics.TempUnit = "℉"; break;
                    case "--simulate-lock": o.SimulateLock = true; break;
                    case "--sysinfo": o.StatusWatch = true; break;
                    case "--sysspec": o.StatusWatch = true; o.SpecOnly = true; break;
                    case "--sysdetails": o.StatusWatch = true; o.DetailsOnly = true; break;
                    case "--no-lock-sleep": o.LockSleep = false; break;
                    case "--status": o.StatusOnly = true; break;
                    case "--telemetry": o.TelemetrySeconds = Int(value); break;
                    case "--seq-reuse": o.SeqReuse = true; break;
                    case "--ctl": o.Controls.Add(value); break;
                    case "--out": o.ControlOut = value; break;
                    case "--fw-info": o.FirmwarePath = value; break;
                    case "--upgrade": o.FirmwarePath = value; o.Upgrade = true; break;
                    case "--yes": o.UpgradeConfirmed = true; break;
                    case "--push-file": o.PushFile = value; break;
                    case "--dump-blocks": o.DumpBlocks = value; break;
                    case "--dump-frame": o.DumpFrame = value; break;
                    case "--run": o.RunTheme = value; break;
                    case "--jpeg-quality": Program.JpegQuality = Long(value); break;
                    case "--mode": o.Mode = value; break;
                    case "--flag": o.PushFlag = byte.Parse(value, CultureInfo.InvariantCulture); break;
                    case "--power": o.SendPower = true; break;
                    case "--warmup": o.Warmup = Int(value); break;
                    case "--cpuusage": o.Metrics.CpuUsage = Double(value); break;
                    case "--gpuusage": o.Metrics.GpuUsage = Double(value); break;
                    case "--cputemp": o.Metrics.CpuTemp = Double(value); break;
                    case "--gputemp": o.Metrics.GpuTemp = Double(value); break;
                    default:
                        Console.WriteLine("unknown argument: " + a);
                        return null;
                }
            }
            return o;
        }

        private static int Int(string v) { return int.Parse(v, CultureInfo.InvariantCulture); }

        private static long Long(string v) { return long.Parse(v, CultureInfo.InvariantCulture); }

        private static double Double(string v) { return double.Parse(v, CultureInfo.InvariantCulture); }
    }
}

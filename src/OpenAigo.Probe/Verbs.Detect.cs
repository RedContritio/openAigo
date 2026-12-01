using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

using OpenAigo.Hardware;
using OpenAigo.Render;
using OpenAigo.Transport;

using OpenAigo.Core;

namespace OpenAigo.Probe
{
    public static partial class Program
    {
        private static void VerbProbe()
        {
            string[][] cmds = new string[][]
            {
                new string[] { "devStateGet", null },
                new string[] { "devStateGet", "{}" },
                new string[] { "brightness", "{\"value\":50}" },
                new string[] { "screenDisplay", "{\"enable\":1}" },
                new string[] { "osdState", "{\"enable\":1}" },
                new string[] { "bootFinish", null },
                new string[] { "timeout", "{\"timeout\":60}" },
                new string[] { "mode", "{\"mode\":1}" },
            };
            Console.WriteLine("\n======== 报告ID 前缀布局 ========");
            foreach (string[] c in cmds) { Run(c[0], c[1], true, 1200); Console.WriteLine(); }
            Console.WriteLine("======== 无前缀布局 ========");
            foreach (string[] c in cmds) { Run(c[0], c[1], false, 1200); Console.WriteLine(); }
        }

        private static void VerbProbe2()
        {
            string[][] list = new string[][]
            {
                new string[] { "brightness", "{\"value\":80}" },
                new string[] { "devStateGet", null },
                new string[] { "osdState", "{\"enable\":1}" },
                new string[] { "screenDisplay", "{\"enable\":1}" },
                new string[] { "realtimeDisplay", "{\"enable\":1}" },
                new string[] { "sysinfoDisplay", "{\"CPU Usage\":12,\"CPU Temperature\":48}" },
                new string[] { "presetThemeId", "{\"themeId\":1}" },
                new string[] { "timeout", "{\"timeout\":60}" },
            };
            foreach (string[] c in list) { Run(c[0], c[1], true, 1500); Console.WriteLine(); }
        }

        private static void VerbOne(string[] args)
        {
            if (args.Length > 3) { long s; if (long.TryParse(args[3], out s)) _seq = s - 1; }
            Run(args[1], args.Length > 2 ? args[2] : null, true, 2500);
        }

        private static void VerbOneNoPrefix(string[] args)
        {
            Run(args[1], args.Length > 2 ? args[2] : null, false, 2500);
        }
    }
}

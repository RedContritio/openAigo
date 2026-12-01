// 用法摘要。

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
    public static partial class Program
    {
        private static void Usage()
        {
            Console.WriteLine("AigoLive --store <store.json> [--theme NAME|ID] [--fps 1] [--frames N]");
            Console.WriteLine("         [--mode realtime|transport] [--window N] [--background] [--dry-run]");
            Console.WriteLine("         [--cpuusage N] [--gpuusage N] [--telemetry N] [--seq-reuse]");
            Console.WriteLine("         [--ctl brightness=60 ...] [--status|--sysinfo|--sysspec|--sysdetails]");
        }
    }
}


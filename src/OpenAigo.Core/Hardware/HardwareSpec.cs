// 强类型硬件规格明细模型：供 OpenAigo.Hardware 采集输出与 OpenAigo.App 硬件信息页直接消费，
// 不再通过手拼 JSON + 硬件层硬编码中文字符串跨层传递。

using System.Collections.Generic;

namespace OpenAigo.Core
{
    public sealed class HardwareSpec
    {
        public Dictionary<string, string> Cpu = new Dictionary<string, string>();
        public List<Dictionary<string, string>> Gpus = new List<Dictionary<string, string>>();
        public Dictionary<string, string> Motherboard = new Dictionary<string, string>();
        public Dictionary<string, string> MemorySummary = new Dictionary<string, string>();
        public List<Dictionary<string, string>> MemoryModules = new List<Dictionary<string, string>>();
        public List<Dictionary<string, string>> Disks = new List<Dictionary<string, string>>();
        public List<Dictionary<string, string>> Monitors = new List<Dictionary<string, string>>();
        public List<Dictionary<string, string>> Networks = new List<Dictionary<string, string>>();
        public List<Dictionary<string, string>> Audios = new List<Dictionary<string, string>>();

        public bool HasAnyData
        {
            get
            {
                return Cpu.Count > 0 || Gpus.Count > 0 || Motherboard.Count > 0
                    || MemorySummary.Count > 0 || Disks.Count > 0 || Monitors.Count > 0
                    || Networks.Count > 0 || Audios.Count > 0;
            }
        }
    }
}

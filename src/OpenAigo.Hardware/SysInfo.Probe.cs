// 显存查询、主显卡对象、分组收尾与数值格式化。

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using OpenAigo.Core;

namespace OpenAigo.Hardware
{
    public static partial class SysInfo
    {
        /// <summary>按显卡名到注册表里查 64 位显存大小；查不到返回 0。</summary>
        private static long VramBytes(string gpuName)
        {
            if (string.IsNullOrEmpty(gpuName)) return 0;
            try
            {
                using (Microsoft.Win32.RegistryKey root = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                    @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}"))
                {
                    if (root == null) return 0;
                    foreach (string sub in root.GetSubKeyNames())
                    {
                        using (Microsoft.Win32.RegistryKey k = root.OpenSubKey(sub))
                        {
                            if (k == null) continue;
                            object desc = k.GetValue("DriverDesc");
                            if (desc == null) continue;
                            if (!gpuName.Trim().Equals(Convert.ToString(desc).Trim(), StringComparison.OrdinalIgnoreCase))
                                continue;
                            object size = k.GetValue("HardwareInformation.qwMemorySize");
                            if (size == null) continue;
                            byte[] raw = size as byte[];
                            if (raw != null)
                            {
                                if (raw.Length >= 8) return BitConverter.ToInt64(raw, 0);
                                if (raw.Length >= 4) return BitConverter.ToUInt32(raw, 0);
                                continue;
                            }
                            return Convert.ToInt64(size, CultureInfo.InvariantCulture);
                        }
                    }
                }
            }
            catch (Exception) { }
            return 0;
        }

        /// <summary>
        /// 枚举全部真实显卡（跳过虚拟/基本适配器），按 64 位注册表显存优先排序
        /// （规避 Win32_VideoController.AdapterRAM 32 位 4GB 溢出导致独显排在核显之后的问题）。
        /// </summary>
        private static List<Dictionary<string, string>> VideoControllers()
        {
            List<KeyValuePair<long, Dictionary<string, string>>> scored =
                new List<KeyValuePair<long, Dictionary<string, string>>>();
            try
            {
                using (System.Management.ManagementObjectSearcher searcher =
                    new System.Management.ManagementObjectSearcher(
                        "SELECT Name, DriverVersion, AdapterRAM, VideoProcessor FROM Win32_VideoController"))
                using (System.Management.ManagementObjectCollection results = searcher.Get())
                {
                    foreach (System.Management.ManagementObject o in results)
                    {
                        using (o)
                        {
                            string name = (Convert.ToString(o["Name"], CultureInfo.InvariantCulture) ?? "").Trim();
                            if (name.Length == 0) continue;
                            if (name.IndexOf("Parsec", StringComparison.OrdinalIgnoreCase) >= 0
                                || name.IndexOf("Virtual", StringComparison.OrdinalIgnoreCase) >= 0
                                || name.IndexOf("Basic", StringComparison.OrdinalIgnoreCase) >= 0
                                || name.IndexOf("Remote", StringComparison.OrdinalIgnoreCase) >= 0)
                                continue;

                            long vram = VramBytes(name);
                            if (vram <= 0)
                            {
                                try { vram = Convert.ToInt64(o["AdapterRAM"], CultureInfo.InvariantCulture); }
                                catch (Exception) { vram = 0; }
                            }
                            Dictionary<string, string> row = new Dictionary<string, string>();
                            row["Name"] = name;
                            string drv = (Convert.ToString(o["DriverVersion"], CultureInfo.InvariantCulture) ?? "").Trim();
                            if (drv.Length > 0) row["DriverVersion"] = drv;
                            if (vram > 0) row["AdapterRAM"] = Bytes(vram);
                            string proc = (Convert.ToString(o["VideoProcessor"], CultureInfo.InvariantCulture) ?? "").Trim();
                            if (proc.Length > 0) row["VideoProcessor"] = proc;
                            scored.Add(new KeyValuePair<long, Dictionary<string, string>>(vram, row));
                        }
                    }
                }
            }
            catch (Exception) { }

            scored.Sort(delegate(KeyValuePair<long, Dictionary<string, string>> a,
                                 KeyValuePair<long, Dictionary<string, string>> b)
            {
                return b.Key.CompareTo(a.Key);
            });
            List<Dictionary<string, string>> list = new List<Dictionary<string, string>>(scored.Count);
            foreach (KeyValuePair<long, Dictionary<string, string>> kv in scored) list.Add(kv.Value);
            return list;
        }

        /// <summary>第一条匹配记录的某个属性；失败返回空串。</summary>
        private static string Query(string cls, string prop)
        {
            try
            {
                using (System.Management.ManagementObjectSearcher searcher =
                    new System.Management.ManagementObjectSearcher("SELECT " + prop + " FROM " + cls))
                using (System.Management.ManagementObjectCollection results = searcher.Get())
                {
                    foreach (System.Management.ManagementObject o in results)
                    {
                        using (o)
                        {
                            object v = o[prop];
                            if (v == null) continue;
                            return Convert.ToString(v, CultureInfo.InvariantCulture);
                        }
                    }
                }
            }
            catch (Exception) { }
            return "";
        }
    }
}


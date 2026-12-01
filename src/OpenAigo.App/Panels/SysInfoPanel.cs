// SysInfoPanel — 硬件信息页，版面逐条照官方样式表还原，直接消费强类型 HardwareSpec。

using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows;

using OpenAigo.Core;
using OpenAigo.Hardware;

namespace OpenAigo.App
{
    /// <summary>硬件信息页及其模态窗体：八个类目、分组键值表。</summary>
    public partial class SysInfoPanel : Window
    {
        private static readonly string[] Keys = new string[] {
            "cpu", "gpu", "motherboard", "memory", "disk", "monitor", "network", "audio" };

        private static readonly string[] Labels = new string[] {
            "device.cpu", "device.gpu", "device.board", "device.memory", "device.hardDrive",
            "device.monitor", "device.netCard", "device.soundCard" };

        private readonly List<SysInfoMenuItem> _menuItems = new List<SysInfoMenuItem>();
        private readonly List<InfoRow> _rows = new List<InfoRow>();
        private HardwareSpec _spec;
        private string _selected = "cpu";
        private volatile bool _loading;

        public SysInfoPanel() : this(null, false) { }

        public SysInfoPanel(Window owner) : this(owner, false) { }

        public SysInfoPanel(Window owner, bool synchronous)
        {
            InitializeComponent();
            Window resolved = Ui.ResolveOwner(owner);
            if (resolved != null) Owner = resolved;

            for (int i = 0; i < Keys.Length; i++)
                _menuItems.Add(new SysInfoMenuItem(Keys[i], Lang.T(Labels[i]), Select));
            Menu.ItemsSource = _menuItems;

            Select("cpu");
            if (synchronous) { Load(); Render(); }
            else Reload();
        }

        /// <summary>重新取一次数据并重画（页面每次显示时调用）。</summary>
        public void Refresh()
        {
            Reload();
        }

        /// <summary>切换语言后刷新菜单项与全部行标签。</summary>
        public void Relocalize()
        {
            for (int i = 0; i < _menuItems.Count && i < Labels.Length; i++)
                _menuItems[i].Label = Lang.T(Labels[i]);
            Render();
        }

        public void SelectTab(string key)
        {
            for (int i = 0; i < Keys.Length; i++)
                if (Keys[i] == key) { Select(key); return; }
        }

        private void Select(string key)
        {
            _selected = key;
            for (int i = 0; i < _menuItems.Count; i++)
                _menuItems[i].Selected = _menuItems[i].Key == key;
            Render();
            Scroller.ScrollToTop();
        }

        private void Reload()
        {
            HardwareSpec cached;
            if (SysInfo.TryGetCachedDetailsSpec(out cached))
            {
                _spec = cached;
                _loading = false;
                Render();
                return;
            }
            _loading = true;
            Render();
            Thread t = new Thread(delegate ()
            {
                try { Load(); }
                catch (Exception) { _spec = null; }
                finally { _loading = false; }
                try
                {
                    if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
                        Dispatcher.BeginInvoke((Action)delegate { Render(); });
                }
                catch (Exception) { }
            });
            t.IsBackground = true;
            t.Start();
        }

        private void Load()
        {
            _spec = SysInfo.DetailsSpec();
        }

        private void Render()
        {
            _rows.Clear();
            if (_spec == null || !_spec.HasAnyData)
            {
                if (_loading)
                {
                    AddGroup(LabelOf(_selected));
                    AddRow(Lang.T("状态"), Lang.T("正在读取硬件信息…"));
                    MarkLastPair();
                }
                else
                {
                    AddGroup(Lang.T("没有读到硬件信息"));
                    AddRow(Lang.T("原因"), Lang.T("硬件信息读取失败"));
                    MarkLastPair();
                }
            }
            else
            {
                RenderCategory(_selected, _spec);
            }
            Body.ItemsSource = null;
            Body.ItemsSource = _rows;
        }

        private void RenderCategory(string cat, HardwareSpec spec)
        {
            switch (cat)
            {
                case "cpu":
                    RenderSingle(cat, spec.Cpu, false);
                    break;
                case "motherboard":
                    RenderSingle(cat, spec.Motherboard, false);
                    break;
                case "memory":
                    RenderSingle(cat, spec.MemorySummary, false);
                    RenderList(cat, spec.MemoryModules, true);
                    break;
                case "gpu":
                    RenderList(cat, spec.Gpus, false);
                    break;
                case "disk":
                    RenderList(cat, spec.Disks, false);
                    break;
                case "monitor":
                    RenderList(cat, spec.Monitors, false);
                    break;
                case "network":
                    RenderList(cat, spec.Networks, false);
                    break;
                case "audio":
                    RenderList(cat, spec.Audios, false);
                    break;
                default:
                    RenderEmptyCategory(cat);
                    break;
            }
        }

        private void RenderSingle(string category, Dictionary<string, string> fields, bool module, int indexSuffix = 0)
        {
            if (fields == null || fields.Count == 0)
            {
                if (!module) RenderEmptyCategory(category);
                return;
            }
            string title;
            if (!fields.TryGetValue("title", out title) || string.IsNullOrWhiteSpace(title))
                title = indexSuffix > 0 ? LabelOf(category) + " " + indexSuffix : LabelOf(category);
            AddGroup(string.IsNullOrWhiteSpace(title) ? "—" : title.Trim());

            int schema = SchemaIndex(category, module);
            if (schema < 0) return;

            string[][] rows = RowSchema[schema];
            for (int i = 0; i < rows.Length; i++)
            {
                string value = "";
                for (int k = 0; k < rows[i].Length; k++)
                {
                    string raw;
                    if (fields.TryGetValue(rows[i][k], out raw) && !string.IsNullOrWhiteSpace(raw))
                    {
                        value = raw.Trim();
                        break;
                    }
                }
                AddRow(Lang.T(RowKey(category, module, i)), value.Length == 0 ? "—" : value);
            }
            MarkLastPair();
        }

        private void RenderList(string category, List<Dictionary<string, string>> items, bool module)
        {
            if (items == null || items.Count == 0)
            {
                if (!module) RenderEmptyCategory(category);
                return;
            }
            for (int idx = 0; idx < items.Count; idx++)
                RenderSingle(category, items[idx], module, items.Count > 1 ? idx + 1 : 0);
        }

        private void RenderEmptyCategory(string category)
        {
            AddGroup(LabelOf(category));
            AddRow(Lang.T("状态"), Lang.T("本机未提供该类目硬件信息"));
            MarkLastPair();
        }

        private string LabelOf(string key)
        {
            for (int i = 0; i < Keys.Length; i++)
                if (Keys[i] == key) return Lang.T(Labels[i]);
            return key;
        }

        private static readonly string[][][] RowSchema = new string[][][]
        {
            // cpu
            new string[][] {
                new string[] { "ProcessorCount" },
                new string[] { "NumberOfCores" },
                new string[] { "NumberOfLogicalProcessors" },
                new string[] { "Name" },
                new string[] { "MaxClockSpeed", "CurrentClockSpeed" },
                new string[] { "ProcessorId" },
                new string[] { "BrandName", "Name" },
                new string[] { "Manufacturer" },
                new string[] { "Tdp" },
                new string[] { "SocketDesignation" },
                new string[] { "CpuCores", "NumberOfCores" },
                new string[] { "CpuLogical", "NumberOfLogicalProcessors" },
                new string[] { "LfmMhz" },
                new string[] { "RatedMhz" },
                new string[] { "TurboMhz" } },
            // gpu
            new string[][] {
                new string[] { "VideoProcessor" },
                new string[] { "AdapterRAM" },
                new string[] { "Name" } },
            // motherboard
            new string[][] {
                new string[] { "Manufacturer" },
                new string[] { "Chipset", "Product" } },
            // memory（总览行）
            new string[][] {
                new string[] { "Total" },
                new string[] { "TotalMb" },
                new string[] { "ChannelsSupported" },
                new string[] { "ChannelsActive" } },
            // memory1（每条内存条）
            new string[][] {
                new string[] { "DeviceLocator" },
                new string[] { "Capacity" },
                new string[] { "MemoryType" },
                new string[] { "Speed" },
                new string[] { "Manufacturer" },
                new string[] { "PartNumber" } },
            // disk
            new string[][] {
                new string[] { "Model" },
                new string[] { "SerialNumber" },
                new string[] { "Size" },
                new string[] { "SizeMb" } },
            // monitor
            new string[][] {
                new string[] { "Name" },
                new string[] { "Manufacturer" },
                new string[] { "SerialNumber" },
                new string[] { "Resolution" } },
            // network
            new string[][] {
                new string[] { "Name" },
                new string[] { "AdapterType" },
                new string[] { "MACAddress" },
                new string[] { "Speed" } },
            // audio
            new string[][] {
                new string[] { "Name" },
                new string[] { "AudioHwId" },
                new string[] { "CodecName", "Manufacturer" },
                new string[] { "CodecHwId" } },
        };

        private static int SchemaIndex(string category, bool module)
        {
            switch (category)
            {
                case "cpu": return 0;
                case "gpu": return 1;
                case "motherboard": return 2;
                case "memory": return module ? 4 : 3;
                case "disk": return 5;
                case "monitor": return 6;
                case "network": return 7;
                case "audio": return 8;
                default: return -1;
            }
        }

        private static string RowKey(string category, bool module, int index)
        {
            string prefix = module ? "memory1Item" : category + "Item";
            return "SystemSpecification." + prefix + (index + 1);
        }

        private void MarkLastPair()
        {
            if (_rows.Count == 0) return;
            InfoRow last = _rows[_rows.Count - 1];
            if (last.Kind == "pair")
                _rows[_rows.Count - 1] = new InfoRow("pair-last", last.Text, last.Key, last.Value);
        }

        private void AddGroup(string text)
        {
            _rows.Add(new InfoRow("group", text, null, null));
        }

        private void AddRow(string key, string value)
        {
            if (value == null || value.Length == 0) return;
            _rows.Add(new InfoRow("pair", null, key, value));
        }
    }
}

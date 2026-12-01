// SerialPanel —— 官方的 设备信息 页（路由 /serial）。
//
// 版式来自 Index-ad91d232.css（组件作用域 data-v-688c8d84 与 data-v-b3047ddb）和
// Index-e6d37966.js 里的渲染函数。页面骨架在 SerialPanel.xaml，一张设备卡在
// DeviceCardView.xaml，而 store 接线与控制命令的收发留在这个文件里。

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;

using OpenAigo.Core;
using OpenAigo.Hardware;
using OpenAigo.Render;
using OpenAigo.Transport;

namespace OpenAigo.App
{
    /// <summary>设备信息页：store 里每台设备一张卡。</summary>
    public partial class SerialPanel : UserControl
    {
        private Window _owner;
        private Dictionary<string, object> _store;
        private string _fallbackDpi;
        private Action<string> _editTheme;
        private Action _flashFirmware;
        private Action<string> _notify;
        private Action _persistStore;
        private bool? _usbPresent;
        private string _liveSn;
        private readonly List<DeviceCardView> _rows = new List<DeviceCardView>();

        public SerialPanel()
        {
            InitializeComponent();
            PreviewImage.Source = Ui.Image("device-preview.png");
            TitleText.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
            EmptyText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
            EmptyText.Text = Lang.T("未检测到设备连接");
        }

        /// <summary>把页面接到当前 store 和窗口提供的动作上。</summary>
        public void Attach(Window owner, Dictionary<string, object> store, string fallbackDpi,
            Action<string> editTheme, Action flashFirmware, Action<string> notify = null, Action persistStore = null)
        {
            _owner = owner;
            _store = store;
            _fallbackDpi = fallbackDpi;
            _editTheme = editTheme;
            _flashFirmware = flashFirmware;
            _notify = notify;
            _persistStore = persistStore;
            Reload();
        }

        /// <summary>按当前语言重贴固定文案与现有设备卡文案。</summary>
        public void Localize()
        {
            TitleText.Text = Lang.T("serial.deviceList");
            EmptyText.Text = Lang.T("未检测到设备连接");
            for (int i = 0; i < _rows.Count; i++)
                _rows[i].Localize();
        }

        /// <summary>按当前 USB 连接状态与 store 里的 <c>devicesInfo</c> 重建设备卡。</summary>
        public void Reload()
        {
            // 未确认 USB 在线前不闪现历史设备卡，等异步探测结果决定。
            if (_usbPresent == true) RebuildCards();
            CheckUsbPresenceAsync();
        }

        /// <summary>由主窗口 WM_DEVICECHANGE 或推流重连事件触发，实时响应 USB 热插拔。</summary>
        public void OnUsbPresenceChanged(bool present)
        {
            _usbPresent = present;
            if (!present)
            {
                _liveSn = null;
                CardHost.Children.Clear();
                _rows.Clear();
                EmptyHost.Visibility = Visibility.Visible;
                CardScroller.Visibility = Visibility.Collapsed;
                return;
            }
            RebuildCards();
            ProbeLiveState();
        }

        private void RebuildCards()
        {
            CardHost.Children.Clear();
            _rows.Clear();

            bool allowShow = _usbPresent == true;
            Dictionary<string, object> devices = allowShow ? J.Get(_store, "devicesInfo") : null;
            if (devices != null)
            {
                if (!string.IsNullOrEmpty(_liveSn) && devices.ContainsKey(_liveSn))
                {
                    Dictionary<string, object> liveDev = J.Obj(devices[_liveSn]);
                    if (liveDev != null) CardHost.Children.Add(BuildCard(_liveSn, liveDev));
                }
                else
                {
                    // 尚未拿到实机 SN 时最多展示第一台历史记录（避免列出多台已拔掉的离线旧设备）。
                    foreach (KeyValuePair<string, object> kv in devices)
                    {
                        if (kv.Key.StartsWith("VID", StringComparison.Ordinal)) continue;
                        Dictionary<string, object> dev = J.Obj(kv.Value);
                        if (dev == null) continue;
                        CardHost.Children.Add(BuildCard(kv.Key, dev));
                        break;
                    }
                }
            }

            bool any = CardHost.Children.Count > 0;
            EmptyHost.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
            CardScroller.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        }

        private void CheckUsbPresenceAsync()
        {
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                bool present = false;
                try
                {
                    present = Hid.Enumerate(Streamer.DefaultVid, Streamer.DefaultPid).Count > 0;
                }
                catch (Exception) { present = false; }
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    OnUsbPresenceChanged(present);
                }));
            });
        }

        private void ProbeLiveState()
        {
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                bool ok;
                string error;
                Dictionary<string, object> state = Ctl.Send(new string[0], out ok, out error);
                if (state == null) return;
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (_usbPresent == false) return;
                    string sn = EnsureLiveDeviceRow(state);
                    Apply(FindCard(sn), state, false);
                }));
            });
        }

        private DeviceCardView FindCard(string sn)
        {
            if (!string.IsNullOrEmpty(sn))
            {
                for (int i = 0; i < _rows.Count; i++)
                    if (string.Equals(_rows[i].Serial, sn, StringComparison.Ordinal)) return _rows[i];
            }
            return _rows.Count > 0 ? _rows[0] : null;
        }

        /// <summary>按实时 conn 回包定位或创建当前在线设备的条目，并返回其 SN。</summary>
        private string EnsureLiveDeviceRow(Dictionary<string, object> state)
        {
            if (_store == null || state == null) return _liveSn;
            Dictionary<string, object> devices = J.Get(_store, "devicesInfo");
            if (devices == null)
            {
                devices = new Dictionary<string, object>();
                _store["devicesInfo"] = devices;
            }
            string sn = J.Str(state, "sn");
            if (sn.Length == 0) sn = J.Str(state, "serial");
            if (sn.Length == 0) sn = "AIGO-USB";
            bool created = false;
            if (!devices.ContainsKey(sn))
            {
                Dictionary<string, object> dev = new Dictionary<string, object>();
                if (!string.IsNullOrEmpty(_fallbackDpi)) dev["dpi"] = _fallbackDpi;
                RotationSpec rot = RotationSpec.Resolve(dev, _fallbackDpi);
                dev["waterBlockScreenBrightness"] = J.Num(state, "brightness", 100);
                dev["waterBlockScreenRotate"] = rot.HardwareToUi((int)J.Num(state, "degree", 270));
                dev["timeout"] = J.Num(state, "timeout", 60);
                devices[sn] = dev;
                created = true;
            }
            bool changed = !string.Equals(_liveSn, sn, StringComparison.Ordinal);
            _liveSn = sn;
            if (changed || created || _rows.Count == 0) RebuildCards();
            if (created && _persistStore != null) _persistStore();
            return sn;
        }

        private FrameworkElement BuildCard(string sn, Dictionary<string, object> dev)
        {
            DeviceCardView card = new DeviceCardView();
            card.Serial = sn;
            RotationSpec rotation = RotationSpec.Resolve(dev, _fallbackDpi);
            int storedRotate = (int)J.Num(dev, "waterBlockScreenRotate", rotation.Min);
            card.Show(ProductName(sn, dev), DpiText(dev),
                (int)J.Num(dev, "waterBlockScreenBrightness", 100),
                rotation.StoredRotateToHardware(storedRotate),
                (int)J.Num(dev, "timeout", 60),
                rotation);

            card.BrightnessChanged += delegate(int v) { Send(card, "brightness", v.ToString(CultureInfo.InvariantCulture), null, null); };
            card.RotateChanged += delegate(int v)
            {
                Send(card, "rotate", card.Rotation.UiToHardware(v).ToString(CultureInfo.InvariantCulture), null, null);
            };
            // recovery 会把设备的 osdState/mode 复位成 0，同时标记板载背景失效以便重连后自动补传当前主题背景。
            card.ResetRequested += delegate
            {
                if (Device.Session != null) Device.Session.InvalidateBackground();
                SendBatch(card, new string[] { "recovery=", "osd=1", "mode=1" }, Lang.T("setting.sendCommand"), false);
            };
            card.EditThemeRequested += delegate { if (_editTheme != null) _editTheme(card.Serial); };
            card.SleepRequested += delegate
            {
                if (Device.Session != null) Device.Session.Pause();
                Send(card, "power", "suspend", Lang.T("setting.sendCommand"), true);
            };
            card.AwakeRequested += delegate
            {
                if (Device.Session != null) Device.Session.Resume();
                Send(card, "power", "resume", Lang.T("setting.sendCommand"), false);
            };
            card.TimeoutRequested += delegate(int v) { Send(card, "timeout", v.ToString(CultureInfo.InvariantCulture), Lang.T("setting.sendCommand"), null); };
            card.FirmwareRequested += delegate { if (_flashFirmware != null) _flashFirmware(); };

            _rows.Add(card);
            return card;
        }

        private string DpiText(Dictionary<string, object> dev)
        {
            object raw = dev.ContainsKey("dpi") ? dev["dpi"] : null;
            string text = raw as string;
            if (!string.IsNullOrEmpty(text)) return Lang.T("serial.resolution") + ": " + text;

            double dpi = J.Num(dev, "dpi");
            if (dpi > 0)
                return Lang.T("serial.resolution") + ": "
                    + dpi.ToString("0", CultureInfo.InvariantCulture) + "X"
                    + J.Num(dev, "height", 462).ToString("0", CultureInfo.InvariantCulture);
            // 官方这个标签的值来自设备状态上报；本编辑器没拿到时退回主题画布尺寸。
            return _fallbackDpi == null ? "" : Lang.T("serial.resolution") + ": " + _fallbackDpi;
        }

        /// <summary>固件上报的板卡代号对应的官方产品名。</summary>
        private static string ProductName(string sn, Dictionary<string, object> dev)
        {
            Dictionary<string, object> config = J.Get(dev, "deviceConfig");
            string code = config == null ? "" : J.Str(config, "code");
            switch (code)
            {
                case "C03P02S1099": return "星璨 大岚 屏显版";
                case "C0TP02S1099": return "星璨 辰 屏显版";
                case "C03P04S0600": return "星璨 岚 屏显版";
                case "C03P05S0273": return "冰魄 R360";
                case "C03P06S0340": return "星璨 S360";
            }
            string name = J.Str(dev, "name");
            if (name.Length > 0) return name;
            // 没有型号名就显示设备序列号，官方在同样情况下这一格是空的。
            return sn;
        }

        // ------------------------------------------------------------- 收发

        private void Send(DeviceCardView card, string cmd, string value, string toastMessage, bool? sleepingAfter)
        {
            string set = value == null ? cmd + "=" : cmd + "=" + value;
            SendBatch(card, new string[] { set }, toastMessage, sleepingAfter);
        }

        private void SendBatch(DeviceCardView card, string[] sets, string toastMessage, bool? sleepingAfter)
        {
            if (card == null || card.IsBusy) return;
            string targetSn = card.Serial;
            card.SetBusy(true);
            // 放到后台线程执行 HID 收发，避免慢应答或上传背景期间卡死 WPF 界面线程。
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                bool ok;
                string error;
                Dictionary<string, object> after = Ctl.Send(sets, out ok, out error);
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    card.SetBusy(false);
                    // 命令在途若发生过 Reload/热插拔重建卡片，始终按 SN 找回当前活卡片避免更新孤儿实例。
                    DeviceCardView liveCard = FindCard(targetSn) ?? card;
                    if (liveCard != card) liveCard.SetBusy(false);
                    if (after == null)
                    {
                        RevertCardFromStore(liveCard);
                        Ui.Message(_owner, Lang.T("theme.tips"), error == null ? Lang.T("theme.dialogTitle.reqTimeOut") : error);
                        return;
                    }
                    if (sleepingAfter.HasValue) liveCard.SetSleeping(sleepingAfter.Value);
                    Apply(liveCard, after, true);
                    if (!string.IsNullOrEmpty(toastMessage) && _notify != null) _notify(toastMessage);
                }));
            });
        }

        /// <summary>HID 命令失败/超时时把滑杆与超时选项回滚到 store 中最后一次确认值。</summary>
        private void RevertCardFromStore(DeviceCardView card)
        {
            if (card == null || _store == null) return;
            Dictionary<string, object> devices = J.Get(_store, "devicesInfo");
            Dictionary<string, object> dev = devices != null && !string.IsNullOrEmpty(card.Serial)
                ? J.Get(devices, card.Serial) : null;
            if (dev == null) return;
            card.Brightness.SetValue((int)J.Num(dev, "waterBlockScreenBrightness", 100));
            int storedRotate = (int)J.Num(dev, "waterBlockScreenRotate", card.Rotation.Min);
            card.Rotate.SetValue(card.Rotation.HardwareToUi(card.Rotation.StoredRotateToHardware(storedRotate)));
            card.ApplyTimeout((int)J.Num(dev, "timeout", 60));
        }

        /// <summary>只把设备回包镜像到对应 SN 的那一张卡和 store 节点，并按需持久化到 store.json。</summary>
        private void Apply(DeviceCardView target, Dictionary<string, object> after, bool persist)
        {
            if (target == null || after == null) return;
            string replySn = J.Str(after, "sn");
            if (!string.IsNullOrEmpty(replySn) && !string.Equals(replySn, target.Serial, StringComparison.Ordinal))
            {
                DeviceCardView matched = FindCard(replySn);
                if (matched != null) target = matched;
            }

            Dictionary<string, object> devices = J.Get(_store, "devicesInfo");
            double brightness = J.Num(after, "brightness", 100);
            int degree = (int)J.Num(after, "degree", 270);
            int timeout = (int)J.Num(after, "timeout", 60);

            int uiAngle = target.Rotation.HardwareToUi(degree);
            target.Brightness.SetValue((int)brightness);
            target.Degree = degree;
            target.Rotate.SetValue(uiAngle);
            target.ApplyTimeout(timeout);

            Dictionary<string, object> dev = devices == null ? null : J.Get(devices, target.Serial);
            if (dev != null)
            {
                dev["waterBlockScreenBrightness"] = (int)Math.Round(brightness);
                dev["waterBlockScreenRotate"] = uiAngle;
                dev["timeout"] = timeout;
                if (persist && _persistStore != null) _persistStore();
            }
        }
    }
}

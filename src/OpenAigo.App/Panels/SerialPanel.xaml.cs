// SerialPanel —— 官方的 设备信息 页（路由 /serial）。
//
// 版式来自 Index-ad91d232.css（组件作用域 data-v-688c8d84 与 data-v-b3047ddb）和
// Index-e6d37966.js 里的渲染函数。页面骨架在 SerialPanel.xaml，一张设备卡在
// DeviceCardView.xaml，而 store 接线与控制命令的收发留在这个文件里。

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

using OpenAigo.Core;
using OpenAigo.Hardware;
using OpenAigo.Render;
using OpenAigo.Transport;
using DeviceControl = OpenAigo.Transport.Control;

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
        private Action<string, Dictionary<string, object>> _persistStore;
        private bool? _usbPresent;
        private string _liveSn;
        private readonly HashSet<string> _busySerials = new(StringComparer.OrdinalIgnoreCase);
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
            Action<string> editTheme, Action flashFirmware, Action<string> notify = null,
            Action<string, Dictionary<string, object>> persistStore = null)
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
                Dictionary<string, object> state = Ctl.ReadState();
                if (state == null) return;
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (_usbPresent == false) return;
                    string sn = EnsureLiveDeviceRow(state);
                    DeviceCardView card = FindCard(sn);
                    if (card?.IsBusy == false) Apply(card, state, false);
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
            return string.IsNullOrEmpty(sn) && _rows.Count > 0 ? _rows[0] : null;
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
            string sn = DeviceControl.DeviceSerial(state);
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
            if (created) _persistStore?.Invoke(sn, J.Get(devices, sn));
            return sn;
        }

        private FrameworkElement BuildCard(string sn, Dictionary<string, object> dev)
        {
            DeviceCardView card = new DeviceCardView();
            card.Serial = sn;
            card.SetBusy(_busySerials.Contains(sn));
            RotationSpec rotation = RotationSpec.Resolve(dev, _fallbackDpi);
            int storedRotate = (int)J.Num(dev, "waterBlockScreenRotate", rotation.Min);
            card.Show(ProductName(sn, dev), DpiText(dev),
                (int)J.Num(dev, "waterBlockScreenBrightness", 100),
                rotation.StoredRotateToHardware(storedRotate),
                (int)J.Num(dev, "timeout", 60),
                rotation);

            card.BrightnessChanged += value => Send(card, "brightness", "brightness", value);
            card.RotateChanged += value => Send(card, "rotate", "degree", card.Rotation.UiToHardware(value));
            card.ResetRequested += () => Recover(card);
            card.EditThemeRequested += () => _editTheme?.Invoke(card.Serial);
            card.SleepRequested += () => SetManualPower(card, true);
            card.AwakeRequested += () => SetManualPower(card, false);
            card.TimeoutRequested += value => Send(card, "timeout", "timeout", value);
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

        private async void Send(DeviceCardView card, string cmd, string stateKey, int value)
        {
            if (card.IsBusy)
            {
                RevertCardFromStore(card);
                return;
            }
            string target = card.Serial;
            if (!Begin(card)) return;
            CommandResult reply = await Task.Run(() => Ctl.Send(cmd, value.ToString(CultureInfo.InvariantCulture), target));
            DeviceCardView live = Finish(card);
            if (live == null) return;
            if (!reply.Ok) { ReportFailure(live, reply); return; }
            Apply(live, new Dictionary<string, object> { [stateKey] = (double)value }, true);
        }

        private async void SetManualPower(DeviceCardView card, bool sleeping)
        {
            Streamer session = Device.Session;
            if (session == null || !Begin(card)) return;
            CommandResult reply = await session.SetPausedAsync(PauseReason.Manual, sleeping, card.Serial);
            DeviceCardView live = Finish(card);
            if (live == null) return;
            if (!reply.Ok) { ReportFailure(live, reply); return; }
            live.SetSleeping(sleeping);
        }

        private async void Recover(DeviceCardView card)
        {
            Streamer session = Device.Session;
            if (session == null || !Begin(card)) return;
            Streamer.RecoveryResult result = await session.RecoverAsync(card.Serial);
            DeviceCardView live = Finish(card);
            if (result.State != null && DeviceControl.DeviceSerial(result.State) == card.Serial)
                Apply(live, result.State, true);
            if (!result.Confirmed)
            {
                ReportFailure(live, result.Reply);
                return;
            }
            live?.SetSleeping(session.ManuallyPaused);
            _notify?.Invoke(result.Synchronized ? Lang.T("serial.hasSendResetCode") : Lang.T("serial.resetSyncPending"));
        }

        private bool Begin(DeviceCardView card)
        {
            if (!_busySerials.Add(card.Serial)) return false;
            card.SetBusy(true);
            return true;
        }

        private DeviceCardView Finish(DeviceCardView original)
        {
            _busySerials.Remove(original.Serial);
            original.SetBusy(false);
            DeviceCardView live = FindCard(original.Serial);
            live?.SetBusy(false);
            return live;
        }

        private void ReportFailure(DeviceCardView card, CommandResult reply)
        {
            RevertCardFromStore(card);
            Ui.Message(_owner, Lang.T("theme.tips"), Ctl.ErrorText(reply));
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
            var changed = new Dictionary<string, object>();
            if (after.ContainsKey("brightness"))
            {
                int brightness = (int)Math.Round(J.Num(after, "brightness", 100));
                target.Brightness.SetValue(brightness);
                changed["waterBlockScreenBrightness"] = brightness;
            }
            if (after.ContainsKey("degree"))
            {
                target.Degree = (int)J.Num(after, "degree", 270);
                int uiAngle = target.Rotation.HardwareToUi(target.Degree);
                target.Rotate.SetValue(uiAngle);
                changed["waterBlockScreenRotate"] = uiAngle;
            }
            if (after.ContainsKey("timeout"))
            {
                int timeout = (int)J.Num(after, "timeout", 60);
                target.ApplyTimeout(timeout);
                changed["timeout"] = timeout;
            }
            Dictionary<string, object> dev = J.Get(J.Get(_store, "devicesInfo"), target.Serial);
            if (dev == null || changed.Count == 0) return;
            foreach (var field in changed) dev[field.Key] = field.Value;
            if (persist) _persistStore?.Invoke(target.Serial, changed);
        }
    }
}

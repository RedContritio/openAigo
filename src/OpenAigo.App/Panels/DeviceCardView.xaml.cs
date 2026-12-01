// 设备信息页里的一张卡片：版式在 DeviceCardView.xaml，这里持状态并把每个控件
// 转成一个事件，具体发什么命令由页面决定。

using System;
using System.Collections.Generic;
using System.Windows.Controls;
using OpenAigo.Core;

namespace OpenAigo.App
{
    /// <summary>
    /// 对齐官方设备页 Index-e6d37966.js 的旋转刻度规则 Q(e) 及主进程 devicesConfigs：
    ///   · 1:1 方屏/圆屏 → 0°/90°/180°/270° 四档（step 90）
    ///   · 非 1:1 宽/长条屏 → 按 enableScreenRotationAlgorithm / screenRotation / isSwitchDirection
    ///     决定 0°/180° 或 90°/270° 两档（step 180）；开启旋转算法时按官方偏移
    ///     hw = (ui + screenRotation) % 360、ui = (hw - screenRotation + 360) % 360 映射
    ///     （例如 C03P02S1099/1920×462 原生 screenRotation=270：UI 0° 对应硬件 270，UI 180° 对应硬件 90）。
    /// </summary>
    public sealed class RotationSpec
    {
        public int Min { get; private set; }
        public int Max { get; private set; }
        public int Step { get; private set; }
        public string[] Marks { get; private set; }
        private readonly int _offset;

        private RotationSpec(int min, int max, int step, string[] marks, int offset)
        {
            Min = min;
            Max = max;
            Step = step;
            Marks = marks;
            _offset = NormalizeRightAngle(offset);
        }

        public static RotationSpec Resolve(Dictionary<string, object> dev, string fallbackDpi)
        {
            Dictionary<string, object> cfg = dev == null ? null : J.Get(dev, "deviceConfig");
            string ratio = cfg == null ? "" : J.Str(cfg, "screenRatio").Trim();
            string status = cfg == null ? "" : J.Str(cfg, "screenStatus").Trim();
            bool isSquare = string.Equals(ratio, "1:1", StringComparison.OrdinalIgnoreCase)
                || string.Equals(status, "round", StringComparison.OrdinalIgnoreCase);

            if (!isSquare)
            {
                int w = 0, h = 0;
                if (cfg != null)
                {
                    w = (int)Math.Round(J.Num(cfg, "screenWidth", 0));
                    h = (int)Math.Round(J.Num(cfg, "screenHeight", 0));
                }
                if (w <= 0 || h <= 0)
                {
                    string dpi = dev == null ? "" : J.Str(dev, "dpi");
                    if (dpi.Length == 0) dpi = fallbackDpi ?? "";
                    ThemeLibrary.TryParseDpi(dpi, out w, out h);
                }
                if (w > 0 && h > 0 && w == h) isSquare = true;
            }

            bool hasCfg = cfg != null;
            bool enableAlgo = !hasCfg || !cfg.ContainsKey("enableScreenRotationAlgorithm")
                || J.Bool(cfg, "enableScreenRotationAlgorithm");

            if (isSquare)
            {
                int sqBase = hasCfg && cfg.ContainsKey("screenRotation")
                    ? NormalizeRightAngle((int)Math.Round(J.Num(cfg, "screenRotation", 0)))
                    : 0;
                return new RotationSpec(0, 270, 90, new string[] { "0°", "90°", "180°", "270°" },
                    enableAlgo ? sqBase : 0);
            }

            bool switched = dev != null && J.Bool(dev, "isSwitchDirection");
            // 官方 devicesConfigs 中所有非 1:1 长条/宽屏（C03P02S1099 / C0TP02S1099 / C03P04S0600）
            // 的默认原生方向均为 screenRotation = 270。
            int baseRot = hasCfg && cfg.ContainsKey("screenRotation")
                ? NormalizeRightAngle((int)Math.Round(J.Num(cfg, "screenRotation", 270)))
                : 270;
            bool portraitNative = baseRot == 90 || baseRot == 270;

            if (enableAlgo)
            {
                if (switched)
                    return new RotationSpec(90, 270, 180, new string[] { "90°", "270°" }, baseRot);
                return new RotationSpec(0, 180, 180, new string[] { "0°", "180°" }, baseRot);
            }

            bool use90_270 = switched != portraitNative;
            if (use90_270)
                return new RotationSpec(90, 270, 180, new string[] { "90°", "270°" }, 0);
            return new RotationSpec(0, 180, 180, new string[] { "0°", "180°" }, 0);
        }

        public int UiToHardware(int uiAngle)
        {
            int snapped = SnapUi(uiAngle);
            return ((snapped + _offset) % 360 + 360) % 360;
        }

        public int HardwareToUi(int hwDegree)
        {
            int unshifted = ((hwDegree - _offset) % 360 + 360) % 360;
            if (Step == 90) return NormalizeRightAngle(unshifted);
            return AngularDist(unshifted, Max) < AngularDist(unshifted, Min) ? Max : Min;
        }

        /// <summary>
        /// 把 store.json 中的 <c>waterBlockScreenRotate</c> 转成硬件角度：
        /// 官方存的是 UI 刻度（如 0/180），兼容旧版误存的硬件角度（如 270/90）。
        /// </summary>
        public int StoredRotateToHardware(int storedValue)
        {
            int norm = NormalizeRightAngle(storedValue);
            if (Step == 90 || norm == Min || norm == Max) return UiToHardware(norm);
            return norm;
        }

        private int SnapUi(int uiAngle)
        {
            int norm = NormalizeRightAngle(uiAngle);
            if (Step == 90) return norm;
            return AngularDist(norm, Max) < AngularDist(norm, Min) ? Max : Min;
        }

        private static int NormalizeRightAngle(int angle)
        {
            int norm = ((angle % 360) + 360) % 360;
            return (int)Math.Round(norm / 90.0) * 90 % 360;
        }

        private static int AngularDist(int a, int b)
        {
            int d = Math.Abs(a - b) % 360;
            return d > 180 ? 360 - d : d;
        }
    }

    public partial class DeviceCardView : UserControl
    {
        public DeviceCardView()
        {
            InitializeComponent();
            Rotation = RotationSpec.Resolve(null, "1920X462");
            Brightness.Configure(10, 100, 1, null);
            Rotate.Configure(Rotation.Min, Rotation.Max, Rotation.Step, Rotation.Marks);
            Brightness.Changed += delegate(int v) { Raise(BrightnessChanged, v); };
            Rotate.Changed += delegate(int v) { Raise(RotateChanged, v); };
        }

        private string _dpiRaw = "";

        public string Serial { get; set; }

        public bool IsBusy { get; private set; }

        public RotationSpec Rotation { get; private set; }

        public void SetSleeping(bool sleeping)
        {
            SleepMask.Visibility = sleeping ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
        }

        public void SetBusy(bool busy)
        {
            IsBusy = busy;
            BusyMask.Visibility = busy ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
        }

        public void Localize()
        {
            if (!string.IsNullOrEmpty(_dpiRaw))
                DpiText.Text = Lang.T("serial.resolution") + ": " + _dpiRaw;
            BrightnessTitle.Text = Lang.T("serial.screenBrightnessControl");
            AngleTitle.Text = Lang.T("serial.screenAngleControl");
            ResetButton.Content = Lang.T("serial.reset");
            EditButton.Content = Lang.T("theme.themeEdit");
            SleepButton.Content = Lang.T("setting.sleep");
            AwakeButton.Content = Lang.T("setting.awake");
            FirmwareButton.Content = Lang.T("setting.firmwareUpdate");
            FirmwareButton.ToolTip = Lang.T("固件升级已禁用（芯片烧录工具为闭源组件）");
            ApplyTimeout(TimeoutValue);
        }

        public event Action<int> BrightnessChanged;

        /// <summary>转屏滑条动了；按屏幕比例可能为 0/180、90/270 或 0/90/180/270。</summary>
        public event Action<int> RotateChanged;

        public event Action ResetRequested;

        public event Action EditThemeRequested;

        public event Action SleepRequested;

        public event Action AwakeRequested;

        /// <summary>切换超时关屏设置；参数是切换后的值（0 或 60）。</summary>
        public event Action<int> TimeoutRequested;

        public event Action FirmwareRequested;

        /// <summary>设备上报的屏幕旋转角度。</summary>
        public int Degree { get; set; }

        /// <summary>设备上报的关屏超时秒数；0 表示永不关。</summary>
        public int TimeoutValue { get; set; }

        public void Show(string product, string dpi, int brightness, int degree, int timeout,
                         RotationSpec rotation = null)
        {
            if (rotation != null)
            {
                Rotation = rotation;
                Rotate.Configure(rotation.Min, rotation.Max, rotation.Step, rotation.Marks);
            }
            ProductText.Text = product;
            ProductText.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
            _dpiRaw = dpi ?? "";
            int colon = _dpiRaw.IndexOf(':');
            if (colon >= 0) _dpiRaw = _dpiRaw.Substring(colon + 1).Trim();
            DpiText.Text = dpi;
            DpiText.SetResourceReference(TextBlock.ForegroundProperty, "DeviceCardDpiFg");

            BrightnessTitle.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
            AngleTitle.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");

            Brightness.SetValue(brightness);
            Degree = degree;
            Rotate.SetValue(Rotation.HardwareToUi(degree));
            TimeoutValue = timeout;
            Localize();
        }

        /// <summary>把设备自己报的超时值镜像进这个字段。</summary>
        public void ApplyTimeout(int timeout)
        {
            TimeoutValue = timeout;
            TimeoutCloseLabel.Text = Lang.T("setting.timeoutClose");
            TimeoutKeepLabel.Text = Lang.T("setting.timeoutNotClose");
            TimeoutCloseLabel.SetResourceReference(TextBlock.ForegroundProperty, timeout != 0 ? "AccentSecondary" : "TextSecondary");
            TimeoutKeepLabel.SetResourceReference(TextBlock.ForegroundProperty, timeout == 0 ? "AccentSecondary" : "TextSecondary");
            TimeoutCloseItem.Tag = timeout != 0 ? "Selected" : null;
            TimeoutKeepItem.Tag = timeout == 0 ? "Selected" : null;
            TimeoutText.Text = timeout == 0
                ? Lang.T("setting.timeoutNotClose")
                : Lang.T("setting.timeoutClose");
        }

        private void OnReset(object sender, System.Windows.RoutedEventArgs e) { Raise(ResetRequested); }

        private void OnEditTheme(object sender, System.Windows.RoutedEventArgs e) { Raise(EditThemeRequested); }

        private void OnSleep(object sender, System.Windows.RoutedEventArgs e) { Raise(SleepRequested); }

        private void OnAwake(object sender, System.Windows.RoutedEventArgs e) { Raise(AwakeRequested); }

        private void OnFirmware(object sender, System.Windows.RoutedEventArgs e) { Raise(FirmwareRequested); }

        private void OnPickTimeoutClose(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            TimeoutPopup.IsOpen = false;
            ApplyTimeout(60);
            Raise(TimeoutRequested, 60);
        }

        private void OnPickTimeoutKeep(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            TimeoutPopup.IsOpen = false;
            ApplyTimeout(0);
            Raise(TimeoutRequested, 0);
        }

        private static void Raise(Action handler)
        {
            if (handler != null) handler();
        }

        private static void Raise(Action<int> handler, int value)
        {
            if (handler != null) handler(value);
        }
    }
}

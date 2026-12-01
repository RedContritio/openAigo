// 重构前红灯护栏测试集：逐条复现第 2 轮 Hydregon 对抗审查检出的架构/布局/渲染/协议/本地化缺陷。
// 预期在旧架构（commit d39d270）上全部 FAIL（红灯），随分阶段架构重构逐项转绿（PASS）。

using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OpenAigo.App;
using OpenAigo.Core;
using OpenAigo.Hardware;
using OpenAigo.Render;
using OpenAigo.Transport;

namespace OpenAigo.Tests
{
    internal static class RefactorGuardrails
    {
        private static bool _wpfReady;

        private static void EnsureWpfApp()
        {
            if (_wpfReady) return;
            _wpfReady = true;
            if (Application.Current == null)
            {
                Application app = new Application();
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                app.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri("/openAigo;component/Themes/styles.xaml", UriKind.Relative)
                });
            }
        }

        private static void Assert(bool cond, string message)
        {
            Program.Assert(cond, message);
        }

        private static T FindVisualChild<T>(DependencyObject root, string name = null) where T : DependencyObject
        {
            if (root == null) return null;
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(root, i);
                if (child is T match && (name == null || (child is FrameworkElement fe && fe.Name == name)))
                    return match;
                T nested = FindVisualChild<T>(child, name);
                if (nested != null) return nested;
            }
            return null;
        }

        public static void RunAll(Action<string, Action> run)
        {
            run("[护栏-UI] ColorPicker SV色域底色必须是纯色相(H,1,1)而非双倍叠加S/V", TestColorPickerPureHueField);
            run("[护栏-UI] DeviceCardView + SliderBar 在200px高与980px最小窗宽下零纵横溢出", TestDeviceCardNoOverflow);
            run("[护栏-UI] SliderBar 进度条圆角必须通过Geometry真正裁切", TestSliderBarTrueRoundedClip);
            run("[护栏-UI] SysInfoDialog 在MinHeight=700下底部零裁切", TestSysInfoDialogFitsMinHeight);
            run("[护栏-UI] BackdropDialog 1:1双列不折行且无纯黑不透明遮底", TestBackdropDialogSquareGridAndNoBlackMask);
            run("[护栏-UI] HomeView ApplyScreenShape 必须同步内层胶囊圆角", TestHomeViewDrawerShape);
            run("[护栏-UI] MessageDialog/NameDialog 必须支持Enter/Esc键盘确认与取消", TestDialogDefaultAndCancelKeys);
            run("[护栏-UI] EditorWindow 在MinHeight=700下PreviewBox+Center+Ops总高不得超界", TestEditorWindowFitsMinHeight);
            run("[护栏-UI] OverviewPanel 水泵0RPM时必须回退显示CPU风扇转速", TestOverviewPumpZeroFallback);
            run("[护栏-渲染] Renderer.ReadOpacity(1) 必须保持完全不透明而非1%隐形", TestRendererOpacityOneFullOpaque);
            run("[护栏-渲染] DrawProcessBar 低占比圆角不得溢到外轨圆角之外", TestProcessBarLowFractionNoCornerBleed);
            run("[护栏-协议] Proto.ToReport 超1024B帧拒绝静默截断且Unescape严守切片边界", TestProtoOversizeAndUnescapeBounds);
            run("[护栏-存储] ThemeLibrary.NewId 在JS安全整数范围内且ReadDeviceState不串设备圆屏", TestThemeIdAndMultiDeviceIsolation);
            run("[护栏-素材] MediaLib.Import 按(hash,dpi)去重且不返回已删除死路径", TestMediaLibDpiAndExistsDedup);
            run("[护栏-本地化] 全仓库 Lang.T 键必须全部在 strings.tsv / aliases.tsv 注册", TestLocalizationKeysCoverage);
            run("[架构-传输] Link.ClassifyIncoming 3路入站分流(遥测/块确认/命令应答)", TestLinkClassifyIncomingDemux);
            run("[架构-采集] Metrics 4路独立过期时间戳与磁盘列表原子替换", TestMetricsPerSourceFreshness);
            run("[架构-编辑] DocumentSession 延迟Undo提交对无变动点击零污染", TestDocumentSessionDeferredUndoNoOp);
            run("[架构-硬件] HardwareSpec MT/s速率格式与零硬编码中文序列化", TestHardwareSpecTransferRateAndNoChinese);
            run("[架构-裁剪] Crop 归一化缩放联动与受限句柄锚定不漂移", TestCropNormalizedResizeAndAnchorClamp);
            run("[协议-P0] 文件标志、严格回执与新 Ack0 门槛", TestFileTransferAckAndStatus);
            run("[推流-P0] 文件提交、图片 HUD 补传及空背景", TestTransportThemeCommit);
            run("[推流-P0] 背景重试耗尽与过期请求", TestFileFailureAndSupersededSwitch);
            run("[恢复-P0] 拒绝保留状态与独占重连重放", TestExclusiveRecovery);
            run("[设备-P1] 电源顺序、HUD 意图与动态保活", TestPowerAndKeepalive);
            run("[推流-P1] HUD 保存保留排队的背景更换意图", TestRefreshKeepsPendingBackground);
            run("[推流-P2] 整帧合成、热切换与实时回退", TestRealtimeSessionAndFallback);
            run("[界面-P1/P2] 取消选背景与推流模式选择", TestStreamModeSettingsAndCancel);
            run("[回归-P0] 开机自启任务XML关闭72小时强杀与电池限制", TestStartupTaskXmlNoTimeoutNoBatteryKill);
            run("[回归-P0] SingleInstance 幂等释放与激活/退出IPC", TestSingleInstanceIdempotentAndIpc);
            run("[回归-P0] StoreFile 主文件损坏自动从.bak恢复与并发共享读", TestStoreFileBackupRecoveryAndSharedLoad);
            run("[回归-P0] J.Num拒绝NaN/Infinity与渲染器极端值/单控件隔离", TestJsonAndRendererExtremeValueIsolation);
            run("[回归-P0] ZIP导入清理缺失背景路径/条数上限与Previews防穿越", TestZipImportSafetyAndPathSanitization);
            run("[回归-P1] 中文字体英文族名双语解析与视频裁剪边界钳制", TestCjkFontResolutionAndVideoCropClamp);
            run("[回归-P1] 舞台z-order命中/圆弧1:1缩放与官方类型名归一化", TestStageZOrderArcResizeAndOfficialKinds);
            run("[回归-P1] 克隆与导入预设主题剥离preset标记可正常删除", TestPresetCloneAndImportDeletable);
            run("[回归-P1] OverviewPanel过期/NaN防护与Metrics切温标清曲线", TestOverviewStaleNanAndMetricsChartTempUnit);
            run("[回归-P2] app.manifest保持纯ASCII且声明PerMonitorV2", TestManifestAsciiAndPerMonitorV2);
            run("[主题-UI] 双主题(官方紫色/蓝白色)键对齐、即时换肤与图标重着色", TestAppThemeSwitchingAndParity);
            run("[交互-UI] 控件信息步进器、颜色标签、开关与九宫格矢量锚点", TestInspectorRedesignInteractions);
            run("[安装-核心] 单文件自安装判定、原子覆盖、快捷方式读写与CLI参数解析", TestSelfInstallerAndShellLink);
            run("[迁移-隔离] 独立AppData\\openAigo目录与官方主题深拷贝迁入幂等性", TestIsolatedAppDataAndOfficialMigration);
        }

        private static void TestColorPickerPureHueField()
        {
            EnsureWpfApp();
            // 传入黑色 rgba(0, 0, 0, 1) 或低饱和度深色，SV 面板底层 HueFill 仍必须是纯色相 (H, 1, 1)（高亮度、高饱和度）。
            ColorPicker picker = new ColorPicker(null, "rgba(10, 5, 5, 1)", null);
            var hueFill = picker.Window.FindName("HueFill") as System.Windows.Shapes.Rectangle;
            Assert(hueFill != null, "应找到 HueFill");
            SolidColorBrush brush = hueFill.Fill as SolidColorBrush;
            Assert(brush != null, "HueFill.Fill 应为 SolidColorBrush");
            System.Windows.Media.Color c = brush.Color;
            int maxChannel = Math.Max(c.R, Math.Max(c.G, c.B));
            int minChannel = Math.Min(c.R, Math.Min(c.G, c.B));
            Assert(maxChannel >= 250 && minChannel <= 5,
                string.Format("SV底色应为纯色相(max=255,min=0)，实际 RGB=({0},{1},{2}) — 双重叠加了S/V", c.R, c.G, c.B));
        }

        private static void TestDeviceCardNoOverflow()
        {
            EnsureWpfApp();
            DeviceCardView card = new DeviceCardView();
            card.Show("Test", "分辨率: 480X480", 80, 90, 60, RotationSpec.Resolve(null, "480X480"));

            // 先用无限高度 Measure 左列 StackPanel，测出真实无裁切需求高度（避免被外层 140px Grid 夹断）。
            SliderBar rotate = card.FindName("Rotate") as SliderBar;
            Assert(rotate != null, "应找到 Rotate SliderBar");
            FrameworkElement leftCol = VisualTreeHelper.GetParent(VisualTreeHelper.GetParent(rotate)) as FrameworkElement;
            Assert(leftCol != null, "应找到左列 StackPanel");
            leftCol.Measure(new System.Windows.Size(300, double.PositiveInfinity));
            Assert(leftCol.DesiredSize.Height <= 140.5,
                "设备卡左列真实所需高度 " + leftCol.DesiredSize.Height.ToString("0.0") + "px 超出卡身高度(140px)，角度刻度会被裁切");

            // 再测 980px 最小窗宽下横向总需求宽度（不加截断）是否超出卡片可用宽度 717px。
            double minCardWidth = 980 - 177 - 40 - 40 - 6;
            card.Measure(new System.Windows.Size(double.PositiveInfinity, 200));
            Assert(card.DesiredSize.Width <= minCardWidth + 0.5,
                "980px最小窗宽下设备卡所需最小宽度 " + card.DesiredSize.Width.ToString("0.0") + "px 超出可用宽度 " + minCardWidth.ToString("0.0") + "px");
        }

        private static void TestSliderBarTrueRoundedClip()
        {
            EnsureWpfApp();
            SliderBar bar = new SliderBar();
            bar.Configure(0, 100, 1, null);
            bar.SetValue(50);
            bar.Measure(new System.Windows.Size(300, 50));
            bar.Arrange(new Rect(0, 0, 300, 50));
            Border fill = bar.FindName("Fill") as Border;
            Assert(fill != null, "应找到 Fill");
            // WPF Border.CornerRadius 不裁切子元素：要么无子元素直接画圆角渐变背景，要么自带圆角 Geometry Clip。
            bool hasChild = fill.Child != null;
            bool hasRoundedClip = fill.Clip is RectangleGeometry rg && rg.RadiusX > 0 && rg.RadiusY > 0;
            Assert(!hasChild || hasRoundedClip,
                "SliderBar.Fill 内含矩形子元素却无圆角 RectangleGeometry Clip，WPF 会露出 90° 尖角");
        }

        private static void TestSysInfoDialogFitsMinHeight()
        {
            EnsureWpfApp();
            SysInfoPanel dlg = new SysInfoPanel(null);
            UIElement content = dlg.Content as UIElement;
            Assert(content != null, "SysInfoPanel 应有内容");
            double minContentH = 700 - 23; // EditorWindow MinHeight=700 - ChromeBar 23
            // 传入无限高测真实最小所需高度（避免被有限 Measure 夹断）。
            content.Measure(new System.Windows.Size(803, double.PositiveInfinity));
            Assert(content.DesiredSize.Height <= minContentH + 0.5,
                "SysInfoPanel 最小所需高度 " + content.DesiredSize.Height.ToString("0.0") + "px 超出最小内容区高度 " + minContentH + "px");
        }

        private static void TestBackdropDialogSquareGridAndNoBlackMask()
        {
            EnsureWpfApp();
            string tmpDir = Path.Combine(Path.GetTempPath(), "openaigo-bd-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpDir);
            try
            {
                string f1 = Path.Combine(tmpDir, "a.png");
                string f2 = Path.Combine(tmpDir, "b.png");
                using (Bitmap b = new Bitmap(8, 8)) { b.Save(f1, System.Drawing.Imaging.ImageFormat.Png); b.Save(f2, System.Drawing.Imaging.ImageFormat.Png); }

                Dictionary<string, object> store = new Dictionary<string, object>
                {
                    { MediaLib.StoreKey, new List<object>
                        {
                            new Dictionary<string, object> { { "name", "a.png" }, { "type", "PNG" }, { "path", f1 }, { "dpi", "480X480" }, { "ratio", "1:1" } },
                            new Dictionary<string, object> { { "name", "b.png" }, { "type", "PNG" }, { "path", f2 }, { "dpi", "480X480" }, { "ratio", "1:1" } }
                        }
                    }
                };
                BackdropPicker picker = new BackdropPicker(null, store, "480X480", "1:1", "");
                BackdropDialog dlg = (BackdropDialog)picker.Window;
                // 计算 ListBox 在默认窗宽下的内部视口宽度（Width - 16 OS 边框 - 20 Margin - 6 滚动条）
                double viewportW = dlg.Width - 16 - 20 - 6;
                Assert(picker.Rows.Count == 2, "应有 2 张 1:1 背景");
                double itemTotalW = picker.Rows[0].ItemWidth + picker.Rows[0].ItemMargin.Left + picker.Rows[0].ItemMargin.Right;
                Assert(itemTotalW * 2 <= viewportW,
                    string.Format("1:1 背景双列所需宽 {0:0}px > 默认视口宽 {1:0}px，将被迫折成单列", itemTotalW * 2, viewportW));

                // 检查 XAML 模板中不再把纯黑 #000000 的 mask Border 叠在透明图片正下方
                string xamlPath = Path.Combine(RepoRoot(), "src", "OpenAigo.App", "Dialogs", "BackdropDialog.xaml");
                string xaml = File.ReadAllText(xamlPath);
                Assert(xaml.IndexOf("x:Name=\"mask\" Background=\"#000000\"", StringComparison.Ordinal) < 0,
                    "BackdropDialog.xaml 不应将实心黑色 mask Border 渲染在 Image 下方（会导致透明图/加载中露出黑块）");
            }
            finally
            {
                try { Directory.Delete(tmpDir, true); } catch (Exception) { }
            }
        }

        private static void TestHomeViewDrawerShape()
        {
            EnsureWpfApp();
            HomeView view = new HomeView();
            view.ApplyScreenShape(false); // 方形屏
            Border drawer = view.FindName("ThemeDrawer") as Border;
            Assert(drawer != null, "应找到 ThemeDrawer");
            Border inner = drawer.Child as Border;
            Assert(inner != null, "ThemeDrawer 内层应为 Border");
            Assert(inner.CornerRadius.TopLeft <= 20,
                "方形屏调用 ApplyScreenShape(false) 后内层抽屉仍硬编码 CornerRadius=" + inner.CornerRadius.TopLeft);
        }

        private static void TestDialogDefaultAndCancelKeys()
        {
            EnsureWpfApp();
            MessageDialog md = new MessageDialog();
            NameDialog nd = new NameDialog();
            Button mOk = md.FindName("OkButton") as Button;
            Button mCancel = md.FindName("CancelButton") as Button;
            Button nOk = nd.FindName("OkButton") as Button;
            Button nCancel = nd.FindName("CancelButton") as Button;
            Assert(mOk != null && mCancel != null && mOk.IsDefault && mCancel.IsCancel,
                "无边框 MessageDialog 必须支持 Enter(IsDefault) 与 Esc(IsCancel)");
            Assert(nOk != null && nCancel != null && nOk.IsDefault && nCancel.IsCancel,
                "无边框 NameDialog 必须支持 Enter(IsDefault) 与 Esc(IsCancel)");
        }

        private static void TestEditorWindowFitsMinHeight()
        {
            string xamlPath = Path.Combine(RepoRoot(), "src", "OpenAigo.App", "Views", "EditorWindow.xaml");
            string xaml = File.ReadAllText(xamlPath);
            // PreviewBox 外套 Viewbox(DownOnly) 支持窄窗自适应缩放，顶部 Margin 与 MinHeight=700 对齐：
            // 23(Chrome) + top + 231(Preview) + 90(Center) + 340(Ops) <= 700
            Match m = Regex.Match(xaml, @"<Viewbox[^>]*Margin=""\d+,(\d+),\d+,\d+""[^>]*>\s*<Border\s+x:Name=""PreviewBox""", RegexOptions.Singleline);
            if (!m.Success)
                m = Regex.Match(xaml, @"x:Name=""PreviewBox""[^>]*Margin=""\d+,(\d+),\d+,\d+""", RegexOptions.Singleline);
            Assert(m.Success, "应找到 PreviewBox 或其外层 Viewbox 的 Margin");
            int topMargin = int.Parse(m.Groups[1].Value);
            int totalMinH = 23 + topMargin + 233 + 90 + 340;
            Assert(totalMinH <= 700,
                string.Format("EditorWindow 最小所需高 {0}px (PreviewBox top={1}) 超出 MinHeight=700px，底部 .ops 将被裁切", totalMinH, topMargin));
            Assert(xaml.Contains("x:Name=\"CanvasHost\" Stretch=\"Fill\""),
                "CanvasHost 应使用 Stretch=\"Fill\" 避免 BorderThickness 1px 造成左右竖向白条");
        }

        private static void TestOverviewPumpZeroFallback()
        {
            EnsureWpfApp();
            Metrics m = Metrics.Demo();
            m.PumpFan = 0;    // 闲置水泵接口报 0 RPM
            m.CpuFan = 1450;  // CPU 风扇实际 1450 RPM
            OverviewPanel panel = new OverviewPanel();
            panel.Attach(m);
            panel.Refresh();
            ContentControl host2 = panel.FindName("GaugeHost2") as ContentControl;
            Assert(host2 != null, "应找到 GaugeHost2");
            // 遍历查找数值 TextBlock，不应被 0 RPM 锁死，必须回退显示 1450。
            string allText = CollectTexts(host2.Content as DependencyObject);
            Assert(allText.IndexOf("1450", StringComparison.Ordinal) >= 0,
                "水泵报 0 RPM 时总览风扇仪表盘应按官方逻辑回退 CPU 风扇 1450，实际文本: " + allText);
        }

        private static string CollectTexts(DependencyObject root)
        {
            if (root == null) return "";
            List<string> parts = new List<string>();
            if (root is TextBlock tb && !string.IsNullOrEmpty(tb.Text)) parts.Add(tb.Text);
            if (root is Panel p)
            {
                foreach (UIElement child in p.Children) parts.Add(CollectTexts(child));
            }
            else if (root is ContentControl cc && cc.Content is DependencyObject d)
            {
                parts.Add(CollectTexts(d));
            }
            return string.Join(" ", parts);
        }

        private static void TestRendererOpacityOneFullOpaque()
        {
            Metrics m = Metrics.Demo();
            Dictionary<string, object> tp = Kinds.Template("text", 200, 100);
            tp["x"] = 10.0; tp["y"] = 10.0; tp["content"] = "██";
            tp["fontSize"] = 40.0; tp["textColor"] = "#ffffff";
            tp["opacity"] = 1.0; // 标准 0..1 满不透明度
            Dictionary<string, object> theme = new Dictionary<string, object>
            {
                { "width", 200.0 }, { "height", 100.0 },
                { "osd", new Dictionary<string, object>
                    {
                        { "widget", new List<object>
                            {
                                new Dictionary<string, object> { { "type", "text" }, { "property", new List<object> { tp } } }
                            }
                        }
                    }
                }
            };
            using (Bitmap bmp = Renderer.RenderTheme(theme, m))
            {
                int maxAlpha = 0;
                for (int y = 0; y < bmp.Height; y++)
                    for (int x = 0; x < bmp.Width; x++)
                        maxAlpha = Math.Max(maxAlpha, bmp.GetPixel(x, y).A);
                Assert(maxAlpha >= 200,
                    "opacity=1 应为 100% 不透明，实际最大 alpha=" + maxAlpha + "（被误当成 1% 透明度）");
            }
        }

        private static void TestProcessBarLowFractionNoCornerBleed()
        {
            Metrics m = Metrics.Demo();
            m.CpuUsage = 5; // 5% => fillW = 10px < 2*radius(40px)
            Dictionary<string, object> bp = Kinds.Template("bar", 200, 60);
            bp["x"] = 0.0; bp["y"] = 0.0; bp["width"] = 200.0; bp["height"] = 40.0;
            bp["cornerRadius"] = 20.0; // 半圆胶囊
            bp["bgColor"] = "rgba(0, 0, 255, 1)";
            bp["startColor"] = "#ff0000"; bp["endColor"] = "#ff0000";
            bp["source"] = "CPU Usage"; bp["minValue"] = 0.0; bp["maxValue"] = 100.0;
            bp["italicAngle"] = 0.0;
            Dictionary<string, object> theme = new Dictionary<string, object>
            {
                { "width", 200.0 }, { "height", 60.0 },
                { "osd", new Dictionary<string, object>
                    {
                        { "widget", new List<object>
                            {
                                new Dictionary<string, object> { { "type", "bar" }, { "property", new List<object> { bp } } }
                            }
                        }
                    }
                }
            };
            using (Bitmap bmp = Renderer.RenderTheme(theme, m))
            {
                // (2, 2) 在 20px 半径圆角外部（距圆心(20,20)距离约 25.4 > 20），绝不能有填充像素溢出！
                System.Drawing.Color cornerPx = bmp.GetPixel(2, 2);
                Assert(cornerPx.A == 0,
                    "低占比 ProcessBar 在外轨圆角外 (2,2) 处像素应透明，实际 ARGB=(" + cornerPx.A + "," + cornerPx.R + "," + cornerPx.G + "," + cornerPx.B + ")");
            }
        }

        private static void TestProtoOversizeAndUnescapeBounds()
        {
            // 1) ToReport 收到 >1024 字节帧必须抛 ArgumentException，不能静默截断尾部校验和 0x5A
            byte[] oversized = new byte[1100];
            bool threw = false;
            try { Proto.ToReport(oversized); }
            catch (ArgumentException) { threw = true; }
            Assert(threw, "Proto.ToReport 收到 >1024B 帧时必须拒绝而非静默截断");

            // 2) Unescape(raw, start, count) 不得越过 start+count 读取切片外字节
            byte[] buf = new byte[] { 0x41, 0x5B, 0x01 }; // 切片 [0..2) 末尾是孤立 0x5B，索引 2 在切片外
            byte[] un = Proto.Unescape(buf, 0, 2);
            Assert(un.Length == 2 && un[0] == 0x41 && un[1] == 0x5B,
                "Proto.Unescape 越过 start+count 误读了切片外字节");
        }

        private static void TestThemeIdAndMultiDeviceIsolation()
        {
            // 1) NewId 必须落在 JS Number.MAX_SAFE_INTEGER (9007199254740991) 以内（13位 Unix 毫秒）
            string id = ThemeLibrary.NewId(new List<object>());
            long parsed;
            Assert(long.TryParse(id, out parsed) && parsed > 1_000_000_000_000L && parsed <= 9_007_199_254_740_991L,
                "ThemeLibrary.NewId 应为 13 位 JS 安全整数毫秒时间戳，实际: " + id);

            // 2) ReadDeviceState 传目标矩形屏 SN 时，不得被另一台历史圆屏污染 roundScreen=true
            Dictionary<string, object> store = new Dictionary<string, object>
            {
                { "devicesInfo", new Dictionary<string, object>
                    {
                        { "VID_OLD", new Dictionary<string, object> { { "isRound", true }, { "currentThemeId", "bad" } } },
                        { "SN_ROUND", new Dictionary<string, object> { { "isRound", true }, { "currentThemeId", "t_round" } } },
                        { "SN_WIDE", new Dictionary<string, object> { { "isRound", false }, { "currentThemeId", "t_wide" } } }
                    }
                }
            };
            string activeId;
            bool round;
            ThemeLibrary.ReadDeviceState(store, out activeId, out round);
            Assert(activeId != "bad", "ReadDeviceState 不应把 VID* 历史键当成真实设备");
        }

        private static void TestMediaLibDpiAndExistsDedup()
        {
            string tmpDir = Path.Combine(Path.GetTempPath(), "openaigo-medialib-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpDir);
            try
            {
                string srcImg = Path.Combine(tmpDir, "sample.png");
                using (Bitmap b = new Bitmap(8, 8)) b.Save(srcImg, System.Drawing.Imaging.ImageFormat.Png);

                Dictionary<string, object> store = new Dictionary<string, object>();
                string mediaRoot = Path.Combine(tmpDir, "media");
                MediaEntry first = MediaLib.Import(store, srcImg, "1920X462", "320:77", out string err, mediaRoot);
                Assert(first != null && MediaLib.IsInsideDirectory(first.Path, mediaRoot), "首次导入应成功: " + err);
                MediaEntry second = MediaLib.Import(store, srcImg, "480X480", "1:1", out err, mediaRoot);
                Assert(second != null && second.Dpi == "480X480" && second.Path != first.Path,
                    "不同分辨率导入同内容应保留独立条目");
                File.Delete(first.Path);
                MediaEntry repaired = MediaLib.Import(store, srcImg, "1920X462", "320:77", out err, mediaRoot);
                Assert(repaired != null && repaired.Path == first.Path && File.Exists(repaired.Path),
                    "重复导入应修复已丢失的素材文件");
            }
            finally
            {
                try { Directory.Delete(tmpDir, true); } catch (Exception) { }
            }
        }

        private static void TestLocalizationKeysCoverage()
        {
            string root = RepoRoot();
            string langDir = Path.Combine(root, "src", "OpenAigo.App", "Lang");
            HashSet<string> known = new HashSet<string>(StringComparer.Ordinal);
            foreach (string file in new string[] { "strings.tsv", "aliases.tsv" })
            {
                string p = Path.Combine(langDir, file);
                if (!File.Exists(p)) continue;
                foreach (string line in File.ReadAllLines(p))
                {
                    if (string.IsNullOrWhiteSpace(line) || line.StartsWith("#")) continue;
                    string[] cols = line.Split('\t');
                    if (cols.Length > 0 && cols[0].Length > 0) known.Add(cols[0].Trim());
                }
            }

            Regex rx = new Regex(@"Lang\.T\(\s*""([^""]+)""\s*\)", RegexOptions.Compiled);
            List<string> missing = new List<string>();
            string appDir = Path.Combine(root, "src", "OpenAigo.App");
            foreach (string cs in Directory.GetFiles(appDir, "*.cs", SearchOption.AllDirectories))
            {
                string text = File.ReadAllText(cs);
                foreach (Match m in rx.Matches(text))
                {
                    string key = m.Groups[1].Value;
                    if (!known.Contains(key) && !missing.Contains(key))
                        missing.Add(key);
                }
            }
            Assert(missing.Count == 0,
                "发现 " + missing.Count + " 个未注册到 strings.tsv/aliases.tsv 的 Lang.T 键: "
                + string.Join(", ", missing.Take(8)));
        }

        private static void TestLinkClassifyIncomingDemux()
        {
            string tele;
            byte[] teleRep = DeviceReply(0, "{\"network\":{\"upload\":1}}");
            Assert(Link.ClassifyIncoming(teleRep, teleRep.Length, out tele) == Link.IncomingKind.Telemetry
                && tele != null && tele.StartsWith("{\"network\"", StringComparison.Ordinal),
                "含 {\"network\" 遥测报文应分流至 Telemetry 并提取 telemetryBody");

            byte[] blkRep = DeviceReply(0, "");
            Assert(Link.ClassifyIncoming(blkRep, blkRep.Length, out tele) == Link.IncomingKind.BlockAck,
                "AckNumber==0 且空包体应分流至 BlockAck");

            byte[] cmdRep = DeviceReply(7, "{\"status\":200}");
            Assert(Link.ClassifyIncoming(cmdRep, cmdRep.Length, out tele) == Link.IncomingKind.CommandReply,
                "带 AckNumber 的响应应分流至 CommandReply");

            byte[] jsonRep = DeviceReply(0, "{\"sn\":\"abc\"}");
            Assert(Link.ClassifyIncoming(jsonRep, jsonRep.Length, out tele) == Link.IncomingKind.CommandReply,
                "非遥测 JSON 响应应分流至 CommandReply");
        }

        private static void TestMetricsPerSourceFreshness()
        {
            Metrics m = new Metrics();
            m.CpuTemp = 55;
            m.Volume = 42;
            m.NetDownKbps = 128;
            m.MemLoad = 50;
            // 仅标记音频刷新，硬件/存储/网络应仍处于 Stale
            m.MarkAudioSampled();
            Assert(!m.AudioStale, "音频刷新后 AudioStale 应为 false");
            Assert(m.HwStale, "仅音频刷新不应清除 HwStale");
            Assert(m.StorageStale, "仅音频刷新不应清除 StorageStale");
            Assert(m.NetStale, "仅音频刷新不应清除 NetStale");
            Assert(m.Resolve("CPU Temperature") == "—", "HwStale 时 CPU 温度应降级为 —，实际 " + m.Resolve("CPU Temperature"));
            Assert(m.Resolve("Volume").Contains("42"), "AudioFresh 时音量应正常输出，实际 " + m.Resolve("Volume"));

            m.SetDriveLoad("C:", 40);
            m.SetDriveLoad("Z:", 90);
            m.ReplaceDriveLoads(new Dictionary<string, double> { { "C:", 42 } });
            m.MarkStorageSampled();
            Assert(m.Resolve("C:").Contains("42"), "C: 应更新为 42%，实际 " + m.Resolve("C:"));
            Assert(m.Resolve("Z:") == "—", "已移除的 Z: 盘不应残留旧读数，实际 " + m.Resolve("Z:"));
        }

        private static void TestDocumentSessionDeferredUndoNoOp()
        {
            DocumentSession doc = new DocumentSession();
            doc.Themes = new List<object> { ThemeLibrary.CreateBlank(new List<object>(), 1920, 462) };
            doc.OpenTheme(0);
            doc.Edit(delegate { doc.Theme["name"] = "v2"; });
            Assert(doc.UndoStep(), "应能撤销到 v1");
            Assert(doc.CanRedo, "撤销后 Redo 应非空");

            // 模拟点击控件但未拖拽（JSON 未变动）
            string before = doc.CaptureSnapshot();
            bool committedNoOp = doc.CommitSnapshot(before);
            Assert(!committedNoOp, "无实质变更不应提交撤销记录");
            Assert(!doc.CanUndo && doc.CanRedo, "无实质变更不得新增 Undo 或清空 Redo");

            // 模拟真正拖拽产生变更
            doc.Theme["name"] = "v3";
            bool committedReal = doc.CommitSnapshot(before);
            Assert(committedReal, "有变更时应提交撤销记录");
            Assert(doc.CanUndo && !doc.CanRedo, "实质变更后应入 Undo 并清空 Redo");
        }

        private static void TestHardwareSpecTransferRateAndNoChinese()
        {
            Assert(SysInfo.FormatMemoryTransferRate(6000) == "6000 MT/s",
                "DDR 内存等效传输速率应使用硬件准确单位 MT/s");
            HardwareSpec spec = new HardwareSpec();
            Assert(!spec.HasAnyData, "空 HardwareSpec.HasAnyData 应为 false");
            spec.MemoryModules.Add(new Dictionary<string, string>
            {
                { "title", "32 GB DDR5" },
                { "Speed", SysInfo.FormatMemoryTransferRate(6000) }
            });
            spec.MemorySummary["Total"] = "32 GB";
            Assert(spec.HasAnyData, "填充后 HasAnyData 应为 true");
            string json = SysInfo.SerializeHardwareSpec(spec);
            Assert(json.Contains("6000 MT/s"), "序列化 JSON 应包含 6000 MT/s");
            Assert(!json.Contains("无数据") && !json.Contains("显卡"), "硬件层序列化输出不应含硬编码中文");
        }

        private static void TestCropNormalizedResizeAndAnchorClamp()
        {
            // 在 800x400 图片区域内选定中心 50% 区域，归一化后投影到 400x200 区域应严格保持中心 50%
            Rect orig = new Rect(300, 150, 400, 200);
            Rect norm = Crop.NormalizeRect(orig, 100, 50, 800, 400);
            Rect projected = Crop.ProjectFromNormalized(norm, 50, 25, 400, 200);
            Assert(Math.Abs(projected.X - 150) < 0.01 && Math.Abs(projected.Y - 75) < 0.01
                && Math.Abs(projected.Width - 200) < 0.01 && Math.Abs(projected.Height - 100) < 0.01,
                "归一化裁剪框在窗口缩放后应精确保持相对选区，实际 " + projected);

            // 拖 nw 左上角超出左边界时，右下角 (Right=500, Bottom=350) 必须锚定不动
            Rect dragBox = new Rect(200, 150, 300, 200);
            Rect clamped = Crop.ClampConstrainedResize(dragBox, "nw", 600, 400, 1.5, 100, 50, 800, 400);
            Assert(Math.Abs(clamped.Right - dragBox.Right) < 0.01 && Math.Abs(clamped.Bottom - dragBox.Bottom) < 0.01,
                "nw 受限缩放越界时必须锚定右下角不漂移，实际 Right=" + clamped.Right + " Bottom=" + clamped.Bottom);
            Assert(clamped.X >= 100 - 0.01 && clamped.Y >= 50 - 0.01, "受限缩放不得越出图片左上边界");
        }

        private static byte[] DeviceReply(long ack, string body = "", string status = "1 200")
        {
            string header = $"{status}\r\nAckNumber={ack}\r\nContentLength={System.Text.Encoding.UTF8.GetByteCount(body)}\r\n\r\n";
            return Proto.ToReport(Proto.BuildFrame(System.Text.Encoding.UTF8.GetBytes(header + body)));
        }

        private static void TestFileTransferAckAndStatus()
        {
            const string success = """{"state":"success"}""";
            Assert(Proto.BackgroundFlag("a.MP4") == 0 && Proto.BackgroundFlag("a.PNG") == 2
                && Proto.BackgroundFlag("a.jpg") == 2 && Proto.BackgroundFlag("a.jpeg") == 2 && Proto.OsdFlag == 1,
                "视频、OSD 和静态背景应使用各自的线上标志");
            Assert(Link.DeclareTimeoutFor(TransferKind.Background) == 1500
                && Link.CommitTimeoutFor(TransferKind.Background) == 5000
                && Link.CommitTimeoutFor(TransferKind.Osd) == 400, "事务类别决定超时");
            foreach (string body in new[] { "{}", "true", "broken", """{"state":"failed"}""",
                """{"state":{"state":"success"}}""", """{"STATE":"success"}""" })
            {
                Assert(!Link.AcceptDeclare(body, "1 200", Link.ReplyError.None, true, out _),
                    "声明必须有明确 success");
                Assert(!Link.ClassifyCommit(body, "1 200", Link.ReplyError.None, true).Ok, "提交必须有明确 success");
            }
            Assert(!Link.ClassifyCommit(success, "1 2000", Link.ReplyError.None, true).Ok, "状态码必须精确解析");

            foreach (bool sendAck in new[] { true, false })
            {
                var requests = new ConcurrentQueue<string>();
                using var wroteBlocks = new ManualResetEventSlim();
                Link link = null;
                void Receive(byte[] report) => link.AcceptReport(report, report.Length);
                link = new Link(report =>
                {
                    string request = Proto.ReplyPayload(report, report.Length);
                    string name = request.Split(' ')[1];
                    requests.Enqueue(name);
                    long seq = long.Parse(Regex.Match(request, @"SeqNumber=(\d+)").Groups[1].Value,
                        System.Globalization.CultureInfo.InvariantCulture);
                    Receive(DeviceReply(seq + 1, success));
                    return true;
                }, reports =>
                {
                    Assert(reports.Count == 2 && reports.All(p => p[9] == Proto.ImageFlag), "背景的块携带 0x02");
                    wroteBlocks.Set();
                    return true;
                });
                using (link)
                {
                    Receive(DeviceReply(0));
                    var transfer = Task.Run(() => link.Transfer("a.png", new byte[1001], TransferKind.Background,
                        Proto.ImageFlag, false, timeoutOverrideMs: sendAck ? 1000 : 150));
                    Assert(wroteBlocks.Wait(1500), "声明成功后应写块");
                    Assert(!requests.Contains("transported"), "历史 Ack0 不得放行提交");
                    if (sendAck)
                    {
                        byte[] bad = DeviceReply(0);
                        int end = Array.LastIndexOf(bad, (byte)0x5a);
                        bad[end - 1] ^= 1;
                        Receive(bad);
                        Assert(link.BlockAcks == 1, "损坏校验的 Ack0 应丢弃");
                        Receive(DeviceReply(0));
                        Assert(transfer.GetAwaiter().GetResult().Ok, "新 Ack0 应触发提交");
                        Assert(requests.SequenceEqual(new[] { "transport", "transported" }), "文件事务顺序错误");
                    }
                    else
                    {
                        TransferResult result = transfer.GetAwaiter().GetResult();
                        Assert(!result.Ok && result.Stage == "block ACK" && result.Error == Link.ReplyError.Timeout
                            && result.TransportBroken, "无新 Ack0 应结束事务");
                        Receive(DeviceReply(0));
                        Assert(!link.Transfer("a.png", new byte[1], TransferKind.Background, Proto.ImageFlag, false).Ok
                            && requests.Count == 1, "失去同步的 Link 不能让迟到 Ack0 进入下一笔事务");
                    }
                }
            }

            Link control = null;
            control = new Link(report =>
            {
                string request = Proto.ReplyPayload(report, report.Length);
                string name = request.Split(' ')[1];
                long seq = long.Parse(Regex.Match(request, @"SeqNumber=(\d+)").Groups[1].Value,
                    System.Globalization.CultureInfo.InvariantCulture);
                byte[] reply = name == "brightness" ? DeviceReply(seq + 1)
                    : name == "rotate" ? DeviceReply(seq + 1, """{"reason":"拒绝"}""", "1 400") : null;
                if (reply != null) control.AcceptReport(reply, reply.Length);
                return true;
            }, _ => true);
            using (control)
            {
                Assert(control.Execute("brightness", """{"value":30}""", 100).Ok, "空正文 200 应确认亮度");
                CommandResult reject = control.Execute("rotate", """{"degree":90}""", 100);
                Assert(!reject.Ok && reject.StatusCode == 400 && reject.Body.Contains("拒绝")
                    && reject.Error == Link.ReplyError.ProtocolError, "400 应保留状态和 UTF-8 正文");
                CommandResult timeout = control.Execute("timeout", """{"value":0}""", 30);
                Assert(!timeout.Ok && timeout.StatusCode == 0 && timeout.Error == Link.ReplyError.Timeout,
                    "无回包应分类为超时");
                Assert(control.PushFrame(new byte[10], false) == ""
                    && control.Transfer("a.osd", new byte[1], TransferKind.Osd, Proto.OsdFlag, false).TransportBroken,
                    "实时裸块和文件 ACK 不应共用同一接收队列");
            }
        }

        private sealed record FilePush(string Name, TransferKind Kind, byte Flag, byte[] Data);
        private sealed class SessionLink : IDeviceLink
        {
            public const string State = """{"sn":"test-panel","OS":"RTOS","mode":1,"osdState":1,"timeout":0,"realtimeBufSize":16384}""";
            public ConcurrentQueue<string> Trace { get; } = new();
            public ConcurrentQueue<FilePush> Files { get; } = new();
            public ConcurrentQueue<byte[]> Frames { get; } = new();
            public volatile Func<string, string, CommandResult> Command;
            public volatile Func<FilePush, TransferResult> FileResult;
            public bool IsAlive { get; private set; } = true;
            public string DevicePath => "offline-hid";

            public CommandResult Execute(string cmd, string json, int timeoutMs, bool anyAck = false, string method = "POST")
            {
                Trace.Enqueue(method + " " + cmd + " " + json);
                return Command?.Invoke(cmd, json) ?? Ack(cmd == "conn" ? State : "");
            }

            public TransferResult Transfer(string fileName, byte[] data, TransferKind kind, byte flag, bool verbose,
                Action<int, int> onBlockProgress = null, int timeoutOverrideMs = 0)
            {
                var file = new FilePush(fileName, kind, flag, data);
                Trace.Enqueue(kind == TransferKind.Background ? "background" : "HUD");
                Files.Enqueue(file);
                return FileResult?.Invoke(file) ?? new TransferResult { Ok = true, Stage = "commit" };
            }

            public string PushFrame(byte[] data, bool verbose)
            {
                Trace.Enqueue("JPEG");
                Frames.Enqueue(data);
                return "";
            }

            public void CancelPending() { }
            public void Dispose() { IsAlive = false; Trace.Enqueue("close"); }
        }

        private static CommandResult Ack(string body = "") => new("1 200", body, Link.ReplyError.None);
        private static CommandResult Reject() => new("1 400", "", Link.ReplyError.ProtocolError);
        private static void Await(Func<bool> ready, string message, int timeout = 4200) =>
            Assert(SpinWait.SpinUntil(ready, timeout), message);

        private static string PngFixture(string dir, string name, System.Drawing.Color color)
        {
            string path = Path.Combine(dir, name);
            using var bmp = new Bitmap(64, 32);
            using (Graphics g = Graphics.FromImage(bmp)) g.Clear(color);
            File.WriteAllBytes(path, Streamer.EncodePng(bmp));
            return path;
        }

        private static Dictionary<string, object> PanelTheme(string id, string path, string text = "")
        {
            var widgets = new List<object>();
            if (text.Length > 0)
                widgets.Add(new Dictionary<string, object>
                {
                    ["type"] = "text",
                    ["property"] = new List<object> { new Dictionary<string, object>
                    {
                        ["content"] = text, ["x"] = 2, ["y"] = 1, ["fontSize"] = 15, ["color"] = "#ffffff"
                    } }
                });
            return new Dictionary<string, object>
            {
                ["id"] = id, ["width"] = 64, ["height"] = 32,
                ["background"] = new Dictionary<string, object> { ["path"] = path },
                ["osd"] = new Dictionary<string, object> { ["widget"] = widgets }
            };
        }

        private static string WriteThemes(string dir, params Dictionary<string, object>[] themes)
        {
            string store = Path.Combine(dir, "store.json");
            File.WriteAllText(store, Json.Write(new Dictionary<string, object>
            {
                ["customizationTheme"] = themes.Cast<object>().ToList()
            }, false));
            return store;
        }

        private static void TestTransportThemeCommit()
        {
            string dir = Directory.CreateTempSubdirectory("openAigo-txn-").FullName;
            try
            {
                string a = PngFixture(dir, "a.png", System.Drawing.Color.Red);
                string b = PngFixture(dir, "b.png", System.Drawing.Color.Blue);
                string store = WriteThemes(dir, PanelTheme("a", a), PanelTheme("b", b),
                    PanelTheme("none", ""), PanelTheme("missing", Path.Combine(dir, "missing.jpg")));
                var link = new SessionLink();
                int modeWrites = 0;
                link.Command = (cmd, _) => cmd == "conn" ? Ack("""{"sn":"test-panel","OS":"RTOS","mode":0,"timeout":0}""")
                    : cmd == "mode" && ++modeWrites == 1 ? Reject() : Ack();
                using var streamer = new Streamer(store, 30, new Metrics(), () => link, TimeSpan.Zero);
                var progress = new ConcurrentQueue<string>();
                streamer.OnProgress = p => progress.Enqueue(p.Stage);
                streamer.ApplyTheme("a");
                Await(() => streamer.Current == "a" && progress.Contains("done"), "确认背景、mode、HUD 后才提交 A");
                string[] first = link.Trace.ToArray();
                Assert(first.SequenceEqual(new[] { "POST conn ", """POST power {"event":"resume"}""",
                    "background", """POST mode {"value":1}""", """POST mode {"value":1}""", "HUD" }),
                    "没有预清帧，mode=400 后只重试 mode");

                link.FileResult = push => push.Kind == TransferKind.Background ? new TransferResult { Ok = true, Stage = "commit" }
                    : new TransferResult { Stage = "commit", Status = "1 200", Unverified = true };
                streamer.ApplyTheme("b");
                Await(() => link.Files.Count >= 4 && streamer.LastError?.StartsWith("HUD:", StringComparison.Ordinal) == true,
                    "图片背景成功后必须补发字节相同的 HUD");
                Assert(streamer.Current == "a", "空 200 HUD 不得推进 Current");
                Assert(progress.Count(p => p == "done") == 1, "空 200 HUD 不得报告完成");
                FilePush[] pushed = link.Files.ToArray();
                Assert(pushed[2].Kind == TransferKind.Background && pushed[2].Flag == Proto.ImageFlag
                    && pushed[1].Data.SequenceEqual(pushed[3].Data), "图片态必须补发旧字节相同的当前 HUD");
                link.FileResult = null;
                Await(() => streamer.Current == "b", "新 HUD 应快速重试");
                Assert(link.Files.Count(p => p.Kind == TransferKind.Background) == 2, "HUD 重试不得重新上传背景");
                Assert(link.Trace.Count(t => t.Contains("POST mode", StringComparison.Ordinal)) == 2, "已确认 mode=1 后不重设");

                int beforeMissing = link.Files.Count;
                streamer.ApplyTheme("missing");
                Await(() => streamer.LastError?.StartsWith("background missing:", StringComparison.Ordinal) == true,
                    "素材路径缺失应报告独立错误");
                Assert(streamer.Current == "b" && link.Files.Count == beforeMissing, "缺失路径不得被当作空背景");
                streamer.ApplyTheme("none");
                Await(() => streamer.Current == "none", "无背景应实际提交黑色背景再提交 HUD");
                Assert(link.Files.Count(p => p.Kind == TransferKind.Background) == 3, "无背景需要经过真实传输");
            }
            finally { Directory.Delete(dir, true); }
        }

        private static void TestFileFailureAndSupersededSwitch()
        {
            string dir = Directory.CreateTempSubdirectory("openAigo-switch-").FullName;
            try
            {
                string a = PngFixture(dir, "a.png", System.Drawing.Color.Red);
                string b = PngFixture(dir, "b.png", System.Drawing.Color.Blue);
                string store = WriteThemes(dir, PanelTheme("a", a, "A"), PanelTheme("b", b, "B"),
                    PanelTheme("c", b, "C"));
                var link = new SessionLink();
                using var streamer = new Streamer(store, 30, new Metrics(), () => link, TimeSpan.Zero);
                var progress = new ConcurrentQueue<string>();
                streamer.OnProgress = p => progress.Enqueue(p.Stage);
                streamer.ApplyTheme("a");
                Await(() => streamer.Current == "a", "A 背景和 HUD 应已确认");
                link.FileResult = push => push.Kind == TransferKind.Background
                    ? new TransferResult { Stage = "commit", Unverified = true, Status = "1 200" }
                    : new TransferResult { Ok = true, Stage = "commit" };
                streamer.ApplyTheme("b");
                Await(() => progress.Contains("error"), "背景失败应达到重试上限并报告");
                Assert(link.Trace.Count(t => t == "background") == 1 + Streamer.MaxBgAttempts
                    && link.Trace.Count(t => t == "HUD") == 1 && streamer.Current == "a",
                    "未确认新背景时不能发送或确认 B HUD");

                link.FileResult = push =>
                {
                    if (push.Kind == TransferKind.Background) streamer.ApplyTheme("c");
                    return new TransferResult { Ok = true, Stage = "commit" };
                };
                streamer.ApplyTheme("b");
                Await(() => streamer.Current == "c", "经过的 B 背景确认后应发与之配对的最新版 C HUD");
                Assert(link.Trace.Count(t => t == "background") == 2 + Streamer.MaxBgAttempts
                    && link.Trace.Count(t => t == "HUD") == 2, "不得发送被覆盖的 B HUD 或重新上传相同背景");
            }
            finally { Directory.Delete(dir, true); }
        }

        private static void TestPowerAndKeepalive()
        {
            string dir = Directory.CreateTempSubdirectory("openAigo-power-").FullName;
            try
            {
                var theme = PanelTheme("a", "", "OLD");
                string store = WriteThemes(dir, theme);
                var link = new SessionLink();
                link.Command = (cmd, body) => cmd == "conn" ? Ack(SessionLink.State)
                    : cmd == "power" && body.Contains("lock-screen", StringComparison.Ordinal) ? Reject() : Ack();
                using var streamer = new Streamer(store, 30, new Metrics(), () => link, TimeSpan.Zero);
                streamer.ApplyTheme("a");
                Await(() => streamer.Current == "a", "开始推流");
                int first = link.Files.Count;
                Assert(!SpinWait.SpinUntil(() => link.Files.Count > first, 450), "timeout=0 不应重发静态 HUD");
                Assert(streamer.Execute("timeout", """{"value":1}""", 100).Ok, "空 200 接受 timeout");
                Await(() => link.Files.Count > first, "timeout 改为非零后应按实际周期重发", 1000);
                Assert(streamer.Execute("timeout", """{"value":0}""", 100).Ok, "timeout 可以热更新回 0");
                Assert(link.Trace.Count(t => t == "POST conn ") == 1, "控制命令确认后不附带 conn");
                Assert(Streamer.KeepaliveInterval(0) == TimeSpan.Zero
                    && Streamer.KeepaliveInterval(1) < TimeSpan.FromSeconds(1)
                    && Streamer.KeepaliveInterval(60) == TimeSpan.FromSeconds(20), "保活区间应短于实际超时");

                int start = link.Trace.Count;
                Task<CommandResult> sleep = streamer.SetPausedAsync(PauseReason.SystemSuspend, true);
                Task<CommandResult> locked = streamer.SetPausedAsync(PauseReason.Lock, true);
                Task<CommandResult> systemWake = streamer.SetPausedAsync(PauseReason.SystemSuspend, false);
                Task.WaitAll(sleep, locked, systemWake);
                Assert(streamer.Paused, "系统唤醒仍应保留锁屏暂停");
                Assert(link.Trace.Skip(start).SequenceEqual(new[] { """POST power {"event":"suspend"}""",
                    """POST power {"event":"lock-screen"}""", """POST power {"event":"suspend"}""" }),
                    "事件应保序尝试锁屏命令并于拒绝时回退");
                Assert(streamer.SetPausedAsync(PauseReason.Lock, false).GetAwaiter().GetResult().Ok && !streamer.Paused,
                    "解锁确认后应恢复推流");
                Assert(link.Trace.Contains("""POST power {"event":"unlock-screen"}"""), "优先发送解锁命令");

                Assert(streamer.SetPausedAsync(PauseReason.Manual, true).GetAwaiter().GetResult().Ok, "手动休眠确认");
                int paused = link.Files.Count;
                string draft = PngFixture(dir, "draft.png", System.Drawing.Color.Blue);
                WriteThemes(dir, PanelTheme("a", draft, "NEW"));
                streamer.RefreshHud("a");
                Assert(!SpinWait.SpinUntil(() => link.Files.Count != paused, 150) && streamer.ManuallyPaused,
                    "HUD 刷新不应解除手动暂停");
                streamer.SetPausedAsync(PauseReason.Manual, false).GetAwaiter().GetResult();
                Await(() => link.Files.Count > paused, "确认唤醒后应用新 HUD");
                Assert(link.Files.Count(p => p.Kind == TransferKind.Background) == 1,
                    "HUD 刷新应保留已请求的背景");
            }
            finally { Directory.Delete(dir, true); }
        }

        private static void TestRefreshKeepsPendingBackground()
        {
            string dir = Directory.CreateTempSubdirectory("openAigo-intents-").FullName;
            try
            {
                string a = PngFixture(dir, "a.png", System.Drawing.Color.Red);
                string b = PngFixture(dir, "b.png", System.Drawing.Color.Blue);
                string draft = PngFixture(dir, "draft.png", System.Drawing.Color.Green);
                string store = WriteThemes(dir, PanelTheme("a", a, "OLD"));
                var link = new SessionLink();
                var commits = new ConcurrentQueue<Streamer.ThemeCommit>();
                using var streamer = new Streamer(store, 30, new Metrics(), () => link, TimeSpan.Zero);
                streamer.OnThemeCommitted = commits.Enqueue;
                streamer.ApplyTheme("a");
                Await(() => commits.Count == 1, "A 的初始版本应已提交");
                streamer.SetPausedAsync(PauseReason.Manual, true).GetAwaiter().GetResult();
                streamer.ChangeBackground("a", background: new Dictionary<string, object> { ["path"] = b });
                WriteThemes(dir, PanelTheme("a", draft, "NEW"));
                streamer.RefreshHud("a");
                streamer.SetPausedAsync(PauseReason.Manual, false).GetAwaiter().GetResult();
                Await(() => commits.Count == 2, "HUD 保存不能吞掉新背景的确认事件");
                FilePush[] backgrounds = link.Files.Where(p => p.Kind == TransferKind.Background).ToArray();
                Assert(backgrounds.Length == 2 && backgrounds[1].Data.SequenceEqual(File.ReadAllBytes(b)),
                    "暂停期间保存的背景草稿不得替换排队的背景更换");
                Dictionary<string, object> committed = J.Obj(Json.Parse(commits.Last().ThemeJson));
                Assert(J.Str(J.Get(committed, "background"), "path") == b
                    && commits.Last().ThemeJson.Contains("NEW", StringComparison.Ordinal), "确认应携带真实发送版本");
            }
            finally { Directory.Delete(dir, true); }
        }

        private static void TestExclusiveRecovery()
        {
            foreach (bool recoveryAck in new[] { true, false })
            foreach (DisplayMode mode in new[] { DisplayMode.Transport, DisplayMode.Realtime })
            {
                string dir = Directory.CreateTempSubdirectory("openAigo-recover-").FullName;
                try
                {
                    string store = WriteThemes(dir, PanelTheme("a", ""));
                    var original = new SessionLink();
                    var premature = new SessionLink();
                    var reset = new SessionLink
                    {
                        Command = (cmd, _) => cmd == "conn"
                            ? Ack("""{"sn":"test-panel","OS":"RTOS","mode":0,"osdState":0,"brightness":100,"timeout":60}""")
                            : Ack()
                    };
                    int opens = 0;
                    using var streamer = new Streamer(store, 30, new Metrics(), () => ++opens switch
                    {
                        1 => original, 2 => premature, _ => reset
                    }, TimeSpan.Zero);
                    streamer.Mode = mode;
                    streamer.ApplyTheme("a", "test-panel");
                    Await(() => streamer.Current == "a", "恢复前主题应已确认");
                    original.Command = (cmd, _) => cmd == "recovery" ? Reject() : Ack();
                    Streamer.RecoveryResult rejected = streamer.RecoverAsync("test-panel").GetAwaiter().GetResult();
                    Assert(!rejected.Confirmed && rejected.Reply.StatusCode == 400 && original.IsAlive
                        && original.Files.Count == (mode == DisplayMode.Transport ? 2 : 0),
                        "400 应保留链接和已确认的显示通道");
                    original.Command = (cmd, _) => cmd == "recovery" && !recoveryAck
                        ? new CommandResult(null, null, Link.ReplyError.ReadClosed) : Ack();
                    Task<Streamer.RecoveryResult> recovery = streamer.RecoverAsync("test-panel");
                    CommandResult concurrent = streamer.Execute("brightness", """{"value":50}""", 100);
                    Assert(!concurrent.Ok, "恢复期间控制面不得插入");
                    Await(() => recovery.IsCompleted, "恢复流程应等待重连与画面提交");
                    Streamer.RecoveryResult completed = recovery.GetAwaiter().GetResult();
                    Assert(completed.Confirmed && completed.Synchronized && J.Num(completed.State, "mode") == 0,
                        "收到 ACK 或核验实际设备已重置后均应重新同步");
                    Assert(premature.Trace.SequenceEqual(new[] { "POST conn ", "close" }), "旧设备状态只能用于重启探测");
                    string[] expected = mode == DisplayMode.Transport
                        ? new[] { "POST conn ", """POST power {"event":"resume"}""", "background", """POST mode {"value":1}""", "HUD" }
                        : new[] { "POST conn ", """POST power {"event":"resume"}""", """STATE all {"heartbeat":1}""",
                            """POST realtimeDisplay {"enable":true}""", "JPEG" };
                    Assert(reset.Trace.Take(5).SequenceEqual(expected), "恢复提交必须在新链路重建所选显示通道");
                    Assert(original.Trace.ToArray().TakeLast(2).SequenceEqual(new[] { """POST recovery {"enable":true}""", "close" }),
                        "旧链路不应收到 recovery 后续指令");
                }
                finally { Directory.Delete(dir, true); }
            }
        }

        private static void TestRealtimeSessionAndFallback()
        {
            string dir = Directory.CreateTempSubdirectory("openAigo-realtime-").FullName;
            try
            {
                string a = PngFixture(dir, "a.png", System.Drawing.Color.Red);
                string b = PngFixture(dir, "b.png", System.Drawing.Color.Blue);
                string video = Path.Combine(dir, "unavailable.mp4");
                File.WriteAllBytes(video, new byte[] { 1, 2, 3 });
                string store = WriteThemes(dir, PanelTheme("a", a, "A"), PanelTheme("b", b, "B"),
                    PanelTheme("video", video));
                var first = new SessionLink();
                first.Command = (cmd, _) => Ack(cmd == "conn"
                    ? """{"sn":"test-panel","mode":1,"timeout":1,"realtimeBufSize":4096}""" : "");
                var file = new SessionLink();
                int opens = 0;
                using var blocked = new ManualResetEventSlim();
                using var preparing = new ManualResetEventSlim();
                using var streamer = new Streamer(store, 30, new Metrics(), () => ++opens == 1 ? first : file, TimeSpan.Zero,
                    (theme, w, h, token) =>
                    {
                        string id = J.Str(theme, "id");
                        if (id == "b") { preparing.Set(); blocked.Wait(token); }
                        return Backdrop.Load(id == "video" ? PanelTheme("empty", "") : theme, w, h, 12,
                            allowDownload: false, cancellation: token);
                    });
                streamer.Mode = DisplayMode.Realtime;
                streamer.ApplyTheme("a");
                Await(() => streamer.Current == "a", "收到实时模式 200 后应推合成首帧");
                Assert(first.Trace.Take(5).SequenceEqual(new[] { "POST conn ", """POST power {"event":"resume"}""",
                    """STATE all {"heartbeat":1}""", """POST realtimeDisplay {"enable":true}""", "JPEG" }),
                    "实时模式应按 1.5.8 顺序初始化");
                Assert(first.Files.IsEmpty, "实时模式只写 JPEG 裸块");
                byte[] firstFrame = first.Frames.First();

                streamer.ApplyTheme("b");
                Assert(preparing.Wait(2000), "后台开始准备 B");
                int before = first.Frames.Count;
                Await(() => first.Frames.Count > before, "新素材准备期间应继续维持已提交整帧");
                Assert(first.Frames.All(frame => frame.SequenceEqual(firstFrame)) && streamer.Current == "a",
                    "B 未准备好前只能看到 A 的完整帧");
                blocked.Set();
                Await(() => streamer.Current == "b", "合成首帧就绪后应切换 B");
                byte[] secondFrame = first.Frames.Last();
                Assert(!secondFrame.SequenceEqual(firstFrame) && first.Frames.All(bytes => bytes.Length <= 4096),
                    "主题切换应提交新 JPEG，且遵守设备缓冲");
                VerifyComposedJpeg(firstFrame, red: true);
                VerifyComposedJpeg(secondFrame, red: false);
                Assert(first.Trace.Count(t => t == """POST realtimeDisplay {"enable":true}""") == 1,
                    "实时主题切换不重复启用显示页");
                Assert(Backdrop.SplitJpegFrames(firstFrame.Concat(secondFrame).Concat(new byte[] { 0xff, 0xd8 }).ToArray()).Count == 2,
                    "预解码缓存只收完整 JPEG");

                streamer.Mode = DisplayMode.Transport;
                Await(() => file.Files.Any(p => p.Kind == TransferKind.Osd), "热切换应退出实时并在独立链路恢复文件");
                Assert(first.Trace.Contains("""POST realtimeDisplay {"enable":false}""") && !first.IsAlive, "退出实时后应退役旧 Link");
                streamer.Mode = DisplayMode.Realtime;
                streamer.ApplyTheme("video");
                Await(() => streamer.Current == "video", "没有视频预解码器时应落回板载背景");
                Assert(file.Files.Any(p => p.Kind == TransferKind.Background && p.Flag == Proto.VideoFlag),
                    "回退视频背景仍应用文件通道");
            }
            finally { Directory.Delete(dir, true); }

            string fallback = Directory.CreateTempSubdirectory("openAigo-fallback-").FullName;
            try
            {
                var link = new SessionLink
                {
                    Command = (cmd, _) => cmd == "realtimeDisplay" ? Reject() : Ack(cmd == "conn" ? SessionLink.State : "")
                };
                using var streamer = new Streamer(WriteThemes(fallback, PanelTheme("a", "")), 30, new Metrics(), () => link, TimeSpan.Zero);
                streamer.Mode = DisplayMode.Realtime;
                streamer.ApplyTheme("a");
                Await(() => streamer.Current == "a", "设备拒绝实时模式后应优雅回退");
                Assert(link.Files.Count == 2 && link.Frames.IsEmpty
                    && link.Trace.Count(t => t.StartsWith("POST realtimeDisplay", StringComparison.Ordinal)) == 1,
                    "只有明确启用后才发裸块，拒绝不应反复开启");
            }
            finally { Directory.Delete(fallback, true); }
        }

        private static void VerifyComposedJpeg(byte[] bytes, bool red)
        {
            using var data = new MemoryStream(bytes);
            using var image = new Bitmap(data);
            System.Drawing.Color background = image.GetPixel(62, 30);
            Assert(image.Width == 64 && image.Height == 32 && (red ? background.R > 220 : background.B > 220),
                "JPEG 背景颜色与当前主题一致");
            bool text = false;
            for (int y = 0; y < 28 && !text; y++)
                for (int x = 0; x < 24 && !text; x++)
                    text = image.GetPixel(x, y).G > 150;
            Assert(text, "JPEG 应同时含该主题的 HUD 像素");
        }

        private static void TestStreamModeSettingsAndCancel()
        {
            Assert(Settings.ParseStreamMode("") == DisplayMode.Realtime
                && Settings.ParseStreamMode("realtime") == DisplayMode.Realtime
                && Settings.ParseStreamMode("transport") == DisplayMode.Transport
                && Settings.StreamModeValue(DisplayMode.Transport) == "transport"
                && Settings.StreamModeValue(DisplayMode.Realtime) == "realtime", "推流模式持久化值和默认值");
            EnsureWpfApp();
            var panel = new SettingPanel();
            panel.Localize();
            Assert(panel.FindName("StreamModeField") is SelectField, "设置页应使用普通 SelectField");
            string viewSource = File.ReadAllText(Path.Combine(RepoRoot(), "src", "OpenAigo.App", "Views", "EditorWindow.Home.cs"));
            Assert(viewSource.Contains("if (!ChooseBackdrop(active) || !Save(", StringComparison.Ordinal),
                "取消选择必须短路保存");
        }

        private static void TestStartupTaskXmlNoTimeoutNoBatteryKill()
        {
            string exe = @"C:\Program Files\Aigo & Co\Aigo.exe";
            string xml = Settings.BuildStartupTaskXml(exe, @"DESKTOP\Alice");
            Assert(xml.Contains("<ExecutionTimeLimit>PT0S</ExecutionTimeLimit>"), "自启计划任务必须设为无限运行时间 PT0S");
            Assert(xml.Contains("<DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>"), "必须允许电池模式启动");
            Assert(xml.Contains("<StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>"), "切换电池时绝不可强杀进程");
            Assert(xml.Contains("<RunLevel>HighestAvailable</RunLevel>"), "必须以最高权限运行");
            Assert(xml.Contains("<Command>\"C:\\Program Files\\Aigo &amp; Co\\Aigo.exe\"</Command>"), "含空格与特殊字符路径必须加引号并 XML 转义");
            Assert(xml.Contains("<Arguments>--tray</Arguments>"), "开机自启应带 --tray 参数");

            // 新生成的 XML 必须判定为 Healthy
            Assert(Settings.InspectStartupTaskXml(xml, exe) == Settings.StartupTaskHealth.Healthy,
                "标准自启任务 XML 应判定为 Healthy");

            // 路径漂移必须判定为 StaleOrMismatch
            Assert(Settings.InspectStartupTaskXml(xml, @"D:\Other\Aigo.exe") == Settings.StartupTaskHealth.StaleOrMismatch,
                "指向旧路径的任务必须判定为 StaleOrMismatch");

            // 旧版缺少 PT0S / 开启电池限制的任务必须判定为 StaleOrMismatch
            string legacyXml = xml.Replace("<ExecutionTimeLimit>PT0S</ExecutionTimeLimit>", "")
                                  .Replace("<DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>",
                                           "<DisallowStartIfOnBatteries>true</DisallowStartIfOnBatteries>");
            Assert(Settings.InspectStartupTaskXml(legacyXml, exe) == Settings.StartupTaskHealth.StaleOrMismatch,
                "带 72h 强杀或电池限制的旧任务必须判定为 StaleOrMismatch");

            // 被用户在任务计划中手动禁用的任务必须判定为 Disabled
            string disabledXml = xml.Replace("<Enabled>true</Enabled>\r\n    <Hidden>", "<Enabled>false</Enabled>\r\n    <Hidden>");
            Assert(Settings.InspectStartupTaskXml(disabledXml, exe) == Settings.StartupTaskHealth.Disabled,
                "被禁用的任务必须判定为 Disabled");
        }

        private static void TestSingleInstanceIdempotentAndIpc()
        {
            string tag = Guid.NewGuid().ToString("N");
            string m = @"Local\AigoTestMutex_" + tag;
            string a = @"Local\AigoTestAct_" + tag;
            string q = @"Local\AigoTestQuit_" + tag;

            SingleInstance first = SingleInstance.AcquireNamed(m, a, q, false);
            Assert(first != null, "首个测试实例必须获取所有权");
            using (var actSignal = new System.Threading.ManualResetEventSlim(false))
            using (var quitSignal = new System.Threading.ManualResetEventSlim(false))
            {
                first.ActivateRequested += delegate { actSignal.Set(); };
                first.QuitRequested += delegate { quitSignal.Set(); };

                // Win32 Mutex 对同一线程是可重入的，必须在另一条线程上模拟第二个进程尝试抢占互斥体。
                SingleInstance second = null;
                var t2 = new System.Threading.Thread(delegate () { second = SingleInstance.AcquireNamed(m, a, q, false); });
                t2.Start();
                t2.Join(2000);
                Assert(second == null, "第二个实例不得拿到所有权，而应激活首实例");
                Assert(actSignal.Wait(1500), "第二个实例应触发首实例 ActivateRequested");

                SingleInstance quitter = null;
                var t3 = new System.Threading.Thread(delegate () { quitter = SingleInstance.AcquireNamed(m, a, q, true); });
                t3.Start();
                t3.Join(2000);
                Assert(quitter == null, "--exit 请求不应创建新实例");
                Assert(quitSignal.Wait(1500), "--exit 应触发首实例 QuitRequested");
            }
            // 重复 Dispose 必须完全幂等不抛 ObjectDisposedException
            first.Dispose();
            first.Dispose();
        }

        private static void TestStoreFileBackupRecoveryAndSharedLoad()
        {
            string dir = Path.Combine(Path.GetTempPath(), "openAigo-store-p0-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string storePath = Path.Combine(dir, "store.json");
                var data = new Dictionary<string, object>
                {
                    { "customizationTheme", new List<object>
                        {
                            new Dictionary<string, object>
                            {
                                { "id", "1001" },
                                { "name", "valid" },
                                { "width", 1920.0 },
                                { "height", 462.0 },
                                { "osd", new Dictionary<string, object> { { "widget", new List<object>() } } }
                            }
                        }
                    }
                };
                StoreFile.Snapshot s0 = StoreFile.Read(storePath);
                string err;
                Assert(StoreFile.Write(s0, data, false, out err), "首次写入应成功: " + err);
                // 再写一次生成 .bak 备份
                ((Dictionary<string, object>)((List<object>)data["customizationTheme"])[0])["name"] = "valid-v2";
                Assert(StoreFile.Write(s0, data, false, out err), "二次写入生成 .bak 应成功: " + err);
                Assert(File.Exists(storePath + ".bak"), "应存在 .bak 备份文件");

                // 模拟 Streamer 在共享句柄打开期间读取 store.json 不报共享锁异常
                using (var fs = new FileStream(storePath, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
                {
                    var loaded = Renderer.LoadThemes(storePath);
                    Assert(loaded.Count == 1 && J.Str(loaded[0], "id") == "1001", "共享读模式下 LoadThemes 必须成功");
                }

                // 破坏主文件，验证 StoreFile.Read 自动从 .bak 恢复
                File.WriteAllText(storePath, "{ truncated corrupt json");
                StoreFile.Snapshot recovered = StoreFile.Read(storePath);
                Assert(recovered.Error == null && recovered.Data != null && recovered.RecoveredFromBackup,
                    "主文件损坏时必须自动从 .bak 恢复");
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch (Exception) { }
            }
        }

        private static void TestJsonAndRendererExtremeValueIsolation()
        {
            var dict = new Dictionary<string, object>
            {
                { "nanStr", "NaN" },
                { "infStr", "Infinity" },
                { "negInf", "-Infinity" },
                { "nanBox", double.NaN },
                { "infBox", double.PositiveInfinity },
                { "okInt", 42 }
            };
            Assert(J.Num(dict, "nanStr", 7) == 7, "J.Num 必须拒绝字符串 NaN");
            Assert(J.Num(dict, "infStr", 8) == 8, "J.Num 必须拒绝字符串 Infinity");
            Assert(J.Num(dict, "negInf", 9) == 9, "J.Num 必须拒绝字符串 -Infinity");
            Assert(J.Num(dict, "nanBox", 10) == 10, "J.Num 必须拒绝 double.NaN");
            Assert(J.Num(dict, "infBox", 11) == 11, "J.Num 必须拒绝 double.PositiveInfinity");
            Assert(J.Num(dict, "okInt", 0) == 42, "J.Num 应兼容装箱 int");

            var theme = new Dictionary<string, object>
            {
                { "width", 480.0 },
                { "height", 200.0 },
                { "osd", new Dictionary<string, object>
                    {
                        { "widget", new List<object>
                            {
                                new Dictionary<string, object>
                                {
                                    { "type", "bar" },
                                    { "property", new List<object> { new Dictionary<string, object>
                                        { { "x", 10.0 }, { "y", 10.0 }, { "width", 100.0 }, { "height", 20.0 }, { "italicAngle", 90.0 } } } }
                                },
                                new Dictionary<string, object>
                                {
                                    { "type", "text" },
                                    { "property", new List<object> { new Dictionary<string, object>
                                        { { "x", 10.0 }, { "y", 40.0 }, { "fontSize", 1e10 }, { "content", "HI" } } } }
                                },
                                new Dictionary<string, object>
                                {
                                    { "type", "chart" },
                                    { "property", new List<object> { new Dictionary<string, object>
                                        { { "x", 10.0 }, { "y", 60.0 }, { "width", 100.0 }, { "height", 60.0 }, { "maxTickCount", "NaN" }, { "source", "CPU Usage" } } } }
                                },
                                new Dictionary<string, object>
                                {
                                    { "type", "arc" },
                                    { "property", new List<object> { new Dictionary<string, object>
                                        { { "x", 200.0 }, { "y", 10.0 }, { "radius", 30.0 }, { "width", 10.0 }, { "angleStart", "Infinity" } } } }
                                }
                            }
                        }
                    }
                }
            };
            using (Bitmap bmp = Renderer.RenderTheme(theme, new Metrics()))
            {
                Assert(bmp != null && bmp.Width == 480 && bmp.Height == 200, "含极端/非法参数控件的主题不得击穿渲染器");
            }
        }

        private static void TestZipImportSafetyAndPathSanitization()
        {
            string traversal = Previews.PathFor(@"..\..\evil\bad");
            string themeDir = Path.Combine(MediaLib.AppDataRoot(), "media", "theme");
            Assert(MediaLib.IsInsideDirectory(traversal, themeDir),
                "Previews.PathFor 必须拦截目录穿越，实际: " + traversal);

            string dir = Path.Combine(Path.GetTempPath(), "openAigo-zip-p0-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                // 1) ZIP 缺失对应背景文件时，必须清空导出端残留的本机路径
                string zipMissingBg = Path.Combine(dir, "missing_bg.zip");
                using (var z = System.IO.Compression.ZipFile.Open(zipMissingBg, System.IO.Compression.ZipArchiveMode.Create))
                {
                    var entry = z.CreateEntry("theme.json");
                    using (var sw = new StreamWriter(entry.Open()))
                    {
                        sw.Write("{\"id\":\"999\",\"name\":\"leak\",\"width\":1920,\"height\":462,"
                            + "\"background\":{\"type\":\"PNG\",\"path\":\"C:\\\\Users\\\\Victim\\\\secret.png\"},"
                            + "\"osd\":{\"widget\":[]}}");
                    }
                }
                var store = new Dictionary<string, object>();
                var target = new List<object>();
                string err;
                int added = ThemeLibrary.ImportZip(zipMissingBg, store, target, out err);
                Assert(added == 1, "缺背景的合法主题包应可导入: " + err);
                string importedBgPath = J.Str(J.Get(J.Obj(target[0]), "background"), "path");
                Assert(importedBgPath == "", "ZIP 未附带背景时必须清空外部绝对路径，实际: " + importedBgPath);

                // 2) 超过 64 个条目的 ZIP 必须被安全上限拦截
                string zipTooMany = Path.Combine(dir, "many.zip");
                using (var z = System.IO.Compression.ZipFile.Open(zipTooMany, System.IO.Compression.ZipArchiveMode.Create))
                {
                    for (int i = 0; i < 70; i++)
                    {
                        var e = z.CreateEntry("f" + i + ".txt");
                        using (var sw = new StreamWriter(e.Open())) sw.Write("x");
                    }
                }
                int blocked = ThemeLibrary.ImportZip(zipTooMany, store, target, out err);
                Assert(blocked == 0 && !string.IsNullOrEmpty(err), "超过条目上限的 ZIP 必须被拦截");
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch (Exception) { }
            }
        }

        private static void TestCjkFontResolutionAndVideoCropClamp()
        {
            // 中文 Windows 下 SimSun 应命中系统宋体（"宋体" 或 "SimSun"），绝不能静默回退微软雅黑
            bool hasSimSun = false;
            foreach (System.Drawing.FontFamily ff in System.Drawing.FontFamily.Families)
            {
                using (ff)
                {
                    if (string.Equals(ff.Name, "SimSun", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(ff.Name, "宋体", StringComparison.OrdinalIgnoreCase))
                    { hasSimSun = true; break; }
                }
            }
            if (hasSimSun)
            {
                string resolved = Renderer.ResolveFontFamily("SimSun");
                Assert(string.Equals(resolved, "SimSun", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(resolved, "宋体", StringComparison.OrdinalIgnoreCase),
                    "SimSun 应解析为宋体而非回退微软雅黑，实际: " + resolved);
            }

            // 视频裁剪贴右/下边界 +1px 误差或负起点越界均必须钳制在源尺寸内且保持偶数
            int x = 100, y = 50, w = 1821, h = 413;
            Crop.ClampVideoCropRect(1920, 462, ref x, ref y, ref w, ref h);
            Assert(x >= 0 && y >= 0 && x + w <= 1920 && y + h <= 462 && w % 2 == 0 && h % 2 == 0 && w > 0 && h > 0,
                string.Format("视频裁剪边界钳制失败: ({0},{1},{2},{3})", x, y, w, h));
        }

        private static void TestStageZOrderArcResizeAndOfficialKinds()
        {
            // 官方控件类型名 doughnut-node 必须被 Inspector 和 StageGeometry 正确归一化
            Assert(Inspector.Fields("doughnut-node").Length > 0, "Inspector 必须支持官方类型名 doughnut-node");
            var arcWidget = new Dictionary<string, object>
            {
                { "type", "doughnut-node" },
                { "property", new List<object> { new Dictionary<string, object> { { "x", 10.0 }, { "y", 10.0 }, { "radius", 40.0 }, { "width", 10.0 } } } }
            };
            StageGeometry.Bounds ab;
            Assert(StageGeometry.Of(arcWidget, 1.0, out ab) && Math.Abs(ab.Width - 100) < 0.01,
                "StageGeometry.Of 必须按 arc 处理 doughnut-node，实际 Width=" + ab.Width);

            // z-order 命中：前面 layerIndex=100 的 text 盖在数组后方 layerIndex=90 的 bar 之上，必须命中 text(下标0)
            var widgets = new List<object>
            {
                new Dictionary<string, object>
                {
                    { "type", "text" },
                    { "property", new List<object> { new Dictionary<string, object> { { "x", 10.0 }, { "y", 10.0 }, { "fontSize", 30.0 }, { "content", "HELLO" } } } }
                },
                new Dictionary<string, object>
                {
                    { "type", "bar" },
                    { "property", new List<object> { new Dictionary<string, object> { { "x", 0.0 }, { "y", 0.0 }, { "width", 200.0 }, { "height", 80.0 } } } }
                }
            };
            int hit = StageGeometry.HitTest(widgets, 20, 20, 1.0);
            Assert(hit == 0, "HitTest 必须按渲染 layerIndex 命中前景 text(0) 而非背景 bar(1)，实际: " + hit);

            // 圆弧水平向左拖 dx=-20, dy=0 应将半径缩小 10（delta*0.5）而非卡住不缩
            var arcProps = new Dictionary<string, object> { { "radius", 50.0 }, { "width", 10.0 } };
            StageInteraction.Resize(arcProps, "doughnut-node", 50.0, 50.0, -20.0, 0.0);
            Assert(Math.Abs(J.Num(arcProps, "radius") - 40.0) < 0.01,
                "圆弧水平拖动 -20px 应将半径从 50 缩至 40，实际: " + J.Num(arcProps, "radius"));
        }

        private static void TestPresetCloneAndImportDeletable()
        {
            var preset = new Dictionary<string, object>
            {
                { "id", "1" },
                { "name", "官方预设" },
                { "preset", true },
                { "source", "preset" },
                { "osd", new Dictionary<string, object> { { "widget", new List<object>() } } }
            };
            var list = new List<object> { preset };
            var cloned = ThemeLibrary.Clone(preset, list, "我的副本");
            Assert(cloned != null && !ThemeLibrary.IsPreset(cloned), "另存为克隆的预设主题不得再被标为不可删除预设");

            var target = new List<object>();
            int added = ThemeLibrary.ImportFromRoot(preset, target);
            Assert(added == 1 && !ThemeLibrary.IsPreset(J.Obj(target[0])), "导入的预设主题不得被锁定为不可删除预设");
        }

        private static void TestOverviewStaleNanAndMetricsChartTempUnit()
        {
            EnsureWpfApp();
            Metrics m = new Metrics();
            m.MarkSampled();
            m.DiskTotalGb = 500;
            m.DiskLoad = 50;
            m.DiskUsedGb = double.NaN;
            OverviewPanel panel = new OverviewPanel();
            panel.Attach(m);
            panel.Refresh();
            var diskUsedTb = panel.FindName("DiskUsedText") as TextBlock;
            Assert(diskUsedTb != null && diskUsedTb.Text == "—",
                "DiskUsedGb 为 NaN 时应显示 — 而非 long.MinValue，实际: " + (diskUsedTb == null ? "<null>" : diskUsedTb.Text));

            // 切换温标后，温度类曲线历史必须清空避免 °C 与 °F 混画
            m.CpuTemp = 50;
            m.TempUnit = "°C";
            m.SampleCharts(new Dictionary<string, int> { { "CPU Temperature", 10 } });
            Assert(m.ChartSamples("CPU Temperature", 10).Length == 1, "摄氏采样应写入 1 点");
            m.TempUnit = "°F";
            m.SampleCharts(new Dictionary<string, int> { { "CPU Temperature", 10 } });
            double[] fSamples = m.ChartSamples("CPU Temperature", 10);
            Assert(fSamples.Length == 1 && fSamples[0] >= 120, "切换华氏后应清空旧摄氏点，只保留新华氏点");
        }

        private static void TestManifestAsciiAndPerMonitorV2()
        {
            string manifestPath = Path.Combine(RepoRoot(), "src", "OpenAigo.App", "app.manifest");
            byte[] bytes = File.ReadAllBytes(manifestPath);
            foreach (byte b in bytes)
                Assert(b < 128, "app.manifest 必须保持纯 ASCII 以防 Windows SxS 解析报错");
            string text = System.Text.Encoding.ASCII.GetString(bytes);
            Assert(text.Contains("PerMonitorV2"), "app.manifest 必须声明 PerMonitorV2 DPI 感知");
        }

        private static void TestAppThemeSwitchingAndParity()
        {
            EnsureWpfApp();
            Assert(AppTheme.Normalize(null) == AppTheme.BlueWhite, "空主题值应归一为默认蓝白色");
            Assert(AppTheme.Normalize("PURPLE") == AppTheme.Purple, "PURPLE 应归一为 purple");
            Assert(AppTheme.Normalize("BLUE-WHITE") == AppTheme.BlueWhite, "BLUE-WHITE 应归一为 blue-white");
            Assert(AppTheme.Normalize("light") == AppTheme.BlueWhite, "light 别名应归一为 blue-white");

            ResourceDictionary purple = new ResourceDictionary
            {
                Source = new Uri("/openAigo;component/Themes/ThemePurple.xaml", UriKind.Relative)
            };
            ResourceDictionary blue = new ResourceDictionary
            {
                Source = new Uri("/openAigo;component/Themes/ThemeBlueWhite.xaml", UriKind.Relative)
            };
            foreach (object key in purple.Keys)
                Assert(blue.Contains(key), "ThemeBlueWhite.xaml 缺少与 ThemePurple.xaml 对齐的资源键: " + key);
            foreach (object key in blue.Keys)
                Assert(purple.Contains(key), "ThemePurple.xaml 缺少与 ThemeBlueWhite.xaml 对齐的资源键: " + key);

            string prevTheme = Settings.UiTheme;
            try
            {
                AppTheme.Apply(AppTheme.BlueWhite);
                Assert(AppTheme.IsBlueWhite, "切换到蓝白色后 IsBlueWhite 必须为 true");
                var rootBg = Application.Current.TryFindResource("AppRootBg") as SolidColorBrush;
                var textFg = Application.Current.TryFindResource("TextPrimary") as SolidColorBrush;
                Assert(rootBg != null && rootBg.Color.R >= 200 && rootBg.Color.B > rootBg.Color.R,
                    "蓝白色主题底色应为柔雾冷灰蓝，实际: " + (rootBg == null ? "<null>" : rootBg.Color.ToString()));
                Assert(textFg != null && textFg.Color.R < 40 && textFg.Color.G < 40,
                    "蓝白色主题主文字应为高对比深色，实际: " + (textFg == null ? "<null>" : textFg.Color.ToString()));

                ImageSource navInactive = AppTheme.Icon("nav-overview.png", false);
                ImageSource navActive = AppTheme.Icon("nav-overview.png", true);
                Assert(navInactive != null && navActive != null && !ReferenceEquals(navInactive, navActive),
                    "蓝白色主题下导航图标应按激活态分别着深蓝/白色");

                string expectedVer = CsprojAppVersion();
                Assert(SettingPanel.EditorVersion == "v" + AppInstaller.AppVersion && AppInstaller.AppVersion == expectedVer,
                    "设置页版本号必须与程序集版本 " + expectedVer + " 同源，实际: " + SettingPanel.EditorVersion);
                SettingPanel sp = new SettingPanel();
                sp.Localize();
                var themeField = sp.FindName("ThemeField") as SelectField;
                Assert(themeField != null, "SettingPanel 必须包含 ThemeField 主题选择器");

                AppTheme.Apply(AppTheme.Purple);
                Assert(!AppTheme.IsBlueWhite, "切回官方紫色后 IsBlueWhite 必须为 false");
                var darkBg = Application.Current.TryFindResource("AppRootBg") as SolidColorBrush;
                Assert(darkBg != null && darkBg.Color == Colors.Black, "切回官方紫色后底色应恢复纯黑");
            }
            finally
            {
                Settings.UiTheme = prevTheme;
                AppTheme.Apply(prevTheme);
            }
        }

        private static void TestInspectorRedesignInteractions()
        {
            EnsureWpfApp();
            var props = new Dictionary<string, object>
            {
                { "x", 100.0 },
                { "rotate", 45.0 },
                { "cornerRadius", true },
                { "startColor", "rgba(37, 99, 235, 1)" },
                { "bgColor", "rgba(14, 165, 233, 0.5)" },
            };

            InspectorRow xRow = new InspectorRow(null, props, new Field("theme.xCoord", "x", FieldKind.Number), null);
            Assert(xRow.Unit == "px" && xRow.HasUnit, "坐标字段应显示 px 单位");
            xRow.StepBy(10);
            Assert(xRow.Text == "110" && J.Num(props, "x") == 110, "数值步进 +10 应同步更新模型与文本");
            xRow.StepBy(-5);
            Assert(xRow.Text == "105" && J.Num(props, "x") == 105, "数值步进 -5 应同步更新模型与文本");

            InspectorRow rotRow = new InspectorRow(null, props, new Field("theme.rotationAngle", "rotate", FieldKind.Number), null);
            Assert(rotRow.Unit == "°" && rotRow.HasUnit, "角度字段应显示 ° 单位");

            InspectorRow solidColor = new InspectorRow(null, props, new Field("theme.startColor", "startColor", FieldKind.Color), null);
            Assert(solidColor.ColorText == "#2563EB", "不透明颜色标签应格式化为 #2563EB，实际: " + solidColor.ColorText);
            solidColor.ColorText = "#38BDF8";
            Assert(solidColor.ColorText == "#38BDF8" && J.Str(props, "startColor") == "rgba(56, 189, 248, 1)",
                "直接键入十六进制色值应更新模型并格式化，实际: " + J.Str(props, "startColor"));
            solidColor.ColorText = "not-a-color";
            Assert(solidColor.ColorText == "#38BDF8", "非法颜色输入必须回退到上一个有效值，实际: " + solidColor.ColorText);

            InspectorRow alphaColor = new InspectorRow(null, props, new Field("theme.bgColor", "bgColor", FieldKind.Color), null);
            Assert(alphaColor.ColorText.StartsWith("#0EA5E9") && alphaColor.ColorText.Contains("50%"),
                "半透明颜色标签应包含十六进制与百分比，实际: " + alphaColor.ColorText);

            Assert(InspectorRow.AlignSlotItems.Length == 9
                && InspectorRow.AlignSlotItems[0].Horiz == HorizontalAlignment.Left
                && InspectorRow.AlignSlotItems[0].Vert == VerticalAlignment.Top
                && InspectorRow.AlignSlotItems[4].Horiz == HorizontalAlignment.Center
                && InspectorRow.AlignSlotItems[4].Vert == VerticalAlignment.Center
                && InspectorRow.AlignSlotItems[8].Horiz == HorizontalAlignment.Right
                && InspectorRow.AlignSlotItems[8].Vert == VerticalAlignment.Bottom,
                "九宫格矢量锚点应严格覆盖 1..9 左上到右下全部位置");

            // 实测实例化 InspectorView 并渲染全部字段类型（含 Toggle Switch / Stepper / Color / 3x3 Align），确保 XAML 模板零绑定/资源异常
            InspectorView view = new InspectorView();
            view.Show(props, Inspector.Fields("arc", props), null);
            view.Measure(new System.Windows.Size(220, 600));
            view.Arrange(new Rect(0, 0, 220, 600));
            Assert(view.DesiredSize.Height > 100, "重绘后的 InspectorView 应正常测量排版");
        }

        private static void TestSelfInstallerAndShellLink()
        {
            EnsureWpfApp();
            string tempRoot = Path.Combine(Path.GetTempPath(), "openaigo-install-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);
            try
            {
                // 1. 单文件 vs 多文件开发目录识别
                string sfDir = Path.Combine(tempRoot, "single");
                string mfDir = Path.Combine(tempRoot, "multi");
                Directory.CreateDirectory(sfDir);
                Directory.CreateDirectory(mfDir);
                string sfExe = Path.Combine(sfDir, "openAigo-v1.0.exe");
                File.WriteAllText(sfExe, "MZ-single-v1");
                string mfExe = Path.Combine(mfDir, "Aigo.exe");
                File.WriteAllText(mfExe, "MZ-multi");
                File.WriteAllText(Path.Combine(mfDir, "openAigo.dll"), "dll");
                File.WriteAllText(Path.Combine(mfDir, "openAigo.deps.json"), "{}");

                Assert(AppInstaller.IsSingleFileExecutable(sfExe), "独立目录单 exe 应识别为单文件发布形态");
                Assert(!AppInstaller.IsSingleFileExecutable(mfExe), "含 Aigo.dll + Aigo.deps.json 的目录必须识别为非单文件构建");

                // 2. 原子复制与原地覆盖升级
                Assert(AppInstaller.InstalledExeName == "openAigo.exe", "系统安装可执行文件名必须固定为 openAigo.exe");
                string instDir = Path.Combine(tempRoot, "installed");
                string instExe = Path.Combine(instDir, AppInstaller.InstalledExeName);
                Assert(AppInstaller.GetState(sfExe, instDir) == InstallState.PortableNotInstalled, "安装前应为 PortableNotInstalled");

                AppInstaller.CopyExecutableAtomic(sfExe, instExe);
                Assert(File.Exists(instExe) && File.ReadAllText(instExe) == "MZ-single-v1", "首次安装应原子写入目标路径");
                Assert(AppInstaller.GetState(sfExe, instDir) == InstallState.PortableWithExistingInstall, "外部运行时应识别已有安装版");
                Assert(AppInstaller.GetState(instExe, instDir) == InstallState.RunningInstalled, "从安装目录运行时应识别为 RunningInstalled");

                string sfExeV2 = Path.Combine(sfDir, "openAigo-v1.1.exe");
                File.WriteAllText(sfExeV2, "MZ-single-v2");
                AppInstaller.CopyExecutableAtomic(sfExeV2, instExe);
                Assert(File.ReadAllText(instExe) == "MZ-single-v2", "覆盖更新应原子替换目标 exe 内容");
                Assert(!File.Exists(instExe + ".old"), "覆盖更新完成后不得残留 .old 备份文件");

                // 3. 受保护系统根目录防误删护栏 + 延迟自删参数格式
                Assert(AppInstaller.IsProtectedRootPath(@"C:\"), "盘符根目录必须受保护");
                Assert(AppInstaller.IsProtectedRootPath(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)),
                    "Program Files 根目录必须受保护");
                Assert(!AppInstaller.IsProtectedRootPath(instDir), "专用子目录允许调度清理");
                string delArgs = AppInstaller.BuildSelfDeleteArguments(instDir);
                Assert(delArgs.Contains("rmdir /s /q") && delArgs.Contains(instDir), "延迟自删命令必须包含目标目录");

                string uninstCmd = AppInstaller.BuildUninstallCommand(instExe, false);
                string quietCmd = AppInstaller.BuildUninstallCommand(instExe, true);
                Assert(uninstCmd.EndsWith("--uninstall") && quietCmd.EndsWith("--uninstall --quiet"),
                    "卸载注册表命令行格式不正确: " + uninstCmd + " / " + quietCmd);

                // 4. ShellLink COM 创建与读取往返测试
                string lnkPath = Path.Combine(tempRoot, "openAigo 快捷方式.lnk");
                ShellLink.Create(lnkPath, instExe, arguments: "--tray", workingDirectory: instDir, description: "openAigo");
                Assert(File.Exists(lnkPath), "ShellLink.Create 应产出 .lnk 文件");
                string readBack = ShellLink.ReadTarget(lnkPath);
                Assert(AppInstaller.PathsEqual(readBack, instExe),
                    "ShellLink.ReadTarget 应准确还原目标路径，实际: " + (readBack ?? "<null>"));

                // 5. CLI 参数解析覆盖
                Options cli = Options.Parse(new string[] { "--install", "--quiet", "--no-startup", "--no-desktop-shortcut" });
                Assert(cli.Install && cli.Quiet && cli.NoStartup && cli.NoDesktopShortcut && !cli.Uninstall,
                    "--install 相关命令行开关解析不正确");
                Options cliUn = Options.Parse(new string[] { "--uninstall", "--quiet", "--delete-data" });
                Assert(cliUn.Uninstall && cliUn.Quiet && cliUn.DeleteData && !cliUn.Install,
                    "--uninstall 相关命令行开关解析不正确");

                // 6. SettingPanel 统一使用 SelectField 自启开关、独立安装按钮与独立官方主题导入行；InstallDialog 极简无冗余小字
                string expectedVer = CsprojAppVersion();
                Assert(SettingPanel.EditorVersion == "v" + AppInstaller.AppVersion && AppInstaller.AppVersion == expectedVer,
                    "设置页版本号必须与程序集版本 " + expectedVer + " 同源，实际: " + SettingPanel.EditorVersion);
                SettingPanel sp = new SettingPanel();
                sp.Localize();
                Assert(sp.FindName("StartupField") is SelectField,
                    "SettingPanel 开机自启动应使用与其它开关一致的 SelectField");
                Assert(sp.FindName("StartupNote") == null && sp.FindName("InstallNote") == null,
                    "SettingPanel 不应保留冗余 11px 状态小字");
                Assert(sp.FindName("InstallButton") is Button && sp.FindName("ImportOfficialButton") is Button,
                    "SettingPanel 必须包含 InstallButton 与独立官方主题导入按钮 ImportOfficialButton");
                InstallDialog dlg = new InstallDialog();
                Assert(dlg.FindName("BodyText") == null,
                    "InstallDialog 应彻底移除多余正文小字");
                Assert(dlg.FindName("Option1Check") is CheckBox && dlg.FindName("Option2Check") is CheckBox
                    && dlg.FindName("Option3Check") is CheckBox && dlg.FindName("PrimaryButton") is Button,
                    "InstallDialog XAML 必须包含开始菜单、桌面快捷方式、开机自启三个选项并正常实例化");
                InstallOptions defOpts = new InstallOptions();
                Assert(defOpts.CreateStartMenuShortcut && !defOpts.CreateDesktopShortcut,
                    "默认安装选项应选中开始菜单快捷方式且不选桌面快捷方式");
                InstallOptions updateOpts = new InstallOptions { PreserveExistingOptions = true };
                Assert(updateOpts.PreserveExistingOptions, "更新安装选项应支持沿用现有快捷方式与自启配置");
            }
            finally
            {
                try { Directory.Delete(tempRoot, true); } catch (Exception) { }
            }
        }

        private static void TestIsolatedAppDataAndOfficialMigration()
        {
            // 1. 独立数据目录必须与官方 %APPDATA%\aigo 隔离
            string ownRoot = MediaLib.AppDataRoot();
            string offRoot = MediaLib.OfficialAppDataRoot();
            Assert(ownRoot.EndsWith(Path.DirectorySeparatorChar + "openAigo", StringComparison.OrdinalIgnoreCase),
                "openAigo 独立数据目录必须以 \\openAigo 结尾，实际: " + ownRoot);
            Assert(offRoot.EndsWith(Path.DirectorySeparatorChar + "aigo", StringComparison.OrdinalIgnoreCase),
                "官方只读源目录应指向 \\aigo，实际: " + offRoot);
            Assert(!AppInstaller.PathsEqual(ownRoot, offRoot), "openAigo 数据目录不得与官方目录混用");
            Assert(FfmpegTool.ManagedPath.Contains(Path.DirectorySeparatorChar + "openAigo" + Path.DirectorySeparatorChar),
                "托管 ffmpeg 必须落在 openAigo 独立目录，实际: " + FfmpegTool.ManagedPath);

            Options cli = Options.Parse(new string[] { "--install", "--quiet", "--import-official" });
            Assert(cli.Install && cli.Quiet && cli.ImportOfficial, "--import-official 开关应正确解析");

            string tempRoot = Path.Combine(Path.GetTempPath(), "openaigo-migrate-test-" + Guid.NewGuid().ToString("N"));
            string fakeOfficial = Path.Combine(tempRoot, "official-aigo");
            string fakeExternal = Path.Combine(tempRoot, "fake-program-files-aigo");
            string fakeTarget = Path.Combine(tempRoot, "target-openAigo");
            Directory.CreateDirectory(fakeOfficial);
            Directory.CreateDirectory(fakeExternal);
            try
            {
                Assert(!OfficialMigrator.HasOfficialStore(fakeOfficial), "空目录不应识别为存在官方主题库");

                string extBg = Path.Combine(fakeExternal, "preset-bg.mp4");
                File.WriteAllBytes(extBg, new byte[] { 0x00, 0x00, 0x00, 0x18, 0x66, 0x74, 0x79, 0x70 });
                string missingBg = Path.Combine(fakeExternal, "deleted-bg.png");

                var t1 = new Dictionary<string, object>
                {
                    { "id", 100000000001234L },
                    { "name", "官方示例" },
                    { "width", 1920.0 },
                    { "height", 462.0 },
                    { "ratio", "320:77" },
                    { "preset", true },
                    { "source", "preset" },
                    { "background", new Dictionary<string, object> { { "type", "MP4" }, { "path", extBg } } },
                    { "osd", new Dictionary<string, object> { { "widget", new List<object>() } } }
                };
                var t2 = new Dictionary<string, object>
                {
                    { "id", 100002L },
                    { "name", "缺背景示例" },
                    { "width", 480.0 },
                    { "height", 480.0 },
                    { "ratio", "1:1" },
                    { "background", new Dictionary<string, object> { { "type", "PNG" }, { "path", missingBg } } },
                    { "osd", new Dictionary<string, object> { { "widget", new List<object>() } } }
                };
                var officialStore = new Dictionary<string, object>
                {
                    { "customizationTheme", new List<object> { t1, t2 } },
                    { "devicesInfo", new Dictionary<string, object> { { "SN01", new Dictionary<string, object> { { "timeout", 60.0 }, { "currentThemeId", "100000000001234" } } } } }
                };
                File.WriteAllText(Path.Combine(fakeOfficial, "store.json"), JsonOut.Write(officialStore));
                File.WriteAllText(Path.Combine(fakeOfficial, "settings.json"),
                    JsonOut.Write(new Dictionary<string, object> { { "temperature", "°F" }, { "lockWindowTurnOffScreen", true } }));
                File.WriteAllText(Path.Combine(fakeOfficial, "editor.json"), "{\"lang\":\"en\"}");
                Directory.CreateDirectory(Path.Combine(fakeOfficial, "tools"));
                File.WriteAllText(Path.Combine(fakeOfficial, "tools", "ffmpeg.exe"), "MZ-fake-ffmpeg");

                Assert(OfficialMigrator.HasOfficialStore(fakeOfficial), "含主题的官方 store.json 应被正确探测");
                OfficialStorePreview preview = OfficialMigrator.InspectOfficialStore(1920, 462, fakeOfficial);
                Assert(preview != null && preview.TotalCount == 2 && preview.MatchingCount == 1
                    && preview.SampleNames.Count == 1 && preview.SampleNames[0] == "官方示例",
                    "InspectOfficialStore 应准确统计总数、当前屏适配数与主题名称");

                // 预先在目标目录放一个“主文件损坏但 .bak 完好”的 store.json，验证迁移器走 .bak 恢复而非覆盖丢数据
                Directory.CreateDirectory(fakeTarget);
                var existingUserStore = new Dictionary<string, object>
                {
                    { "customizationTheme", new List<object> {
                        new Dictionary<string, object>
                        {
                            { "id", 888888L },
                            { "name", "用户原有主题" },
                            { "width", 1920.0 },
                            { "height", 462.0 },
                            { "background", new Dictionary<string, object> { { "type", "PNG" }, { "path", "" } } },
                            { "osd", new Dictionary<string, object> { { "widget", new List<object>() } } }
                        }
                    }}
                };
                File.WriteAllText(Path.Combine(fakeTarget, "store.json"), "{corrupt-json!!!");
                File.WriteAllText(Path.Combine(fakeTarget, "store.json.bak"), JsonOut.Write(existingUserStore));

                MigrationResult r1 = OfficialMigrator.ImportFromOfficial(fakeOfficial, fakeTarget);
                Assert(r1.Success && r1.ImportedThemes == 2 && r1.SkippedThemes == 0 && r1.CopiedMedia == 1 && r1.MissingMedia == 1,
                    "首次迁移统计不正确: imported=" + r1.ImportedThemes + ", media=" + r1.CopiedMedia + ", missing=" + r1.MissingMedia);

                // 删除原外部目录后，迁入目标目录里的托管背景仍完整可用且已注册进 MediaLib 实际集合
                Directory.Delete(fakeExternal, true);
                var migrated = Json.Parse(File.ReadAllText(Path.Combine(fakeTarget, "store.json"))) as Dictionary<string, object>;
                List<object> mThemes = J.GetArr(migrated, "customizationTheme");
                Assert(mThemes != null && mThemes.Count == 3, "应从 .bak 恢复原有 1 个用户主题并合并迁入 2 个官方主题，实际: " + (mThemes == null ? 0 : mThemes.Count));
                Assert(J.Str(J.Obj(mThemes[0]), "name") == "用户原有主题", "原有用户主题必须通过 .bak 完整保留");
                Dictionary<string, object> mt1 = J.Obj(mThemes[1]);
                Dictionary<string, object> mt2 = J.Obj(mThemes[2]);
                string newBgPath = J.Str(J.Get(mt1, "background"), "path");
                Assert(!string.IsNullOrEmpty(newBgPath) && File.Exists(newBgPath) && MediaLib.IsInsideDirectory(newBgPath, Path.Combine(fakeTarget, "media")),
                    "背景文件必须已深拷贝托管到 target\\media 下，实际: " + newBgPath);
                List<MediaEntry> mediaEntries = MediaLib.Entries(migrated, "1920X462");
                Assert(mediaEntries.Count == 1 && AppInstaller.PathsEqual(mediaEntries[0].Path, newBgPath),
                    "迁入背景必须写入 MediaLib.Entries (waterBlockScreenCustomMedia)，实际条数: " + mediaEntries.Count);
                Assert(!ThemeLibrary.IsPreset(mt1), "含 preset/source=preset/10000000000 前缀 ID 的迁入主题必须彻底解除不可删除限制");
                Assert(J.Str(J.Get(mt2, "background"), "path") == "", "丢失的背景路径应被安全清空");
                Assert(File.Exists(Path.Combine(fakeTarget, "settings.json")) && File.Exists(Path.Combine(fakeTarget, "editor.json"))
                    && File.Exists(Path.Combine(fakeTarget, "tools", "ffmpeg.exe")),
                    "兼容偏好设置与托管 ffmpeg 应一并迁入");

                // 重复迁移（含重映射 ID 的预设主题）必须按 migratedFromId 幂等跳过
                MigrationResult r2 = OfficialMigrator.ImportFromOfficial(fakeOfficial, fakeTarget);
                Assert(r2.Success && r2.ImportedThemes == 0 && r2.SkippedThemes == 2,
                    "重复迁移必须幂等跳过（含重映射 ID 主题），实际: imported=" + r2.ImportedThemes + ", skipped=" + r2.SkippedThemes);

                // 目标主文件损坏且无 .bak 时必须拒绝覆盖
                string unrecoverableDir = Path.Combine(tempRoot, "corrupt-no-bak");
                Directory.CreateDirectory(unrecoverableDir);
                string badStorePath = Path.Combine(unrecoverableDir, "store.json");
                File.WriteAllText(badStorePath, "{broken-without-bak");
                MigrationResult rBad = OfficialMigrator.ImportFromOfficial(fakeOfficial, unrecoverableDir);
                Assert(!rBad.Success && File.ReadAllText(badStorePath) == "{broken-without-bak",
                    "目标 store.json 不可恢复损坏时必须拒绝写入且保持原文件不动");

                // 自定义 --store 路径路由验证
                string customStore = Path.Combine(tempRoot, "custom-store.json");
                MigrationResult rCustom = OfficialMigrator.ImportFromOfficial(fakeOfficial, fakeTarget, customStore);
                Assert(rCustom.Success && File.Exists(customStore) && rCustom.ImportedThemes == 2,
                    "传入 targetStorePath 时必须写入指定的自定义 store 文件");

                // 验证 Editor.ReloadThemesFromDisk 重新绑定当前选中主题且后续保存不丢修改
                EnsureWpfApp();
                Editor ed = new Editor(customStore, null);
                try
                {
                    ed.Load(connectDevice: false);
                    ed.ReloadThemesFromDisk();
                    var themeProp = typeof(Editor).GetProperty("_theme", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                    var themesProp = typeof(Editor).GetProperty("_themes", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                    var curTheme = themeProp.GetValue(ed) as Dictionary<string, object>;
                    var curThemes = themesProp.GetValue(ed) as List<object>;
                    Assert(curTheme != null && curThemes != null && curThemes.Contains(curTheme),
                        "ReloadThemesFromDisk 后 _theme 必须绑定到新 _themes 中的同一对象引用，避免保存丢修改");
                }
                finally
                {
                    ed.AllowClose = true;
                    ed.PrepareExit();
                }

                // 传输给固件的背景文件名必须为短 ASCII 文件名（<=20 字节且保留扩展名），避免 44 字节 SHA-1 截断丢失 .mp4
                string wireMp4 = Streamer.BuildWireBackgroundFileName(
                    @"C:\Users\Test\AppData\Roaming\openAigo\media\1920X462\98a20e2f596bc3bd3b71e78f4676cfd7c2a78db7.mp4",
                    new byte[] { 1, 2, 3, 4 });
                Assert(wireMp4.Length <= 20 && wireMp4.StartsWith("bg_") && wireMp4.EndsWith(".mp4"),
                    "固件传输背景名必须短于 20 字节并保留 .mp4 扩展名，实际: " + wireMp4);
            }
            finally
            {
                try { Directory.Delete(tempRoot, true); } catch (Exception) { }
            }
        }

        private static string CsprojAppVersion()
        {
            string csproj = File.ReadAllText(Path.Combine(RepoRoot(), "src", "OpenAigo.App", "OpenAigo.App.csproj"));
            Match m = Regex.Match(csproj, @"<Version>([^<]+)</Version>");
            Assert(m.Success, "OpenAigo.App.csproj 必须声明 <Version>");
            return m.Groups[1].Value.Trim();
        }

        private static string RepoRoot()
        {
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            for (int i = 0; i < 8 && !string.IsNullOrEmpty(dir); i++)
            {
                if (File.Exists(Path.Combine(dir, "OpenAigo.slnx"))) return dir;
                dir = Path.GetDirectoryName(dir);
            }
            return Environment.CurrentDirectory;
        }
    }
}

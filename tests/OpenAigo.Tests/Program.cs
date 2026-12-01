using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text;
using System.Threading;
using OpenAigo.Core;
using OpenAigo.Render;
using OpenAigo.Transport;

namespace OpenAigo.Tests
{
    internal static class Program
    {
        private static int _passed;
        private static int _failed;

        [STAThread]
        private static int Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;

            Run("CRC32 标准向量", TestCrc32Vector);
            Run("固件校验：非法与截断输入", TestFirmwareInvalidInputs);
            Run("固件校验：真实镜像与单字节篡改", TestFirmwareRealAndCorrupted);
            Run("协议状态机：Declare 宣告判定", TestTransferDeclareStateMachine);
            Run("协议状态机：Commit 提交判定", TestTransferCommitStateMachine);
            Run("协议解码：转义校验字节与 UTF-8 字节长度", TestProtoReplyUnescapeAndUtf8);
            Run("HID 句柄安全与重复 Dispose", TestHidSafetyAndDoubleDispose);
            Run("共享 Metrics：温标同步与图表并发读写", TestSharedMetricsAndTempUnit);
            Run("全量 OSD 数据源：风扇/内存/硬盘/网速/盘符解析", TestAllOsdSources);
            Run("HWiNFO XML 解析：八大类目与 SubNode 子设备", TestHWiNFOXmlParsing);
            Run("渲染器：NaN 与 Infinity 防崩", TestRenderNaNAndInfinity);
            Run("渲染器：并发多线程与缓存淘汰压测", TestRenderConcurrencyAndEviction);
            Run("DirectWrite：并发与代理对/非法字号", TestDWriteConcurrencyAndEdgeCases);
            Run("Backdrop：流关闭后位图仍可用", TestBackdropDetachedBitmap);
            Run("JSON 与颜色边界：截断/深嵌套/非法值告警回退", TestJsonAndColorSafety);
            Run("素材路径安全：目录越权拦截与温标解析", TestMediaContainmentAndSettings);
            Run("圆弧 LockBits 渲染：像素正确输出", TestArcLockBitsRendering);
            Run("主题库：新建/克隆/导入/最近使用与设备状态", TestThemeLibrary);
            Run("主题包：ZIP 导出导入往返（含随包背景）", TestZipThemeRoundTrip);
            Run("舞台几何：文本控件缩放不再双倍放大", TestStageGeometryNoDoubleScale);
            Run("属性面板：字体下拉初始显示与单次旋转/网格开关", TestInspectorFontAndRenderFlags);
            Run("设备旋转规则：1:1 四档与宽屏/旋转屏两档映射", TestDeviceRotationSpec);
            Run("FFmpeg 工具：ZIP 安全解压与 PE 校验", TestFfmpegZipExtraction);
            Run("画布与预览框：多分辨率自适应尺寸（无 960×231 硬编码）", TestDynamicCanvasAndPreviewBox);
            Run("硬件值与遥测校验：哨兵网卡速率、多卡优先级、STATE all 字段与大轴图表", TestHardwareValuesAndTelemetrySanity);
            Run("控制协议：载荷编码与非法数值告警回退", TestControlPayloadAndSafeJson);
            Run("协议组帧：0x5A/0x5B 转义与超 255 字节双字节长度", TestProtoBuildFrameEscapingAndLength);
            Run("Hydregon 回归：温标/命令/图表类型/传感器优先级与多设备隔离", TestHydregonMetricsControlAndSensors);
            Run("Hydregon 回归：渲染器不透明度/非均匀缩放、属性条件字段与并发写锁", TestHydregonRendererAndInspector);
            RefactorGuardrails.RunAll(Run);

            Console.WriteLine();
            Console.WriteLine("总计: 通过 " + _passed + "，失败 " + _failed);
            return _failed == 0 ? 0 : 1;
        }

        private static void Run(string name, Action body)
        {
            try
            {
                body();
                _passed++;
                Console.WriteLine("[PASS] " + name);
            }
            catch (Exception e)
            {
                _failed++;
                Console.WriteLine("[FAIL] " + name + " -> " + e);
            }
        }

        internal static void Assert(bool cond, string message)
        {
            if (!cond) throw new InvalidOperationException("断言失败: " + message);
        }

        private static void TestCrc32Vector()
        {
            byte[] data = Encoding.ASCII.GetBytes("123456789");
            uint crc = Firmware.Crc32(data, 0, data.Length);
            Assert(crc == 0xCBF43926u, "期望 0xCBF43926，实际 0x" + crc.ToString("X8"));
        }

        private static void TestFirmwareInvalidInputs()
        {
            FirmwareImage empty = Firmware.ParseBytes(new byte[0], "empty.img");
            Assert(!empty.Valid && empty.Problems.Count > 0, "空文件必须校验失败");

            byte[] junk = new byte[4096];
            FirmwareImage badMagic = Firmware.ParseBytes(junk, "junk.img");
            Assert(!badMagic.Valid && badMagic.Problems.Count > 0, "无 AIC.FW 魔数必须失败");

            byte[] fakeHead = new byte[0x200];
            Encoding.ASCII.GetBytes("AIC.FW").CopyTo(fakeHead, 0);
            // metaOffset = 0x800 > file length
            fakeHead[0x14C] = 0x00; fakeHead[0x14D] = 0x08;
            fakeHead[0x150] = 0x00; fakeHead[0x151] = 0x02;
            FirmwareImage badRange = Firmware.ParseBytes(fakeHead, "trunc.img");
            Assert(!badRange.Valid && badRange.Problems.Count >= 2, "越界头与缺组件必须被拦截");
        }

        private static void TestFirmwareRealAndCorrupted()
        {
            string root = FindRepoRoot();
            string[] candidates = new string[]
            {
                Path.Combine(root, "_local", "firmware_ES1099.img"),
                Path.Combine(root, "_local", "firmware_FS0600.img")
            };

            bool testedAny = false;
            foreach (string path in candidates)
            {
                if (!File.Exists(path)) continue;
                testedAny = true;

                FirmwareImage img = Firmware.Parse(path);
                Assert(img.Valid, Path.GetFileName(path) + " 应当通过校验，但报告: " + string.Join("; ", img.Problems));
                Assert(img.Components.Count >= 7, "期望至少 7 个组件，实际 " + img.Components.Count);

                // 验证 --out JSON 格式与 valid / problems 字段一致
                string okJsonPath = Path.Combine(Path.GetTempPath(), "aigo-test-fw-ok-" + Guid.NewGuid().ToString("N") + ".json");
                try
                {
                    int rc = Firmware.WriteInfo(path, okJsonPath);
                    Assert(rc == 0, "合法镜像 Firmware.WriteInfo 应返回 0");
                    Dictionary<string, object> parsed = Json.Parse(File.ReadAllText(okJsonPath, Encoding.UTF8)) as Dictionary<string, object>;
                    Assert(parsed != null, "JSON 应可解析");
                    Assert(J.Bool(parsed, "valid"), "JSON 的 valid 应为 true");
                    List<object> problems = J.GetArr(parsed, "problems");
                    Assert(problems != null && problems.Count == 0, "JSON 的 problems 应为空数组");
                }
                finally
                {
                    if (File.Exists(okJsonPath)) File.Delete(okJsonPath);
                }

                // 篡改最后一个组件的 1 个字节：必须检出 CRC32 失败
                byte[] mutated = File.ReadAllBytes(path);
                FirmwareComponent target = img.Components[img.Components.Count - 1];
                mutated[target.Offset + 16] ^= 0xFF;

                FirmwareImage broken = Firmware.ParseBytes(mutated, "corrupt.img");
                Assert(!broken.Valid, "篡改后镜像必须校验失败");
                Assert(broken.Problems.Count == 1 && broken.Problems[0].IndexOf("CRC32", StringComparison.Ordinal) >= 0,
                    "应精确报告 CRC32 不匹配");

                // 通过文件走一遍 Firmware.WriteInfo，确保即使失败也会写出 valid=false 与 problems
                string badImgPath = Path.Combine(Path.GetTempPath(), "aigo-test-bad-" + Guid.NewGuid().ToString("N") + ".img");
                string badJsonPath = Path.Combine(Path.GetTempPath(), "aigo-test-fw-bad-" + Guid.NewGuid().ToString("N") + ".json");
                try
                {
                    File.WriteAllBytes(badImgPath, mutated);
                    int rc = Firmware.WriteInfo(badImgPath, badJsonPath);
                    Assert(rc != 0, "损坏镜像 Firmware.WriteInfo 应返回非零");
                    Dictionary<string, object> parsed = Json.Parse(File.ReadAllText(badJsonPath, Encoding.UTF8)) as Dictionary<string, object>;
                    Assert(parsed != null && !J.Bool(parsed, "valid"), "损坏镜像 JSON 的 valid 应为 false");
                    List<object> problems = J.GetArr(parsed, "problems");
                    Assert(problems != null && problems.Count == 1, "损坏镜像 JSON 的 problems 应有 1 条原因");
                }
                finally
                {
                    if (File.Exists(badImgPath)) File.Delete(badImgPath);
                    if (File.Exists(badJsonPath)) File.Delete(badJsonPath);
                }
            }

            if (!testedAny)
                Console.WriteLine("  (提示: _local 下未找到 *.img，已跳过真镜像测试)");
        }

        private static void TestTransferDeclareStateMachine()
        {
            TransferResult fail;
            Assert(Link.AcceptDeclare("{}", "1 200", Link.ReplyError.None, true, out fail),
                "200 应接受宣告");
            Assert(Link.AcceptDeclare("", "1 200", Link.ReplyError.None, true, out fail),
                "200 空正文应接受宣告");

            Assert(!Link.AcceptDeclare(null, null, Link.ReplyError.Timeout, true, out fail),
                "超时必须中止宣告");
            Assert(!fail.TransportBroken && fail.Stage == "transport",
                "单次超时不应立即判 TransportBroken");

            Assert(!Link.AcceptDeclare(null, null, Link.ReplyError.WriteFailed, true, out fail),
                "写失败必须中止宣告");
            Assert(fail.TransportBroken, "写失败必须标记 TransportBroken");

            Assert(!Link.AcceptDeclare(null, null, Link.ReplyError.ReadClosed, false, out fail),
                "读线程退出必须中止宣告");
            Assert(fail.TransportBroken, "读线程退出必须标记 TransportBroken");

            Assert(!Link.AcceptDeclare("{\"err\":1}", "1 400", Link.ReplyError.ProtocolError, true, out fail),
                "1 400 必须中止宣告");
            Assert(!fail.TransportBroken && fail.Status == "1 400", "400 不应判 TransportBroken");
        }

        private static void TestTransferCommitStateMachine()
        {
            TransferResult ok = Link.ClassifyCommit("{\"state\":\"success\"}", "1 200", Link.ReplyError.None, true);
            Assert(ok.Ok && !ok.Unverified && !ok.TransportBroken, "200 + 正文 = Ok");

            TransferResult unv = Link.ClassifyCommit("", "1 200", Link.ReplyError.None, true);
            Assert(!unv.Ok && unv.Unverified && !unv.TransportBroken, "200 + 空正文 = Unverified");

            TransferResult bad400 = Link.ClassifyCommit("{\"error\":\"size\"}", "1 400", Link.ReplyError.ProtocolError, true);
            Assert(!bad400.Ok && !bad400.Unverified && !bad400.TransportBroken,
                "400 + 错误正文绝不能算 Ok 或 Unverified");

            TransferResult timeout = Link.ClassifyCommit(null, null, Link.ReplyError.Timeout, true);
            Assert(!timeout.Ok && !timeout.Unverified && !timeout.TransportBroken,
                "超时绝不能算 Unverified");

            TransferResult wfail = Link.ClassifyCommit(null, null, Link.ReplyError.WriteFailed, true);
            Assert(!wfail.Ok && !wfail.Unverified && wfail.TransportBroken,
                "写失败必须标记 TransportBroken");

            TransferResult closed = Link.ClassifyCommit(null, null, Link.ReplyError.ReadClosed, false);
            Assert(!closed.Ok && !closed.Unverified && closed.TransportBroken,
                "读线程断开必须标记 TransportBroken");

            // JSON 转义校验
            string escaped = Proto.EscapeJson("a\"b\\c\nd");
            Assert(escaped == "a\\\"b\\\\c\\nd", "EscapeJson 结果异常: " + escaped);
        }

        private static void TestProtoReplyUnescapeAndUtf8()
        {
            // 构造一条含中文 UTF-8 正文与 Z/[(0x5A/0x5B) 且校验字节本身为 0x5A（转义成 5B 01）的应答报告
            string expectedBody = "{\"sn\":\"BYZL[1]\",\"name\":\"星璨大岚\"}";
            byte[] bodyBytes = Encoding.UTF8.GetBytes(expectedBody);
            string header = "1 200\r\nAckNumber=42\r\nContentType=json\r\nContentLength=" + bodyBytes.Length + "\r\n\r\n";
            byte[] headBytes = Encoding.ASCII.GetBytes(header);
            byte[] plain = new byte[headBytes.Length + bodyBytes.Length];
            Array.Copy(headBytes, plain, headBytes.Length);
            Array.Copy(bodyBytes, 0, plain, headBytes.Length, bodyBytes.Length);

            List<byte> wire = new List<byte>();
            wire.Add(0x00); // report id
            wire.Add(0x5A); // magic
            wire.Add(0x01); // escaped reply type
            wire.Add((byte)((plain.Length + 5) & 0xFF));
            foreach (byte b in plain)
            {
                if (b == 0x5A) { wire.Add(0x5B); wire.Add(0x01); }
                else if (b == 0x5B) { wire.Add(0x5B); wire.Add(0x02); }
                else wire.Add(b);
            }
            // 校验字节为 0x5A -> 转义成两字节 5B 01
            wire.Add(0x5B);
            wire.Add(0x01);
            wire.Add(0x5A); // tail
            wire.Add(0x00); // padding

            byte[] report = wire.ToArray();
            Assert(Proto.ReplyStatus(report, report.Length) == "1 200", "状态行应为 1 200");
            Assert(Proto.ReplyAck(report, report.Length) == 42, "AckNumber 应为 42");
            string actualBody = Proto.ReplyBody(report, report.Length);
            Assert(actualBody == expectedBody, "解码正文不匹配: " + actualBody);

            // 空数组与无魔数包不能抛异常
            Assert(Proto.ReplyBody(new byte[0], 0) == "", "空包应返回空串");
            Assert(Proto.ReplyAck(new byte[] { 0x00, 0x01, 0x02 }, 3) == -1, "无魔数包应返回 -1");
        }

        private static void TestSharedMetricsAndTempUnit()
        {
            Metrics m = Metrics.Demo();
            m.CpuTemp = 50;
            using (Streamer s = new Streamer("", 1, m))
            {
                s.TempUnit = "℉";
                Assert(m.TempUnit == "°F", "Streamer.TempUnit 应规范化为官方 °F 并同步到共享 Metrics");
                Assert(m.Resolve("CPU Temperature") == "122°F", "华氏转换应为 122°F，实际 " + m.Resolve("CPU Temperature"));
                s.TempUnit = "℃";
                Assert(m.Resolve("CPU Temperature") == "50°C", "切回摄氏应为 50°C");
            }

            // 并发图表采样与读取压测
            List<Exception> errs = new List<Exception>();
            Thread writer = new Thread(delegate()
            {
                try
                {
                    Dictionary<string, int> caps = new Dictionary<string, int> { { "CPU Usage", 10 } };
                    for (int i = 0; i < 300; i++)
                    {
                        m.CpuUsage = i % 100;
                        m.SampleCharts(caps);
                    }
                }
                catch (Exception e) { lock (errs) errs.Add(e); }
            });
            Thread reader = new Thread(delegate()
            {
                try
                {
                    for (int i = 0; i < 300; i++)
                    {
                        double[] arr = m.ChartSamples("CPU Usage", 10);
                        if (arr == null || arr.Length == 0) throw new InvalidOperationException("empty");
                    }
                }
                catch (Exception e) { lock (errs) errs.Add(e); }
            });
            writer.Start();
            reader.Start();
            writer.Join();
            reader.Join();
            Assert(errs.Count == 0, "共享 Metrics 并发采样异常: " + (errs.Count > 0 ? errs[0].Message : ""));
        }

        private static void TestHidSafetyAndDoubleDispose()
        {
            int err;
            bool wrote = Hid.Write(new IntPtr(-1), new byte[16], 50, out err);
            Assert(!wrote, "无效句柄 Hid.Write 必须返回 false");

            Hid.Reader reader = new Hid.Reader(new IntPtr(-1));
            Assert(reader.Read(new byte[1025], 20) == -1, "无效句柄 Reader.Read 应返回 -1");
            reader.Dispose();
            reader.Dispose();
            Assert(reader.Read(new byte[1025], 20) == -1, "Dispose 后 Reader.Read 应安全返回 -1");

            Hid.Pipeline pipe = new Hid.Pipeline(new IntPtr(-1), 4);
            pipe.Push(new byte[32]);
            Assert(pipe.Failures > 0, "无效句柄 Pipeline.Push 应记录失败");
            pipe.Dispose();
            pipe.Dispose();

            Link link = new Link();
            Assert(!link.IsAlive, "未 Open 的 Link.IsAlive 应为 false");
            Assert(link.Command("conn", null, 50) == null, "未 Open 的 Link.Command 应返回 null");
            Assert(link.LastError == Link.ReplyError.ReadClosed, "未 Open 的 LastError 应为 ReadClosed");
            link.Dispose();
            link.Dispose();
        }

        private static void TestRenderNaNAndInfinity()
        {
            Dictionary<string, object> theme = BuildAllWidgetTheme(MakePngBase64(Color.CornflowerBlue, 16, 16), 24);

            // 1) 默认全 NaN + Stale Metrics
            Metrics nanMetrics = new Metrics();
            using (Bitmap bmp = Renderer.RenderTheme(theme, nanMetrics))
            {
                Assert(bmp.Width == 640 && bmp.Height == 160, "NaN 渲染尺寸正确");
            }

            // 2) Infinity / 极值 / 混合 NaN 图表历史
            Metrics extreme = Metrics.Demo();
            extreme.CpuTemp = double.PositiveInfinity;
            extreme.GpuTemp = double.NegativeInfinity;
            extreme.CpuUsage = double.NaN;
            extreme.GpuUsage = 99999.0;
            extreme.ForcedHistory = new double[] { double.NaN, double.PositiveInfinity, -50, 42, double.NaN, 1200 };
            using (Bitmap bmp = Renderer.RenderTheme(theme, extreme))
            {
                Assert(bmp.Width == 640 && bmp.Height == 160, "极端值渲染尺寸正确");
            }

            // 3) SampleCharts 跳过 NaN 且按最大窗口去重
            Metrics sampleCheck = new Metrics();
            sampleCheck.MarkSampled();
            sampleCheck.CpuUsage = double.NaN;
            Dictionary<string, int> caps = new Dictionary<string, int>();
            caps["CPU Usage"] = 5;
            sampleCheck.SampleCharts(caps);
            Assert(!sampleCheck.ChartHistory.ContainsKey("CPU Usage"), "SampleCharts 不应把 NaN 推进历史");

            sampleCheck.CpuUsage = 37;
            sampleCheck.SampleCharts(caps);
            Assert(sampleCheck.ChartHistory["CPU Usage"].Count == 1, "有效值每拍只应追加 1 次");
        }

        private static void TestRenderConcurrencyAndEviction()
        {
            // 生成 60 张不同图片（超过 ImageCacheLimit=48）与多字号（超过 FontCacheLimit=64）以强制持续淘汰。
            string[] images = new string[60];
            for (int i = 0; i < images.Length; i++)
                images[i] = MakePngBase64(Color.FromArgb(255, (i * 17) % 256, (i * 53) % 256, (i * 97) % 256), 12, 12);

            List<Exception> errors = new List<Exception>();
            object errLock = new object();
            Thread[] threads = new Thread[4];

            for (int t = 0; t < threads.Length; t++)
            {
                int tid = t;
                threads[t] = new Thread(delegate()
                {
                    try
                    {
                        Metrics m = Metrics.Demo();
                        for (int iter = 0; iter < 80; iter++)
                        {
                            int imgIdx = (tid * 19 + iter) % images.Length;
                            double fontSize = 10 + ((tid * 23 + iter) % 72);
                            Dictionary<string, object> theme = BuildAllWidgetTheme(images[imgIdx], fontSize);
                            using (Bitmap bmp = Renderer.RenderTheme(theme, m))
                            {
                                if (bmp.Width != 640) throw new InvalidOperationException("unexpected width");
                            }

                            Dictionary<string, object> tp = new Dictionary<string, object>();
                            tp["fontFamily"] = "Microsoft YaHei";
                            tp["fontSize"] = fontSize;
                            double w, h;
                            Renderer.MeasureWidget(tp, "CPU 56℃ " + iter, 1.5f, out w, out h);
                            if (w <= 0 || h <= 0) throw new InvalidOperationException("measure returned zero");
                        }
                    }
                    catch (Exception ex)
                    {
                        lock (errLock) errors.Add(ex);
                    }
                });
                threads[t].IsBackground = true;
                threads[t].Start();
            }

            foreach (Thread th in threads) th.Join();
            Assert(errors.Count == 0, "并发渲染出现异常: " + (errors.Count > 0 ? errors[0].ToString() : ""));
        }

        private static void TestDWriteConcurrencyAndEdgeCases()
        {
            Assert(DWrite.RenderMask("", "Microsoft YaHei", 24f, 500,
                DWrite.RenderingNaturalSymmetric, DWrite.MeasuringNatural) == null, "空字符串应返回 null");
            Assert(DWrite.RenderMask("abc", "Microsoft YaHei", 0f, 500,
                DWrite.RenderingNaturalSymmetric, DWrite.MeasuringNatural) == null, "字号 0 应返回 null");
            Assert(DWrite.RenderMask("abc", "Microsoft YaHei", float.NaN, 500,
                DWrite.RenderingNaturalSymmetric, DWrite.MeasuringNatural) == null, "NaN 字号应返回 null");

            List<Exception> errors = new List<Exception>();
            object errLock = new object();
            Thread[] threads = new Thread[4];
            for (int t = 0; t < threads.Length; t++)
            {
                int tid = t;
                threads[t] = new Thread(delegate()
                {
                    try
                    {
                        for (int i = 0; i < 40; i++)
                        {
                            // 包含非 BMP 代理对字符与中文
                            string txt = "温度 56℃ " + "\U0001F525" + " #" + tid + "-" + i;
                            DWrite.Mask mask = DWrite.RenderMask(txt, "Microsoft YaHei", 24f + (i % 10),
                                (i % 2 == 0) ? 500 : 800, DWrite.RenderingNaturalSymmetric, DWrite.MeasuringNatural);
                            if (mask != null && mask.Bitmap != null) mask.Bitmap.Dispose();
                        }
                    }
                    catch (Exception ex)
                    {
                        lock (errLock) errors.Add(ex);
                    }
                });
                threads[t].IsBackground = true;
                threads[t].Start();
            }
            foreach (Thread th in threads) th.Join();
            Assert(errors.Count == 0, "DWrite 并发异常: " + (errors.Count > 0 ? errors[0].ToString() : ""));
        }

        private static void TestBackdropDetachedBitmap()
        {
            string pngPath = Path.Combine(Path.GetTempPath(), "aigo-test-bg-" + Guid.NewGuid().ToString("N") + ".png");
            try
            {
                using (Bitmap src = new Bitmap(32, 16, PixelFormat.Format32bppArgb))
                using (Graphics g = Graphics.FromImage(src))
                {
                    g.Clear(Color.DarkSlateBlue);
                    src.Save(pngPath, ImageFormat.Png);
                }

                Dictionary<string, object> bg = new Dictionary<string, object>();
                bg["type"] = "PNG";
                bg["path"] = pngPath;
                Dictionary<string, object> theme = new Dictionary<string, object>();
                theme["background"] = bg;

                using (Backdrop backdrop = Backdrop.Load(theme, 32, 16, 1))
                {
                    Assert(backdrop.Count == 1, "应加载 1 帧背景");
                    using (Bitmap frame = backdrop.Frame(0))
                    {
                        GC.Collect();
                        GC.WaitForPendingFinalizers();
                        using (MemoryStream ms = new MemoryStream())
                        {
                            frame.Save(ms, ImageFormat.Png);
                            Assert(ms.Length > 0, "分离流后的 Bitmap 应可正常重新编码");
                        }
                    }
                }
            }
            finally
            {
                if (File.Exists(pngPath)) File.Delete(pngPath);
            }
        }

        private static void TestJsonAndColorSafety()
        {
            // 截断 JSON 必须抛 FormatException 而非 IndexOutOfRangeException
            string[] brokenInputs = new string[] { "{", "{\"a\"", "{\"a\":1", "[", "[1", "tru", "\"abc" };
            foreach (string bad in brokenInputs)
            {
                bool gotFormat = false;
                try { Json.Parse(bad); }
                catch (FormatException) { gotFormat = true; }
                Assert(gotFormat, "截断输入应抛 FormatException: " + bad);
            }

            // 过深嵌套必须抛 FormatException 而非 StackOverflow
            string deep = new string('[', 100) + new string(']', 100);
            bool depthCaught = false;
            try { Json.Parse(deep); }
            catch (FormatException) { depthCaught = true; }
            Assert(depthCaught, "过深嵌套应抛 FormatException");

            // J.Color 非法输入与越界通道：必须回退/钳制并触发警告钩子
            List<string> warnings = new List<string>();
            Action<string> prevWarn = J.Warn;
            J.Warn = delegate(string msg) { warnings.Add(msg); };
            try
            {
                Color fallback = Color.FromArgb(255, 11, 22, 33);
                Assert(J.Color("#gggggg", fallback) == fallback, "非法十六进制应回退默认值");
                Assert(J.Color("rgba(10, 20", fallback) == fallback, "缺右括号应回退默认值");
                Assert(J.Color("rgba(10, 20, abc, 1)", fallback) == fallback, "非法数字应回退默认值");
                Color clamped = J.Color("rgba(999, -5, 128, 2.0)", fallback);
                Assert(clamped.R == 255 && clamped.G == 0 && clamped.B == 128 && clamped.A == 255,
                    "越界 RGB 应钳制到 0..255");
                Assert(warnings.Count == 4, "每次回退/钳制都应输出警告，实际 " + warnings.Count);
                // Json.Write / JsonOut 遇 NaN / Infinity 应触发告警并写出可重新解析的合法 JSON（回退 0）
                Dictionary<string, object> badNums = new Dictionary<string, object>
                {
                    { "a", double.NaN },
                    { "b", double.PositiveInfinity },
                    { "c", 42.0 }
                };
                int beforeNumWarns = warnings.Count;
                string serialized = OpenAigo.App.JsonOut.Write(badNums);
                Assert(warnings.Count == beforeNumWarns + 2, "NaN 与 Infinity 各应产生 1 条警告");
                Dictionary<string, object> roundTrip = Json.Parse(serialized) as Dictionary<string, object>;
                Assert(roundTrip != null && J.Num(roundTrip, "a", -1) == 0 && J.Num(roundTrip, "b", -1) == 0
                    && J.Num(roundTrip, "c", -1) == 42, "NaN/Infinity 应安全回退为 0 并可往返解析");
            }
            finally
            {
                J.Warn = prevWarn;
            }
        }

        private static void TestMediaContainmentAndSettings()
        {
            string root = @"C:\Users\Test\AppData\Roaming\aigo\media";
            Assert(OpenAigo.App.MediaLib.IsInsideDirectory(root + @"\1920X462\abc.png", root), "目录内文件应允许");
            Assert(!OpenAigo.App.MediaLib.IsInsideDirectory(root + @"2\abc.png", root), "同前缀兄弟目录必须拒绝");
            Assert(!OpenAigo.App.MediaLib.IsInsideDirectory(root + @"\..\store.json", root), ".. 路径穿越必须拒绝");
            Assert(!OpenAigo.App.MediaLib.IsInsideDirectory(@"C:\Windows\System32\cmd.exe", root), "系统目录必须拒绝");

            Assert(OpenAigo.App.Settings.ParseTempUnit("℉") == "°F", "应将历史 Unicode ℉ 规范化为官方 °F");
            Assert(OpenAigo.App.Settings.ParseTempUnit("°F") == "°F", "应识别 °F");
            Assert(OpenAigo.App.Settings.ParseTempUnit("℃") == "°C", "应将历史 Unicode ℃ 规范化为官方 °C");
            Assert(OpenAigo.App.Settings.ParseTempUnit("°C") == "°C", "应识别 °C");
        }

        private static void TestArcLockBitsRendering()
        {
            Metrics m = Metrics.Demo();
            m.CpuTemp = 75;
            Dictionary<string, object> theme = BuildAllWidgetTheme(MakePngBase64(Color.Red, 8, 8), 20);
            using (Bitmap bmp = Renderer.RenderTheme(theme, m))
            {
                // 验证圆弧区域（x=240..316, y=10..86）确实画出了非透明像素
                int opaque = 0;
                for (int y = 10; y < 86; y++)
                    for (int x = 240; x < 316; x++)
                        if (bmp.GetPixel(x, y).A > 0) opaque++;
                Assert(opaque > 500, "LockBits 圆弧渲染应产生可见像素，实际 " + opaque);
            }
        }

        private static void TestThemeLibrary()
        {
            List<object> themes = new List<object>();
            Dictionary<string, object> t1 = OpenAigo.App.ThemeLibrary.CreateBlank(themes);
            Dictionary<string, object> t2 = OpenAigo.App.ThemeLibrary.CreateBlank(themes);
            Assert(J.Str(t1, "name") == "新主题 1" && J.Str(t2, "name") == "新主题 2", "空白主题自动递增命名");
            Assert(J.Str(t1, "id") != J.Str(t2, "id"), "空白主题 ID 必须唯一");

            Dictionary<string, object> cloned = OpenAigo.App.ThemeLibrary.Clone(t1, themes, "副本");
            Assert(cloned != null && J.Str(cloned, "name") == "副本" && J.Str(cloned, "id") != J.Str(t1, "id"),
                "克隆主题应分配新 ID");

            // 导入整份 store 与单个主题均应去重命名
            Dictionary<string, object> importRoot = new Dictionary<string, object>
            {
                { "customizationTheme", new List<object> { t1 } }
            };
            int imported = OpenAigo.App.ThemeLibrary.ImportFromRoot(importRoot, themes);
            Assert(imported == 1 && themes.Count == 4, "应成功导入 1 个主题");
            Assert(J.Str(J.Obj(themes[3]), "name") == "新主题 1 2", "同名导入应自动避让");

            // RecordActive：跳过 VID* 节点、更新设备当前主题、recent 最多保留 5 条且去重置顶
            Dictionary<string, object> devReal = new Dictionary<string, object>
            {
                { "deviceConfig", new Dictionary<string, object> { { "screenStatus", "round" } } }
            };
            Dictionary<string, object> devVid = new Dictionary<string, object>();
            Dictionary<string, object> store = new Dictionary<string, object>
            {
                { "devicesInfo", new Dictionary<string, object> { { "VID_1D6B", devVid }, { "SN001", devReal } } }
            };
            for (int i = 0; i < 7; i++)
            {
                Dictionary<string, object> ti = OpenAigo.App.ThemeLibrary.CreateBlank(themes);
                OpenAigo.App.ThemeLibrary.RecordActive(store, ti);
            }
            OpenAigo.App.ThemeLibrary.RecordActive(store, t1);
            List<object> recent = J.GetArr(store, "recentUsedTheme");
            Assert(recent != null && recent.Count == 5, "recentUsedTheme 最多 5 条，实际 " + (recent == null ? -1 : recent.Count));
            Assert(J.Str(J.Obj(recent[0]), "id") == J.Str(t1, "id"), "最新激活的主题应排在首位");
            Assert(!devVid.ContainsKey("currentThemeId"), "VID* 占位设备节点不应被写入");
            Assert(OpenAigo.App.ThemeLibrary.IsRecent(store, t1), "IsRecent 应命中刚激活主题");

            string activeId;
            bool roundScreen;
            OpenAigo.App.ThemeLibrary.ReadDeviceState(store, out activeId, out roundScreen);
            Assert(activeId == J.Str(t1, "id") && roundScreen, "ReadDeviceState 应读出当前主题与圆屏标记");

            Dictionary<string, object> preset = new Dictionary<string, object> { { "id", "100000000001" } };
            Assert(OpenAigo.App.ThemeLibrary.IsPreset(preset) && !OpenAigo.App.ThemeLibrary.IsPreset(t1), "IsPreset 判定正确");

            // 分辨率过滤：混入 1920x462 / 1480x720 / 320x320 时只展示当前屏幕尺寸主题
            List<object> multi = new List<object>
            {
                new Dictionary<string, object> { { "id", "a" }, { "name", "御姐" }, { "width", "1920" }, { "height", "462" } },
                new Dictionary<string, object> { { "id", "b" }, { "name", "御姐" }, { "width", "1480" }, { "height", "720" } },
                new Dictionary<string, object> { { "id", "c" }, { "name", "御姐" }, { "width", "320" }, { "height", "320" } },
                new Dictionary<string, object> { { "id", "d" }, { "name", "" }, { "width", "1920" }, { "height", "462" } }
            };
            List<int> visible = OpenAigo.App.ThemeLibrary.VisibleIndices(multi, 1920, 462);
            Assert(visible.Count == 2 && visible[0] == 0 && visible[1] == 3, "只应筛出 1920x462 的 2 条主题");
            Assert(OpenAigo.App.ThemeLibrary.DisplayName(J.Obj(multi[3])) == "d", "空名称主题应回退显示 ID");

            int sw, sh;
            Dictionary<string, object> devStore = new Dictionary<string, object>
            {
                { "devicesInfo", new Dictionary<string, object>
                    {
                        { "SN1", new Dictionary<string, object> { { "currentThemeId", "a" } } }
                    }
                },
                { "customizationTheme", multi }
            };
            OpenAigo.App.ThemeLibrary.ResolveScreenSize(devStore, "a", out sw, out sh);
            Assert(sw == 1920 && sh == 462, "应从当前主题推断屏幕分辨率 1920x462");

            // 素材库按分辨率过滤
            Dictionary<string, object> mediaStore = new Dictionary<string, object>
            {
                { OpenAigo.App.MediaLib.StoreKey, new List<object>
                    {
                        new Dictionary<string, object> { { "name", "a.png" }, { "dpi", "1920X462" }, { "path", "a.png" } },
                        new Dictionary<string, object> { { "name", "b.png" }, { "dpi", "320X320" }, { "path", "b.png" } }
                    }
                }
            };
            List<OpenAigo.App.MediaEntry> filteredMedia = OpenAigo.App.MediaLib.Entries(mediaStore, "1920X462");
            Assert(filteredMedia.Count == 1 && filteredMedia[0].Name == "a.png", "素材库应按 dpi 过滤");
        }

        private static void TestControlPayloadAndSafeJson()
        {
            Assert(Control.CmdFor("osd") == "osdState" && Control.CmdFor("brightness") == "brightness", "CmdFor 映射正确");
            Assert(Control.PayloadFor("brightness", "75") == "{\"value\":75}", "整数载荷正确");
            Assert(Control.PayloadFor("rotate", "90") == "{\"degree\":90}", "角度载荷正确");
            Assert(Control.PayloadFor("presetThemeId", "2") == "{\"index\":2}", "预设索引载荷正确");
            Assert(Control.PayloadFor("osd", "0") == "{\"enable\":false}" && Control.PayloadFor("osd", "1") == "{\"enable\":true}",
                "开关载荷正确");

            // power 事件必须经 Utf8JsonWriter 安全转义
            string powerPayload = Control.PayloadFor("power", "sleep\"test\\x");
            Dictionary<string, object> parsedPower = Json.Parse(powerPayload) as Dictionary<string, object>;
            Assert(parsedPower != null && J.Str(parsedPower, "event") == "sleep\"test\\x", "power JSON 转义往返一致");

            List<string> warnings = new List<string>();
            Action<string> prevWarn = J.Warn;
            J.Warn = delegate(string msg) { warnings.Add(msg); };
            try
            {
                Assert(Control.PayloadFor("brightness", "abc") == "{\"value\":0}", "非法数值应回退 0");
                Assert(Control.SafeJson("{\"ok\":1}") == "{\"ok\":1}", "合法 JSON 应原样返回");
                Assert(Control.SafeJson("{broken") == "null", "非法 JSON 应回退 null");
                Assert(warnings.Count == 2, "非法数值与非法 JSON 各应产生 1 条警告，实际 " + warnings.Count);
            }
            finally
            {
                J.Warn = prevWarn;
            }
        }

        private static Dictionary<string, object> BuildAllWidgetTheme(string imgBase64, double fontSize)
        {
            Dictionary<string, object> canvas = new Dictionary<string, object>();
            canvas["width"] = 640.0;
            canvas["height"] = 160.0;

            List<object> widgets = new List<object>();

            // text
            widgets.Add(Widget("text", new Dictionary<string, object>
            {
                { "x", 10.0 }, { "y", 10.0 }, { "content", "测试文本" },
                { "fontFamily", "Microsoft YaHei" }, { "fontSize", fontSize },
                { "textColor", "rgba(255,255,255,1)" }, { "canvasProperties", canvas }
            }));

            // data
            widgets.Add(Widget("data", new Dictionary<string, object>
            {
                { "x", 120.0 }, { "y", 10.0 }, { "source", "CPU Temperature" },
                { "fontFamily", "Microsoft YaHei" }, { "fontSize", fontSize },
                { "textColor", "#ffffff" }, { "canvasProperties", canvas }
            }));

            // arc (full 360)
            widgets.Add(Widget("arc", new Dictionary<string, object>
            {
                { "x", 240.0 }, { "y", 10.0 }, { "radius", 30.0 }, { "width", 8.0 },
                { "angleStart", 0.0 }, { "angleEnd", 360.0 }, { "minValue", 0.0 }, { "maxValue", 100.0 },
                { "source", "CPU Temperature" }, { "startColor", "#ff0000" }, { "endColor", "#00ff00" },
                { "bgColor", "#333" }, { "cornerRadius", true }, { "canvasProperties", canvas }
            }));

            // arc (half 180)
            widgets.Add(Widget("arc", new Dictionary<string, object>
            {
                { "x", 330.0 }, { "y", 10.0 }, { "radius", 30.0 }, { "width", 8.0 },
                { "angleStart", 0.0 }, { "angleEnd", 180.0 }, { "minValue", 0.0 }, { "maxValue", 100.0 },
                { "source", "GPU Usage" }, { "startColor", "#0000ff" }, { "endColor", "#00ffff" },
                { "bgColor", "#333" }, { "cornerRadius", false }, { "canvasProperties", canvas }
            }));

            // chart (line)
            widgets.Add(Widget("chart", new Dictionary<string, object>
            {
                { "x", 420.0 }, { "y", 10.0 }, { "width", 90.0 }, { "height", 50.0 },
                { "source", "CPU Temperature" }, { "chartType", "line" }, { "maxTickCount", 10.0 },
                { "maxValue", 100.0 }, { "lineColor", "#00ff88" }, { "lineWidth", 2.0 },
                { "canvasProperties", canvas }
            }));

            // chart (bar)
            widgets.Add(Widget("chart", new Dictionary<string, object>
            {
                { "x", 520.0 }, { "y", 10.0 }, { "width", 90.0 }, { "height", 50.0 },
                { "source", "GPU Usage" }, { "chartType", "bar" }, { "maxTickCount", 10.0 },
                { "maxValue", 100.0 }, { "lineColor", "#ff8800" }, { "lineWidth", 2.0 },
                { "canvasProperties", canvas }
            }));

            // bar
            widgets.Add(Widget("bar", new Dictionary<string, object>
            {
                { "x", 10.0 }, { "y", 100.0 }, { "width", 120.0 }, { "height", 16.0 },
                { "source", "CPU Temperature" }, { "maxValue", 100.0 }, { "cornerRadius", 4.0 },
                { "startColor", "#00ff00" }, { "endColor", "#ff0000" }, { "bgColor", "#444" },
                { "canvasProperties", canvas }
            }));

            // img
            widgets.Add(Widget("img", new Dictionary<string, object>
            {
                { "x", 150.0 }, { "y", 95.0 }, { "width", 32.0 }, { "height", 32.0 },
                { "base64", imgBase64 }, { "opacity", 80.0 }, { "canvasProperties", canvas }
            }));

            // line
            widgets.Add(Widget("line", new Dictionary<string, object>
            {
                { "x", 200.0 }, { "y", 110.0 }, { "width", 100.0 }, { "height", 2.0 },
                { "canvasProperties", canvas }
            }));

            Dictionary<string, object> osd = new Dictionary<string, object>();
            osd["widget"] = widgets;
            Dictionary<string, object> theme = new Dictionary<string, object>();
            theme["width"] = 640.0;
            theme["height"] = 160.0;
            theme["osd"] = osd;
            return theme;
        }

        private static Dictionary<string, object> Widget(string type, Dictionary<string, object> prop)
        {
            Dictionary<string, object> w = new Dictionary<string, object>();
            w["type"] = type;
            w["layerIndex"] = 1.0;
            w["property"] = new List<object> { prop };
            return w;
        }

        private static string MakePngBase64(Color color, int w, int h)
        {
            using (Bitmap bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb))
            using (Graphics g = Graphics.FromImage(bmp))
            using (MemoryStream ms = new MemoryStream())
            {
                g.Clear(color);
                bmp.Save(ms, ImageFormat.Png);
                return "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
            }
        }

        private static string FindRepoRoot()
        {
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            for (int i = 0; i < 8 && !string.IsNullOrEmpty(dir); i++)
            {
                if (File.Exists(Path.Combine(dir, "OpenAigo.slnx"))) return dir;
                dir = Path.GetDirectoryName(dir);
            }
            return Environment.CurrentDirectory;
        }

        private static void TestAllOsdSources()
        {
            Metrics m = new Metrics();
            m.CpuTemp = 55; m.CpuUsage = 30; m.CpuFreq = 4800; m.CpuPower = 85;
            m.GpuTemp = 48; m.GpuHotSpotTemp = 62; m.GpuUsage = 40; m.GpuFreq = 2500; m.GpuPower = 120;
            m.CpuFan = 1400; m.GpuFan = 0; m.PumpFan = 2600;
            m.MemTotalMb = 32768; m.MemUsedMb = 16384; m.MemLoad = 50;
            m.DiskTotalGb = 2000; m.DiskUsedGb = 800; m.DiskLoad = 40; m.DiskTemp = 38;
            m.NetDownKbps = 2048; m.NetUpKbps = 512;
            m.MotherboardName = "B650M"; m.DiskName = "SSD 990"; m.Fps = 144; m.Volume = 72;
            m.SetDriveLoad("C:", 63);
            m.MarkSampled();

            Assert(m.Resolve("CPU Fan Speed") == "1400RPM", "CPU Fan Speed");
            Assert(m.Resolve("GPU Fan Speed") == "0RPM", "GPU Fan Speed 停转应显示 0RPM");
            Assert(m.Resolve("Pump Speed") == "2600RPM", "Pump Speed");
            Assert(m.Resolve("Memory Usage") == "50%", "Memory Usage");
            Assert(m.Resolve("Memory Total") == "32G", "Memory Total");
            Assert(m.Resolve("Main HardDisk Usage") == "40%", "Main HardDisk Usage");
            Assert(m.Resolve("Download Speed") == "2MB/s", "Download Speed 2048KB -> 2MB/s");
            Assert(m.Resolve("Upload Speed") == "512KB/s", "Upload Speed");
            Assert(m.Resolve("GPU Hot Spot Temperature") == "62°C", "GPU Hot Spot");
            Assert(m.Resolve("Disk Temperature") == "38°C", "Disk Temperature");
            Assert(m.Resolve("Motherboard Name") == "B650M", "Motherboard Name");
            Assert(m.Resolve("Disk Name") == "SSD 990", "Disk Name");
            Assert(m.Resolve("Volume") == "72%", "系统音量 Volume");
            Assert(m.Resolve("C:") == "63%", "盘符 C: 占用率");
            Assert(Math.Abs(m.Value("CPU Frequency") - 4800) < 0.1, "Value(CPU Frequency)");
            Assert(Math.Abs(m.Value("Memory Usage") - 50) < 0.1, "Value(Memory Usage)");
            Assert(Math.Abs(m.Value("Volume") - 72) < 0.1, "Value(Volume)");
            Assert(Math.Abs(m.Value("C:") - 63) < 0.1, "Value(C:)");
            double liveVol;
            if (OpenAigo.Hardware.AudioVolume.TryRead(out liveVol))
            {
                Assert(liveVol >= 0 && liveVol <= 100, "实时系统音量应在 0..100，实际 " + liveVol);
                Console.WriteLine("  live system volume: " + liveVol + "%");
            }
        }

        private static void TestHWiNFOXmlParsing()
        {
            const string xml = @"<?xml version=""1.0""?><HWINFO><COMPUTER>
              <Property><Entry>Computer Brand Name</Entry><Description>ASUS</Description></Property>
              <SubNodes>
                <CPU><NodeName>Central Processor(s)</NodeName>
                  <Property><Entry>Number Of Processor Packages (Physical)</Entry><Description>1</Description></Property>
                  <SubNode><NodeName>Intel Core i5-13400</NodeName>
                    <Property><Entry>Processor Name</Entry><Description>Intel Core i5-13400</Description></Property>
                    <Property><Entry>CPU Thermal Design Power (TDP)</Entry><Description>65.0 W</Description></Property>
                  </SubNode>
                </CPU>
                <MOBO><NodeName>Motherboard</NodeName>
                  <Property><Entry>Motherboard Model</Entry><Description>ASUS PRIME B760M</Description></Property>
                  <Property><Entry>Motherboard Chipset</Entry><Description>Intel B760</Description></Property>
                </MOBO>
                <MEMORY><NodeName>Memory</NodeName>
                  <Property><Entry>Total Memory Size</Entry><Description>16 GBytes</Description></Property>
                  <Property><Entry>Memory Channels Supported</Entry><Description>2</Description></Property>
                  <SubNode><NodeName>Row: 2
                    DDR4 Kingston</NodeName>
                    <Property><Entry>Module Size</Entry><Description>16 GBytes</Description></Property>
                  </SubNode>
                </MEMORY>
                <VIDEO><NodeName>Video Adapter</NodeName>
                  <SubNode><NodeName>AMD Radeon RX 5600 XT</NodeName>
                    <Property><Entry>Video Chipset</Entry><Description>AMD Navi 10</Description></Property>
                  </SubNode>
                </VIDEO>
                <DRIVES><NodeName>Drives</NodeName>
                  <SubNode><NodeName>NVMe Drives</NodeName>
                    <SubNode><NodeName>NVMe SSD</NodeName>
                      <Property><Entry>Drive Model</Entry><Description>CN600 512GB</Description></Property>
                    </SubNode>
                  </SubNode>
                </DRIVES>
                <MONITOR><NodeName>Monitor</NodeName>
                  <SubNode><NodeName>DELL</NodeName>
                    <Property><Entry>Monitor Name</Entry><Description>DELL U2723QE</Description></Property>
                  </SubNode>
                </MONITOR>
                <NETWORK><NodeName>Network</NodeName>
                  <SubNode><NodeName>RTL8125</NodeName>
                    <Property><Entry>Network Card</Entry><Description>RealTek RTL8125</Description></Property>
                  </SubNode>
                </NETWORK>
                <SOUND><NodeName>Audio</NodeName>
                  <SubNode><NodeName>Intel Audio</NodeName>
                    <Property><Entry>Audio Adapter</Entry><Description>Intel cAVS</Description></Property>
                    <Property><Entry>Audio Controller Hardware ID</Entry><Description>PCI\VEN_8086</Description></Property>
                  </SubNode>
                </SOUND>
              </SubNodes></COMPUTER></HWINFO>";

            string json = OpenAigo.Hardware.SysInfo.ParseHWiNFOReport(xml);
            Assert(!string.IsNullOrEmpty(json), "ParseHWiNFOReport 不应返回空");
            Dictionary<string, object> root = Json.Parse(json) as Dictionary<string, object>;
            Assert(root != null, "JSON 应可解析");
            Assert(J.Str(J.Get(root, "cpu"), "Tdp") == "65.0 W", "CPU TDP 应解析");
            Assert(J.Str(J.Get(root, "motherboard"), "Chipset") == "Intel B760", "主板芯片组应解析");
            Assert(J.GetArr(J.Get(root, "memory"), "memorys").Count == 1, "内存 SubNode 应解析出 1 条");
            Assert(J.Str(J.Obj(J.GetArr(J.Get(root, "memory"), "memorys")[0]), "title") == "Row: 2 DDR4 Kingston", "多行 NodeName 应折叠空白");
            Assert(J.GetArr(J.Get(root, "gpu"), "drives").Count == 1, "GPU SubNode 应解析出 1 张卡");
            Assert(J.GetArr(J.Get(root, "disk"), "drives").Count == 1, "硬盘应解析出 1 块");
            Assert(J.GetArr(J.Get(root, "monitor"), "drives").Count == 1, "显示器 SubNode 应解析出 1 台");
            Assert(J.GetArr(J.Get(root, "network"), "drives").Count == 1, "网卡 SubNode 应解析出 1 张");
            Assert(J.GetArr(J.Get(root, "audio"), "drives").Count == 1, "声卡 SubNode 应解析出 1 张");
        }

        private static void TestZipThemeRoundTrip()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "openAigo-zip-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            string importedMediaPath = null;
            try
            {
                string bgPng = Path.Combine(tempDir, "bg-sample.png");
                using (Bitmap b = new Bitmap(32, 16))
                using (Graphics g = Graphics.FromImage(b))
                {
                    g.Clear(Color.FromArgb(255, 100, 50, 200));
                    b.Save(bgPng, ImageFormat.Png);
                }

                List<object> srcThemes = new List<object>();
                Dictionary<string, object> t = OpenAigo.App.ThemeLibrary.CreateBlank(srcThemes, 1920, 462);
                t["name"] = "测试主题包";
                J.Get(t, "background")["path"] = bgPng;
                J.Get(t, "background")["type"] = "PNG";

                string zipPath = Path.Combine(tempDir, "export.zip");
                OpenAigo.App.ThemeLibrary.ExportZip(t, zipPath);
                Assert(File.Exists(zipPath) && new FileInfo(zipPath).Length > 0, "ZIP 应成功生成");

                Dictionary<string, object> store = new Dictionary<string, object>();
                List<object> dstThemes = new List<object>();
                string err;
                int added = OpenAigo.App.ThemeLibrary.ImportZip(zipPath, store, dstThemes, out err);
                Assert(added == 1 && err == null, "ZIP 应导入 1 个主题，错误=" + err);
                Dictionary<string, object> got = J.Obj(dstThemes[0]);
                Assert(J.Str(got, "name") == "测试主题包", "主题名应保留");
                Assert(J.Str(got, "id") != J.Str(t, "id"), "导入后应分配新 ID");
                importedMediaPath = J.Str(J.Get(got, "background"), "path");
                Assert(!string.IsNullOrEmpty(importedMediaPath) && File.Exists(importedMediaPath),
                    "随包背景应自动导入并存在");
                Assert(OpenAigo.App.MediaLib.IsInsideMediaRoot(importedMediaPath),
                    "随包背景应落在托管素材目录内");
            }
            finally
            {
                try { if (importedMediaPath != null && File.Exists(importedMediaPath)) File.Delete(importedMediaPath); } catch (Exception) { }
                try { Directory.Delete(tempDir, true); } catch (Exception) { }
            }
        }

        private static void TestStageGeometryNoDoubleScale()
        {
            Dictionary<string, object> p = OpenAigo.App.Kinds.Template("text", 960, 231);
            p["content"] = "HELLO";
            p["fontSize"] = 40.0;
            p["x"] = 100.0;
            p["y"] = 50.0;
            Dictionary<string, object> w = new Dictionary<string, object>
            {
                { "type", "text" },
                { "property", new List<object> { p } }
            };
            OpenAigo.App.StageGeometry.Bounds b1, b2;
            Assert(OpenAigo.App.StageGeometry.Of(w, 1.0, out b1), "scale=1 测量成功");
            Assert(OpenAigo.App.StageGeometry.Of(w, 2.0, out b2), "scale=2 测量成功");
            Assert(Math.Abs(b1.Width - b2.Width) < 0.01 && Math.Abs(b1.Height - b2.Height) < 0.01,
                "画布坐标系下的文本宽高不应随 scale=2 被重复放大：" + b1.Width + " vs " + b2.Width);
        }

        private static void TestInspectorFontAndRenderFlags()
        {
            // 1. InspectorRow 字体行必须初始化 Text，避免可编辑 ComboBox 打开即空白
            Dictionary<string, object> props = OpenAigo.App.Kinds.Template("text", 960, 231);
            props["fontFamily"] = "DS-Digital";
            OpenAigo.App.Field fontField = new OpenAigo.App.Field("theme.typeface", "fontFamily", OpenAigo.App.FieldKind.Select);
            OpenAigo.App.InspectorRow row = new OpenAigo.App.InspectorRow(null, props, fontField,
                new List<object> { "DS-Digital", "Arial" });
            Assert(row.Text == "DS-Digital", "字体下拉 Text 应初始化为 DS-Digital，实际=" + row.Text);

            // 2. 图表 showGrid=false 时空白数据不应画出网格线；showGrid=true 应画出网格线
            Dictionary<string, object> cp = OpenAigo.App.Kinds.Template("chart", 400, 200);
            cp["x"] = 20.0; cp["y"] = 20.0; cp["width"] = 200.0; cp["height"] = 100.0;
            cp["source"] = "CPU Temperature";
            cp["showGrid"] = false;
            Dictionary<string, object> cw = new Dictionary<string, object>
            {
                { "type", "chart" }, { "property", new List<object> { cp } }
            };
            Dictionary<string, object> chartTheme = new Dictionary<string, object>
            {
                { "width", 400.0 }, { "height", 200.0 },
                { "osd", new Dictionary<string, object> { { "widget", new List<object> { cw } } } }
            };
            Metrics m = new Metrics();
            m.CpuTemp = double.NaN;
            m.SampleCharts(new Dictionary<string, int> { { "CPU Temperature", 5 } });
            int pxNoGrid = 0, pxWithGrid = 0;
            using (Bitmap bNo = Renderer.RenderTheme(chartTheme, m))
            {
                for (int y = 0; y < bNo.Height; y++)
                    for (int x = 0; x < bNo.Width; x++)
                        if (bNo.GetPixel(x, y).A > 0) pxNoGrid++;
            }
            cp["showGrid"] = true;
            using (Bitmap bYes = Renderer.RenderTheme(chartTheme, m))
            {
                for (int y = 0; y < bYes.Height; y++)
                    for (int x = 0; x < bYes.Width; x++)
                        if (bYes.GetPixel(x, y).A > 0) pxWithGrid++;
            }
            Assert(pxNoGrid == 0 && pxWithGrid > 100,
                "showGrid 开关应生效：关=" + pxNoGrid + "，开=" + pxWithGrid);

            // 3. 进度条 rotate=90 应仅旋转一次（竖条高度 > 宽度），不能旋转两次成 180° 横条
            Dictionary<string, object> bp = OpenAigo.App.Kinds.Template("bar", 400, 400);
            bp["x"] = 150.0; bp["y"] = 180.0; bp["width"] = 100.0; bp["height"] = 20.0;
            bp["rotate"] = 90.0; bp["bgColor"] = "#ffffff";
            Dictionary<string, object> bw = new Dictionary<string, object>
            {
                { "type", "bar" }, { "property", new List<object> { bp } }
            };
            Dictionary<string, object> barTheme = new Dictionary<string, object>
            {
                { "width", 400.0 }, { "height", 400.0 },
                { "osd", new Dictionary<string, object> { { "widget", new List<object> { bw } } } }
            };
            using (Bitmap bRot = Renderer.RenderTheme(barTheme, m))
            {
                int minX = 999, maxX = -1, minY = 999, maxY = -1;
                for (int y = 0; y < bRot.Height; y++)
                    for (int x = 0; x < bRot.Width; x++)
                        if (bRot.GetPixel(x, y).A > 128)
                        {
                            if (x < minX) minX = x; if (x > maxX) maxX = x;
                            if (y < minY) minY = y; if (y > maxY) maxY = y;
                        }
                int spanX = maxX - minX + 1;
                int spanY = maxY - minY + 1;
                Assert(spanY > spanX * 3, "bar 旋转 90° 后应为竖条（单次旋转），实际 " + spanX + "×" + spanY);
            }
        }

        private static void TestDeviceRotationSpec()
        {
            // 1. 1:1 方屏/圆屏 → 0°/90°/180°/270° 四档（step=90）
            Dictionary<string, object> roundDev = new Dictionary<string, object>
            {
                { "deviceConfig", new Dictionary<string, object> { { "screenRatio", "1:1" }, { "screenStatus", "round" } } }
            };
            OpenAigo.App.RotationSpec rSquare = OpenAigo.App.RotationSpec.Resolve(roundDev, "480X480");
            Assert(rSquare.Min == 0 && rSquare.Max == 270 && rSquare.Step == 90 && rSquare.Marks.Length == 4,
                "1:1 圆屏应为四档 0..270 step 90");
            Assert(rSquare.UiToHardware(90) == 90 && rSquare.UiToHardware(270) == 270
                && rSquare.HardwareToUi(180) == 180, "1:1 屏幕 UI 与硬件角度应 1:1 对应");

            // 2. 1920x462 长条屏（官方 C03P02S1099 默认 screenRotation=270, enableScreenRotationAlgorithm=true）
            //    → UI 0°/180° 两档，0° 对应正立硬件 270，180° 对应倒立硬件 90
            Dictionary<string, object> barDev = new Dictionary<string, object>
            {
                { "isSwitchDirection", false }
            };
            OpenAigo.App.RotationSpec rBar = OpenAigo.App.RotationSpec.Resolve(barDev, "1920X462");
            Assert(rBar.Min == 0 && rBar.Max == 180 && rBar.Step == 180 && rBar.Marks.Length == 2,
                "1920x462 应为 0°/180° 两档");
            Assert(rBar.UiToHardware(0) == 270 && rBar.UiToHardware(180) == 90, "0°/180° 应映射为硬件 270/90");
            Assert(rBar.HardwareToUi(270) == 0 && rBar.HardwareToUi(90) == 180, "硬件 270/90 应回显 0°/180°");
            Assert(rBar.StoredRotateToHardware(0) == 270 && rBar.StoredRotateToHardware(180) == 90,
                "store.json 里的 UI 角度 0/180 应还原为硬件 270/90");
            Assert(rBar.StoredRotateToHardware(270) == 270 && rBar.StoredRotateToHardware(90) == 90,
                "兼容旧版 store.json 误存的硬件角度 270/90");

            // 3. 竖屏切换方向（isSwitchDirection=true, screenRotation=270）→ 90°/270° 两档，映射硬件 0/180
            Dictionary<string, object> swDev = new Dictionary<string, object>
            {
                { "isSwitchDirection", true },
                { "deviceConfig", new Dictionary<string, object> { { "screenRatio", "77:320" }, { "enableScreenRotationAlgorithm", true }, { "screenRotation", 270.0 } } }
            };
            OpenAigo.App.RotationSpec rSw = OpenAigo.App.RotationSpec.Resolve(swDev, "1920X462");
            Assert(rSw.Min == 90 && rSw.Max == 270 && rSw.Step == 180 && rSw.Marks[0] == "90°",
                "切换方向后应为 90°/270° 两档");
            Assert(rSw.UiToHardware(90) == 0 && rSw.UiToHardware(270) == 180,
                "切换方向后 90°/270° 应按 +270° 偏移映射为硬件 0/180");
            Assert(rSw.HardwareToUi(0) == 90 && rSw.HardwareToUi(180) == 270,
                "切换方向后硬件 0/180 应回显 90°/270°");

            // 4. enableScreenRotationAlgorithm=false + screenRotation=270 + isSwitchDirection=false → 90°/270° 直通
            Dictionary<string, object> rawDev = new Dictionary<string, object>
            {
                { "isSwitchDirection", false },
                { "deviceConfig", new Dictionary<string, object>
                    {
                        { "screenRatio", "16:9" },
                        { "enableScreenRotationAlgorithm", false },
                        { "screenRotation", 270.0 }
                    }
                }
            };
            OpenAigo.App.RotationSpec rRaw = OpenAigo.App.RotationSpec.Resolve(rawDev, "1480X720");
            Assert(rRaw.Min == 90 && rRaw.Max == 270 && rRaw.Step == 180,
                "非算法模式且原生 270° 时应显示 90°/270°");
            Assert(rRaw.UiToHardware(270) == 270 && rRaw.UiToHardware(90) == 90
                && rRaw.HardwareToUi(270) == 270 && rRaw.HardwareToUi(90) == 90,
                "非算法模式下 UI 角度应直通硬件角度");
        }

        private static void TestFfmpegZipExtraction()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "openAigo-ff-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                string goodZip = Path.Combine(tempDir, "good.zip");
                using (System.IO.Compression.ZipArchive zip = System.IO.Compression.ZipFile.Open(goodZip, System.IO.Compression.ZipArchiveMode.Create))
                {
                    var e = zip.CreateEntry("ffmpeg-7.0/bin/ffmpeg.exe");
                    using (Stream s = e.Open())
                        s.Write(new byte[] { (byte)'M', (byte)'Z', 0x90, 0x00, 0x03, 0x00 }, 0, 6);
                }
                string outExe = Path.Combine(tempDir, "out", "ffmpeg.exe");
                Assert(FfmpegTool.ExtractFfmpegFromZip(goodZip, outExe), "合法 PE 压缩包应解压成功");
                Assert(File.Exists(outExe) && new FileInfo(outExe).Length == 6, "解压后的 ffmpeg.exe 应存在");

                string badZip = Path.Combine(tempDir, "bad.zip");
                using (System.IO.Compression.ZipArchive zip = System.IO.Compression.ZipFile.Open(badZip, System.IO.Compression.ZipArchiveMode.Create))
                {
                    var e = zip.CreateEntry("bin/ffmpeg.exe");
                    using (Stream s = e.Open())
                        s.Write(new byte[] { 0x00, 0x01, 0x02, 0x03 }, 0, 4);
                }
                string outBad = Path.Combine(tempDir, "out", "bad.exe");
                Assert(!FfmpegTool.ExtractFfmpegFromZip(badZip, outBad) && !File.Exists(outBad),
                    "非 MZ 头伪造文件应被拒绝");
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch (Exception) { }
            }
        }

        private static void TestDynamicCanvasAndPreviewBox()
        {
            double cw, ch, pw, ph;
            OpenAigo.App.ThemeLibrary.DefaultCanvasSize(
                new Dictionary<string, object> { { "width", 1920.0 }, { "height", 462.0 } }, out cw, out ch);
            Assert(Math.Abs(cw - 960) < 0.1 && Math.Abs(ch - 231) < 0.1, "1920×462 逻辑画布应为 960×231");

            OpenAigo.App.ThemeLibrary.DefaultCanvasSize(
                new Dictionary<string, object> { { "width", 480.0 }, { "height", 480.0 } }, out cw, out ch);
            Assert(Math.Abs(cw - 480) < 0.1 && Math.Abs(ch - 480) < 0.1, "480×480 方屏画布应为 480×480");

            OpenAigo.App.ThemeLibrary.DefaultCanvasSize(
                new Dictionary<string, object> { { "width", 1480.0 }, { "height", 720.0 } }, out cw, out ch);
            Assert(Math.Abs(cw - 740) < 0.1 && Math.Abs(ch - 360) < 0.1, "1480×720 画布应为 740×360");

            OpenAigo.App.ThemeLibrary.PreviewBoxSize(1920, 462, out pw, out ph);
            Assert(Math.Abs(pw - 960) < 0.1 && Math.Abs(ph - 231) < 0.1, "1920×462 预览框应为 960×231");

            OpenAigo.App.ThemeLibrary.PreviewBoxSize(480, 480, out pw, out ph);
            Assert(Math.Abs(pw - 260) < 0.1 && Math.Abs(ph - 260) < 0.1, "480×480 预览框应保持 1:1 比例");
        }

        private static void TestHardwareValuesAndTelemetrySanity()
        {
            // 1. 网卡 Int64.MaxValue 哨兵速率必须拦截（不能再出现 9223372036.85 Gbps）
            Assert(OpenAigo.Hardware.SysInfo.FormatLinkSpeedBits(long.MaxValue) == "",
                "Int64.MaxValue 哨兵网卡速率应过滤为空");
            Assert(OpenAigo.Hardware.SysInfo.FormatLinkSpeedBits(2500000000L) == "2.5 Gbps",
                "2.5 Gbps 应正常格式化");
            Assert(OpenAigo.Hardware.SysInfo.FormatLinkSpeedBits(100000000L) == "100 Mbps",
                "100 Mbps 应正常格式化");

            // 2. 多显卡优先级：独显必须高于核显（避免 Ryzen iGPU 覆盖 RTX 独显）
            int pRtx = OpenAigo.Hardware.LhmSensors.GpuPriority(
                LibreHardwareMonitor.Hardware.HardwareType.GpuNvidia, "NVIDIA GeForce RTX 5070 Ti");
            int pIgpu = OpenAigo.Hardware.LhmSensors.GpuPriority(
                LibreHardwareMonitor.Hardware.HardwareType.GpuAmd, "AMD Radeon(TM) Graphics");
            int pAmdDiscrete = OpenAigo.Hardware.LhmSensors.GpuPriority(
                LibreHardwareMonitor.Hardware.HardwareType.GpuAmd, "AMD Radeon RX 7900 XTX");
            Assert(pRtx > pIgpu && pAmdDiscrete > pIgpu, "独立显卡优先级必须高于集成核显");

            // 3. STATE all 快照：网络单位为 KB/s，fans 字段按官方为 bool onBoard + string type
            Metrics m = new Metrics();
            m.NetDownKbps = 123.5;
            m.NetUpKbps = 45.2;
            m.CpuVoltage = 1.325;
            m.GpuVoltage = 0.875;
            m.Fans.Add(new FanReading { OnBoard = 1, Type = 3, Name = "Fan AIO Pump", Value = 2900 });
            m.Fans.Add(new FanReading { OnBoard = 1, Type = 0, Name = "Fan Chassis1", Value = 1200 });
            m.MarkSampled();
            string snapJson = OpenAigo.Hardware.SysInfo.Snapshot(m);
            Dictionary<string, object> snap = Json.Parse(snapJson) as Dictionary<string, object>;
            Assert(snap != null, "Snapshot JSON 应可解析");
            Dictionary<string, object> net = J.Get(snap, "network");
            Assert(Math.Abs(J.Num(net, "download") - 123.5) < 0.01 && Math.Abs(J.Num(net, "upload") - 45.2) < 0.01,
                "Snapshot 网络速率应复用 KB/s 而非 Bytes/s");
            Assert(Math.Abs(J.Num(J.Get(snap, "cpu"), "voltage") - 1.325) < 0.001, "CPU 电压应写入快照");
            List<object> fans = J.GetArr(snap, "fans");
            Assert(fans != null && fans.Count == 2, "风扇数组应有 2 项");
            Dictionary<string, object> f0 = J.Obj(fans[0]);
            Dictionary<string, object> f1 = J.Obj(fans[1]);
            Assert(f0["onBoard"] is bool && (bool)f0["onBoard"] && J.Str(f0, "type") == "Pump",
                "水泵风扇应序列化为 onBoard:true + type:\"Pump\"");
            Assert(J.Str(f1, "type") == "Chassis", "机箱风扇应序列化为 type:\"Chassis\"");

            // 4. 大量程图表（maxValue=5000）不应画 500 条横线糊成白块，也不应因重复点除零崩溃
            Dictionary<string, object> cp = OpenAigo.App.Kinds.Template("chart", 400, 200);
            cp["x"] = 0.0; cp["y"] = 0.0; cp["width"] = 200.0; cp["height"] = 100.0;
            cp["source"] = "CPU Frequency"; cp["maxValue"] = 5000.0; cp["showGrid"] = true;
            cp["lineColor"] = "#00ff00"; cp["chartType"] = "line"; cp["maxTickCount"] = 10.0;
            Dictionary<string, object> cw = new Dictionary<string, object>
            {
                { "type", "chart" }, { "property", new List<object> { cp } }
            };
            Dictionary<string, object> theme = new Dictionary<string, object>
            {
                { "width", 400.0 }, { "height", 200.0 },
                { "osd", new Dictionary<string, object> { { "widget", new List<object> { cw } } } }
            };
            m.ForcedHistory = new double[] { 4800, 4800, 4800, 5000, 5000 };
            using (Bitmap bmp = Renderer.RenderTheme(theme, m))
            {
                int gridPx = 0;
                for (int y = 0; y < 100; y++)
                    for (int x = 0; x < 200; x++)
                    {
                        Color px = bmp.GetPixel(x, y);
                        if (px.A > 0 && px.A < 80) gridPx++;
                    }
                Assert(gridPx > 100 && gridPx < 8000,
                    "大量程图表网格应按 10 等分稀疏绘制，不应糊满全图，实际网格像素=" + gridPx);
            }
        }

        private static void TestProtoBuildFrameEscapingAndLength()
        {
            // 1. 含 0x5A ('Z') 和 0x5B ('[') 的请求载荷必须转义，帧体内绝不出现裸 0x5A
            byte[] payload = Proto.BuildState("all", "{\"sn\":\"BYZL\",\"fans\":[1,2,3]}", 7);
            byte[] frame = Proto.BuildFrame(payload);
            Assert(frame[0] == 0x5A && frame[frame.Length - 1] == 0x5A, "首尾必须是 0x5A 帧界定符");
            for (int i = 3; i < frame.Length - 1; i++)
                Assert(frame[i] != 0x5A, "帧体内位置 " + i + " 不允许出现未转义的 0x5A");
            byte[] decoded = Proto.ReplyPayloadBytes(frame, frame.Length);
            Assert(decoded.Length == payload.Length, "反转义后长度必须与原载荷一致");
            for (int i = 0; i < payload.Length; i++)
                Assert(decoded[i] == payload[i], "第 " + i + " 字节往返不一致");

            // 2. 超 255 字节长帧（如 STATE all 完整遥测）双字节大端长度不能回绕截断
            string bigBody = "{\"data\":\"" + new string('Z', 320) + "\",\"arr\":[1,2,3]}";
            byte[] bigPayload = Proto.BuildState("all", bigBody, 99);
            byte[] bigFrame = Proto.BuildFrame(bigPayload);
            int expectedTotal = bigPayload.Length + 5;
            int headerLen = (bigFrame[1] << 8) | bigFrame[2];
            Assert(headerLen == expectedTotal && expectedTotal > 255,
                "超 255 字节帧头长度应为 " + expectedTotal + "，实际 " + headerLen);
            byte[] bigDecoded = Proto.ReplyPayloadBytes(bigFrame, bigFrame.Length);
            Assert(bigDecoded.Length == bigPayload.Length, "长帧反转义长度应完全一致");
        }

        private static void TestHydregonMetricsControlAndSensors()
        {
            // 1. Control realtime -> realtimeDisplay 映射与载荷
            Assert(Control.CmdFor("realtime") == "realtimeDisplay", "realtime 应映射到官方 realtimeDisplay");
            Assert(Control.PayloadFor("realtimeDisplay", "1") == "{\"enable\":true}", "realtimeDisplay 应编码布尔载荷");
            Assert(Control.PayloadFor("mcuPresetThemeId", "3") == "{\"index\":3}", "mcuPresetThemeId 应编码 index");

            // 2. Metrics 温标、UnitOf、Math.Floor、0G、独立 Pump Speed、初始 NaN 网速与 Fingerprint
            Metrics m = new Metrics();
            Assert(m.TempUnit == "°C", "默认温标应为官方 °C");
            Assert(double.IsNaN(m.NetDownKbps) && double.IsNaN(m.NetUpKbps), "未采样前网速应为 NaN");
            m.CpuTemp = 50.9;
            m.CpuFan = 1200;
            m.PumpFan = -1;
            m.MemTotalMb = 32768;
            m.MemUsedMb = 32768;
            m.MarkSampled();
            Assert(m.Resolve("CPU Temperature") == "50°C", "温度显示应按官方 Math.Floor 截断，实际 " + m.Resolve("CPU Temperature"));
            Assert(m.Resolve("Pump Speed") == "—", "无水泵时 Pump Speed 不应拿 CpuFan 充数");
            Assert(double.IsNaN(m.Value("Pump Speed")), "无水泵时 Pump Speed 数值应为 NaN");
            Assert(m.Resolve("Memory Free") == "0G", "剩余 0 GB 应显示 0G 而非 —");
            Assert(Metrics.UnitOf("CPU Fan Speed", "°C") == "RPM", "风扇单位应为 RPM");
            Assert(Metrics.UnitOf("Volume", "°C") == "%", "音量单位应为 %");
            Assert(Metrics.UnitOf("C:", "°C") == "%", "盘符单位应为 %");
            Assert(m.Resolve("1:") == "", "非法盘符 '1:' 不应命中盘符解析");

            string fp1 = m.Fingerprint();
            m.SetDriveLoad("C:", 77);
            string fp2 = m.Fingerprint();
            Assert(fp1 != fp2, "盘符占用率变化必须反映在 Fingerprint 中");

            // 3. Streamer.PushChartSamples 应支持官方 "chart-node" 和 "4"
            Dictionary<string, object> chartNode = new Dictionary<string, object>
            {
                { "type", "chart-node" },
                { "property", new List<object> { new Dictionary<string, object> { { "source", "CPU Usage" }, { "maxTickCount", 5.0 } } } }
            };
            Dictionary<string, object> chartNum = new Dictionary<string, object>
            {
                { "type", "4" },
                { "property", new List<object> { new Dictionary<string, object> { { "source", "GPU Usage" }, { "maxTickCount", 5.0 } } } }
            };
            Dictionary<string, object> chartTheme = new Dictionary<string, object>
            {
                { "osd", new Dictionary<string, object> { { "widget", new List<object> { chartNode, chartNum } } } }
            };
            m.CpuUsage = 42;
            m.GpuUsage = 66;
            Streamer.PushChartSamples(chartTheme, m);
            Streamer.PushChartSamples(chartTheme, m);
            Assert(m.ChartSamples("CPU Usage", 5).Length == 2, "chart-node 必须被 PushChartSamples 采样");
            Assert(m.ChartSamples("GPU Usage", 5).Length == 2, "type='4' 必须被 PushChartSamples 采样");

            // 4. LhmSensors.GpuPriority 不得误伤 RX Vega 独显；SysInfo.Snapshot(null) 不得崩
            int pVegaDiscrete = OpenAigo.Hardware.LhmSensors.GpuPriority(
                LibreHardwareMonitor.Hardware.HardwareType.GpuAmd, "AMD Radeon RX Vega 64");
            int pVegaApu = OpenAigo.Hardware.LhmSensors.GpuPriority(
                LibreHardwareMonitor.Hardware.HardwareType.GpuAmd, "AMD Radeon(TM) Vega 8 Graphics");
            Assert(pVegaDiscrete >= 90 && pVegaApu == 10, "RX Vega 64 应保持独显高优先级，Vega 核显应为 10");
            string nullSnap = OpenAigo.Hardware.SysInfo.Snapshot(null);
            Assert(!string.IsNullOrEmpty(nullSnap) && Json.Parse(nullSnap) is Dictionary<string, object>,
                "SysInfo.Snapshot(null) 应安全返回合法 JSON");

            // 5. ThemeLibrary.RecordActive 传入 targetSn 时不得覆盖其他设备
            Dictionary<string, object> devA = new Dictionary<string, object> { { "currentThemeId", "oldA" } };
            Dictionary<string, object> devB = new Dictionary<string, object> { { "currentThemeId", "oldB" } };
            Dictionary<string, object> multiStore = new Dictionary<string, object>
            {
                { "devicesInfo", new Dictionary<string, object> { { "SN_A", devA }, { "SN_B", devB } } }
            };
            Dictionary<string, object> tNew = new Dictionary<string, object> { { "id", "newTheme" }, { "background", new Dictionary<string, object>() } };
            OpenAigo.App.ThemeLibrary.RecordActive(multiStore, tNew, "SN_A");
            Assert(J.Str(devA, "currentThemeId") == "newTheme", "目标设备 SN_A 应更新");
            Assert(J.Str(devB, "currentThemeId") == "oldB", "非目标设备 SN_B 不得被覆盖");
        }

        private static void TestHydregonRendererAndInspector()
        {
            Metrics m = Metrics.Demo();
            // 1. RenderFrame 极端尺寸必须被钳制而不抛 ArgumentException
            Dictionary<string, object> badSizeTheme = new Dictionary<string, object>
            {
                { "width", 0.0 }, { "height", -50.0 },
                { "osd", new Dictionary<string, object> { { "widget", new List<object>() } } }
            };
            using (Bitmap f = Renderer.RenderFrame(badSizeTheme, m, null))
                Assert(f.Width == 1 && f.Height == 1, "RenderFrame 应将非正尺寸钳制到 1×1");

            // 2. 非均匀 canvasProperties (480×480 在 1920×462 上) 不应把控件 Y 推到画布外
            Dictionary<string, object> bp = OpenAigo.App.Kinds.Template("bar", 480, 480);
            bp["x"] = 20.0; bp["y"] = 240.0; bp["width"] = 100.0; bp["height"] = 20.0;
            bp["source"] = "CPU Usage"; bp["bgColor"] = "#00ff00"; bp["opacity"] = 100.0;
            Dictionary<string, object> nonUniformTheme = new Dictionary<string, object>
            {
                { "width", 1920.0 }, { "height", 462.0 },
                { "osd", new Dictionary<string, object> { { "widget", new List<object> { new Dictionary<string, object> { { "type", "bar" }, { "property", new List<object> { bp } } } } } } }
            };
            using (Bitmap bmp = Renderer.RenderTheme(nonUniformTheme, m))
            {
                int lit = 0;
                for (int y = 200; y < 300; y++)
                    for (int x = 60; x < 260; x++)
                        if (bmp.GetPixel(x, y).A > 0) lit++;
                Assert(lit > 50, "非均匀 canvasProperties 下控件应仍落在画布内而非飞出底部，像素=" + lit);
            }

            // 3. opacity=0 时控件应完全不可见
            bp["opacity"] = 0.0;
            using (Bitmap bmp0 = Renderer.RenderTheme(nonUniformTheme, m))
            {
                int lit0 = 0;
                for (int y = 200; y < 300; y++)
                    for (int x = 60; x < 260; x++)
                        if (bmp0.GetPixel(x, y).A > 0) lit0++;
                Assert(lit0 == 0, "opacity=0 的进度条不应绘制任何像素");
            }

            // 4. Inspector.Fields("chart", ...) 柱状图隐藏 lineWidth，折线图保留 lineWidth
            var lineFields = OpenAigo.App.Inspector.Fields("chart", new Dictionary<string, object> { { "chartType", "line" } });
            var barFields = OpenAigo.App.Inspector.Fields("chart", new Dictionary<string, object> { { "chartType", "bar" } });
            bool lineHasLw = false, barHasLw = false;
            foreach (var fld in lineFields) if (fld.Property == "lineWidth") lineHasLw = true;
            foreach (var fld in barFields) if (fld.Property == "lineWidth") barHasLw = true;
            Assert(lineHasLw && !barHasLw, "折线图应显示 lineWidth，柱状图必须隐藏 lineWidth");

            // 5. StoreFile.Write 当初始文件不存在但随后被并发创建时应检出冲突
            string tmpDir = Path.Combine(Path.GetTempPath(), "openaigo-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpDir);
            try
            {
                string storePath = Path.Combine(tmpDir, "store.json");
                var snap = OpenAigo.App.StoreFile.Read(storePath);
                Assert(snap.Hash == null, "未存在文件初始 Hash 应为 null");
                File.WriteAllText(storePath, "{\"other\":1}");
                string err;
                bool wrote = OpenAigo.App.StoreFile.Write(snap, new Dictionary<string, object> { { "mine", 2 } }, false, out err);
                Assert(!wrote && err != null, "并发新建 store.json 时非 force 写必须检出冲突");
            }
            finally
            {
                try { Directory.Delete(tmpDir, true); } catch (Exception) { }
            }
        }
    }
}

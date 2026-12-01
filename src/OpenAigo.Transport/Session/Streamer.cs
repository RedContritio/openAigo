// 设备推流会话：持有 HID 链路、传感器采样和帧节奏，并把所有碰面板的命令串行化。

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using OpenAigo.Core;
using OpenAigo.Hardware;
using OpenAigo.Render;

namespace OpenAigo.Transport
{
    public sealed class Streamer : IDisposable
    {
        public const ushort DefaultVid = 0x1D6B;
        public const ushort DefaultPid = 0x0103;

        /// <summary>隔这么久就重发一遍没变的帧；面板在 60 秒无新帧时会黑屏。</summary>
        public const int KeepaliveSeconds = 20;
        private const int MaxConsecutiveTimeouts = 3;

        private readonly string _store;
        private readonly int _fps;
        private readonly int _window;
        private readonly Metrics _sharedMetrics;
        private readonly object _lock = new object();
        private readonly object _io = new object();      // 链路上同一时刻只允许一条命令
        private Thread _thread;
        private Link _link;
        private volatile bool _quit;
        private volatile bool _paused;
        private volatile string _tempUnit = "°C";
        private string _want;
        private int _wantRev;
        private int _appliedRev = -1;
        private bool _wantForceBg;
        private bool _wantForceBgUnconditional;
        private volatile bool _powerResumePending;

        /// <summary>推送进度快照（供 GUI 顶部进度条展示预热、背景分块传输、提交与完成状态）。</summary>
        public sealed class PushProgress
        {
            public string Stage;
            public double Fraction;
            public int SentBlocks;
            public int TotalBlocks;
            public int TotalBytes;
            public string Detail;
        }

        public volatile string Current;
        /// <summary>最近一次失败的文本，供状态行显示；健康时是 null。</summary>
        public volatile string LastError;
        public volatile string LastFrameUtc;
        public Action<string> OnLog;
        public Action<PushProgress> OnProgress;

        /// <summary>protocol.md §3d：会话前 11 帧为冷态（~23 块/s），第 12 帧进入热态（~3936 块/s），预热满 12 帧再传大背景。</summary>
        public const int WarmupFrames = 12;
        public const int MaxBgAttempts = 2;

        private DateTime _lastPushUtc = DateTime.MinValue;
        private DateTime _lastTransferUtc = DateTime.MinValue;
        private DateTime _linkConnectedUtc = DateTime.MinValue;
        private DateTime _nextReconnectUtc = DateTime.MinValue;
        private DateTime _nextBgRetryUtc = DateTime.MinValue;
        private int _unverified;
        private int _consecutiveTimeouts;
        private string _syncedBgKey;
        private string _bgAttemptKey;
        private int _bgAttempts;
        private bool _bgUploadedThisSession;
        private bool _pendingForceBg;
        private bool _pendingForceBgUnconditional;
        private int _framesSinceLink;

        private const double BgTransferCooldownSeconds = 1.0;
        private const double BgRetryBackoffSeconds = 6.0;

        public Streamer(string storePath, int fps, Metrics sharedMetrics = null)
        {
            _store = storePath;
            _fps = fps > 0 ? fps : 1;
            _window = 32;
            _sharedMetrics = sharedMetrics;
            if (sharedMetrics != null && !string.IsNullOrEmpty(sharedMetrics.TempUnit))
                _tempUnit = Metrics.NormalizeTempUnit(sharedMetrics.TempUnit);
        }

        public string TempUnit
        {
            get { return _tempUnit; }
            set
            {
                string unit = Metrics.NormalizeTempUnit(value);
                _tempUnit = unit;
                if (_sharedMetrics != null) _sharedMetrics.TempUnit = unit;
            }
        }

        public bool Connected
        {
            get
            {
                Link link = _link;
                return link != null && link.IsAlive;
            }
        }

        public bool Paused { get { return _paused; } }

        /// <summary>起后台循环，重复调用无副作用。</summary>
        public void Start()
        {
            lock (_lock)
            {
                if (_thread != null) return;
                _quit = false;
                _thread = new Thread(Loop);
                _thread.IsBackground = true;
                _thread.Start();
            }
        }

        /// <summary>
        /// 选定要推的主题；循环在下一拍换上去。
        /// <paramref name="uploadBackground"/> 为 false（如启动接管设备当前主题或仅改 OSD 控件）时，
        /// 若设备已处于 mode=1 叠加态且背景哈希未变，则对齐官方不重传板载背景；
        /// 若为 true（如显式点击「应用主题」/切换主题）或背景文件实际变更，则会上传背景。
        /// </summary>
        public void SetTheme(string themeId, bool uploadBackground = true)
        {
            Start();
            lock (_lock)
            {
                _want = themeId;
                if (uploadBackground)
                {
                    _wantForceBg = true;
                    // 显式「应用主题」始终允许重传背景（避免因本会话曾上传过同一哈希而被静默跳过）。
                    _wantForceBgUnconditional = true;
                }
                // 递增版本号，让"改过内容但 id 没变"的主题也能重新加载。
                _wantRev++;
            }
            _paused = false;
            if (uploadBackground)
                EmitProgress("connecting", 0.02, 0, 0, 0, null);
        }

        /// <summary>标记设备端背景失效（如执行恢复出厂设置后），强制下一轮无条件重传当前主题背景。</summary>
        public void InvalidateBackground()
        {
            lock (_lock)
            {
                _wantForceBg = true;
                _wantForceBgUnconditional = true;
                _wantRev++;
            }
        }

        /// <summary>系统从睡眠/休眠唤醒后通知推流会话补发 resume/osdState 并强制刷新一帧 OSD。</summary>
        public void NotifyPowerResume()
        {
            _powerResumePending = true;
        }

        /// <summary>停止送帧；设备句柄和传感器都留着。</summary>
        public void Pause() { _paused = true; }

        public void Resume() { _paused = false; }

        /// <summary>把面板独占交给刷固件流程：暂停推流并释放 HID 句柄。</summary>
        public void EnterMaintenance()
        {
            _paused = true;
            lock (_io)
            {
                DropLink();
            }
        }

        /// <summary>维护结束后收回面板；循环会自动重连并重发背景。</summary>
        public void LeaveMaintenance()
        {
            lock (_lock)
            {
                _appliedRev = -1;
                _wantForceBg = true;
                _wantForceBgUnconditional = true;
            }
            _nextReconnectUtc = DateTime.MinValue;
            _paused = false;
        }

        /// <summary>在共享链路上跑一条控制命令；没连上、超时或断链时返回 null。</summary>
        public string Command(string cmd, string json, int timeoutMs)
        {
            lock (_io)
            {
                Link link = _link;
                if (link == null || !link.IsAlive)
                {
                    if (link != null) DropLink();
                    return null;
                }
                try
                {
                    string reply = link.Command(cmd, json, timeoutMs);
                    if (reply == null && (link.LastError == Link.ReplyError.WriteFailed
                        || link.LastError == Link.ReplyError.ReadClosed || !link.IsAlive))
                    {
                        DropLink();
                    }
                    return reply;
                }
                catch (Exception e)
                {
                    LastError = cmd + ": " + e.Message;
                    DropLink();
                    return null;
                }
            }
        }

        public string Status
        {
            get
            {
                return "theme=" + (Current ?? "-")
                    + " connected=" + (Connected ? "1" : "0")
                    + " paused=" + (_paused ? "1" : "0")
                    + " last=" + (LastFrameUtc ?? "-")
                    + (LastError == null ? "" : " error=" + LastError);
            }
        }

        private void EmitLog(string message)
        {
            Action<string> cb = OnLog;
            if (cb != null) { try { cb(message); } catch (Exception) { } }
        }

        private void EmitProgress(string stage, double fraction, int sentBlocks, int totalBlocks, int totalBytes, string detail)
        {
            Action<PushProgress> cb = OnProgress;
            if (cb == null) return;
            try
            {
                cb(new PushProgress
                {
                    Stage = stage,
                    Fraction = Math.Max(0.0, Math.Min(1.0, fraction)),
                    SentBlocks = sentBlocks,
                    TotalBlocks = totalBlocks,
                    TotalBytes = totalBytes,
                    Detail = detail
                });
            }
            catch (Exception) { }
        }

        /// <summary>
        /// 生成固件安全的短传输文件名（固定 &lt;= 20 字节，如 bg_98a20e2f596b.mp4）：
        /// 避免 44 字节的 SHA-1 本地文件名被设备端 32 字节文件名缓冲区截断导致丢失 .mp4/.png 扩展名。
        /// </summary>
        public static string BuildWireBackgroundFileName(string path, byte[] data)
        {
            string ext = "";
            if (!string.IsNullOrWhiteSpace(path))
            {
                try { ext = Path.GetExtension(path).ToLowerInvariant(); } catch (Exception) { ext = ""; }
            }
            if (ext != ".mp4" && ext != ".png" && ext != ".jpg" && ext != ".jpeg" && ext != ".gif" && ext != ".avi")
                ext = ".png";
            string shortHash;
            using (MD5 md5 = MD5.Create())
            {
                byte[] h = md5.ComputeHash(data ?? new byte[0]);
                shortHash = BitConverter.ToString(h).Replace("-", "").ToLowerInvariant().Substring(0, 12);
            }
            return "bg_" + shortHash + ext;
        }

        private void DropLink()
        {
            if (_link != null)
            {
                try { _link.Dispose(); } catch (Exception) { }
                _link = null;
            }
            _bgAttemptKey = null;
            _bgAttempts = 0;
            _framesSinceLink = 0;
            _consecutiveTimeouts = 0;
            _lastPushUtc = DateTime.MinValue;
            _lastTransferUtc = DateTime.MinValue;
            _nextBgRetryUtc = DateTime.MinValue;
        }

        /// <summary>从 `conn` 应答 JSON 解析设备当前 mode（恢复出厂后为 0，正常叠加态为 1）。</summary>
        public static int ParseConnMode(string connBody)
        {
            if (string.IsNullOrWhiteSpace(connBody)) return 1;
            try
            {
                Dictionary<string, object> obj = Json.Parse(connBody) as Dictionary<string, object>;
                if (obj != null && obj.ContainsKey("mode"))
                    return (int)Math.Round(J.Num(obj, "mode", 1));
            }
            catch (Exception) { }
            return 1;
        }

        /// <summary>
        /// 计算连接建立时是否需要上传背景：
        /// 对齐官方行为——启动接管且设备已在叠加模式（mode==1）时不重传 Flash 里的既有背景；
        /// 若设备处于恢复出厂态（mode!=1）或用户显式应用/切换了主题，则触发上传。
        /// </summary>
        public static bool ShouldSyncBackgroundOnConnect(int connMode, bool forceBackgroundUpload)
        {
            return connMode != 1 || forceBackgroundUpload;
        }

        public static bool ShouldAttemptBackground(bool warmedUp, string desiredBgKey, string syncedBgKey,
            int attempts, DateTime nowUtc, DateTime nextRetryUtc)
        {
            return warmedUp
                && !string.IsNullOrEmpty(desiredBgKey)
                && !string.Equals(desiredBgKey, syncedBgKey, StringComparison.Ordinal)
                && attempts < MaxBgAttempts
                && nowUtc >= nextRetryUtc;
        }

        private void Loop()
        {
            Dictionary<string, object> theme = null;
            bool ownsMetrics = _sharedMetrics == null;
            Metrics metrics = _sharedMetrics ?? new Metrics();
            Sensors sensors = null;
            if (ownsMetrics)
            {
                try { sensors = new Sensors(metrics); sensors.Start(); Thread.Sleep(400); }
                catch (Exception e) { Console.WriteLine("streamer: sensors " + e.Message); }
            }

            string lastHash = null;
            string lastRenderFp = null;
            byte[] lastPayload = null;
            string lastRenderedHash = null;
            Bitmap reusableBmp = null;
            MemoryStream reusablePngStream = new MemoryStream(65536);
            SHA256 reusableSha = SHA256.Create();
            Stopwatch chartClock = Stopwatch.StartNew();
            bool chartPrimed = false;
            try
            {
                while (!_quit)
                {
                    string want;
                    int wantRev;
                    int appliedRev;
                    bool wantForceBg;
                    bool wantForceBgUnconditional;
                    lock (_lock)
                    {
                        want = _want;
                        wantRev = _wantRev;
                        appliedRev = _appliedRev;
                        wantForceBg = _wantForceBg;
                        wantForceBgUnconditional = _wantForceBgUnconditional;
                    }

                    bool themeChanged = false;
                    if (want != null && appliedRev != wantRev)
                    {
                        Dictionary<string, object> picked = null;
                        bool storeReadError = false;
                        try
                        {
                            foreach (Dictionary<string, object> cand in Renderer.LoadThemes(_store))
                                if (J.Str(cand, "id") == want) { picked = cand; break; }
                        }
                        catch (Exception e)
                        {
                            LastError = "store: " + e.Message;
                            storeReadError = true;
                        }
                        if (storeReadError)
                        {
                            // 读 store.json 遭遇并发写冲突/瞬时 IO 错误：不推进 _appliedRev，下一拍自动重试。
                        }
                        else if (picked == null)
                        {
                            LastError = "theme not found: " + want;
                            lock (_lock)
                            {
                                if (_wantRev == wantRev)
                                {
                                    _appliedRev = wantRev;
                                    _wantForceBg = false;
                                    _wantForceBgUnconditional = false;
                                }
                            }
                        }
                        else
                        {
                            theme = picked;
                            Current = want;
                            LastError = null;
                            lastHash = null;
                            lastRenderFp = null;
                            lastPayload = null;
                            lastRenderedHash = null;
                            themeChanged = true;
                            if (wantForceBg) _pendingForceBg = true;
                            if (wantForceBgUnconditional) _pendingForceBgUnconditional = true;
                            lock (_lock)
                            {
                                if (_wantRev == wantRev)
                                {
                                    _appliedRev = wantRev;
                                    _wantForceBg = false;
                                    _wantForceBgUnconditional = false;
                                }
                            }
                        }
                    }

                    if (!_paused && theme != null)
                    {
                        byte[] payload = null;
                        string hash = null;
                        try
                        {
                            metrics.Now = DateTime.Now;
                            metrics.TempUnit = _tempUnit;
                            if (!chartPrimed || chartClock.ElapsedMilliseconds >= 950)
                            {
                                PushChartSamples(theme, metrics);
                                chartClock.Restart();
                                chartPrimed = true;
                            }
                            // 指标与主题版本均未变时复用上帧已编码 PNG，避免 2fps 空转重复渲染与编码；
                            // 复用 payload 后下方的 20 秒 Keepalive 心跳帧仍按时正常推送，绝不影响防黑屏保活。
                            string renderFp = wantRev.ToString(System.Globalization.CultureInfo.InvariantCulture)
                                + "|" + metrics.TempUnit + "|" + metrics.Fingerprint();
                            if (renderFp == lastRenderFp && lastPayload != null)
                            {
                                payload = lastPayload;
                                hash = lastRenderedHash;
                            }
                            else
                            {
                                Bitmap rendered = Renderer.RenderTheme(theme, metrics, reusableBmp);
                                if (!ReferenceEquals(rendered, reusableBmp))
                                {
                                    if (reusableBmp != null) reusableBmp.Dispose();
                                    reusableBmp = rendered;
                                }
                                payload = EncodePng(reusableBmp, reusablePngStream);
                                hash = BitConverter.ToString(reusableSha.ComputeHash(payload));
                                lastRenderFp = renderFp;
                                lastPayload = payload;
                                lastRenderedHash = hash;
                            }
                        }
                        catch (Exception e)
                        {
                            LastError = "render: " + e.Message;
                            if (reusableBmp != null)
                            {
                                try { reusableBmp.Dispose(); } catch (Exception) { }
                                reusableBmp = null;
                            }
                        }

                        if (payload != null)
                        {
                            lock (_io)
                            {
                                if (!_paused && !_quit)
                                {
                                    try
                                    {
                                        if (_link != null && !_link.IsAlive)
                                        {
                                            LastError = "device disconnected";
                                            DropLink();
                                            lastHash = null;
                                        }

                                        if (_link == null)
                                        {
                                            if (DateTime.UtcNow >= _nextReconnectUtc)
                                            {
                                                Link opened = new Link();
                                                try
                                                {
                                                    opened.Open(DefaultVid, DefaultPid);
                                                    opened.Window = _window;
                                                    string conn = opened.Command("conn", null, 1500);
                                                    if (conn == null)
                                                        throw new IOException("conn failed (" + opened.LastError + ")");
                                                    int connMode = ParseConnMode(conn);
                                                    opened.Command("power", "{\"event\":\"resume\"}", 300);
                                                    string osd = opened.Command("osdState", "{\"enable\":true}", 500);
                                                    if (osd == null)
                                                        throw new IOException("osdState failed (" + opened.LastError + ")");
                                                    // 对齐官方：设备已处于叠加态(mode==1)时不重发 mode=1，避免重置板载视频播放器触发黑屏闪动。
                                                    if (connMode != 1)
                                                        opened.Command("mode", "{\"value\":1}", 300);
                                                    _link = opened;
                                                    lastHash = null;
                                                    _lastPushUtc = DateTime.MinValue;
                                                    _lastTransferUtc = DateTime.MinValue;
                                                    _linkConnectedUtc = DateTime.UtcNow;
                                                    string initialBgKey = ComputeDesiredBgKey(theme);
                                                    if (ShouldSyncBackgroundOnConnect(connMode, _pendingForceBg))
                                                    {
                                                        _syncedBgKey = null;
                                                    }
                                                    else if (_syncedBgKey == null && !string.IsNullOrEmpty(initialBgKey))
                                                    {
                                                        // 启动接管且设备已在 mode=1：直接信任 Flash 中既有背景，只推 OSD，不重复写 Flash。
                                                        _syncedBgKey = initialBgKey;
                                                    }
                                                    _pendingForceBg = false;
                                                    _pendingForceBgUnconditional = false;
                                                    _powerResumePending = false;
                                                    _bgAttemptKey = null;
                                                    _bgAttempts = 0;
                                                    _nextBgRetryUtc = DateTime.MinValue;
                                                    _framesSinceLink = 0;
                                                    _consecutiveTimeouts = 0;
                                                    EmitLog("connected " + opened.DevicePath + " (mode=" + connMode
                                                        + ", syncBg=" + (_syncedBgKey == null ? "yes" : "skip") + ")");
                                                }
                                                catch
                                                {
                                                    try { opened.Dispose(); } catch (Exception) { }
                                                    throw;
                                                }
                                            }
                                        }

                                        if (_link != null)
                                        {
                                            if (_powerResumePending)
                                            {
                                                _powerResumePending = false;
                                                _link.Command("power", "{\"event\":\"resume\"}", 500);
                                                string osdResume = _link.Command("osdState", "{\"enable\":true}", 500);
                                                if (osdResume == null && (_link.LastError == Link.ReplyError.WriteFailed
                                                    || _link.LastError == Link.ReplyError.ReadClosed || !_link.IsAlive))
                                                {
                                                    EmitLog("link dropped after power resume probe");
                                                    DropLink();
                                                    lastHash = null;
                                                    _nextReconnectUtc = DateTime.UtcNow.AddSeconds(1);
                                                }
                                                else
                                                {
                                                    lastHash = null;
                                                    _lastPushUtc = DateTime.MinValue;
                                                }
                                            }

                                            if (_link != null)
                                            {
                                            string desiredBgKey = ComputeDesiredBgKey(theme);
                                            if (themeChanged || _pendingForceBg || _pendingForceBgUnconditional)
                                            {
                                                if (_pendingForceBg || _pendingForceBgUnconditional)
                                                {
                                                    // 显式「应用主题」或恢复出厂：无条件失效（恢复出厂/维护回归）或本会话尚未上传/哈希变更时强制上传一次。
                                                    if (_pendingForceBgUnconditional
                                                        || !_bgUploadedThisSession
                                                        || !string.Equals(desiredBgKey, _syncedBgKey, StringComparison.Ordinal))
                                                    {
                                                        _syncedBgKey = null;
                                                    }
                                                    _pendingForceBg = false;
                                                    _pendingForceBgUnconditional = false;
                                                }
                                                _bgAttemptKey = null;
                                                _bgAttempts = 0;
                                                _nextBgRetryUtc = DateTime.MinValue;
                                            }

                                            // 声明式背景对齐：仅当背景实际变化/显式应用/恢复出厂后才在热态(>=12帧)上传，
                                            // 冷却 >= 1s 且最多重试 2 次，杜绝启动黑屏闪动或无限重传。
                                            if (!string.Equals(desiredBgKey, _bgAttemptKey, StringComparison.Ordinal))
                                            {
                                                _bgAttemptKey = desiredBgKey;
                                                _bgAttempts = 0;
                                                _nextBgRetryUtc = DateTime.MinValue;
                                            }
                                            bool warmedUp = _framesSinceLink >= WarmupFrames
                                                || (_linkConnectedUtc != DateTime.MinValue
                                                    && (DateTime.UtcNow - _linkConnectedUtc).TotalSeconds >= 10);
                                            bool bgPending = !string.IsNullOrEmpty(desiredBgKey)
                                                && !string.Equals(desiredBgKey, _syncedBgKey, StringComparison.Ordinal)
                                                && _bgAttempts < MaxBgAttempts;
                                            if (bgPending && !warmedUp)
                                            {
                                                double secRatio = _linkConnectedUtc == DateTime.MinValue
                                                    ? 0
                                                    : Math.Min(1.0, (DateTime.UtcNow - _linkConnectedUtc).TotalSeconds / 10.0);
                                                double frameRatio = Math.Min(1.0, _framesSinceLink / (double)WarmupFrames);
                                                double ratio = Math.Max(secRatio, frameRatio);
                                                EmitProgress("warmup", 0.04 + ratio * 0.14, _framesSinceLink, WarmupFrames, 0, null);
                                            }
                                            bool needBgSync = ShouldAttemptBackground(
                                                warmedUp, desiredBgKey, _syncedBgKey, _bgAttempts, DateTime.UtcNow, _nextBgRetryUtc);
                                            bool bgCooldownReady = _lastTransferUtc == DateTime.MinValue
                                                || (DateTime.UtcNow - _lastTransferUtc).TotalSeconds >= BgTransferCooldownSeconds;

                                            if (needBgSync && bgCooldownReady)
                                            {
                                                bool bgReady = SendBackgroundLocked(theme, desiredBgKey);
                                                if (bgReady && _link != null && _link.IsAlive)
                                                {
                                                    // 背景切完立刻在同一拍补发新主题 OSD，消除切主题后旧 HUD 残留约 1 秒的问题。
                                                    TransferResult osdSent = PushFrameTo(_link, payload);
                                                    _lastTransferUtc = DateTime.UtcNow;
                                                    if (osdSent.Ok || osdSent.Unverified)
                                                    {
                                                        _consecutiveTimeouts = 0;
                                                        lastHash = hash;
                                                        _lastPushUtc = DateTime.UtcNow;
                                                        LastFrameUtc = DateTime.UtcNow.ToString("HH:mm:ss");
                                                        LastError = osdSent.Unverified ? "frame unconfirmed" : null;
                                                        if (osdSent.Unverified) _unverified++;
                                                        if (_framesSinceLink < WarmupFrames) _framesSinceLink++;
                                                    }
                                                    EmitProgress("done", 1.0, 1, 1, 0, null);
                                                }
                                            }
                                            else if (!needBgSync)
                                            {
                                                bool sameContent = hash == lastHash;
                                                bool stale = _lastPushUtc == DateTime.MinValue
                                                    || (DateTime.UtcNow - _lastPushUtc).TotalSeconds >= KeepaliveSeconds;
                                                if (!sameContent || stale)
                                                {
                                                    TransferResult sent = PushFrameTo(_link, payload);
                                                    _lastTransferUtc = DateTime.UtcNow;
                                                    if (sent.Ok || sent.Unverified)
                                                    {
                                                        _consecutiveTimeouts = 0;
                                                        lastHash = hash;
                                                        _lastPushUtc = DateTime.UtcNow;
                                                        LastFrameUtc = DateTime.UtcNow.ToString("HH:mm:ss");
                                                        LastError = sent.Unverified ? "frame unconfirmed" : null;
                                                        if (sent.Unverified) _unverified++;
                                                        if (_framesSinceLink < WarmupFrames) _framesSinceLink++;
                                                    }
                                                    else
                                                    {
                                                        LastError = "frame: " + sent.Message;
                                                        lastHash = null;
                                                        bool broken = sent.TransportBroken || !_link.IsAlive;
                                                        if (!broken && sent.Status == null)
                                                            broken = ++_consecutiveTimeouts >= MaxConsecutiveTimeouts;
                                                        if (broken)
                                                        {
                                                            EmitLog("link dropped after frame error: " + sent.Message);
                                                            DropLink();
                                                            _nextReconnectUtc = DateTime.UtcNow.AddSeconds(2);
                                                        }
                                                    }
                                                }
                                            }
                                            }
                                        }
                                    }
                                    catch (Exception e)
                                    {
                                        LastError = "push: " + e.Message;
                                        DropLink();
                                        lastHash = null;
                                        _nextReconnectUtc = DateTime.UtcNow.AddSeconds(2);
                                    }
                                }
                            }
                        }
                    }
                    Thread.Sleep(Math.Max(1, 1000 / _fps));
                }
            }
            finally
            {
                lock (_io) { DropLink(); }
                if (reusableBmp != null) { try { reusableBmp.Dispose(); } catch (Exception) { } }
                try { reusablePngStream.Dispose(); } catch (Exception) { }
                try { reusableSha.Dispose(); } catch (Exception) { }
                if (sensors != null) sensors.Dispose();
            }
        }

        private string _cachedBgPath;
        private long _cachedBgLen = -1;
        private long _cachedBgWriteTicks = -1;
        private string _cachedBgKey;

        private string ComputeDesiredBgKey(Dictionary<string, object> theme)
        {
            if (theme == null) return null;
            string path = J.Str(J.Get(theme, "background"), "path");
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return "__blank__";
            try
            {
                FileInfo fi = new FileInfo(path);
                if (string.Equals(path, _cachedBgPath, StringComparison.OrdinalIgnoreCase)
                    && fi.Length == _cachedBgLen
                    && fi.LastWriteTimeUtc.Ticks == _cachedBgWriteTicks
                    && !string.IsNullOrEmpty(_cachedBgKey))
                {
                    return _cachedBgKey;
                }
                using (FileStream fs = File.OpenRead(path))
                using (SHA256 sha = SHA256.Create())
                {
                    string key = BitConverter.ToString(sha.ComputeHash(fs));
                    _cachedBgPath = path;
                    _cachedBgLen = fi.Length;
                    _cachedBgWriteTicks = fi.LastWriteTimeUtc.Ticks;
                    _cachedBgKey = key;
                    return key;
                }
            }
            catch (Exception e)
            {
                LastError = "background: " + e.Message;
                return null;
            }
        }

        private bool SendBackgroundLocked(Dictionary<string, object> theme, string desiredBgKey)
        {
            if (theme == null || _link == null || string.IsNullOrEmpty(desiredBgKey)) return false;
            if (desiredBgKey == "__blank__")
            {
                if (_syncedBgKey != null && _syncedBgKey != "__blank__")
                {
                    _bgAttempts++;
                    // 从有背景切到无背景时推一张纯黑底图覆盖硬件残留背景。
                    try
                    {
                        using (Bitmap blank = new Bitmap(16, 16))
                        using (Graphics g = Graphics.FromImage(blank))
                        {
                            g.Clear(Color.Black);
                            byte[] png = EncodePng(blank);
                            TransferResult cleared = _link.Transfer("blank_bg.png", png, 0x00, true);
                            _lastTransferUtc = DateTime.UtcNow;
                            _consecutiveTimeouts = 0;
                            if (cleared.Ok)
                            {
                                _link.Command("mode", "{\"value\":1}", 1000);
                                _syncedBgKey = "__blank__";
                                _nextBgRetryUtc = DateTime.MinValue;
                                EmitLog("background cleared");
                                return true;
                            }
                            else if (cleared.TransportBroken || !_link.IsAlive)
                            {
                                LastError = "background clear: " + cleared.Message;
                                EmitLog("link dropped during background clear: " + cleared.Message);
                                EmitProgress("error", 0, 0, 0, 0, LastError);
                                DropLink();
                                _bgAttempts = 0;
                                _nextReconnectUtc = DateTime.UtcNow.AddSeconds(2);
                            }
                            else
                            {
                                LastError = "background clear: " + cleared.Message;
                                EmitLog("background clear attempt " + _bgAttempts + "/" + MaxBgAttempts + " failed: " + cleared.Message);
                                _nextBgRetryUtc = DateTime.UtcNow.AddSeconds(BgRetryBackoffSeconds);
                                if (_bgAttempts >= MaxBgAttempts)
                                {
                                    _syncedBgKey = "__blank__";
                                    EmitProgress("error", 0, 0, 0, 0, LastError);
                                }
                            }
                        }
                    }
                    catch (Exception e)
                    {
                        LastError = "background clear: " + e.Message;
                        EmitLog("background clear error: " + e.Message);
                        _nextBgRetryUtc = DateTime.UtcNow.AddSeconds(BgRetryBackoffSeconds);
                        if (_bgAttempts >= MaxBgAttempts)
                        {
                            _syncedBgKey = "__blank__";
                            EmitProgress("error", 0, 0, 0, 0, LastError);
                        }
                    }
                    return false;
                }
                else
                {
                    _syncedBgKey = "__blank__";
                    return true;
                }
            }
            if (desiredBgKey == _syncedBgKey) return false;
            _bgAttempts++;
            try
            {
                bool transportBroken;
                bool ok = UploadBackgroundCore(theme, _link, out transportBroken);
                _lastTransferUtc = DateTime.UtcNow;
                _consecutiveTimeouts = 0;
                if (ok)
                {
                    _syncedBgKey = desiredBgKey;
                    _bgUploadedThisSession = true;
                    _nextBgRetryUtc = DateTime.MinValue;
                    EmitLog("background synced (attempt " + _bgAttempts + ")");
                    return true;
                }
                else if (transportBroken || _link == null || !_link.IsAlive)
                {
                    // 传输中发生断链/睡眠：丢弃旧链路等待重连，绝不把未传完的背景错标为已同步。
                    LastError = "background: link broken";
                    EmitLog("link dropped during background upload");
                    EmitProgress("error", 0, 0, 0, 0, LastError);
                    DropLink();
                    _bgAttempts = 0;
                    _nextReconnectUtc = DateTime.UtcNow.AddSeconds(2);
                }
                else
                {
                    LastError = "background: upload failed";
                    EmitLog("background upload attempt " + _bgAttempts + "/" + MaxBgAttempts + " did not confirm");
                    _nextBgRetryUtc = DateTime.UtcNow.AddSeconds(BgRetryBackoffSeconds);
                    if (_bgAttempts >= MaxBgAttempts)
                    {
                        // 达到重试上限后停止重传，避免反复发送背景与 mode=1 引发屏幕周期性黑屏闪烁。
                        _syncedBgKey = desiredBgKey;
                        EmitProgress("error", 0, 0, 0, 0, LastError);
                    }
                }
            }
            catch (Exception e)
            {
                LastError = "background: " + e.Message;
                EmitLog("background upload exception: " + e.Message);
                _nextBgRetryUtc = DateTime.UtcNow.AddSeconds(BgRetryBackoffSeconds);
                if (_bgAttempts >= MaxBgAttempts)
                {
                    _syncedBgKey = desiredBgKey;
                    EmitProgress("error", 0, 0, 0, 0, LastError);
                }
            }
            return false;
        }

        private static TransferResult PushFrameTo(Link link, byte[] payload)
        {
            return link.Transfer(DateTime.Now.ToString("yyyy-MM-dd") + ".osd", payload, 0x01, false);
        }

        public static void PushChartSamples(Dictionary<string, object> theme, Metrics m)
        {
            if (theme == null || m == null) return;
            Dictionary<string, object> osd = J.Get(theme, "osd");
            List<object> widgets = J.GetArr(osd, "widget");
            if (widgets == null) return;

            Dictionary<string, int> caps = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (object o in widgets)
            {
                Dictionary<string, object> w = J.Obj(o);
                if (w == null || Renderer.WidgetKind(J.Str(w, "type")) != "chart") continue;
                List<object> props = J.GetArr(w, "property");
                if (props == null || props.Count == 0) continue;
                Dictionary<string, object> p = J.Obj(props[0]);
                if (p == null) continue;
                string source = J.Str(p, "source");
                if (source.Length == 0) continue;
                int cap = 21;
                if (p.ContainsKey("maxTickCount"))
                    cap = Math.Max(1, (int)J.Num(p, "maxTickCount", 20)) + 1;
                int known;
                if (!caps.TryGetValue(source, out known) || cap > known) caps[source] = cap;
            }
            m.SampleCharts(caps);
        }

        public static bool UploadBackground(Dictionary<string, object> theme, Link link)
        {
            bool broken;
            return UploadBackgroundCore(theme, link, out broken, null, null);
        }

        private bool UploadBackgroundCore(Dictionary<string, object> theme, Link link, out bool transportBroken)
        {
            return UploadBackgroundCore(theme, link, out transportBroken, EmitLog, EmitProgress);
        }

        private static bool UploadBackgroundCore(Dictionary<string, object> theme, Link link, out bool transportBroken,
            Action<string> emitLog, Action<string, double, int, int, int, string> emitProgress)
        {
            transportBroken = false;
            Dictionary<string, object> bg = J.Get(theme, "background");
            string path = J.Str(bg, "path");
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                Console.WriteLine("background: skipped (" + (string.IsNullOrEmpty(path) ? "no path" : path + " missing") + ")");
                return false;
            }
            byte[] data = File.ReadAllBytes(path);
            string wireName = BuildWireBackgroundFileName(path, data);
            Console.WriteLine(string.Format("background: {0} -> {1} ({2} bytes)", Path.GetFileName(path), wireName, data.Length));
            if (emitLog != null)
                emitLog("uploading background " + wireName + " (" + data.Length + " bytes)");
            if (emitProgress != null)
                emitProgress("uploading", 0.20, 0, Math.Max(1, (data.Length + 999) / 1000), data.Length, wireName);

            Stopwatch sw = Stopwatch.StartNew();
            TransferResult sent = link.Transfer(wireName, data, 0x00, true, delegate(int sentBlocks, int totalBlocks)
            {
                if (emitProgress != null && totalBlocks > 0)
                {
                    double frac = 0.20 + 0.75 * (sentBlocks / (double)totalBlocks);
                    emitProgress("uploading", frac, sentBlocks, totalBlocks, data.Length, wireName);
                }
            });
            sw.Stop();
            transportBroken = sent.TransportBroken || !link.IsAlive;
            if (!sent.Ok && !sent.Unverified)
            {
                Console.WriteLine("background: " + sent.Message);
                if (emitLog != null) emitLog("background failed (" + wireName + "): " + sent.Message);
                return false;
            }
            if (sent.Unverified)
            {
                Console.WriteLine("background: commit body missing -> device did not take the file");
                if (emitLog != null) emitLog("background unverified (" + wireName + "): empty commit body");
                return false;
            }
            if (emitProgress != null)
                emitProgress("committing", 0.96, 1, 1, data.Length, wireName);
            string modeReply = link.Command("mode", "{\"value\":1}", 1000);
            if (emitLog != null)
                emitLog("background committed " + wireName + " in " + sw.ElapsedMilliseconds + " ms (modeReply=" + (modeReply == null ? "<null>" : "ok") + ")");
            return sent.Ok;
        }

        public static byte[] EncodePng(Bitmap bmp)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                bmp.Save(ms, ImageFormat.Png);
                return ms.ToArray();
            }
        }

        private static byte[] EncodePng(Bitmap bmp, MemoryStream buffer)
        {
            buffer.Position = 0;
            buffer.SetLength(0);
            bmp.Save(buffer, ImageFormat.Png);
            return buffer.ToArray();
        }

        public static byte[] EncodeJpeg(Bitmap bmp, long quality)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                ImageCodecInfo jpg = null;
                foreach (ImageCodecInfo c in ImageCodecInfo.GetImageEncoders())
                    if (c.FormatID == ImageFormat.Jpeg.Guid) { jpg = c; break; }
                using (EncoderParameters p = new EncoderParameters(1))
                using (EncoderParameter q = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality))
                {
                    p.Param[0] = q;
                    bmp.Save(ms, jpg, p);
                }
                return ms.ToArray();
            }
        }

        public static string Hash(byte[] data)
        {
            using (SHA256 sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(data));
        }

        public void Dispose()
        {
            _quit = true;
            Link link = _link;
            if (link != null) link.CancelPending();
            Thread th;
            lock (_lock) th = _thread;
            if (th != null) th.Join(2000);
            lock (_lock) _thread = null;
        }
    }
}

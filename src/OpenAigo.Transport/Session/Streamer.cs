// 设备推流会话：持有 HID 链路、传感器采样和帧节奏，并把所有碰面板的命令串行化。

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using OpenAigo.Core;
using OpenAigo.Hardware;
using OpenAigo.Render;

namespace OpenAigo.Transport
{
    public enum DisplayMode { Transport, Realtime }

    [Flags]
    public enum PauseReason { Manual = 1, Lock = 2, SystemSuspend = 4 }

    public sealed class Streamer : IDisposable
    {
        public const ushort DefaultVid = 0x1D6B;
        public const ushort DefaultPid = 0x0103;
        public const int KeepaliveSeconds = 20;
        public const int MaxBgAttempts = 2;
        private const int RealtimeFps = 12;
        private const string Heartbeat = """{"heartbeat":1}""";
        private static readonly CommandResult Disconnected = new(null, null, Link.ReplyError.ReadClosed);

        private enum Intent { Apply, Background, Hud }
        private sealed record Request(string Id, int Version, int DisplayVersion, Intent Intent, string Serial,
            Dictionary<string, object> Background);
        private sealed record PowerRequest(PauseReason Reason, bool Pause, string Serial,
            TaskCompletionSource<CommandResult> Completion);
        private sealed record RecoveryRequest(string Serial, TaskCompletionSource<RecoveryResult> Completion);
        public sealed record RecoveryResult(CommandResult Reply, Dictionary<string, object> State, bool Synchronized)
        {
            public bool Confirmed => Reply.Ok || State != null;
        }
        public sealed record ThemeCommit(string Id, string Serial, string ThemeJson);

        private sealed record Background(string Path, string Key, bool Missing);
        private sealed class ThemeFrame : IDisposable
        {
            public readonly Request Request;
            public readonly Dictionary<string, object> Theme;
            public readonly int Width, Height;
            public readonly Background Background;
            public readonly bool DynamicHud;
            public string HudFingerprint;
            public Bitmap HudBitmap;
            public Bitmap StaticBackdrop;
            public byte[] Hud;
            public string JpegFingerprint;
            public byte[] Jpeg;
            public Backdrop Backdrop;
            public Task<Backdrop> LoadingBackdrop;
            public CancellationTokenSource DecodeCancellation;
            public Stopwatch Playback;
            public bool RealtimeUnavailable;

            public ThemeFrame(Request request, Dictionary<string, object> theme)
            {
                Request = request;
                Theme = theme;
                Width = Math.Clamp((int)J.Num(theme, "width", 1920), 1, 8192);
                Height = Math.Clamp((int)J.Num(theme, "height", 462), 1, 8192);
                Background = ReadBackground(theme, Width, Height);
                var widgets = J.GetArr(J.Get(Theme, "osd"), "widget");
                DynamicHud = widgets?.Exists(widget => Renderer.WidgetKind(J.Str(J.Obj(widget), "type"))
                    is "data" or "arc" or "bar" or "chart") == true;
            }

            public void Dispose()
            {
                HudBitmap?.Dispose();
                StaticBackdrop?.Dispose();
                Backdrop?.Dispose();
                CancelBackdropPreparation();
            }

            public void CancelBackdropPreparation()
            {
                if (LoadingBackdrop == null) return;
                DecodeCancellation.Cancel();
                var cancellation = DecodeCancellation;
                _ = LoadingBackdrop.ContinueWith(task =>
                {
                    if (task.IsCompletedSuccessfully) task.Result.Dispose();
                    else _ = task.Exception;
                    cancellation.Dispose();
                }, TaskScheduler.Default);
                DecodeCancellation = null;
                LoadingBackdrop = null;
            }
        }

        private readonly string _store;
        private readonly int _fps;
        private readonly Metrics _sharedMetrics;
        private readonly Func<IDeviceLink> _openLink;
        private readonly TimeSpan _recoveryDelay;
        private readonly Func<Dictionary<string, object>, int, int, CancellationToken, Backdrop> _loadBackdrop;
        private readonly object _lock = new();
        private readonly object _io = new();
        private readonly AutoResetEvent _work = new(false);
        private readonly Queue<object> _operations = new();
        private Thread _thread;
        private volatile IDeviceLink _link;
        private volatile bool _quit;
        private volatile bool _maintenance;
        private volatile PauseReason _pauseReasons;
        private volatile PauseReason _requestedPauseReasons;
        private volatile bool _wakePending;
        private PauseReason _wakeReason;
        private string _wakeSerial;
        private volatile bool _recoveryQueued;
        private RecoveryRequest _recovery;
        private CommandResult _recoveryReply;
        private DateTime _recoveryDeadline;
        private string _recoveryPath;
        private bool _recoverySawDisconnect;
        private bool _alreadyAtFactoryDisplay;
        private Dictionary<string, object> _recoveryState;
        private volatile string _tempUnit = "°C";
        private volatile Request _want;
        private int _version;
        private volatile DisplayMode _mode;
        private int _modeVersion;
        private int _blockedRealtimeModeVersion = -1;
        private bool _realtimeActive;
        private bool _realtimeUnknown;
        private bool _realtimeInitialized;
        private bool _modeReady;
        private int _deviceMode;
        private int _deviceTimeout;
        private int _jpegBudget;
        private int _softwareDegree;
        private volatile string _serial;
        private string _blockedRealtimeSerial;
        private Dictionary<string, object> _deviceState;
        private CommandResult _conn;
        private DateTime _nextConnect;
        private DateTime _nextTick;
        private int _tickModeVersion;
        private DateTime _nextBackground;
        private DateTime _lastFrame;
        private string _syncedBgKey;
        private byte[] _sentHud;
        private byte[] _sentJpeg;
        private int _bgAttempts;
        private int _hudFailures;
        private ThemeFrame _desired;
        private ThemeFrame _committedTheme;
        private string _committedSerial;
        private int _reportedDisplayVersion = -1;
        private int _failedVersion = -1;
        private readonly Stopwatch _charts = Stopwatch.StartNew();

        public volatile string Current;
        public volatile string LastError;
        public volatile string LastFrameUtc;
        public Action<string> OnLog;
        public Action<PushProgress> OnProgress;
        public Action<ThemeCommit> OnThemeCommitted;
        public Action<string> OnDeviceConnected;
        private volatile bool _watchDevice;

        public Streamer(string storePath, int fps, Metrics sharedMetrics = null)
            : this(storePath, fps, sharedMetrics, OpenDevice, TimeSpan.FromSeconds(2)) { }

        internal Streamer(string storePath, int fps, Metrics sharedMetrics, Func<IDeviceLink> openLink, TimeSpan recoveryDelay,
            Func<Dictionary<string, object>, int, int, CancellationToken, Backdrop> loadBackdrop = null)
        {
            _store = storePath;
            _fps = Math.Clamp(fps, 1, 60);
            _sharedMetrics = sharedMetrics;
            _openLink = openLink;
            _recoveryDelay = recoveryDelay;
            _loadBackdrop = loadBackdrop ?? ((theme, width, height, token) =>
                Backdrop.Load(theme, width, height, RealtimeFps, allowDownload: false, cancellation: token));
            if (sharedMetrics != null) TempUnit = sharedMetrics.TempUnit;
        }

        private static IDeviceLink OpenDevice()
        {
            var link = new Link();
            link.Open(DefaultVid, DefaultPid);
            return link;
        }

        public string TempUnit
        {
            get => _tempUnit;
            set
            {
                _tempUnit = Metrics.NormalizeTempUnit(value);
                if (_sharedMetrics != null) _sharedMetrics.TempUnit = _tempUnit;
            }
        }

        public bool HasRequestedTheme => _want != null;
        public bool Connected => !_recoveryQueued && _link?.IsAlive == true;
        public bool ManuallyPaused => (_requestedPauseReasons & PauseReason.Manual) != 0;
        public bool Paused => _requestedPauseReasons != 0 || _pauseReasons != 0 || _wakePending || _maintenance;
        public string Status => "theme=" + (Current ?? "-") + " connected=" + (Connected ? "1" : "0")
            + " paused=" + (Paused ? "1" : "0") + " last=" + (LastFrameUtc ?? "-")
            + (LastError == null ? "" : " error=" + LastError);

        public DisplayMode Mode
        {
            get => _mode;
            set
            {
                lock (_lock)
                {
                    if (_mode == value || _quit) return;
                    _mode = value;
                    _modeVersion++;
                    _work.Set();
                }
            }
        }

        public void Start()
        {
            lock (_lock)
            {
                if (_thread != null || _quit) return;
                _thread = new Thread(Loop) { IsBackground = true };
                _thread.Start();
            }
        }

        public void WatchDevice()
        {
            _watchDevice = true;
            Start();
        }

        public void ApplyTheme(string id, string serial = null, Dictionary<string, object> background = null) =>
            RequestTheme(id, Intent.Apply, serial, background);
        public void ChangeBackground(string id, string serial = null, Dictionary<string, object> background = null) =>
            RequestTheme(id, Intent.Background, serial, background);
        public void RefreshHud(string id, string serial = null) => RequestTheme(id, Intent.Hud, serial, null);

        private void RequestTheme(string id, Intent intent, string serial, Dictionary<string, object> background)
        {
            if (string.IsNullOrEmpty(id)) return;
            lock (_lock)
            {
                if (_quit) return;
                if (intent == Intent.Hud)
                {
                    if (_want?.Id != id || !MatchesSerial(serial, _want.Serial ?? _serial)) return;
                    _want = _want with { Version = ++_version, Intent = Intent.Hud };
                }
                else
                {
                    _version++;
                    _want = new Request(id, _version, _version, intent, serial,
                        background == null ? null : new Dictionary<string, object>(background));
                    EmitProgress("connecting", 0.02, 0, 0, 0, null);
                }
                _work.Set();
            }
            Start();
        }

        public Task<CommandResult> SetPausedAsync(PauseReason reason, bool pause, string serial = null)
        {
            var done = new TaskCompletionSource<CommandResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_lock)
            {
                if (_quit) return Task.FromResult(Disconnected);
                _requestedPauseReasons = pause ? _requestedPauseReasons | reason : _requestedPauseReasons & ~reason;
                _operations.Enqueue(new PowerRequest(reason, pause, serial, done));
                _work.Set();
            }
            Start();
            return done.Task;
        }

        public Task<RecoveryResult> RecoverAsync(string serial = null)
        {
            var done = new TaskCompletionSource<RecoveryResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_lock)
            {
                if (_quit || _recoveryQueued || _maintenance)
                    return Task.FromResult(new RecoveryResult(Disconnected, null, false));
                _recoveryQueued = true;
                _operations.Enqueue(new RecoveryRequest(serial, done));
                _work.Set();
            }
            Start();
            return done.Task;
        }

        public void EnterMaintenance()
        {
            _maintenance = true;
            lock (_io)
            {
                if (_recovery != null) EndRecovery(false);
                DropLink();
            }
        }

        public void LeaveMaintenance()
        {
            lock (_lock)
            {
                if (_quit) return;
                _maintenance = false;
                _work.Set();
            }
        }

        public CommandResult Execute(string cmd, string json, int timeoutMs, string serial = null,
            bool anyAck = false, string method = "POST")
        {
            lock (_io)
            {
                if (_quit || _maintenance || _recoveryQueued) return Disconnected;
                if (_link?.IsAlive != true && cmd == "conn" && (_pauseReasons & PauseReason.SystemSuspend) == 0)
                {
                    try { Connect(serial); }
                    catch (Exception e) { LastError = "conn: " + e.Message; }
                    if (_link?.IsAlive == true) return _conn;
                }
                if (_link?.IsAlive != true || !MatchesSerial(serial, _serial)) return Disconnected;
                try
                {
                    CommandResult reply = _link.Execute(cmd, json, timeoutMs, anyAck, method);
                    if (reply.LinkBroken) DropLink();
                    else if (reply.Ok && cmd == "conn") ReadDeviceState(reply);
                    else if (reply.Ok && cmd == "timeout")
                        _deviceTimeout = Math.Max(0, (int)J.Num(Json.Parse(json) as Dictionary<string, object>, "value", _deviceTimeout));
                    else if (reply.Ok && cmd == "rotate" && UsesSoftwareRotation(_deviceState))
                        _softwareDegree = (int)J.Num(Json.Parse(json) as Dictionary<string, object>, "degree", _softwareDegree);
                    return reply;
                }
                catch (Exception e)
                {
                    LastError = cmd + ": " + e.Message;
                    DropLink();
                    return Disconnected;
                }
            }
        }
        public sealed class PushProgress
        {
            public string Stage;
            public double Fraction;
            public int SentBlocks;
            public int TotalBlocks;
            public int TotalBytes;
            public string Detail;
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
            if (ext != ".mp4" && ext != ".png" && ext != ".jpg" && ext != ".jpeg" && ext != ".gif" && ext != ".avi" && ext != ".mov" && ext != ".m4v")
                ext = ".png";
            string shortHash;
            using (MD5 md5 = MD5.Create())
            {
                byte[] h = md5.ComputeHash(data ?? new byte[0]);
                shortHash = BitConverter.ToString(h).Replace("-", "").ToLowerInvariant().Substring(0, 12);
            }
            return "bg_" + shortHash + ext;
        }

        private static bool MatchesSerial(string expected, string actual) =>
            string.IsNullOrEmpty(expected) || string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase);

        private static Dictionary<string, object> ParseState(string body) =>
            Json.Parse(body ?? "null") as Dictionary<string, object> ?? throw new IOException("invalid conn state");

        private static bool Flag(Dictionary<string, object> state, string name) =>
            J.Bool(state, name) || J.Num(state, name, 0) == 1;

        private static bool UsesSoftwareRotation(Dictionary<string, object> state) => Flag(state, "softwareRotate");

        private void ReadDeviceState(CommandResult conn)
        {
            _deviceState = ParseState(conn.Body);
            _conn = conn;
            _serial = Control.DeviceSerial(_deviceState);
            _deviceMode = (int)J.Num(_deviceState, "mode", -1);
            _deviceTimeout = Math.Max(0, (int)J.Num(_deviceState, "timeout", 60));
            _jpegBudget = Math.Clamp((int)J.Num(_deviceState, "realtimeBufSize", 512 * 1024), 0, 4 * 1024 * 1024);
            _softwareDegree = UsesSoftwareRotation(_deviceState) ? (int)J.Num(_deviceState, "degree", 0) : 0;
        }

        private static bool FactoryDisplay(Dictionary<string, object> state) =>
            J.Num(state, "mode", -1) == 0 && !Flag(state, "osdState") && !Flag(state, "realtimeDisplay");

        private void Connect(string serial)
        {
            if (_link?.IsAlive == true) return;
            if (_link != null) DropLink();
            IDeviceLink opened = _openLink();
            try
            {
                CommandResult conn = opened.Execute("conn", null, 1500);
                if (!conn.Ok) throw new IOException(conn.Message);
                Dictionary<string, object> state = ParseState(conn.Body);
                if (!MatchesSerial(serial, Control.DeviceSerial(state))
                    || (_recovery != null && serial == "AIGO-USB"
                        && !string.Equals(_recoveryPath, opened.DevicePath, StringComparison.OrdinalIgnoreCase)))
                    throw new IOException("device identity changed");
                if (_recovery != null && _recoveryState == null)
                {
                    if (!FactoryDisplay(state) || (_alreadyAtFactoryDisplay && !_recoverySawDisconnect))
                        throw new IOException("waiting for the device to reset");
                    _recoveryState = state;
                    _blockedRealtimeModeVersion = -1;
                    _syncedBgKey = null;
                    _bgAttempts = 0;
                    _nextBackground = DateTime.MinValue;
                }

                ReadDeviceState(conn);
                _realtimeActive = Flag(state, "realtimeDisplay");
                _link = opened;
                _nextTick = DateTime.MinValue;
                EmitLog("connected " + opened.DevicePath);
                try { OnDeviceConnected?.Invoke(_serial); }
                catch (Exception e) { EmitLog("connect callback: " + e.Message); }
            }
            catch
            {
                opened.Dispose();
                throw;
            }
        }

        private void DropLink(bool invalidateDisplay = true)
        {
            IDeviceLink link = _link;
            _link = null;
            link?.Dispose();
            if (invalidateDisplay) _syncedBgKey = null;
            _sentHud = null;
            _sentJpeg = null;
            _realtimeActive = false;
            _realtimeUnknown = false;
            _realtimeInitialized = false;
            _modeReady = false;
            _deviceMode = -1;
            _hudFailures = 0;
            _nextConnect = DateTime.UtcNow.AddMilliseconds(500);
        }

        private void BeginRecovery(RecoveryRequest request)
        {
            CommandResult reply = Disconnected;
            if (!_maintenance)
            {
                if (_link?.IsAlive != true) Connect(request.Serial);
                if (MatchesSerial(request.Serial, _serial))
                    reply = _link.Execute("recovery", """{"enable":true}""", 1500);
            }
            bool uncertain = reply.LinkBroken || reply.Error == Link.ReplyError.Timeout;
            if (_link == null || _maintenance || !MatchesSerial(request.Serial, _serial) || (!reply.Ok && !uncertain))
            {
                _recoveryQueued = false;
                request.Completion.TrySetResult(new RecoveryResult(reply, null, false));
                return;
            }

            _recovery = request with { Serial = string.IsNullOrEmpty(_serial) ? request.Serial : _serial };
            _recoveryReply = reply;
            _recoveryPath = _link.DevicePath;
            _recoverySawDisconnect = !_link.IsAlive;
            _alreadyAtFactoryDisplay = _deviceMode == 0 && !_realtimeActive && !Flag(_deviceState, "osdState");
            _recoveryState = null;
            DropLink(reply.Ok);
            _nextConnect = DateTime.UtcNow + _recoveryDelay;
            _recoveryDeadline = DateTime.UtcNow.AddSeconds(40);
        }

        private void EndRecovery(bool synchronized)
        {
            RecoveryRequest completed = _recovery;
            _recovery = null;
            _recoveryQueued = false;
            completed?.Completion.TrySetResult(new RecoveryResult(_recoveryReply,
                _recoveryState, synchronized));
            _recoveryState = null;
        }

        private static CommandResult Accepted => new("1 200", "", Link.ReplyError.None);

        private CommandResult ChangePower(PowerRequest request)
        {
            if (!MatchesSerial(request.Serial, _serial) && _link?.IsAlive == true)
            {
                RevertPowerRequest(request);
                return Disconnected;
            }
            if (request.Pause)
            {
                if ((_pauseReasons & request.Reason) != 0) return Accepted;
                _pauseReasons |= request.Reason;
                _wakePending = false;
                if (_link?.IsAlive != true && request.Reason == PauseReason.Manual && !_maintenance)
                {
                    try { Connect(request.Serial); }
                    catch (Exception e) { LastError = "suspend: " + e.Message; }
                }
                if (_link?.IsAlive != true || _maintenance)
                {
                    if (request.Reason == PauseReason.Manual && request.Serial != null)
                    {
                        _pauseReasons &= ~request.Reason;
                        RevertPowerRequest(request);
                    }
                    return Disconnected;
                }
                CommandResult result = SendPower(request.Reason, true);
                if (request.Reason == PauseReason.Manual && !result.Ok && !result.LinkBroken)
                {
                    _pauseReasons &= ~request.Reason;
                    RevertPowerRequest(request);
                }
                return result;
            }
            if ((_pauseReasons & request.Reason) == 0 && !_wakePending && _link?.IsAlive == true)
                return Accepted;
            _pauseReasons &= ~request.Reason;
            if (_pauseReasons != 0 || _requestedPauseReasons != 0) return Accepted;
            _wakeReason = request.Reason;
            _wakeSerial = request.Serial;
            _wakePending = true;
            if (_link?.IsAlive != true && !_maintenance && !_recoveryQueued)
            {
                try { Connect(request.Serial); }
                catch (Exception e) { LastError = "wake: " + e.Message; }
            }
            return TryWake();
        }

        private void RevertPowerRequest(PowerRequest request)
        {
            lock (_lock)
            {
                foreach (object queued in _operations)
                    if (queued is PowerRequest power && power.Reason == request.Reason) return;
                _requestedPauseReasons = (_requestedPauseReasons & ~request.Reason) | (_pauseReasons & request.Reason);
            }
        }

        private CommandResult SendPower(PauseReason reason, bool pause)
        {
            string generic = pause ? "suspend" : "resume";
            string action = reason == PauseReason.Lock ? (pause ? "lock-screen" : "unlock-screen") : generic;
            CommandResult result = _link.Execute("power", Control.PayloadFor("power", action), 500);
            if (reason == PauseReason.Lock && result.StatusCode == 400)
                result = _link.Execute("power", Control.PayloadFor("power", generic), 500);
            if (result.LinkBroken) DropLink();
            return result;
        }

        private CommandResult TryWake()
        {
            if (_link?.IsAlive != true || _maintenance || !MatchesSerial(_wakeSerial, _serial)) return Disconnected;
            CommandResult reply = SendPower(_wakeReason, false);
            if (reply.Ok)
            {
                _wakePending = false;
                _modeReady = true;
                _realtimeInitialized = false;
                _sentHud = _sentJpeg = null;
                _nextTick = DateTime.MinValue;
            }
            else if (_link != null) DropLink();
            return reply;
        }

        private void DrainOperations()
        {
            while (!_quit)
            {
                object operation;
                lock (_lock)
                {
                    if (_operations.Count == 0 || _recovery != null) return;
                    operation = _operations.Dequeue();
                }
                if (operation is PowerRequest power)
                {
                    CommandResult result;
                    try { result = ChangePower(power); }
                    catch (Exception e) { LastError = "power: " + e.Message; result = Disconnected; }
                    power.Completion.TrySetResult(result);
                }
                else if (operation is RecoveryRequest recovery)
                {
                    try { BeginRecovery(recovery); }
                    catch (Exception e)
                    {
                        LastError = "recovery: " + e.Message;
                        _recoveryQueued = false;
                        recovery.Completion.TrySetResult(new RecoveryResult(Disconnected, null, false));
                    }
                }
            }
        }

        private void Loop()
        {
            Metrics metrics = _sharedMetrics ?? new Metrics();
            Sensors sensors = null;
            if (_sharedMetrics == null)
            {
                try { sensors = new Sensors(metrics); sensors.Start(); }
                catch (Exception e) { EmitLog("sensors: " + e.Message); }
            }
            try
            {
                while (!_quit)
                {
                    try
                    {
                        lock (_io)
                        {
                            DrainOperations();
                            if (!_maintenance && !_quit) Tick(metrics);
                        }
                    }
                    catch (Exception e) { LastError = e.Message; }
                    _work.WaitOne(25);
                }
            }
            finally
            {
                lock (_io)
                {
                    if (_link?.IsAlive == true && (_realtimeActive || _realtimeUnknown))
                    {
                        try { _link.Execute("realtimeDisplay", """{"enable":false}""", 400); }
                        catch (Exception e) { EmitLog("realtime exit: " + e.Message); }
                    }
                    EndRecovery(false);
                    DropLink();
                    lock (_lock)
                    {
                        foreach (object operation in _operations)
                        {
                            if (operation is PowerRequest power) power.Completion.TrySetResult(Disconnected);
                            if (operation is RecoveryRequest recovery)
                                recovery.Completion.TrySetResult(new RecoveryResult(Disconnected, null, false));
                        }
                        _operations.Clear();
                    }
                }
                if (_desired != _committedTheme) _desired?.Dispose();
                _committedTheme?.Dispose();
                sensors?.Dispose();
                _work.Dispose();
            }
        }

        private void Tick(Metrics metrics)
        {
            DateTime now = DateTime.UtcNow;
            if (_recovery != null && now >= _recoveryDeadline)
            {
                EndRecovery(false);
                _syncedBgKey = null;
            }
            if (_link != null && !_link.IsAlive)
            {
                if (_recovery != null) _recoverySawDisconnect = true;
                DropLink();
            }
            if (_link == null)
            {
                if (now < _nextConnect) return;
                if (_recovery == null && (_pauseReasons != 0 || (_want == null && !_wakePending && !_watchDevice))) return;
                try { Connect(_recovery?.Serial ?? (_wakePending ? _wakeSerial : null)); }
                catch (Exception e)
                {
                    LastError = "conn: " + e.Message;
                    if (_recovery != null && e is Link.DeviceMissingException) _recoverySawDisconnect = true;
                    _nextConnect = now.AddMilliseconds(750);
                    return;
                }
            }
            if (_recovery != null && (_pauseReasons != 0 || _requestedPauseReasons != 0 || _want == null))
            {
                if (_pauseReasons != 0)
                {
                    PauseReason reason = (_pauseReasons & PauseReason.Lock) != 0 ? PauseReason.Lock : PauseReason.Manual;
                    SendPower(reason, true);
                    EndRecovery(false);
                }
                else if (_requestedPauseReasons != 0) EndRecovery(false);
                else EndRecovery(EnsureAwake());
                return;
            }
            if (_requestedPauseReasons != 0 || _pauseReasons != 0 || (_recoveryQueued && _recovery == null)) return;
            if (_wakePending && !TryWake().Ok) return;
            if (now < _nextTick && _desired?.Request == _want && _tickModeVersion == Volatile.Read(ref _modeVersion)) return;
            int modeVersion;
            DisplayMode mode;
            Request want;
            lock (_lock)
            {
                want = _want;
                mode = _mode;
                modeVersion = _modeVersion;
            }
            if (want == null) return;
            if (!MatchesSerial(want.Serial, _serial))
            {
                if (_failedVersion != want.Version)
                {
                    _failedVersion = want.Version;
                    LastError = "device identity changed";
                    EmitProgress("error", 0, 0, 0, 0, LastError);
                }
                return;
            }
            bool wantsRealtime = mode == DisplayMode.Realtime
                && (_blockedRealtimeModeVersion != modeVersion || _blockedRealtimeSerial != _serial);
            _tickModeVersion = modeVersion;
            TimeSpan keepalive = KeepaliveInterval(_deviceTimeout);
            double tick = _realtimeActive || wantsRealtime ? 1000.0 / RealtimeFps : 1000.0 / _fps;
            _nextTick = now.AddMilliseconds(keepalive > TimeSpan.Zero ? Math.Min(tick, keepalive.TotalMilliseconds) : tick);
            LoadDesired(want);
            ThemeFrame target = _desired;
            if (target?.Request != want || !StillWanted(target)) return;
            if (target.Background.Missing)
            {
                Fail(target, "background missing: " + target.Background.Path);
                if (_realtimeActive) KeepRealtime(metrics);
                else KeepTransport(metrics);
                return;
            }

            if (wantsRealtime && _jpegBudget > 0 && !target.RealtimeUnavailable)
            {
                if (!PrepareBackdrop(target))
                {
                    if (!target.RealtimeUnavailable)
                    {
                        if (_realtimeActive) KeepRealtime(metrics);
                        else KeepTransport(metrics);
                        return;
                    }
                }
                else if (TryRealtime(target, metrics, modeVersion)) return;
            }

            target.CancelBackdropPreparation();
            TryTransport(target, metrics, modeVersion);
        }

        private bool StillWanted(ThemeFrame target)
        {
            lock (_lock)
                return !_quit && !_maintenance && _requestedPauseReasons == 0
                    && (!_recoveryQueued || _recovery != null) && _want == target.Request;
        }

        private void LoadDesired(Request want)
        {
            if (_desired?.Request == want) return;
            Dictionary<string, object> theme = Renderer.LoadThemes(_store).Find(t => J.Str(t, "id") == want.Id);
            if (theme == null)
            {
                LastError = "theme not found: " + want.Id;
                return;
            }
            ThemeFrame previous = _desired ?? _committedTheme;
            if (want.Background != null) theme["background"] = want.Background;
            else if (want.Intent == Intent.Hud && previous?.Request.DisplayVersion == want.DisplayVersion)
            {
                if (previous.Theme.TryGetValue("background", out object background)) theme["background"] = background;
                else theme.Remove("background");
            }
            if (want.Intent == Intent.Background && previous?.Request.Id == want.Id
                && previous.Theme.TryGetValue("osd", out object osd))
                theme["osd"] = osd;
            var next = new ThemeFrame(want, theme);
            if (previous != null && previous != _committedTheme) previous.Dispose();
            _desired = next;
            if (previous?.Request.DisplayVersion != want.DisplayVersion)
            {
                _bgAttempts = 0;
                _nextBackground = DateTime.MinValue;
            }
        }

        private static Background ReadBackground(Dictionary<string, object> theme, int width, int height)
        {
            string path = J.Str(J.Get(theme, "background"), "path");
            if (path.Length == 0) return new Background("", "black:" + width + "x" + height, false);
            if (!File.Exists(path)) return new Background(path, null, true);
            using FileStream bytes = File.OpenRead(path);
            return new Background(path, BackgroundKey(path, MD5.HashData(bytes)), false);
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

        public static byte[] EncodePng(Bitmap bmp)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                bmp.Save(ms, ImageFormat.Png);
                return ms.ToArray();
            }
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

        private static string BackgroundKey(string path, byte[] hash) =>
            Path.GetExtension(path).ToLowerInvariant() + ":" + Convert.ToHexString(hash);

        private bool PrepareBackdrop(ThemeFrame target)
        {
            if (target.Backdrop != null || target.Background.Path.Length == 0) return true;
            if ((long)target.Width * target.Height > 8_388_608)
            {
                target.RealtimeUnavailable = true;
                return false;
            }
            if (_committedTheme != target && _committedTheme?.Backdrop != null
                && _committedTheme.Background.Key == target.Background.Key
                && _committedTheme.Width == target.Width && _committedTheme.Height == target.Height)
            {
                target.Backdrop = _committedTheme.Backdrop.Share();
                target.Playback = _committedTheme.Playback;
                return true;
            }
            if (target.LoadingBackdrop == null)
            {
                target.DecodeCancellation = new CancellationTokenSource();
                var token = target.DecodeCancellation.Token;
                target.LoadingBackdrop = Task.Run(() =>
                {
                    Backdrop backdrop = _loadBackdrop(target.Theme, target.Width, target.Height, token);
                    try
                    {
                        token.ThrowIfCancellationRequested();
                        if (ReadBackground(target.Theme, target.Width, target.Height) != target.Background)
                            throw new IOException("background changed during realtime preparation");
                        return backdrop;
                    }
                    catch { backdrop.Dispose(); throw; }
                }, token);
                return false;
            }
            if (!target.LoadingBackdrop.IsCompleted) return false;
            try
            {
                target.Backdrop = target.LoadingBackdrop.GetAwaiter().GetResult();
                target.RealtimeUnavailable = target.Backdrop.Count == 0;
            }
            catch (Exception e)
            {
                EmitLog("backdrop: " + e.Message);
                target.RealtimeUnavailable = true;
            }
            finally
            {
                target.LoadingBackdrop = null;
                target.DecodeCancellation.Dispose();
                target.DecodeCancellation = null;
            }
            return !target.RealtimeUnavailable;
        }

        private string FrameFingerprint(ThemeFrame target, Metrics metrics)
        {
            metrics.Now = DateTime.Now;
            metrics.TempUnit = _tempUnit;
            if (_charts.ElapsedMilliseconds >= 950)
            {
                PushChartSamples(target.Theme, metrics);
                _charts.Restart();
            }
            return metrics.TempUnit + "|" + metrics.Fingerprint();
        }

        private void RenderHud(ThemeFrame target, Metrics metrics)
        {
            string fingerprint = target.DynamicHud ? FrameFingerprint(target, metrics) : "";
            if (target.HudBitmap != null && target.HudFingerprint == fingerprint) return;
            Bitmap rendered = Renderer.RenderTheme(target.Theme, metrics, target.HudBitmap);
            if (!ReferenceEquals(rendered, target.HudBitmap)) target.HudBitmap?.Dispose();
            target.HudBitmap = rendered;
            target.HudFingerprint = fingerprint;
            target.Hud = null;
        }

        private byte[] Hud(ThemeFrame target, Metrics metrics)
        {
            RenderHud(target, metrics);
            return target.Hud ??= EncodePng(target.HudBitmap);
        }

        private byte[] Jpeg(ThemeFrame target, Metrics metrics)
        {
            if ((long)target.Width * target.Height > 8_388_608) throw new IOException("realtime canvas too large");
            RenderHud(target, metrics);
            int count = target.Backdrop?.Count ?? 0;
            int index = count > 1
                ? (int)((target.Playback?.ElapsedMilliseconds ?? 0) * RealtimeFps / 1000 % count) : 0;
            string fingerprint = target.HudFingerprint + "|" + index + "|" + _softwareDegree + "|" + _jpegBudget;
            if (target.Jpeg != null && target.JpegFingerprint == fingerprint) return target.Jpeg;

            if (count == 1) target.StaticBackdrop ??= target.Backdrop.Frame(0);
            using Bitmap video = count > 1 ? target.Backdrop.Frame(index) : null;
            Bitmap background = video ?? target.StaticBackdrop;
            using Bitmap frame = new(target.Width, target.Height, PixelFormat.Format24bppRgb);
            using (Graphics g = Graphics.FromImage(frame))
            {
                g.Clear(Color.Black);
                if (background != null) g.DrawImage(background, 0, 0, target.Width, target.Height);
                g.DrawImageUnscaled(target.HudBitmap, 0, 0);
            }
            RotateRealtime(frame, _softwareDegree);
            target.Jpeg = EncodeJpegWithin(frame, _jpegBudget);
            target.JpegFingerprint = fingerprint;
            return target.Jpeg;
        }

        internal static void RotateRealtime(Bitmap frame, int degree)
        {
            switch (degree)
            {
                case 90: frame.RotateFlip(RotateFlipType.Rotate90FlipNone); break;
                case 180: frame.RotateFlip(RotateFlipType.Rotate180FlipNone); break;
                case 270: frame.RotateFlip(RotateFlipType.Rotate270FlipNone); break;
            }
        }

        internal static byte[] EncodeJpegWithin(Bitmap frame, int budget)
        {
            foreach (long quality in new long[] { 85, 70, 55, 40, 25, 12 })
            {
                byte[] data = EncodeJpeg(frame, quality);
                if (data.Length <= budget) return data;
            }
            throw new IOException("JPEG exceeds the device realtime buffer");
        }

        private bool EnsureAwake()
        {
            if (_modeReady) return true;
            CommandResult resume = SendPower(PauseReason.Manual, false);
            if (!resume.Ok)
            {
                LastError = "resume: " + resume.Message;
                if (_link != null) DropLink();
                return false;
            }
            _modeReady = true;
            return true;
        }

        private bool TryRealtime(ThemeFrame target, Metrics metrics, int modeVersion)
        {
            byte[] frame;
            try { frame = Jpeg(target, metrics); }
            catch (Exception e)
            {
                EmitLog("realtime frame: " + e.Message);
                BlockRealtime(modeVersion);
                return false;
            }
            if (!StillWanted(target) || modeVersion != Volatile.Read(ref _modeVersion) || !EnsureAwake()) return true;
            bool entering = !_realtimeInitialized;
            if (entering)
            {
                // 1.5.8 sends STATE before entering the RAM display channel.
                CommandResult heartbeat = _link.Execute("all", Heartbeat, 400, method: "STATE");
                if (heartbeat.LinkBroken) { DropLink(); return true; }
                if (!StillWanted(target) || modeVersion != Volatile.Read(ref _modeVersion)) return true;
                CommandResult enable = _link.Execute("realtimeDisplay", """{"enable":true}""", 1000);
                if (!enable.Ok)
                {
                    EmitLog("realtime unavailable: " + enable.Message);
                    BlockRealtime(modeVersion);
                    _realtimeUnknown = enable.StatusCode == 0;
                    if (enable.LinkBroken) { DropLink(); return true; }
                    return false;
                }
                _realtimeActive = true;
                _deviceState["realtimeDisplay"] = true;
                _realtimeInitialized = true;
                _sentJpeg = null;
            }
            if (_quit || _maintenance || _requestedPauseReasons != 0 || modeVersion != Volatile.Read(ref _modeVersion))
            {
                if (entering) LeaveRealtime();
                return true;
            }
            // Once enabled, fill the page with the prepared complete frame even if a newer theme is queued.
            if (!entering && !StillWanted(target)) return true;
            if (!SendRealtimeFrame(frame, entering || target != _committedTheme))
            {
                if (!entering) return true;
                BlockRealtime(modeVersion);
                return _link == null;
            }
            target.Playback ??= Stopwatch.StartNew();
            Commit(target);
            return true;
        }

        private void BlockRealtime(int modeVersion)
        {
            _blockedRealtimeModeVersion = modeVersion;
            _blockedRealtimeSerial = _serial;
        }

        private void LeaveRealtime()
        {
            CommandResult exit = _link.Execute("realtimeDisplay", """{"enable":false}""", 1000);
            if (!exit.Ok) LastError = "realtime exit: " + exit.Message;
            // A late ACK from a raw JPEG must never satisfy the next file transaction.
            DropLink();
            _nextConnect = DateTime.UtcNow.AddMilliseconds(exit.Ok ? 100 : 750);
        }

        private bool SendRealtimeFrame(byte[] frame, bool force)
        {
            if (!force && SameBytes(frame, _sentJpeg) && !KeepaliveDue()) return true;
            string error = _link.PushFrame(frame, false);
            if (error.Length != 0)
            {
                LastError = error;
                if (++_hudFailures >= 3 || !_link.IsAlive) DropLink();
                return false;
            }
            _sentJpeg = frame;
            FrameSent();
            return true;
        }

        private void KeepRealtime(Metrics metrics)
        {
            if (_committedTheme?.Jpeg == null || _committedSerial != _serial || _requestedPauseReasons != 0 || _recoveryQueued && _recovery == null) return;
            SendRealtimeFrame(Jpeg(_committedTheme, metrics), false);
        }

        private void TryTransport(ThemeFrame target, Metrics metrics, int modeVersion)
        {
            byte[] hud = Hud(target, metrics);
            if (!StillWanted(target) || modeVersion != Volatile.Read(ref _modeVersion) || !EnsureAwake()) return;
            if (_realtimeActive || _realtimeUnknown)
            {
                LeaveRealtime();
                return;
            }
            if (_deviceState.ContainsKey("osdState") && !Flag(_deviceState, "osdState")
                && !string.Equals(J.Str(_deviceState, "OS"), "RTOS", StringComparison.OrdinalIgnoreCase))
            {
                CommandResult osd = _link.Execute("osdState", """{"enable":true}""", 1000);
                if (!osd.Ok)
                {
                    LastError = "osdState: " + osd.Message;
                    if (osd.LinkBroken) DropLink();
                    return;
                }
                _deviceState["osdState"] = true;
            }

            Background background = target.Background;
            if (_syncedBgKey == null && background.Path.Length > 0 && _deviceMode == 1 && _bgAttempts == 0
                && ConnReportsBackground(background))
                _syncedBgKey = background.Key;
            if (_syncedBgKey != background.Key)
            {
                if (_bgAttempts >= MaxBgAttempts || DateTime.UtcNow < _nextBackground)
                {
                    KeepTransport(metrics);
                    return;
                }
                if (!StillWanted(target) || modeVersion != Volatile.Read(ref _modeVersion) || !SendBackground(target)) return;
            }
            if (!StillWanted(target) || modeVersion != Volatile.Read(ref _modeVersion)) return;
            if (_deviceMode != 1)
            {
                CommandResult mode = _link.Execute("mode", """{"value":1}""", 1000);
                if (!mode.Ok)
                {
                    LastError = "mode: " + mode.Message;
                    if (mode.LinkBroken) DropLink();
                    return;
                }
                _deviceMode = 1;
                _deviceState["mode"] = 1.0;
            }
            if (!StillWanted(target) || modeVersion != Volatile.Read(ref _modeVersion) || !SendHud(hud)) return;
            Commit(target);
        }

        private bool SendBackground(ThemeFrame target)
        {
            Background background = target.Background;
            _bgAttempts++;
            _nextBackground = DateTime.UtcNow.AddSeconds(2);
            try
            {
                byte[] data = LoadBackgroundBytes(background.Path, target.Width, target.Height);
                if (background.Path.Length != 0
                    && background.Key != BackgroundKey(background.Path, MD5.HashData(data)))
                    throw new IOException("background changed during preparation");
                string wireName = BuildWireBackgroundFileName(background.Path.Length == 0 ? "black.png" : background.Path, data);
                if (!StillWanted(target)) return false;
                _deviceState.Remove("background");
                TransferResult result = _link.Transfer(wireName, data, TransferKind.Background, Proto.BackgroundFlag(wireName), false,
                    (sent, total) => EmitProgress("uploading", 0.20 + 0.75 * sent / Math.Max(1.0, total),
                        sent, total, data.Length, wireName));
                if (result.Ok)
                {
                    _syncedBgKey = background.Key;
                    _bgAttempts = 0;
                    _sentHud = null;
                    EmitProgress("committing", 0.96, 1, 1, data.Length, wireName);
                    return true;
                }
                // A missing commit reply leaves the physical background uncertain.
                if (result.Stage == "commit" && Proto.StatusCode(result.Status) != 400) _syncedBgKey = null;
                LastError = "background: " + result.Message;
                if (result.TransportBroken) DropLink();
            }
            catch (Exception e) { LastError = "background: " + e.Message; }
            if (_bgAttempts >= MaxBgAttempts) Fail(target, LastError);
            return false;
        }

        private bool ConnReportsBackground(Background background)
        {
            List<object> paths = J.GetArr(_deviceState, "background");
            if (paths?.Count != 1 || paths[0] is not string path) return false;
            string extension = Path.GetExtension(background.Path).ToLowerInvariant();
            string wireName = "bg_" + background.Key.Split(':')[1][..12].ToLowerInvariant() + extension;
            return string.Equals(Path.GetFileName(path), wireName, StringComparison.OrdinalIgnoreCase);
        }

        private static byte[] LoadBackgroundBytes(string path, int width, int height)
        {
            if (path.Length != 0)
            {
                if (new FileInfo(path).Length > Proto.MaxFileBytes) throw new IOException("background exceeds the file transport limit");
                return File.ReadAllBytes(path);
            }
            using Bitmap black = new Bitmap(width, height);
            using Graphics graphics = Graphics.FromImage(black);
            graphics.Clear(Color.Black);
            return EncodePng(black);
        }

        internal static TimeSpan KeepaliveInterval(int seconds) => seconds <= 0 ? TimeSpan.Zero
            : TimeSpan.FromSeconds(Math.Min(KeepaliveSeconds, seconds / 3.0));

        private bool KeepaliveDue()
        {
            TimeSpan interval = KeepaliveInterval(_deviceTimeout);
            return interval > TimeSpan.Zero && DateTime.UtcNow - _lastFrame >= interval;
        }

        private static bool SameBytes(byte[] left, byte[] right) => right != null && left.AsSpan().SequenceEqual(right);

        private bool SendHud(byte[] hud)
        {
            if (SameBytes(hud, _sentHud) && !KeepaliveDue()) return true;
            TransferResult result = _link.Transfer(DateTime.Now.ToString("yyyy-MM-dd") + ".osd", hud,
                TransferKind.Osd, Proto.OsdFlag, false);
            if (!result.Ok)
            {
                _sentHud = null;
                LastError = "HUD: " + result.Message;
                if (result.TransportBroken) DropLink();
                else _nextTick = DateTime.UtcNow.AddMilliseconds(++_hudFailures <= 3 ? 50 : 500);
                return false;
            }
            _sentHud = hud;
            FrameSent();
            return true;
        }

        private void KeepTransport(Metrics metrics)
        {
            if (_requestedPauseReasons != 0 || _recoveryQueued && _recovery == null) return;
            if (_committedTheme == null || _committedSerial != _serial || _deviceMode != 1 || _syncedBgKey == null
                || _committedTheme.Background.Key != _syncedBgKey) return;
            SendHud(Hud(_committedTheme, metrics));
        }

        private void FrameSent()
        {
            _hudFailures = 0;
            _lastFrame = DateTime.UtcNow;
            LastFrameUtc = _lastFrame.ToString("O");
        }

        private void Commit(ThemeFrame target)
        {
            if (_committedTheme != target)
            {
                _committedTheme?.Dispose();
                _committedTheme = target;
            }
            _committedSerial = _serial;
            Current = target.Request.Id;
            if (!StillWanted(target)) return;
            LastError = null;
            if (_reportedDisplayVersion != target.Request.DisplayVersion)
            {
                _reportedDisplayVersion = target.Request.DisplayVersion;
                try { OnThemeCommitted?.Invoke(new ThemeCommit(Current, _serial, Json.Write(target.Theme, indented: false))); }
                catch (Exception e) { EmitLog("commit callback: " + e.Message); }
                EmitProgress("done", 1, 0, 0, 0, null);
            }
            if (_recovery != null) EndRecovery(true);
        }

        private void Fail(ThemeFrame target, string error)
        {
            LastError = error;
            if (_failedVersion == target.Request.Version || !StillWanted(target)) return;
            _failedVersion = target.Request.Version;
            EmitProgress("error", 0, 0, 0, 0, error);
        }

        public static bool UploadBackground(Dictionary<string, object> theme, Link link)
        {
            string path = J.Str(J.Get(theme, "background"), "path");
            if (path.Length == 0 || !File.Exists(path)) return false;
            byte[] data = LoadBackgroundBytes(path, 0, 0);
            string wireName = BuildWireBackgroundFileName(path, data);
            TransferResult result = link.Transfer(wireName, data, TransferKind.Background, Proto.BackgroundFlag(wireName), true);
            return result.Ok;
        }

        public void Dispose()
        {
            Thread thread;
            lock (_lock)
            {
                if (_quit) return;
                _quit = true;
                thread = _thread;
                if (thread == null) { _work.Dispose(); return; }
                _work.Set();
            }
            _link?.CancelPending();
            if (thread != Thread.CurrentThread) thread.Join(4500);
        }
    }
}

// 设备会话：命令、状态行、序号。

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using OpenAigo.Hardware;
using OpenAigo.Render;
using OpenAigo.Core;
using System.Threading;

namespace OpenAigo.Transport
{

    public readonly record struct CommandResult(string Status, string Body, Link.ReplyError Error, int Win32Error = 0)
    {
        public int StatusCode => Proto.StatusCode(Status);
        public bool Ok => StatusCode == 200 && Error == Link.ReplyError.None;
        public bool LinkBroken => Error == Link.ReplyError.WriteFailed || Error == Link.ReplyError.ReadClosed;
        public string Message => Status == null ? Error.ToString()
            : Status + (string.IsNullOrEmpty(Body) ? "" : " " + Body);
    }

    internal interface IDeviceLink : IDisposable
    {
        bool IsAlive { get; }
        string DevicePath { get; }
        CommandResult Execute(string cmd, string json, int timeoutMs, bool anyAck = false, string method = "POST");
        TransferResult Transfer(string fileName, byte[] data, TransferKind kind, byte payloadFlag, bool verbose,
            Action<int, int> onBlockProgress = null, int timeoutOverrideMs = 0);
        string PushFrame(byte[] data, bool verbose);
        void CancelPending();
    }

    public sealed class Link : IDeviceLink
    {
        public enum ReplyError
        {
            None,
            WriteFailed,
            ReadClosed,
            Timeout,
            ProtocolError
        }

        private IntPtr _ctl = new IntPtr(-1);
        private IntPtr _blk = new IntPtr(-1);
        private IntPtr _rd = new IntPtr(-1);
        private Thread _reader;
        private volatile bool _stop;
        private volatile bool _alive;
        private bool _transferDesynced;
        private bool _sentRealtimeBlocks;
        private bool _disposed;
        private readonly Queue<Proto.Reply> _replies = new();
        private readonly object _lock = new object();

        public long Seq;

        /// <summary>下一帧会用到的 seq（--seq-reuse 验复用语义时需要）。</summary>
        public long NextSeq { get { return Seq; } }
        public ushort TransferSeq = 1;
        public string DevicePath { get; private set; }
        private int _reportLength = Proto.ReportSize;
        public int Window = 32;
        public int DiscardedReplies;
        private int _blockAcks;
        private int _blockReplies;
        private int _lastBlockCode;
        public int BlockAcks => Volatile.Read(ref _blockAcks);
        private readonly Func<byte[], bool> _testWrite;
        private readonly Func<List<byte[]>, bool> _testBlocks;

        public Link() { }

        internal Link(Func<byte[], bool> write, Func<List<byte[]>, bool> blocks)
        {
            _testWrite = write;
            _testBlocks = blocks;
            _alive = true;
        }

        public static bool Debug;

        /// <summary>读线程仍在运行且未主动关闭时为真；拔插或读取出错后变为假。</summary>
        public bool IsAlive => _alive && !_stop && !_transferDesynced;

        /// <summary>最近一次 Command 的失败分类。</summary>
        public ReplyError LastError { get; private set; }

        /// <summary>最近一次写失败的 Win32 错误码（0 表示非写失败或超时）。</summary>
        public int LastWin32Error { get; private set; }

        internal sealed class DeviceMissingException(string message) : InvalidOperationException(message);

        public void Open(ushort vid, ushort pid)
        {
            if (_ctl.ToInt64() != -1 || _rd.ToInt64() != -1) Dispose();
            List<Hid.DeviceInfo> devs = Hid.Enumerate(vid, pid);
            if (devs.Count == 0) throw new DeviceMissingException("device VID_" + vid.ToString("X4") + "&PID_" + pid.ToString("X4") + " not found");
            Hid.DeviceInfo chosen = devs[0];
            for (int i = 0; i < devs.Count; i++)
            {
                if (devs[i].OutputLen >= Proto.ReportSize) { chosen = devs[i]; break; }
            }
            DevicePath = chosen.Path;
            _reportLength = chosen.OutputLen > 0 ? chosen.OutputLen : Proto.ReportSize;
            _ctl = Hid.OpenOverlapped(DevicePath);
            _blk = _ctl;   // 写只用一个句柄：两个写句柄会互相串行化
            _rd = Hid.OpenOverlapped(DevicePath);   // 只读：让读线程不占着写句柄
            if (_ctl.ToInt64() == -1 || _rd.ToInt64() == -1)
            {
                int err = Marshal.GetLastWin32Error();
                Hid.Close(_rd);
                Hid.Close(_ctl);
                _rd = _ctl = _blk = new IntPtr(-1);
                throw new InvalidOperationException("open failed: " + err);
            }
            _stop = false;
            _alive = true;
            _transferDesynced = false;
            _sentRealtimeBlocks = false;
            lock (_lock) _replies.Clear();
            _disposed = false;
            _reader = new Thread(ReadLoop);
            _reader.IsBackground = true;
            _reader.Start();
        }

        /// <summary>读环三路分流分类结果（公开给单元测试验证）。</summary>
        public enum IncomingKind
        {
            CommandReply,
            Telemetry,
            BlockAck
        }

        public static IncomingKind ClassifyIncoming(byte[] report, int len, out string telemetryBody)
        {
            telemetryBody = null;
            return Proto.TryParseReply(report, len, out Proto.Reply reply)
                ? ClassifyIncoming(reply, out telemetryBody) : IncomingKind.CommandReply;
        }

        private static IncomingKind ClassifyIncoming(Proto.Reply reply, out string telemetryBody)
        {
            telemetryBody = null;
            if (reply.Body.StartsWith("{\"network\"", StringComparison.Ordinal))
            {
                telemetryBody = reply.Body;
                return IncomingKind.Telemetry;
            }
            return reply.Ack == 0 && reply.Code is 200 or 400 && reply.Body.Length == 0
                ? IncomingKind.BlockAck : IncomingKind.CommandReply;
        }

        // 只有在设备的 IN 端点一直有人抽干的情况下，它才会全速收块；把应答丢着不读，
        // 每一笔 OUT 写都会被压到每个 USB 间隔一包。读环在此完成三路分流，避免遥测/块确认污染命令应答队列。
        private void ReadLoop()
        {
            byte[] buf = new byte[4096];
            try
            {
                using (Hid.Reader reader = new Hid.Reader(_rd))
                {
                    while (!_stop)
                    {
                        int n = reader.Read(buf, 200);
                        if (n > 0)
                        {
                            AcceptReport(buf, n);
                        }
                        else if (n < 0)
                        {
                            if (Debug) Console.WriteLine("      [dbg] read error, reader stopping");
                            break;
                        }
                    }
                }
            }
            finally
            {
                _alive = false;
                lock (_lock) Monitor.PulseAll(_lock);
            }
        }

        internal void AcceptReport(byte[] report, int length)
        {
            Received++;
            if (!Proto.TryParseReply(report, length, out Proto.Reply reply)) return;
            IncomingKind kind = ClassifyIncoming(reply, out string body);
            if (kind == IncomingKind.Telemetry)
            {
                AllBody = body;
                return;
            }

            lock (_lock)
            {
                if (kind == IncomingKind.BlockAck)
                {
                    _blockReplies++;
                    _lastBlockCode = reply.Code;
                    if (reply.Code == 200) _blockAcks++;
                }
                else
                {
                    if (_replies.Count >= 256) { _replies.Dequeue(); DiscardedReplies++; }
                    _replies.Enqueue(reply);
                }
                Monitor.PulseAll(_lock);
            }
        }

        private ReplyError WaitForBlockAck(int before, int timeoutMs)
        {
            Stopwatch sw = Stopwatch.StartNew();
            lock (_lock)
            {
                while (IsAlive && _blockReplies == before)
                {
                    int left = timeoutMs - (int)sw.ElapsedMilliseconds;
                    if (left <= 0) return ReplyError.Timeout;
                    Monitor.Wait(_lock, left);
                }
                if (!IsAlive) return ReplyError.ReadClosed;
                return _lastBlockCode == 200 ? ReplyError.None : ReplyError.ProtocolError;
            }
        }

        /// <summary>最近一次 Command 的状态行（"1 200"、"1 400"，超时为 null）。</summary>
        public string LastStatus;

        /// <summary>
        /// 发一帧控制命令，返回 seq 对得上的那条应答 body。
        ///
        /// <paramref name="anyAck"/> 允许接受 AckNumber 对不上的 200：`devStateGet` 回的 ack
        /// 跟请求无关（实测有 25552 / 0 / 25553），严格匹配会把一条好好的应答判成超时。
        /// </summary>
        public string Command(string cmd, string json, int timeoutMs, bool anyAck = false)
        {
            return Send("POST", cmd, json, Seq++, timeoutMs, anyAck);
        }

        /// <summary>
        /// 自定义方法行（`STATE` 心跳用）；seq 仍按帧自增，与 Command 一致。
        /// </summary>
        public string CommandMethod(string method, string cmd, string json, int timeoutMs, bool anyAck)
        {
            return Send(method, cmd, json, Seq++, timeoutMs, anyAck);
        }

        /// <summary>
        /// 指定 seq 发送：官方一组帧复用同一个 seq（一次传输的多块），用来验设备是否接受。
        /// </summary>
        public string CommandWithSeq(string cmd, string json, long seq, int timeoutMs, bool anyAck)
        {
            return Send("POST", cmd, json, seq, timeoutMs, anyAck);
        }

        public CommandResult Execute(string cmd, string json, int timeoutMs, bool anyAck = false, string method = "POST")
        {
            string body = Send(method, cmd, json, Seq++, timeoutMs, anyAck);
            return new CommandResult(LastStatus, body, LastError, LastWin32Error);
        }

        private string Send(string method, string cmd, string json, long seq, int timeoutMs, bool anyAck)
        {
            LastStatus = null;
            LastError = ReplyError.None;
            LastWin32Error = 0;

            if (!IsAlive)
            {
                LastError = ReplyError.ReadClosed;
                return null;
            }

            if (anyAck)
            {
                // 发送 anyAck 命令前先排空残留旧回复，杜绝把历史 200 当成本次命令回包。
                lock (_lock) { _replies.Clear(); }
            }

            byte[] frame = Proto.BuildFrame(Proto.BuildRequest(method, cmd, json, seq));
            int writeErr = 0;
            byte[] report = Proto.ToReport(frame);
            bool wrote = _testWrite != null ? _testWrite(report)
                : Hid.Write(_ctl, report, timeoutMs, out writeErr, _reportLength);
            if (!wrote)
            {
                LastError = ReplyError.WriteFailed;
                LastWin32Error = writeErr;
                return null;
            }

            long want = seq + 1;
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                Proto.Reply rep;
                lock (_lock)
                {
                    while (_replies.Count == 0)
                    {
                        if (!IsAlive)
                        {
                            LastError = ReplyError.ReadClosed;
                            return null;
                        }
                        int left = timeoutMs - (int)sw.ElapsedMilliseconds;
                        if (left <= 0) break;
                        Monitor.Wait(_lock, left);
                    }
                    if (_replies.Count == 0) break;
                    rep = _replies.Dequeue();
                }

                long ack = rep.Ack;
                string status = rep.Status;
                if (Debug)
                    Console.WriteLine(string.Format("      [dbg] {0} want={1} ack={2} status='{3}'",
                        cmd, want, ack, status));
                int code = rep.Code;
                if (ack != want && !(anyAck && (code == 200 || code == 400)))
                    continue;

                LastStatus = status;
                LastError = code == 200 ? ReplyError.None : ReplyError.ProtocolError;
                return rep.Body;
            }
            if (Debug)
                Console.WriteLine(string.Format("      [dbg] {0} TIMEOUT after {1} ms", cmd, sw.ElapsedMilliseconds));
            LastError = IsAlive ? ReplyError.Timeout : ReplyError.ReadClosed;
            return null;
        }

        public string Command(string cmd, string json, int timeoutMs)
        {
            return Command(cmd, json, timeoutMs, false);
        }

        /// <summary>最近一条设备主动推送的硬件状态（`all`）。</summary>
        public volatile string AllBody;
        public volatile int Received;

        private static TransferResult ClassifyTransferReply(string stage, CommandResult reply, bool linkAlive)
        {
            bool success = false;
            if (reply.Ok && !string.IsNullOrEmpty(reply.Body))
            {
                try
                {
                    using var json = System.Text.Json.JsonDocument.Parse(reply.Body);
                    success = json.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
                        && json.RootElement.TryGetProperty("state", out var state)
                        && state.ValueKind == System.Text.Json.JsonValueKind.String
                        && state.GetString() == "success";
                }
                catch (System.Text.Json.JsonException) { }
            }
            return new TransferResult
            {
                Stage = stage,
                Status = reply.Status,
                Body = reply.Body,
                Error = reply.Ok && !success ? ReplyError.ProtocolError : reply.Error,
                LastError = reply.Win32Error,
                Ok = success,
                Unverified = reply.Ok && reply.Body == "",
                TransportBroken = !linkAlive || reply.LinkBroken
            };
        }

        public static bool AcceptDeclare(string body, string status, ReplyError error, bool linkAlive,
            out TransferResult result)
        {
            result = ClassifyTransferReply("transport", new CommandResult(status, body, error), linkAlive);
            return result.Ok;
        }

        public static TransferResult ClassifyCommit(string body, string status, ReplyError error, bool linkAlive)
        {
            return ClassifyTransferReply("commit", new CommandResult(status, body, error), linkAlive);
        }

        /// <summary>取消句柄上所有在途重叠 HID I/O，用于退出或快速打断卡死端点。</summary>
        public void CancelPending()
        {
            IntPtr invalid = new IntPtr(-1);
            IntPtr b = _blk, c = _ctl, r = _rd;
            if (b != IntPtr.Zero && b != invalid) { try { Hid.CancelAll(b); } catch (Exception) { } }
            if (c != IntPtr.Zero && c != invalid) { try { Hid.CancelAll(c); } catch (Exception) { } }
            if (r != IntPtr.Zero && r != invalid) { try { Hid.CancelAll(r); } catch (Exception) { } }
        }

        private int SendBlocks(List<byte[]> blocks, out int lastError, Action<int, int> onBlockProgress = null)
        {
            int failures = 0;
            lastError = 0;
            if (_testBlocks != null) return _testBlocks(blocks) ? 0 : 1;
            int total = blocks.Count;
            int step = Math.Max(1, total / 40);
            using (Hid.Pipeline pipe = new Hid.Pipeline(_blk, Window, _reportLength))
            {
                for (int i = 0; i < total; i++)
                {
                    if (pipe.Failures > 0 || !IsAlive) break;
                    pipe.Push(blocks[i]);
                    if (onBlockProgress != null && ((i + 1) % step == 0 || i + 1 == total))
                    {
                        try { onBlockProgress(i + 1, total); } catch (Exception) { }
                    }
                }
                pipe.Flush(10000);
                failures += pipe.Failures;
                lastError = pipe.LastError;
            }
            return failures;
        }

        public static int DeclareTimeoutFor(TransferKind kind) => kind == TransferKind.Background ? 1500 : 400;
        public static int CommitTimeoutFor(TransferKind kind) => kind == TransferKind.Background ? 5000 : 400;

        /// <summary>一次 transport → blocks → Ack0 → transported 事务，由会话串行调用。</summary>
        public TransferResult Transfer(string fileName, byte[] data, TransferKind kind, byte payloadFlag, bool verbose,
            Action<int, int> onBlockProgress = null, int timeoutOverrideMs = 0)
        {
            if (_sentRealtimeBlocks)
                return new TransferResult { Stage = "transport", Error = ReplyError.ProtocolError, TransportBroken = true };
            if (data.Length > Proto.MaxFileBytes) throw new ArgumentOutOfRangeException(nameof(data));
            ushort seq = TransferSeq++;
            int declareTimeoutMs = timeoutOverrideMs > 0 ? timeoutOverrideMs : DeclareTimeoutFor(kind);
            int commitTimeoutMs = timeoutOverrideMs > 0 ? timeoutOverrideMs : CommitTimeoutFor(kind);

            // 官方对同一天反复覆盖写同一个 .osd，尺寸来回变，从不删：这里也不需要先删。
            string decl = Json.Write(new Dictionary<string, object>
            {
                { "type", "media" },
                { "fileSize", (double)data.Length },
                { "fileName", fileName ?? "" }
            }, indented: false);
            TransferResult declare = ClassifyTransferReply("transport", Execute("transport", decl, declareTimeoutMs), IsAlive);
            if (!declare.Ok) return declare;

            List<byte[]> blocks = Proto.BuildBlocks(data, seq, payloadFlag);
            if (onBlockProgress != null)
            {
                try { onBlockProgress(0, blocks.Count); } catch (Exception) { }
            }
            Stopwatch sw = Stopwatch.StartNew();
            int lastError;
            int before;
            lock (_lock) before = _blockReplies;
            int failures = SendBlocks(blocks, out lastError, onBlockProgress);
            if (failures > 0 && verbose)
                Console.WriteLine("    WARN " + failures + " block writes failed"
                    + (lastError != 0 ? " (win32 " + lastError + ")" : " (cancelled after timeout)"));
            sw.Stop();
            if (failures > 0)
            {
                _transferDesynced = true;
                TransferResult blkFail = new TransferResult();
                blkFail.Stage = "blocks";
                blkFail.Failures = failures;
                blkFail.Error = ReplyError.WriteFailed;
                blkFail.LastError = lastError;
                blkFail.TransportBroken = true;
                return blkFail;      // 文件不可能完整，别提交
            }

            ReplyError blockAck = WaitForBlockAck(before, timeoutOverrideMs > 0 ? timeoutOverrideMs : 1000);
            if (blockAck != ReplyError.None)
            {
                _transferDesynced = true;
                return new TransferResult { Stage = "block ACK", Error = blockAck, TransportBroken = true };
            }

            string md5;
            using (MD5 hash = MD5.Create())
                md5 = BitConverter.ToString(hash.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
            string commitBody = Json.Write(new Dictionary<string, object>
            {
                { "md5", md5 },
                { "fileName", fileName ?? "" }
            }, indented: false);
            CommandResult commit = Execute("transported", commitBody, commitTimeoutMs);
            TransferResult result = ClassifyTransferReply("commit", commit, IsAlive);
            string done = commit.Body;
            if (verbose)
                Console.WriteLine(string.Format("    {0}: {1} bytes, {2} blocks, {3} ms ({4:0.0} blocks/s), transported={5}",
                    fileName, data.Length, blocks.Count, sw.ElapsedMilliseconds,
                    sw.ElapsedMilliseconds > 0 ? blocks.Count * 1000.0 / sw.ElapsedMilliseconds : 0,
                    done == null ? "<fail>" : (done.Length == 0 ? "<ack>" : "[" + done + "]")));
            return result;
        }

        /// <summary>把一帧推进实时（RAM）通道：只发块，不走 transport 握手。</summary>
        public string PushFrame(byte[] data, bool verbose)
        {
            ushort seq = TransferSeq++;
            List<byte[]> blocks = Proto.BuildBlocks(data, seq, Proto.OsdFlag);
            _sentRealtimeBlocks = true;
            int seen = BlockAcks;
            int lastError;
            Stopwatch sw = Stopwatch.StartNew();
            int failures = SendBlocks(blocks, out lastError);
            sw.Stop();
            if (verbose)
                // 设备用 `AckNumber=0` 应答一帧的最后一块；实时通道没有 `transported` 握手可引用，
                // 数这些应答是它唯一能拿到的设备侧确认。
                Console.WriteLine(string.Format("    realtime: {0} bytes, {1} blocks, {2} ms ({3:0.0} blocks/s), acks={4} failed={5}",
                    data.Length, blocks.Count, sw.ElapsedMilliseconds,
                    sw.ElapsedMilliseconds > 0 ? blocks.Count * 1000.0 / sw.ElapsedMilliseconds : 0,
                    BlockAcks - seen, failures));
            if (failures > 0 || !IsAlive) return "realtime write failed (" + failures + ")";
            return "";
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _stop = true;
            _alive = false;
            CancelPending();
            lock (_lock) Monitor.PulseAll(_lock);
            if (_testWrite != null) return;
            bool readerStopped = true;
            if (_reader != null)
            {
                readerStopped = _reader.Join(1000);
                _reader = null;
            }

            // 仅在读线程已安全退出后关闭读句柄，避免 Win32 句柄号复用竞态。
            if (readerStopped)
            {
                Hid.Close(_rd);
                _rd = new IntPtr(-1);
            }
            Hid.Close(_ctl);
            _ctl = new IntPtr(-1);
            _blk = new IntPtr(-1);
        }
    }
}

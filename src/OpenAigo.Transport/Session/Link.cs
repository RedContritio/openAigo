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

    public sealed class Link : IDisposable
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
        private bool _disposed;
        private readonly Queue<byte[]> _replies = new Queue<byte[]>();
        private readonly object _lock = new object();

        public long Seq;

        /// <summary>下一帧会用到的 seq（--seq-reuse 验复用语义时需要）。</summary>
        public long NextSeq { get { return Seq; } }
        public ushort TransferSeq = 1;
        public string DevicePath;
        private int _reportLength = Proto.ReportSize;
        public int Window = 32;
        public int DiscardedReplies;
        public volatile int BlockAcks;
        public static bool Debug;

        /// <summary>读线程仍在运行且未主动关闭时为真；拔插或读取出错后变为假。</summary>
        public bool IsAlive { get { return _alive && !_stop; } }

        /// <summary>最近一次 Command 的失败分类。</summary>
        public ReplyError LastError { get; private set; }

        /// <summary>最近一次写失败的 Win32 错误码（0 表示非写失败或超时）。</summary>
        public int LastWin32Error { get; private set; }

        public void Open(ushort vid, ushort pid)
        {
            if (_ctl.ToInt64() != -1 || _rd.ToInt64() != -1) Dispose();
            List<Hid.DeviceInfo> devs = Hid.Enumerate(vid, pid);
            if (devs.Count == 0) throw new InvalidOperationException("device VID_" + vid.ToString("X4") + "&PID_" + pid.ToString("X4") + " not found");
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
            try
            {
                string body = Proto.ReplyBody(report, len);
                if (body != null && body.StartsWith("{\"network\"", StringComparison.Ordinal))
                {
                    telemetryBody = body;
                    return IncomingKind.Telemetry;
                }
                long ack = Proto.ReplyAck(report, len);
                if (ack == 0 && string.IsNullOrEmpty(body))
                    return IncomingKind.BlockAck;
            }
            catch (Exception) { }
            return IncomingKind.CommandReply;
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
                            byte[] copy = new byte[n];
                            Array.Copy(buf, copy, n);
                            Received++;
                            string teleBody;
                            IncomingKind kind = ClassifyIncoming(copy, n, out teleBody);
                            if (kind == IncomingKind.Telemetry)
                            {
                                AllBody = teleBody;
                                continue;
                            }
                            if (kind == IncomingKind.BlockAck)
                            {
                                BlockAcks++;
                                continue;
                            }
                            lock (_lock)
                            {
                                if (_replies.Count > 256) { _replies.Dequeue(); DiscardedReplies++; }
                                _replies.Enqueue(copy);
                                Monitor.PulseAll(_lock);
                            }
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
            int writeErr;
            if (!Hid.Write(_ctl, Proto.ToReport(frame), timeoutMs, out writeErr, _reportLength))
            {
                LastError = ReplyError.WriteFailed;
                LastWin32Error = writeErr;
                return null;
            }

            long want = seq + 1;
            Stopwatch sw = Stopwatch.StartNew();
            while (true)
            {
                byte[] rep = null;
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
                    if (_replies.Count > 0) rep = _replies.Dequeue();
                }

                if (rep == null) break;

                long ack = Proto.ReplyAck(rep, rep.Length);
                string status = Proto.ReplyStatus(rep, rep.Length);
                if (Debug)
                    Console.WriteLine(string.Format("      [dbg] {0} want={1} ack={2} status='{3}'",
                        cmd, want, ack, status));
                bool ok = status.StartsWith("1 200", StringComparison.Ordinal)
                       || status.StartsWith("1 400", StringComparison.Ordinal);
                if (ack != want)
                {
                    if (anyAck && ok)
                    {
                        LastStatus = status;
                        if (!status.StartsWith("1 200", StringComparison.Ordinal))
                            LastError = ReplyError.ProtocolError;
                        return Proto.ReplyBody(rep, rep.Length);
                    }
                    continue;                // 块写入的 ack 噪声
                }
                if (ok)
                {
                    LastStatus = status;
                    if (!status.StartsWith("1 200", StringComparison.Ordinal))
                        LastError = ReplyError.ProtocolError;
                    return Proto.ReplyBody(rep, rep.Length);
                }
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

        /// <summary>
        /// 判定 `transport` 宣告阶段是否被设备接受；返回 false 时必须中止事务，不发送数据块。
        /// </summary>
        public static bool AcceptDeclare(string replyBody, string status, ReplyError error, bool linkAlive,
                                         out TransferResult failure)
        {
            failure = new TransferResult();
            failure.Stage = "transport";
            failure.Status = status;
            if (replyBody != null && status != null && status.StartsWith("1 200", StringComparison.Ordinal))
                return true;

            failure.TransportBroken = !linkAlive
                || error == ReplyError.WriteFailed
                || error == ReplyError.ReadClosed;
            return false;
        }

        /// <summary>
        /// 判定 `transported` 提交阶段结果：
        /// 只有 `1 200` + 非空 body 才是 Ok；`1 200` + 空 body 是 Unverified；
        /// 超时/写失败/400 均为失败（绝不能把 400 带错误体算作 Ok，也不能把超时算作 Unverified）。
        /// </summary>
        public static TransferResult ClassifyCommit(string replyBody, string status, ReplyError error, bool linkAlive)
        {
            TransferResult result = new TransferResult();
            result.Stage = "commit";
            result.Status = status;
            result.Body = replyBody;

            if (replyBody == null || status == null)
            {
                result.TransportBroken = !linkAlive
                    || error == ReplyError.WriteFailed
                    || error == ReplyError.ReadClosed;
                return result;
            }
            if (status.StartsWith("1 200", StringComparison.Ordinal))
            {
                result.Ok = replyBody.Length > 0;
                result.Unverified = replyBody.Length == 0;
            }
            return result;
        }

        /// <summary>
        /// 通过重叠写流水线发出一次传输的所有块。
        ///
        /// 每一块都是完整的 1025 字节报告：Windows 对短 HID 写在重叠和阻塞两条路径上都报
        /// ERROR_INVALID_PARAMETER；官方客户端那个短的最后一块能上线，只是因为它的 HID 层
        /// 替它补齐了（protocol.md §4a）。
        /// </summary>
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

        /// <summary>按载荷类型返回 `transported` 提交确认超时：背景大文件落盘+算 MD5 需更长窗口，OSD 保持快速。</summary>
        public static int CommitTimeoutFor(byte payloadFlag)
        {
            return payloadFlag == 0x00 ? 5000 : 400;
        }

        /// <summary>一次 transport → blocks → transported 事务。</summary>
        public TransferResult Transfer(string fileName, byte[] data, byte payloadFlag, bool verbose,
            Action<int, int> onBlockProgress = null)
        {
            ushort seq = TransferSeq++;
            int declareTimeoutMs = payloadFlag == 0x00 ? 1500 : 400;
            int commitTimeoutMs = CommitTimeoutFor(payloadFlag);

            // 官方对同一天反复覆盖写同一个 .osd，尺寸来回变，从不删：这里也不需要先删。
            string decl = Json.Write(new Dictionary<string, object>
            {
                { "type", "media" },
                { "fileSize", (double)data.Length },
                { "fileName", fileName ?? "" }
            }, indented: false);
            string ack = Command("transport", decl, declareTimeoutMs);
            TransferResult failedDeclare;
            if (!AcceptDeclare(ack, LastStatus, LastError, IsAlive, out failedDeclare))
            {
                // 声明被拒或超时/断链就说明设备不会收这个文件，块也就不用发了。
                return failedDeclare;
            }

            List<byte[]> blocks = Proto.BuildBlocks(data, seq, payloadFlag);
            if (onBlockProgress != null)
            {
                try { onBlockProgress(0, blocks.Count); } catch (Exception) { }
            }
            Stopwatch sw = Stopwatch.StartNew();
            int lastError;
            int failures = SendBlocks(blocks, out lastError, onBlockProgress);
            if (failures > 0 && verbose)
                Console.WriteLine("    WARN " + failures + " block writes failed"
                    + (lastError != 0 ? " (win32 " + lastError + ")" : " (cancelled after timeout)"));
            sw.Stop();
            if (failures > 0)
            {
                TransferResult blkFail = new TransferResult();
                blkFail.Stage = "blocks";
                blkFail.Failures = failures;
                blkFail.LastError = lastError;
                blkFail.TransportBroken = true;
                return blkFail;      // 文件不可能完整，别提交
            }

            string md5;
            using (MD5 hash = MD5.Create())
                md5 = BitConverter.ToString(hash.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
            string commitBody = Json.Write(new Dictionary<string, object>
            {
                { "md5", md5 },
                { "fileName", fileName ?? "" }
            }, indented: false);
            string done = Command("transported", commitBody, commitTimeoutMs);
            TransferResult result = ClassifyCommit(done, LastStatus, LastError, IsAlive);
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
            List<byte[]> blocks = Proto.BuildBlocks(data, seq, 0x01);
            int seen = Received;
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
                    Received - seen, failures));
            if (failures > 0 || !IsAlive) return "realtime write failed (" + failures + ")";
            return "";
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _stop = true;
            _alive = false;
            Hid.CancelAll(_rd);
            Hid.CancelAll(_ctl);
            lock (_lock) Monitor.PulseAll(_lock);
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

// HID 枚举、原生互操作结构、设备描述、读线程与写队列。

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
    public static class Hid
    {
        private const uint GENERIC_READ = 0x80000000, GENERIC_WRITE = 0x40000000;
        private const uint FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2;
        private const uint OPEN_EXISTING = 3, FILE_FLAG_OVERLAPPED = 0x40000000;
        private static readonly Guid HidGuid = new Guid("4d1e55b2-f16f-11cf-88cb-001111000030");

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVICE_INTERFACE_DATA
        {
            public int cbSize; public Guid InterfaceClassGuid;
            public int Flags; public IntPtr Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct HIDD_ATTRIBUTES
        {
            public int Size; public ushort VendorID, ProductID, VersionNumber;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct HIDP_CAPS
        {
            public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength;
            public ushort FeatureReportByteLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
            public ushort NumberLinkCollectionNodes, NumberInputButtonCaps, NumberInputValueCaps,
                NumberInputDataIndices, NumberOutputButtonCaps, NumberOutputValueCaps,
                NumberOutputDataIndices, NumberFeatureButtonCaps, NumberFeatureValueCaps,
                NumberFeatureDataIndices;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct OVERLAPPED
        {
            public UIntPtr Internal, InternalHigh;
            public uint Offset, OffsetHigh;
            public IntPtr hEvent;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct DeviceInfo { public string Path; public ushort Vid, Pid, InputLen, OutputLen; }

        [DllImport("setupapi.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr e, IntPtr p, int f);
        [DllImport("setupapi.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInterfaces(IntPtr s, IntPtr d, ref Guid g, int i, ref SP_DEVICE_INTERFACE_DATA did);
        [DllImport("setupapi.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr s, ref SP_DEVICE_INTERFACE_DATA did, IntPtr det, int size, ref int req, IntPtr info);
        [DllImport("setupapi.dll")]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr s);
        [DllImport("hid.dll")]
        private static extern bool HidD_GetAttributes(IntPtr h, ref HIDD_ATTRIBUTES a);
        [DllImport("hid.dll")]
        private static extern bool HidD_GetPreparsedData(IntPtr h, out IntPtr pp);
        [DllImport("hid.dll")]
        private static extern bool HidD_FreePreparsedData(IntPtr pp);
        [DllImport("hid.dll")]
        private static extern int HidP_GetCaps(IntPtr pp, ref HIDP_CAPS c);
        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr CreateFile(string n, uint a, uint s, IntPtr sa, uint c, uint f, IntPtr t);
        [DllImport("kernel32.dll", EntryPoint = "WriteFile", SetLastError = true)]
        private static extern bool WriteFileSync(IntPtr h, byte[] b, int n, out int w, IntPtr o);
        [DllImport("kernel32.dll", EntryPoint = "ReadFile", SetLastError = true)]
        private static extern bool ReadFileOvl(IntPtr h, IntPtr b, int n, IntPtr r, IntPtr o);
        [DllImport("kernel32.dll", EntryPoint = "WriteFile", SetLastError = true)]
        private static extern bool WriteFileOvlAddr(IntPtr h, IntPtr b, int n, IntPtr w, IntPtr o);
        [DllImport("kernel32.dll", EntryPoint = "GetOverlappedResult", SetLastError = true)]
        private static extern bool GetOverlappedResultOvl(IntPtr h, IntPtr o, out uint t, bool w);
        [DllImport("kernel32.dll", EntryPoint = "CancelIoEx", SetLastError = true)]
        private static extern bool CancelIoExOvl(IntPtr h, IntPtr o);
        [DllImport("kernel32.dll", EntryPoint = "ResetEvent", SetLastError = true)]
        private static extern bool ResetEventOvl(IntPtr e);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateEvent(IntPtr a, bool m, bool i, string n);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForSingleObject(IntPtr h, uint ms);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr h);

        private const uint ERROR_IO_PENDING = 997, WAIT_OBJECT_0 = 0;

        public static List<DeviceInfo> Enumerate(ushort vid, ushort pid)
        {
            List<DeviceInfo> result = new List<DeviceInfo>();
            Guid guid = HidGuid;
            IntPtr set = SetupDiGetClassDevs(ref guid, IntPtr.Zero, IntPtr.Zero, 0x12);
            if (set == IntPtr.Zero || set.ToInt64() == -1) return result;
            SP_DEVICE_INTERFACE_DATA did = new SP_DEVICE_INTERFACE_DATA();
            did.cbSize = Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DATA));
            for (int i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, i, ref did); i++)
            {
                int req = 0;
                SetupDiGetDeviceInterfaceDetail(set, ref did, IntPtr.Zero, 0, ref req, IntPtr.Zero);
                if (req <= 0) continue;
                IntPtr det = Marshal.AllocHGlobal(req);
                try
                {
                    Marshal.WriteInt32(det, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetail(set, ref did, det, req, ref req, IntPtr.Zero)) continue;
                    string path = Marshal.PtrToStringAuto(new IntPtr(det.ToInt64() + 4));
                    IntPtr h = CreateFile(path, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
                    if (h.ToInt64() == -1) continue;
                    try
                    {
                        HIDD_ATTRIBUTES a = new HIDD_ATTRIBUTES();
                        a.Size = Marshal.SizeOf(typeof(HIDD_ATTRIBUTES));
                        if (!HidD_GetAttributes(h, ref a)) continue;
                        if (a.VendorID != vid || a.ProductID != pid) continue;
                        DeviceInfo di = new DeviceInfo();
                        di.Path = path; di.Vid = a.VendorID; di.Pid = a.ProductID;
                        IntPtr pp;
                        if (HidD_GetPreparsedData(h, out pp))
                        {
                            HIDP_CAPS c = new HIDP_CAPS();
                            if (HidP_GetCaps(pp, ref c) == 0x00110000)
                            { di.InputLen = c.InputReportByteLength; di.OutputLen = c.OutputReportByteLength; }
                            HidD_FreePreparsedData(pp);
                        }
                        result.Add(di);
                    }
                    finally { CloseHandle(h); }
                }
                finally { Marshal.FreeHGlobal(det); }
            }
            SetupDiDestroyDeviceInfoList(set);
            return result;
        }

        public static IntPtr OpenOverlapped(string path)
        {
            return CreateFile(path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE,
                IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_OVERLAPPED, IntPtr.Zero);
        }

        public static IntPtr OpenSync(string path)
        {
            return CreateFile(path, GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE,
                IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        }

        private static byte[] Fit(byte[] buf, int reportLength)
        {
            int len = reportLength > 0 ? reportLength : Proto.ReportSize;
            if (buf.Length >= len) return buf;
            byte[] padded = new byte[len];
            Array.Copy(buf, padded, buf.Length);
            return padded;
        }

        public static bool Write(IntPtr h, byte[] buf, int timeoutMs, int reportLength = Proto.ReportSize)
        {
            int ignored;
            return Write(h, buf, timeoutMs, out ignored, reportLength);
        }

        /// <summary>
        /// 单笔重叠写：固定托管缓冲并在非托管内存里保存 OVERLAPPED；超时取消后排空完成结果，
        /// 确保内核交回指针之后才释放缓冲与事件。
        /// </summary>
        public static bool Write(IntPtr h, byte[] buf, int timeoutMs, out int lastError, int reportLength = Proto.ReportSize)
        {
            lastError = 0;
            if (h == IntPtr.Zero || h.ToInt64() == -1 || buf == null) return false;
            buf = Fit(buf, reportLength);
            int size = Marshal.SizeOf(typeof(OVERLAPPED));
            int eventOffset = IntPtr.Size == 8 ? 24 : 16;
            IntPtr ov = Marshal.AllocHGlobal(size);
            IntPtr ev = IntPtr.Zero;
            GCHandle pin = default(GCHandle);
            try
            {
                for (int i = 0; i < size; i++) Marshal.WriteByte(ov, i, 0);
                ev = CreateEvent(IntPtr.Zero, true, false, null);
                if (ev == IntPtr.Zero)
                {
                    lastError = Marshal.GetLastWin32Error();
                    return false;
                }
                Marshal.WriteIntPtr(ov, eventOffset, ev);
                pin = GCHandle.Alloc(buf, GCHandleType.Pinned);
                IntPtr addr = pin.AddrOfPinnedObject();

                if (!WriteFileOvlAddr(h, addr, buf.Length, IntPtr.Zero, ov))
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err != ERROR_IO_PENDING)
                    {
                        lastError = err;
                        return false;
                    }
                    if (WaitForSingleObject(ev, (uint)timeoutMs) != WAIT_OBJECT_0)
                    {
                        CancelIoExOvl(h, ov);
                        uint aborted;
                        GetOverlappedResultOvl(h, ov, out aborted, true);
                        lastError = 0;
                        return false;
                    }
                    uint written;
                    if (!GetOverlappedResultOvl(h, ov, out written, false) || written < (uint)buf.Length)
                    {
                        lastError = Marshal.GetLastWin32Error();
                        return false;
                    }
                }
                return true;
            }
            finally
            {
                if (pin.IsAllocated) pin.Free();
                if (ev != IntPtr.Zero) CloseHandle(ev);
                if (ov != IntPtr.Zero) Marshal.FreeHGlobal(ov);
            }
        }

        public static void CancelAll(IntPtr h)
        {
            if (h != IntPtr.Zero && h.ToInt64() != -1)
                CancelIoExOvl(h, IntPtr.Zero);
        }

        public static bool WriteSync(IntPtr h, byte[] buf, int reportLength = Proto.ReportSize)
        {
            buf = Fit(buf, reportLength);
            int written;
            return WriteFileSync(h, buf, buf.Length, out written, IntPtr.Zero) && written == buf.Length;
        }

        /// <summary>
        /// 读线程：只要还有请求在路上，就把自己的缓冲钉住、把 OVERLAPPED 留在非托管内存里。
        /// 复用同一个实例，是为了把分配开销挪出“每报告一次”的热路径。
        /// </summary>
        public sealed class Reader : IDisposable
        {
            private readonly IntPtr _h;
            private IntPtr _ov;
            private IntPtr _event;
            private readonly int _eventOffset = IntPtr.Size == 8 ? 24 : 16;
            private GCHandle _pin;
            private byte[] _buffer;
            private bool _disposed;

            public Reader(IntPtr handle)
            {
                _h = handle;
                int size = Marshal.SizeOf(typeof(OVERLAPPED));
                _ov = Marshal.AllocHGlobal(size);
                for (int i = 0; i < size; i++) Marshal.WriteByte(_ov, i, 0);
                _event = CreateEvent(IntPtr.Zero, true, false, null);
                if (_event != IntPtr.Zero)
                    Marshal.WriteIntPtr(_ov, _eventOffset, _event);
            }

            /// <summary>读一包报告进 <paramref name="dst"/>：返回读到的字节数，超时返回 0，出错返回 -1。</summary>
            public int Read(byte[] dst, int timeoutMs)
            {
                if (_disposed || _event == IntPtr.Zero || _ov == IntPtr.Zero) return -1;
                if (_pin.IsAllocated) { _pin.Free(); _buffer = null; }
                ResetEventOvl(_event);
                _buffer = dst;
                _pin = GCHandle.Alloc(dst, GCHandleType.Pinned);
                IntPtr addr = _pin.AddrOfPinnedObject();

                if (!ReadFileOvl(_h, addr, dst.Length, IntPtr.Zero, _ov))
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err != ERROR_IO_PENDING) { Release(); return -1; }
                    if (WaitForSingleObject(_event, (uint)timeoutMs) != WAIT_OBJECT_0)
                    {
                        // 只取消这一个请求，并等到它真正结束：内核还拿着缓冲之前，这块内存不能解钉。
                        // 若取消竞态中请求恰好先完成，保留真实读到的字节而非静默丢包；若底层已断链则按 -1 返回。
                        CancelIoExOvl(_h, _ov);
                        uint aborted;
                        bool ok = GetOverlappedResultOvl(_h, _ov, out aborted, true);
                        int errAfter = ok ? 0 : Marshal.GetLastWin32Error();
                        Release();
                        if (ok && aborted > 0) return (int)aborted;
                        if (!ok && errAfter != 995 /* ERROR_OPERATION_ABORTED */) return -1;
                        return 0;
                    }
                }
                uint done;
                if (!GetOverlappedResultOvl(_h, _ov, out done, false)) { Release(); return -1; }
                Release();
                return (int)done;
            }

            private void Release()
            {
                if (_pin.IsAllocated) _pin.Free();
                _buffer = null;
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                Release();
                if (_event != IntPtr.Zero) { CloseHandle(_event); _event = IntPtr.Zero; }
                if (_ov != IntPtr.Zero) { Marshal.FreeHGlobal(_ov); _ov = IntPtr.Zero; }
            }
        }

        public static void Close(IntPtr h)
        {
            if (h != IntPtr.Zero && h.ToInt64() != -1) CloseHandle(h);
        }

        /// <summary>
        /// 流水线写：同时挂着若干笔重叠写，而不是一笔一笔等。单笔同步写大约要等一个 USB 中断间隔
        /// 才完成，吞吐被压在每秒 30 块上下；挂出一个窗口让主控器能连着排下去。
        /// </summary>
        public sealed class Pipeline : IDisposable
        {
            private sealed class Slot
            {
                public IntPtr Ov;
                public IntPtr Event;
                public byte[] Buffer;
                public GCHandle Pin;
                public bool Busy;
            }

            private readonly IntPtr _h;
            private readonly int _reportLength;
            private readonly Slot[] _slots;
            private readonly int _eventOffset = IntPtr.Size == 8 ? 24 : 16;
            private int _next;
            private bool _disposed;
            /// <summary>主控器拒掉、中止掉、或者根本没完成的写次数。</summary>
            public int Failures;
            /// <summary>最近一次失败背后的 Win32 错误码（0 = 超时后被取消）。</summary>
            public int LastError;


            public Pipeline(IntPtr handle, int window, int reportLength = Proto.ReportSize)
            {
                _h = handle;
                _reportLength = reportLength > 0 ? reportLength : Proto.ReportSize;
                _slots = new Slot[window];
                int size = Marshal.SizeOf(typeof(OVERLAPPED));
                try
                {
                    for (int i = 0; i < window; i++)
                    {
                        Slot s = new Slot();
                        s.Ov = Marshal.AllocHGlobal(size);
                        for (int b = 0; b < size; b++) Marshal.WriteByte(s.Ov, b, 0);
                        s.Event = CreateEvent(IntPtr.Zero, true, false, null);
                        if (s.Event == IntPtr.Zero) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                        Marshal.WriteIntPtr(s.Ov, _eventOffset, s.Event);
                        _slots[i] = s;
                    }
                }
                catch
                {
                    foreach (Slot s in _slots)
                    {
                        if (s == null) continue;
                        if (s.Event != IntPtr.Zero) CloseHandle(s.Event);
                        if (s.Ov != IntPtr.Zero) Marshal.FreeHGlobal(s.Ov);
                    }
                    throw;
                }
            }

            /// <summary>
            /// 回收一个还挂着在途写的槽位。
            ///
            /// 完成事件是手动复位的，所以一次写完之后再被复用的槽位仍然带着上一次的置位。
            /// 对着这个陈旧的置位等待，`GetOverlappedResult` 会在新写还挂着的时候就开始跑；
            /// 缓冲于是被释放，而主控器还在从里面读——这正是当初每帧丢一块、设备最后丢掉
            /// 整个文件的原因。`Push` 每次写之前都会清事件，而超时的写会在这里被取消并抽干，
            /// 之后才放开它的缓冲。
            /// </summary>
            private bool Reap(Slot s, int timeoutMs)
            {
                if (!s.Busy) return true;
                bool ok;
                if (WaitForSingleObject(s.Event, (uint)timeoutMs) == WAIT_OBJECT_0)
                {
                    uint done;
                    ok = GetOverlappedResultOvl(_h, s.Ov, out done, false);
                    if (!ok) { LastError = Marshal.GetLastWin32Error(); Failures++; }
                }
                else
                {
                    CancelIoExOvl(_h, s.Ov);
                    uint done;
                    GetOverlappedResultOvl(_h, s.Ov, out done, true);
                    LastError = 0;
                    Failures++;
                    ok = false;
                }
                s.Busy = false;
                Unpin(s);
                return ok;
            }

            private static void Unpin(Slot s)
            {
                if (s.Pin.IsAllocated) s.Pin.Free();
                s.Buffer = null;
            }

            public void Push(byte[] buffer)
            {
                if (_disposed || Failures > 0) return;
                buffer = Fit(buffer, _reportLength);
                Slot s = _slots[_next];
                _next = (_next + 1) % _slots.Length;
                if (s.Busy && !Reap(s, 3000)) return;

                if (s.Event == IntPtr.Zero || s.Ov == IntPtr.Zero) { Failures++; return; }
                ResetEventOvl(s.Event);
                // 内核会一直拿着这个指针直到写完成，所以数组要钉住（不只是引用）那么久。
                s.Buffer = buffer;
                s.Pin = GCHandle.Alloc(buffer, GCHandleType.Pinned);
                IntPtr addr = s.Pin.AddrOfPinnedObject();
                if (!WriteFileOvlAddr(_h, addr, buffer.Length, IntPtr.Zero, s.Ov))
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err == ERROR_IO_PENDING) { s.Busy = true; return; }
                    LastError = err;
                    Failures++;
                    Unpin(s);
                    return;
                }
                Unpin(s);
            }

            /// <summary>
            /// 在总超时预算内回收全部在途槽位；一旦超时或已有写失败，先整句柄 CancelAll 再快速抽干，
            /// 避免 32 槽位 × 10 秒串行叠加挂死数分钟。
            /// </summary>
            public bool Flush(int totalTimeoutMs)
            {
                bool ok = Failures == 0;
                bool cancelledAll = false;
                if (!ok)
                {
                    CancelAll(_h);
                    cancelledAll = true;
                }
                System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
                foreach (Slot s in _slots)
                {
                    if (!s.Busy) continue;
                    int remain = cancelledAll ? 200 : Math.Max(0, totalTimeoutMs - (int)sw.ElapsedMilliseconds);
                    if (remain == 0 && !cancelledAll)
                    {
                        CancelAll(_h);
                        cancelledAll = true;
                        remain = 200;
                    }
                    if (!Reap(s, remain))
                    {
                        ok = false;
                        if (!cancelledAll)
                        {
                            CancelAll(_h);
                            cancelledAll = true;
                        }
                    }
                }
                return ok;
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                Flush(1500);
                foreach (Slot s in _slots)
                {
                    if (s.Event != IntPtr.Zero) { CloseHandle(s.Event); s.Event = IntPtr.Zero; }
                    if (s.Ov != IntPtr.Zero) { Marshal.FreeHGlobal(s.Ov); s.Ov = IntPtr.Zero; }
                }
            }
        }
    }
}

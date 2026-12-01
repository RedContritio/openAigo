// SingleInstance —— 一个会话里只跑一个面板客户端。
//
// 第二次启动不能开出第二个窗口：两个进程会抢同一个 HID 接口，各带一套序号计数器。所以第二次
// 启动只戳一下正在跑的那个，然后自己退出。

using System;
using System.Threading;

namespace OpenAigo.App
{
    /// <summary>具名互斥体的所有权，加上后一次启动能发的两个信号。</summary>
    public sealed class SingleInstance : IDisposable
    {
        private const string MutexName = @"Local\OpenAigo.Instance";
        private const string ActivateName = @"Local\OpenAigo.Activate";
        private const string QuitName = @"Local\OpenAigo.Quit";

        private readonly Mutex _mutex;
        private readonly EventWaitHandle _activate;
        private readonly EventWaitHandle _quit;
        private Thread _waiter;
        private volatile bool _watching;
        private int _disposed;

        private SingleInstance(Mutex mutex, EventWaitHandle activate, EventWaitHandle quit)
        {
            _mutex = mutex;
            _activate = activate;
            _quit = quit;
        }

        /// <summary>在工作线程上触发：后一次启动要求把窗口显示出来。</summary>
        public event Action ActivateRequested;

        /// <summary>在工作线程上触发：有人要求客户端退出。</summary>
        public event Action QuitRequested;

        /// <summary>拿到所有权；拿不到就把请求转给正在跑的实例并返回 null。带 <paramref name="requestQuit"/> 时绝不启动新实例。</summary>
        public static SingleInstance Acquire(bool requestQuit)
        {
            return AcquireNamed(MutexName, ActivateName, QuitName, requestQuit);
        }

        /// <summary>
        /// 通知正在运行的正式实例优雅退出，并等待单实例互斥体释放（供安装/覆盖更新/卸载前解锁 exe）。
        /// </summary>
        public static bool SignalQuitAndWait(int timeoutMs = 5000)
        {
            Send(QuitName);
            System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                Mutex probe;
                if (TryOwn(MutexName, out probe))
                {
                    try { probe.ReleaseMutex(); } catch (Exception) { }
                    try { probe.Dispose(); } catch (Exception) { }
                    return true;
                }
                Thread.Sleep(120);
            }
            return false;
        }

        /// <summary>可指定具名内核对象前缀的获取入口，供自动化测试隔离运行，不干扰正在运行的正式实例。</summary>
        public static SingleInstance AcquireNamed(string mutexName, string activateName, string quitName, bool requestQuit)
        {
            if (requestQuit)
            {
                Send(quitName);
                return null;
            }

            Mutex mutex;
            if (!TryOwn(mutexName, out mutex))
            {
                Send(activateName);
                return null;
            }

            EventWaitHandle act = null;
            EventWaitHandle quit = null;
            try
            {
                act = new EventWaitHandle(false, EventResetMode.AutoReset, activateName);
                quit = new EventWaitHandle(false, EventResetMode.AutoReset, quitName);
                SingleInstance instance = new SingleInstance(mutex, act, quit);
                instance.StartWatching();
                return instance;
            }
            catch (Exception)
            {
                if (act != null) { try { act.Dispose(); } catch (Exception) { } }
                if (quit != null) { try { quit.Dispose(); } catch (Exception) { } }
                try { mutex.ReleaseMutex(); } catch (Exception) { }
                try { mutex.Dispose(); } catch (Exception) { }
                return null;
            }
        }

        private static bool TryOwn(string mutexName, out Mutex mutex)
        {
            mutex = null;
            try
            {
                mutex = new Mutex(true, mutexName, out bool created);
                if (created) return true;
                // 互斥体在、但属主可能已经死了：一次短等一下就能判出来。
                try
                {
                    if (mutex.WaitOne(TimeSpan.Zero)) return true;
                }
                catch (AbandonedMutexException)
                {
                    return true;
                }
                mutex.Dispose();
                mutex = null;
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                // 已有高权限或不同用户会话的实例占用了同名互斥体。
                if (mutex != null) { try { mutex.Dispose(); } catch (Exception) { } mutex = null; }
                return false;
            }
        }

        private static void Send(string name)
        {
            try
            {
                using (EventWaitHandle signal = EventWaitHandle.OpenExisting(name))
                    signal.Set();
            }
            catch (WaitHandleCannotBeOpenedException)
            {
                // 正在跑的那个实例已经在退出，没什么可戳的。
            }
            catch (UnauthorizedAccessException)
            {
                // 跨权限边界无权打开事件对象，安全退出避免崩溃。
            }
        }

        private void StartWatching()
        {
            _watching = true;
            _waiter = new Thread(delegate ()
            {
                WaitHandle[] handles = new WaitHandle[] { _activate, _quit };
                while (_watching)
                {
                    int index;
                    try
                    {
                        index = WaitHandle.WaitAny(handles);
                    }
                    catch (ObjectDisposedException)
                    {
                        return;
                    }
                    catch (Exception)
                    {
                        return;
                    }
                    if (!_watching) return;
                    if (index == 0) Raise(ActivateRequested);
                    else { Raise(QuitRequested); return; }
                }
            });
            _waiter.IsBackground = true;
            _waiter.Name = "aigo-single-instance";
            _waiter.Start();
        }

        private static void Raise(Action handler)
        {
            if (handler != null)
            {
                try { handler(); }
                catch (Exception) { }
            }
        }

        /// <summary>停止监听并释放名字（幂等，重复调用安全）。</summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            _watching = false;
            if (_quit != null) { try { _quit.Set(); } catch (Exception) { } }
            bool joined = true;
            if (_waiter != null && _waiter.IsAlive && Thread.CurrentThread != _waiter)
            {
                try { joined = _waiter.Join(1500); } catch (Exception) { joined = false; }
            }
            if (joined)
            {
                if (_activate != null) { try { _activate.Dispose(); } catch (Exception) { } }
                if (_quit != null) { try { _quit.Dispose(); } catch (Exception) { } }
            }
            if (_mutex != null)
            {
                try { _mutex.ReleaseMutex(); }
                catch (ApplicationException) { }
                catch (ObjectDisposedException) { }
                try { _mutex.Dispose(); } catch (Exception) { }
            }
        }
    }
}

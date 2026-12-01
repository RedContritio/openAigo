// Device —— 编辑器唯一的那个设备会话。
//
// 一个进程、一个属主：编辑器自己托管 OpenAigo.Transport.Streamer 这个推流会话，所以推主题
// 和控制命令（亮度、旋转、超时……）共用一条 HID 链路和一个序号计数器。官方客户端也是这么搭的
// ——设备握在主进程里，窗口只是提要求。
//
// 所有碰面板的事情都必须从这里走；为了一条控制命令另起一个 AigoLive，等于让两个组件在同一个
// 接口上各持一套独立的序号。

using System;
using OpenAigo.Hardware;
using OpenAigo.Render;
using OpenAigo.Transport;

using OpenAigo.Core;
namespace OpenAigo.App
{
    public static class Device
    {
        private static readonly object Gate = new();
        private static volatile Streamer _session;
        private static string _storePath;
        private static bool _locked;
        private static bool _lockPause;
        private static bool _systemSuspend;

        public static Streamer Session => _session;

        public static Streamer Ensure(string storePath, int fps, Metrics sharedMetrics = null)
        {
            lock (Gate)
            {
                if (_session != null && _storePath == storePath) return _session;
                _session?.Dispose();
                _storePath = storePath;
                _session = new Streamer(storePath, fps, sharedMetrics)
                {
                    TempUnit = Settings.TempUnit,
                    Mode = Settings.StreamMode,
                    OnLog = msg => Log.Info("stream", msg)
                };
                if (_systemSuspend) _ = _session.SetPausedAsync(PauseReason.SystemSuspend, true);
                if (_lockPause) _ = _session.SetPausedAsync(PauseReason.Lock, true);
                return _session;
            }
        }

        public static void SetLocked(bool locked)
        {
            lock (Gate)
            {
                _locked = locked;
                UpdateLockPolicy();
            }
        }

        public static void UpdateLockPolicy()
        {
            lock (Gate)
            {
                bool pause = _locked && Settings.LockWindowTurnOffScreen;
                if (_lockPause == pause) return;
                _lockPause = pause;
                _ = _session?.SetPausedAsync(PauseReason.Lock, pause);
            }
        }

        public static void SetSystemSuspended(bool suspended)
        {
            lock (Gate)
            {
                if (_systemSuspend == suspended) return;
                _systemSuspend = suspended;
                _ = _session?.SetPausedAsync(PauseReason.SystemSuspend, suspended);
            }
        }

        public static void Shutdown()
        {
            lock (Gate)
            {
                _session?.Dispose();
                _session = null;
            }
        }
    }
}

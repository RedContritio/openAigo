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
        private static Streamer _session;
        private static string _storePath;

        /// <summary>活着的会话；第一次使用之前是 null。</summary>
        public static Streamer Session { get { return _session; } }

        /// <summary>
        /// 第一次用时创建会话，并把它指向 <paramref name="storePath"/>。
        /// 传入编辑器的共享 <paramref name="sharedMetrics"/> 可避免同一进程里跑两份传感器线程。
        /// </summary>
        public static Streamer Ensure(string storePath, int fps, Metrics sharedMetrics = null)
        {
            if (_session != null && _storePath == storePath)
            {
                _session.TempUnit = Settings.TempUnit;
                return _session;
            }
            if (_session != null) { _session.Dispose(); _session = null; }
            _storePath = storePath;
            _session = new Streamer(storePath, fps, sharedMetrics);
            _session.TempUnit = Settings.TempUnit;
            _session.OnLog = delegate(string msg) { Log.Info("stream", msg); };
            return _session;
        }

        /// <summary>停掉循环并释放设备句柄。</summary>
        public static void Shutdown()
        {
            if (_session == null) return;
            try { _session.Dispose(); } catch (Exception) { }
            _session = null;
        }
    }
}

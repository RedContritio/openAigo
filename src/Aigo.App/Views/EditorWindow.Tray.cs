using System;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Threading;
using Aigo.Hardware;

namespace Aigo.App
{
    public sealed partial class Editor
    {
        private bool _allowClose;
        private volatile bool _uiVisible = true;
        private int _trayTrimGen;

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll")]
        private static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr minimumWorkingSetSize, IntPtr maximumWorkingSetSize);

        /// <summary>同步 UI 可见态到后台线程与传感器降频开关。</summary>
        private void SyncUiVisibilityState()
        {
            bool visible = IsUiVisible;
            _uiVisible = visible;
            if (visible) Interlocked.Increment(ref _trayTrimGen);
            LhmSensors.BackgroundMode = !visible;
        }

        private void OnWindowVisibilityChanged()
        {
            SyncUiVisibilityState();
            SyncBackdropVideoPlayback();
            if (!IsVisible) TrimMemoryForTray();
        }

        /// <summary>收进托盘时释放高分辨率 UI 预览/缩略图缓冲并触发紧凑 GC + 工作集裁剪（带代数防重叠竞态）。</summary>
        private void TrimMemoryForTray()
        {
            ReleasePreviewBuffer();
            if (_homeCtrl != null) _homeCtrl.ClearCache();
            int gen = Interlocked.Increment(ref _trayTrimGen);
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    Thread.Sleep(250);
                    if (_uiVisible || Volatile.Read(ref _trayTrimGen) != gen) return;
                    GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                    GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, false);
                    GC.WaitForPendingFinalizers();
                    if (_uiVisible || Volatile.Read(ref _trayTrimGen) != gen) return;
                    GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, false);
                    if (!_uiVisible && Volatile.Read(ref _trayTrimGen) == gen)
                        SetProcessWorkingSetSize(GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1));
                }
                catch (Exception) { }
            });
        }

        /// <summary>只有进程真的要退出时才是 true，否则关窗按设置决定是否收起。</summary>
        public bool AllowClose
        {
            get { return _allowClose; }
            set { _allowClose = value; }
        }

        /// <summary>真实的设备推流会话是否在运行（而非仅本地预览定时器）。</summary>
        public bool PushEnabled
        {
            get
            {
                Aigo.Transport.Streamer session = Device.Session;
                return session != null && !session.Paused;
            }
        }

        /// <summary>托盘悬停提示：反映真实设备连接与推流状态。</summary>
        public string PushTooltip
        {
            get
            {
                Aigo.Transport.Streamer session = Device.Session;
                if (session == null || session.Paused) return "AIGO — " + Lang.T("已暂停");
                return session.Connected ? "AIGO — " + Lang.T("正在推流") : "AIGO — " + Lang.T("等待设备连接");
            }
        }

        public void TogglePush()
        {
            Aigo.Transport.Streamer session = Device.Session;
            if (session == null)
            {
                ApplyActiveTheme();
                return;
            }
            if (session.Paused) session.Resume();
            else session.Pause();
        }

        public void ShowFromTray()
        {
            if (!IsVisible) Show();
            if (WindowState == System.Windows.WindowState.Minimized)
                WindowState = System.Windows.WindowState.Normal;
            Activate();
            SyncUiVisibilityState();
            SyncBackdropVideoPlayback();
            if (_overview != null && _page == "overview") _overview.Refresh();
            else if (_page == "theme") Render();
            else if (_page == "home") OpenThemeWindow();
        }
    }
}

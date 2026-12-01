using System;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Threading;
using OpenAigo.Hardware;
using OpenAigo.Transport;

namespace OpenAigo.App
{
    public sealed partial class Editor
    {
        private bool _allowClose;
        private volatile bool _uiVisible = true;
        private int _trayTrimGen;
        private bool _emptyThemePrompted;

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
                OpenAigo.Transport.Streamer session = Device.Session;
                return session != null && !session.Paused;
            }
        }

        /// <summary>托盘悬停提示：反映真实设备连接与推流状态。</summary>
        public string PushTooltip
        {
            get
            {
                OpenAigo.Transport.Streamer session = Device.Session;
                if (session == null || session.Paused) return "openAigo — " + Lang.T("已暂停");
                return session.Connected ? "openAigo — " + Lang.T("正在推流") : "openAigo — " + Lang.T("等待设备连接");
            }
        }

        public void TogglePush()
        {
            OpenAigo.Transport.Streamer session = Device.Session;
            if (session == null)
            {
                ApplyActiveTheme();
                return;
            }
            _ = session.SetPausedAsync(PauseReason.Manual, !session.ManuallyPaused);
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
            ScheduleEmptyLibraryPromptIfNeeded();
        }

        private void ScheduleEmptyLibraryPromptIfNeeded()
        {
            if (_emptyThemePrompted || _store == null || _visibleThemeIndices.Count > 0) return;
            _emptyThemePrompted = true;
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(delegate
            {
                if (!IsVisible || _store == null || _visibleThemeIndices.Count > 0) return;
                OfficialStorePreview preview = OfficialMigrator.InspectOfficialStore(_screenW, _screenH);
                if (preview == null || preview.TotalCount <= 0) return;
                if (!InstallDialog.ShowOfficialImportPrompt(this, preview)) return;
                ImportOfficialToCurrentStore(delegate(MigrationResult res)
                {
                    if (res == null) return;
                    if (!res.Success)
                    {
                        Ui.Message(this, Lang.T("theme.tips"),
                            res.Error ?? Lang.T("install.errOfficialInvalid"));
                        return;
                    }
                    ShowToast(FormatOfficialImportMessage(res));
                });
            }));
        }

        internal static string FormatOfficialImportMessage(MigrationResult res)
        {
            if (res == null || res.ImportedThemes <= 0)
                return Lang.T("install.importOfficialUpToDate");
            if (res.SkippedThemes > 0)
                return string.Format(Lang.T("install.importOfficialAddedSkipped"),
                    res.ImportedThemes, res.SkippedThemes);
            return string.Format(Lang.T("install.importOfficialAdded"), res.ImportedThemes);
        }
    }
}

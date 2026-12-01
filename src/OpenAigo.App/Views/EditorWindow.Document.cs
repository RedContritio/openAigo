using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Path = System.IO.Path;
using System.Windows.Threading;
using OpenAigo.Hardware;
using OpenAigo.Render;
using OpenAigo.Transport;

using OpenAigo.Core;

namespace OpenAigo.App
{
    /// <summary>文档会话、定时器、主题列表与选择。</summary>
    public sealed partial class Editor
    {
        /// <summary>
        /// 从官方 AIGO 目录只读导入主题到当前编辑器正在使用的 _storePath（兼容 --store 自定义路径）。
        /// 导入前先落盘当前未保存编辑，完成后重载并重新绑定当前选中主题，防止旧对象图游离丢改动。
        /// </summary>
        public void ImportOfficialToCurrentStore(Action<MigrationResult> onCompleted = null)
        {
            if (_dirty && !Save(true))
            {
                if (onCompleted != null) onCompleted(null);
                return;
            }
            string activeStorePath = _storePath;
            string dataRoot = MediaLib.AppDataRoot();
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                MigrationResult res = OfficialMigrator.ImportFromOfficial(
                    officialDir: null,
                    targetDataRoot: dataRoot,
                    targetStorePath: activeStorePath);
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (res.Success) ReloadThemesFromDisk();
                    if (onCompleted != null) onCompleted(res);
                }));
            });
        }

        /// <summary>外部写入 _storePath 后重新加载主题列表，并按原 ID 重新绑定当前选中主题与保留未保存编辑。</summary>
        public void ReloadThemesFromDisk()
        {
            string previousThemeId = _theme != null ? J.Str(_theme, "id") : "";
            int previousSel = _sel;
            bool wasDirty = _theme != null && _dirty;
            string dirtyJson = wasDirty ? JsonOut.Write(_theme) : null;
            string prevBaseline = wasDirty ? _doc.Baseline : null;
            List<string> prevUndo = wasDirty ? new List<string>(_doc.Undo) : null;
            List<string> prevRedo = wasDirty ? new List<string>(_doc.Redo) : null;

            StoreFile.Snapshot snap = StoreFile.Read(_storePath);
            if (snap.Error != null) return;
            _storeSnapshot = snap;
            _store = snap.Data ?? new Dictionary<string, object>();
            object list;
            if (!_store.TryGetValue("customizationTheme", out list) || !(list is List<object>))
            {
                _store["customizationTheme"] = new List<object>();
            }
            _themes = (List<object>)_store["customizationTheme"];
            ThemeLibrary.ReadDeviceState(_store, out _deviceThemeId, out _roundScreen);
            ThemeLibrary.ResolveScreenSize(_store, _deviceThemeId, out _screenW, out _screenH);
            RefreshThemeList();

            int targetIdx = -1;
            if (!string.IsNullOrEmpty(previousThemeId))
                targetIdx = FindThemeIndexById(previousThemeId);
            if (targetIdx < 0 && _visibleThemeIndices.Count > 0)
                targetIdx = _visibleThemeIndices[0];

            // 先解绑旧对象图，防止 SelectTheme 误触发 DiscardEdits 污染新 store。
            _currentIndex = -1;
            _theme = null;
            _widgets = null;

            if (targetIdx >= 0)
            {
                bool reapplyingDirty = wasDirty
                    && !string.IsNullOrEmpty(dirtyJson)
                    && !string.IsNullOrEmpty(previousThemeId)
                    && J.Str(J.Obj(_themes[targetIdx]), "id") == previousThemeId;
                if (reapplyingDirty)
                {
                    Dictionary<string, object> restored = Json.Parse(dirtyJson) as Dictionary<string, object>;
                    if (restored != null) _themes[targetIdx] = restored;
                }

                SelectTheme(targetIdx);

                if (reapplyingDirty)
                {
                    _doc.Baseline = prevBaseline;
                    _doc.Undo.Clear();
                    if (prevUndo != null) _doc.Undo.AddRange(prevUndo);
                    _doc.Redo.Clear();
                    if (prevRedo != null) _doc.Redo.AddRange(prevRedo);
                    UpdateHistoryButtons();
                }

                if (previousSel >= 0 && _widgets != null && previousSel < _widgets.Count)
                {
                    _sel = previousSel;
                    BuildInspector();
                    Render();
                }
                SyncThemeListSelection();
            }
            else
            {
                ClearSelectionUi();
            }
            RefreshHome();
        }

        public void Load(bool connectDevice = true)
        {
            _storeSnapshot = StoreFile.Read(_storePath);
            if (_storeSnapshot.Error != null)
            {
                // 宁可让 store 保持"没有"，也不拿一份空的顶上：把它写回去等于用空白替换掉
                // 用户那个（也许还能救回来的）文件。
                Ui.Message(null, Lang.T("theme.tips"), Lang.T("读不到 store.json：\n") + _storeSnapshot.Error);
                _store = null;
                return;
            }
            _store = _storeSnapshot.Data ?? new Dictionary<string, object>();

            object list;
            if (!_store.TryGetValue("customizationTheme", out list) || !(list is List<object>))
            {
                List<object> fresh = new List<object>();
                _store["customizationTheme"] = fresh;
            }
            _themes = (List<object>)_store["customizationTheme"];

            ThemeLibrary.ReadDeviceState(_store, out _deviceThemeId, out _roundScreen);
            ThemeLibrary.ResolveScreenSize(_store, _deviceThemeId, out _screenW, out _screenH);

            RefreshThemeList();
            int initialStoreIndex = -1;
            if (_initialPick != null)
            {
                for (int i = 0; i < _themes.Count; i++)
                {
                    Dictionary<string, object> t = _themes[i] as Dictionary<string, object>;
                    if (t == null) continue;
                    if (J.Str(t, "id") == _initialPick || J.Str(t, "name") == _initialPick)
                    {
                        initialStoreIndex = i;
                        break;
                    }
                }
            }
            if (initialStoreIndex < 0 && _deviceThemeId.Length > 0)
            {
                for (int i = 0; i < _visibleThemeIndices.Count; i++)
                {
                    Dictionary<string, object> t = J.Obj(_themes[_visibleThemeIndices[i]]);
                    if (t != null && J.Str(t, "id") == _deviceThemeId)
                    {
                        initialStoreIndex = _visibleThemeIndices[i];
                        break;
                    }
                }
            }
            if (initialStoreIndex < 0 && _visibleThemeIndices.Count > 0)
                initialStoreIndex = _visibleThemeIndices[0];
            if (initialStoreIndex >= 0)
            {
                SelectTheme(initialStoreIndex);
                SyncThemeListSelection();
            }

            try
            {
                _sensors = new Sensors(_metrics);
                _sensors.Sampled += delegate
                {
                    // 窗口藏进托盘/最小化时直接在采集线程短路，避免每秒白白派发 Dispatcher 闭包。
                    if (!_uiVisible) return;
                    try
                    {
                        Dispatcher.BeginInvoke(new Action(delegate
                        {
                            if (IsUiVisible && _overview != null && _page == "overview") _overview.Refresh();
                        }));
                    }
                    catch (Exception) { }
                };
                _sensors.Start();
            }
            catch (Exception)
            {
                _sensors = null;
            }

            // 后台提前预加载「硬件信息」页数据（对齐官方 initDetails），切页即瞬开。
            SysInfo.PreloadDetails();

            _timer = new DispatcherTimer();
            _timer.Interval = TimeSpan.FromSeconds(1);
            _timer.Tick += delegate { Tick(); };
            SyncTimer();

            // 监听锁屏/解锁与系统睡眠/唤醒事件（锁屏休眠开启时同步暂停/恢复推流；系统唤醒时通知设备恢复叠加态）。
            try { Microsoft.Win32.SystemEvents.SessionSwitch += OnSessionSwitch; }
            catch (Exception) { }
            try { Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged; }
            catch (Exception) { }

            // 与官方一致：正常启动默认进「状态概览」页并高亮左侧菜单；指定 --theme 时直接进「主题编辑」。
            ShowPage(_initialPick != null ? "theme" : "overview");
            SyncUiVisibilityState();

            // 官方客户端一连接就套用设备当前的主题，所以窗口开着的时候面板不会停在别人的内容上。
            if (connectDevice) AdoptDeviceTheme();

            this.Closing += delegate(object sender, System.ComponentModel.CancelEventArgs e)
            {
                if (_allowClose) return;
                if (e.Cancel) return;
                if (string.Equals(Settings.CloseAction, "MinimizeWithTray", StringComparison.OrdinalIgnoreCase))
                {
                    // 常驻托盘：关窗只是收起，推流不停。退出走托盘菜单或 --exit。
                    e.Cancel = true;
                    if (_themeWindow != null) _themeWindow.Window.Hide();
                    Hide();
                    return;
                }
                if (Application.Current != null) Application.Current.Shutdown();
            };
            this.Closed += delegate { PrepareExit(); };
        }

        private bool _exitPrepared;
        private readonly object _powerStateLock = new object();
        private bool _pausedByLock;
        private bool _pausedByPower;

        /// <summary>进程退出或系统关机时的幂等清理（即使 --tray 启动从未 Show 过主窗口也能安全释放资源）。</summary>
        public void PrepareExit()
        {
            if (_exitPrepared) return;
            _exitPrepared = true;
            try { Microsoft.Win32.SystemEvents.SessionSwitch -= OnSessionSwitch; }
            catch (Exception) { }
            try { Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged; }
            catch (Exception) { }
            if (_themeWindow != null)
            {
                _themeWindow.AllowClose = true;
                try { _themeWindow.Window.Close(); } catch (Exception) { }
                _themeWindow = null;
            }
            if (_hwndSource != null) { _hwndSource.RemoveHook(WndProc); _hwndSource = null; }
            if (_usbDebounceTimer != null) _usbDebounceTimer.Stop();
            StopBackdropVideo(true);
            if (_toastTimer != null) _toastTimer.Stop();
            if (_timer != null) _timer.Stop();
            if (_sensors != null) { _sensors.Dispose(); _sensors = null; }
            Fans.Shutdown();
            LhmSensors.Shutdown();
            Device.Shutdown();
        }

        private void OnSessionSwitch(object sender, Microsoft.Win32.SessionSwitchEventArgs e)
        {
            if (!Settings.LockWindowTurnOffScreen) return;
            bool isLock = e.Reason == Microsoft.Win32.SessionSwitchReason.SessionLock;
            bool isUnlock = e.Reason == Microsoft.Win32.SessionSwitchReason.SessionUnlock;
            if (!isLock && !isUnlock) return;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                // 串行化锁屏/解锁顺序，避免快速锁屏解锁导致 suspend 晚于 resume 覆盖黑屏；
                // 锁屏时同步暂停推流，防止后台 OSD 帧持续唤醒已休眠面板。
                lock (_powerStateLock)
                {
                    Streamer session = Device.Session;
                    bool ok;
                    string err;
                    if (isLock)
                    {
                        if (session != null && !session.Paused)
                        {
                            session.Pause();
                            _pausedByLock = true;
                        }
                        Ctl.Send(new string[] { "power=suspend" }, out ok, out err);
                    }
                    else
                    {
                        Ctl.Send(new string[] { "power=resume" }, out ok, out err);
                        if (_pausedByLock)
                        {
                            _pausedByLock = false;
                            if (session != null && !_pausedByPower) session.Resume();
                        }
                    }
                }
            });
        }

        private void OnPowerModeChanged(object sender, Microsoft.Win32.PowerModeChangedEventArgs e)
        {
            bool isSuspend = e.Mode == Microsoft.Win32.PowerModes.Suspend;
            bool isResume = e.Mode == Microsoft.Win32.PowerModes.Resume;
            if (!isSuspend && !isResume) return;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                lock (_powerStateLock)
                {
                    Streamer session = Device.Session;
                    if (isSuspend)
                    {
                        if (session != null && !session.Paused)
                        {
                            session.Pause();
                            _pausedByPower = true;
                        }
                    }
                    else
                    {
                        if (session != null)
                        {
                            session.NotifyPowerResume();
                            if (_pausedByPower)
                            {
                                _pausedByPower = false;
                                if (!_pausedByLock) session.Resume();
                            }
                        }
                    }
                }
            });
        }

        private void ShowToast(string message, int seconds = 3)
        {
            if (StatusText == null) return;
            StatusText.Text = message ?? "";
            if (_toastTimer == null)
            {
                _toastTimer = new DispatcherTimer();
                _toastTimer.Tick += delegate
                {
                    _toastTimer.Stop();
                    if (StatusText != null) StatusText.Text = "";
                };
            }
            _toastTimer.Stop();
            if (!string.IsNullOrEmpty(message) && seconds > 0)
            {
                _toastTimer.Interval = TimeSpan.FromSeconds(seconds);
                _toastTimer.Start();
            }
        }

        private void ApplyTempUnit(string unit)
        {
            _metrics.TempUnit = unit;
            Streamer session = Device.Session;
            if (session != null) session.TempUnit = unit;
            if (_overview != null && _page == "overview") _overview.Refresh();
            Render();
        }

        private void SyncTimer()
        {
            if (_timer == null) return;
            if (LiveToggle.IsChecked == true) _timer.Start();
            else _timer.Stop();
        }

        private bool IsUiVisible { get { return IsVisible && WindowState != WindowState.Minimized; } }

        private void Tick()
        {
            _metrics.Now = DateTime.Now;
            // 推流循环在跑时会按 1 Hz 给共享 Metrics 采样图表；只有未推流/暂停时才由界面定时器补采。
            if (Device.Session == null || Device.Session.Paused) PushChartSamples();
            bool sessionConn = Device.Session != null && Device.Session.Connected;
            if (sessionConn != _lastSessionConnected)
            {
                _lastSessionConnected = sessionConn;
                ProbeUsbPresenceAsync();
            }
            // 窗口收进托盘或最小化时跳过 UI 预览渲染，避免后台每秒做无意义的 WPF 重绘与大位图拷贝；设备推流与心跳完全独立不受影响。
            if (!IsUiVisible) return;
            if (_overview != null && _page == "overview") _overview.Refresh();
            if (_page == "theme") Render();
        }

        /// <summary>
        /// 每拍给每个图表数据源喂一个采样点。同一数据源上挂两张图时，以前会追加两次，画出来的
        /// 窗口就取决于有多少个控件引用了它；现在按数据源记最宽的那个窗口，每拍只采一次。
        /// </summary>
        private void PushChartSamples()
        {
            if (_widgets == null) return;
            Dictionary<string, int> caps = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (object o in _widgets)
            {
                Dictionary<string, object> w = o as Dictionary<string, object>;
                if (w == null || J.Str(w, "type") != "chart") continue;
                Dictionary<string, object> p = FirstProp(w);
                if (p == null) continue;
                string source = J.Str(p, "source");
                if (source.Length == 0) continue;
                int cap = 21;
                if (p.ContainsKey("maxTickCount")) cap = Math.Max(1, (int)J.Num(p, "maxTickCount")) + 1;
                int known;
                if (!caps.TryGetValue(source, out known) || cap > known) caps[source] = cap;
            }
            _metrics.SampleCharts(caps);
        }

        private void RefreshThemeList()
        {
            _suppress = true;
            ThemeList.Items.Clear();
            _visibleThemeIndices.Clear();
            List<int> indices = ThemeLibrary.VisibleIndices(_themes, _screenW, _screenH);
            string currentId = _theme == null ? "" : J.Str(_theme, "id");
            foreach (int storeIndex in indices)
            {
                Dictionary<string, object> t = _themes[storeIndex] as Dictionary<string, object>;
                if (t == null) continue;
                _visibleThemeIndices.Add(storeIndex);
                string name = ThemeLibrary.DisplayName(t, Lang.T("theme.customTheme"));
                string size = J.Num(t, "width").ToString("0") + " × " + J.Num(t, "height").ToString("0");
                if (IsActiveTheme(t)) size = Lang.T("theme.currentTheme") + " · " + size;
                else if (IsRecent(t)) size = Lang.T("theme.recentUseTheme") + " · " + size;
                bool canDelete = J.Str(t, "id") != currentId && !ThemeLibrary.IsPreset(t) && !IsActiveTheme(t);
                int capturedIndex = storeIndex;
                ThemeList.Items.Add(new ThemeRow
                {
                    StoreIndex = storeIndex,
                    Name = name,
                    Size = size,
                    DeleteVisibility = canDelete ? Visibility.Visible : Visibility.Collapsed,
                    Delete = new RelayCommand(delegate { DeleteThemeAt(capturedIndex); }, null)
                });
            }
            _suppress = false;
        }

        private int VisibleIndexOf(int storeIndex)
        {
            for (int i = 0; i < _visibleThemeIndices.Count; i++)
                if (_visibleThemeIndices[i] == storeIndex) return i;
            return -1;
        }

        private void SyncThemeListSelection()
        {
            _suppress = true;
            ThemeList.SelectedIndex = VisibleIndexOf(_currentIndex);
            _suppress = false;
        }

        private void SelectVisibleTheme(int visibleIndex)
        {
            if (_suppress) return;
            if (ThemePopup != null) ThemePopup.IsOpen = false;
            if (visibleIndex < 0 || visibleIndex >= _visibleThemeIndices.Count) return;
            SelectTheme(_visibleThemeIndices[visibleIndex]);
            RefreshThemeList();
            SyncThemeListSelection();
        }

        /// <summary>这个主题在客户端的 recentUsedTheme 列表里时为真。</summary>
        private bool IsRecent(Dictionary<string, object> theme)
        {
            return ThemeLibrary.IsRecent(_store, theme);
        }

        /// <summary>设备此刻正在显示的就是这个主题时为真。</summary>
        private bool IsActiveTheme(Dictionary<string, object> theme)
        {
            if (theme == null || _deviceThemeId.Length == 0) return false;
            return J.Str(theme, "id") == _deviceThemeId;
        }

        private void SelectTheme(int index)
        {
            if (_suppress || index < 0 || index >= _themes.Count) return;
            if (_theme != null && _dirty && !ConfirmDiscard())
            {
                // 用户选择继续编辑，store 里什么都不能动。
                RevertSelection();
                return;
            }
            if (_theme != null && _dirty) DiscardEdits();

            // 文档只有一个属主：接住那一行、它的控件列表和一份新基线。
            _doc.OpenTheme(index);
            if (_theme == null) return;
            UpdateHistoryButtons();

            double w = Math.Max(1, J.Num(_theme, "width", _screenW));
            double h = Math.Max(1, J.Num(_theme, "height", _screenH));
            Stage.Width = w;
            Stage.Height = h;
            if (PreviewBox != null)
            {
                double pw, ph;
                ThemeLibrary.PreviewBoxSize(w, h, out pw, out ph);
                // PreviewBox 四周各有 1px BorderThickness，外框加 2px 保证内区严格等于 pw × ph，零左右白边。
                PreviewBox.Width = pw + 2;
                PreviewBox.Height = ph + 2;
            }

            UpdateTitle();
            RefreshBackdrop();
            Render();
            BuildInspector();
        }

        private void UpdateTitle()
        {
            if (_theme == null)
            {
                ThemeTitle.Text = "";
                SetThemeSelectText("");
                return;
            }
            string name = ThemeLibrary.DisplayName(_theme, Lang.T("theme.customTheme"));
            ThemeTitle.Text = J.Str(_theme, "name");
            SetThemeSelectText(name);
        }

        private void SetThemeSelectText(string text)
        {
            TextBlock label = this.FindName("ThemeSelectText") as TextBlock;
            if (label != null) label.Text = text;
        }

        /// <summary>改完主题名称输入框后落库：同名不写，空名回退。</summary>
        private void CommitThemeName()
        {
            if (_theme == null) return;
            string typed = ThemeTitle.Text == null ? "" : ThemeTitle.Text.Trim();
            string current = J.Str(_theme, "name");
            if (typed.Length == 0 || typed == current)
            {
                UpdateTitle();
                return;
            }
            if (NameTaken(typed))
            {
                ShowToast(Lang.T("主题名已存在：") + typed);
                UpdateTitle();
                return;
            }
            Snapshot();
            _theme["name"] = typed;
            MarkDirty();
            UpdateTitle();
            RefreshThemeList();
            SyncThemeListSelection();
        }

        /// <summary>控件列表里的一行。</summary>
        public sealed class WidgetRow
        {
            public string Name { get; set; }
            public string Info { get; set; }
            public Brush Tint { get; set; }
        }

        private static Brush Tint(string kind)
        {
            switch (kind)
            {
                case "text": return new SolidColorBrush(Color.FromRgb(0x8b, 0x93, 0xa7));
                case "data": return new SolidColorBrush(Color.FromRgb(0x4c, 0x8d, 0xff));
                case "arc": return new SolidColorBrush(Color.FromRgb(0xff, 0x9f, 0x43));
                case "chart": return new SolidColorBrush(Color.FromRgb(0xb4, 0x40, 0xc4));
                case "bar": return new SolidColorBrush(Color.FromRgb(0x13, 0xce, 0x66));
                case "img": return new SolidColorBrush(Color.FromRgb(0x38, 0xbd, 0xf8));
                default: return new SolidColorBrush(Color.FromRgb(0x6f, 0x77, 0x89));
            }
        }

    }
}

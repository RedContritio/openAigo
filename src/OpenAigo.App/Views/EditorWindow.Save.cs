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
    /// <summary>撤销、保存与设备接管。</summary>
    public sealed partial class Editor
    {
        private void Undo()
        {
            if (_undo.Count == 0) return;
            if (!_doc.UndoStep()) return;
            SyncAfterRestore();
        }

        private void Redo()
        {
            if (_redo.Count == 0) return;
            if (!_doc.RedoStep()) return;
            SyncAfterRestore();
        }

        private void SyncAfterRestore()
        {
            List<int> keep = new List<int>();
            int count = _widgets == null ? 0 : _widgets.Count;
            foreach (int i in _picked) if (i >= 0 && i < count) keep.Add(i);
            PickSet(keep);
            RefreshBackdrop();
            UpdateTitle();
            RefreshThemeList();
            SyncThemeListSelection();
            Render();
            BuildInspector();
            RecomputeDirty();
            UpdateHistoryButtons();
        }

        private DispatcherTimer _saveFeedbackTimer;

        private void FlashSaveButtonSaved()
        {
            if (SaveButton == null) return;
            if (_saveFeedbackTimer == null)
            {
                _saveFeedbackTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
                _saveFeedbackTimer.Tick += delegate
                {
                    _saveFeedbackTimer.Stop();
                    if (SaveButton != null) SaveButton.Content = Lang.T("theme.saveTheme");
                };
            }
            _saveFeedbackTimer.Stop();
            SaveButton.Content = Lang.T("theme.saved");
            _saveFeedbackTimer.Start();
        }

        private void ResetSaveButtonLabel()
        {
            if (_saveFeedbackTimer != null) _saveFeedbackTimer.Stop();
            if (SaveButton != null) SaveButton.Content = Lang.T("theme.saveTheme");
        }

        private bool Save(bool showSavedFeedback = false, bool notifyActiveStreamer = true)
        {
            if (_store == null) return false;
            try
            {
                // 官方客户端的主题列表显示的是 osd.path/osd.pathData；改过的主题必须换一张新
                // 缩略图，否则它一直显示改之前那张。
                if (_theme != null)
                {
                    try { Previews.Refresh(_theme, _metrics); }
                    catch (Exception) { }
                }
                if (_storeSnapshot == null)
                {
                    Ui.Message(this, Lang.T("theme.tips"), Lang.T("读不到 store.json：\n") + Lang.T("未成功读取，已拒绝覆盖"));
                    return false;
                }
                bool force = false;
                string error;
                while (!StoreFile.Write(_storeSnapshot, _store, force, out error))
                {
                    if (error != null && error.IndexOf("已被其它程序修改", StringComparison.Ordinal) >= 0)
                    {
                        // 别的写者（另一个编辑器窗口或官方客户端）在这个窗口开着的时候写过文件；
                        // 要不要盖掉由用户决定。
                        if (!Ui.Confirm(this, Lang.T("theme.tips"),
                                Lang.T("store.json 已被其它程序修改，仍要覆盖吗？")))
                            return false;
                        force = true;
                        continue;
                    }
                    Log.Error("store", "save rejected: " + error, null);
                    Ui.Message(this, Lang.T("theme.tips"), Lang.T("theme.saveError") + "：\n" + error);
                    return false;
                }
                MarkBaseline();
                // 普通保存只刷新正在显示的主题 HUD。
                if (notifyActiveStreamer && _theme != null && IsActiveTheme(_theme) && Device.Session != null)
                {
                    string activeId = J.Str(_theme, "id");
                    if (activeId.Length > 0) Device.Session.RefreshHud(activeId, _activeDeviceSn);
                }
                if (showSavedFeedback) FlashSaveButtonSaved();
                return true;
            }
            catch (Exception e)
            {
                Ui.Message(this, Lang.T("theme.tips"), Lang.T("theme.saveError") + "：\n" + e.Message);
                return false;
            }
        }

        private void ApplyCurrentTheme()
        {
            if (_theme == null || !Save(notifyActiveStreamer: false)) return;
            ApplyActiveTheme();
        }

        private void PersistDeviceMetadata(string serial, Dictionary<string, object> fields)
        {
            PatchSavedStore(saved =>
            {
                Dictionary<string, object> devices = J.Get(saved, "devicesInfo");
                if (devices == null) { devices = new(); saved["devicesInfo"] = devices; }
                Dictionary<string, object> device = J.Get(devices, serial);
                if (device == null) { device = new(); devices[serial] = device; }
                foreach (var field in fields) device[field.Key] = field.Value;
            });
        }

        private void PatchSavedStore(Action<Dictionary<string, object>> patch)
        {
            StoreFile.Snapshot saved = StoreFile.Read(_storePath);
            if (saved.Data == null || _storeSnapshot == null || saved.Hash != _storeSnapshot.Hash) return;
            patch(saved.Data);
            if (StoreFile.Write(saved, saved.Data, false, out string error))
                _storeSnapshot.Hash = saved.Hash;
            else Log.Warn("store", "device metadata persist skipped: " + error);
        }

        private void RecordActive(Streamer.ThemeCommit commit)
        {
            Dictionary<string, object> theme = J.Obj(Json.Parse(commit.ThemeJson));
            if (theme == null) return;
            _initialThemeRequested = false;
            _activeDeviceSn = commit.Serial;
            _deviceThemeId = ThemeLibrary.RecordActive(_store, theme, commit.Serial);
            PatchSavedStore(saved => ThemeLibrary.RecordActive(saved, theme, commit.Serial));
            _homeCtrl?.InvalidateThumbnail(commit.Id);
            RefreshThemeList();
            SyncThemeListSelection();
            RefreshHome();
        }

        private bool _adoptConnectedDevice;
        private bool _initialThemeRequested;

        private Streamer EnsureDisplaySession()
        {
            Streamer session = Device.Ensure(_storePath, 2, _metrics);
            EnsureStreamerProgressWired(session);
            session.OnThemeCommitted = commit =>
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!_exitPrepared && ReferenceEquals(Device.Session, session)) RecordActive(commit);
                }));
            };
            session.OnDeviceConnected = serial =>
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!_exitPrepared && ReferenceEquals(Device.Session, session)) OnDisplayConnected(session, serial);
                }));
            };
            return session;
        }

        private void OnDisplayConnected(Streamer session, string serial)
        {
            if (string.Equals(_activeDeviceSn, serial, StringComparison.OrdinalIgnoreCase)) return;
            bool firstConnection = string.IsNullOrEmpty(_activeDeviceSn);
            _activeDeviceSn = serial;
            Dictionary<string, object> device = J.Get(J.Get(_store, "devicesInfo"), serial);
            _deviceThemeId = J.Str(device, "currentThemeId");
            if (_adoptConnectedDevice && !(firstConnection && _initialThemeRequested))
            {
                int index = FindThemeIndexById(_deviceThemeId);
                Dictionary<string, object> theme = index >= 0 ? J.Obj(_themes[index]) : _theme;
                string id = J.Str(theme, "id");
                if (id.Length > 0)
                {
                    var background = new Dictionary<string, object>(J.Get(theme, "background") ?? new());
                    if (index >= 0 && device != null && device.ContainsKey("currentThemeBg"))
                    {
                        string confirmed = J.Str(device, "currentThemeBg");
                        background["path"] = confirmed;
                        background["type"] = MediaLib.KindOf(confirmed);
                    }
                    session.ApplyTheme(id, serial, background);
                }
            }
            RefreshThemeList();
            RefreshHome();
        }

        private DispatcherTimer _pushHideTimer;

        private void EnsureStreamerProgressWired(Streamer session)
        {
            if (session == null) return;
            session.OnProgress = delegate(Streamer.PushProgress p)
            {
                if (p == null) return;
                try
                {
                    Dispatcher.BeginInvoke(new Action(delegate { UpdatePushProgressUi(p); }));
                }
                catch (Exception) { }
            };
        }

        private void UpdatePushProgressUi(Streamer.PushProgress p)
        {
            if (PushProgressHost == null || PushProgressText == null || PushProgressPct == null || PushProgressFill == null)
                return;

            if (_pushHideTimer == null)
            {
                _pushHideTimer = new DispatcherTimer();
                _pushHideTimer.Tick += delegate
                {
                    _pushHideTimer.Stop();
                    if (PushProgressHost != null) PushProgressHost.Visibility = Visibility.Collapsed;
                    SyncToastOffset();
                };
            }
            _pushHideTimer.Stop();

            double frac = Math.Max(0.0, Math.Min(1.0, p.Fraction));
            int pct = (int)Math.Round(frac * 100);

            string text;
            if (p.Stage == "connecting")
            {
                text = Lang.T("push.connecting");
            }
            else if (p.Stage == "warmup")
            {
                text = string.Format(Lang.T("push.warmup"), p.SentBlocks, Math.Max(1, p.TotalBlocks));
            }
            else if (p.Stage == "uploading")
            {
                double totalMb = p.TotalBytes / (1024.0 * 1024.0);
                double sentMb = p.TotalBlocks > 0 ? totalMb * (p.SentBlocks / (double)p.TotalBlocks) : 0;
                text = p.TotalBytes > 0
                    ? string.Format(Lang.T("push.uploadingSize"), sentMb, totalMb)
                    : Lang.T("push.uploading");
            }
            else if (p.Stage == "committing")
            {
                text = Lang.T("push.committing");
            }
            else if (p.Stage == "done")
            {
                text = Lang.T("push.done");
                pct = 100;
                frac = 1.0;
                _pushHideTimer.Interval = TimeSpan.FromSeconds(2.5);
                _pushHideTimer.Start();
            }
            else if (p.Stage == "error")
            {
                text = Lang.T("push.failed") + (string.IsNullOrEmpty(p.Detail) ? "" : " (" + p.Detail + ")");
                _pushHideTimer.Interval = TimeSpan.FromSeconds(4.5);
                _pushHideTimer.Start();
            }
            else
            {
                PushProgressHost.Visibility = Visibility.Collapsed;
                SyncToastOffset();
                return;
            }

            PushProgressText.Text = text;
            PushProgressPct.Text = p.Stage == "error" ? "" : (pct + "%");
            PushProgressHost.Visibility = Visibility.Visible;
            SyncToastOffset();
            double trackW = PushProgressTrack != null && PushProgressTrack.ActualWidth > 0
                ? PushProgressTrack.ActualWidth
                : Math.Max(200, ActualWidth - 177);
            PushProgressFill.Width = Math.Round(trackW * frac);
        }

        private void ApplyActiveTheme()
        {
            if (_theme == null) return;
            string id = J.Str(_theme, "id");
            if (id.Length == 0) return;
            _initialThemeRequested = string.IsNullOrEmpty(_activeDeviceSn);
            EnsureDisplaySession().ApplyTheme(id, _activeDeviceSn, J.Get(_theme, "background") ?? new());
        }

        private void AdoptDeviceTheme()
        {
            if (_initialPick != null) return;
            _adoptConnectedDevice = true;
            EnsureDisplaySession().WatchDevice();
        }
    }
}

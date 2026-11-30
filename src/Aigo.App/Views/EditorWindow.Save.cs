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
using Aigo.Hardware;
using Aigo.Render;
using Aigo.Transport;

using Aigo.Core;

namespace Aigo.App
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

        private bool Save(bool requireBackdrop = false)
        {
            if (_store == null) return false;
            if (requireBackdrop && _theme != null)
            {
                string bgPath = J.Str(J.Get(_theme, "background"), "path");
                if (bgPath.Length == 0)
                {
                    Ui.Message(this, Lang.T("theme.saveError"), Lang.T("theme.saveErrorMsg"));
                    return false;
                }
            }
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
                // 若保存的是当前正在水冷屏上显示的主题，通知推流器重读新版主题 JSON：
                // 仅改 OSD 控件时不重传背景；若更换了背景文件，Streamer 会按背景哈希变化自动上传新背景。
                if (_theme != null && IsActiveTheme(_theme) && Device.Session != null)
                {
                    string activeId = J.Str(_theme, "id");
                    if (activeId.Length > 0) Device.Session.SetTheme(activeId, uploadBackground: false);
                }
                ShowToast(Lang.T("theme.saveTheme") + "：" + Path.GetFileName(_storePath));
                return true;
            }
            catch (Exception e)
            {
                Ui.Message(this, Lang.T("theme.tips"), Lang.T("theme.saveError") + "：\n" + e.Message);
                return false;
            }
        }

        /// <summary>记为当前使用主题、落盘保存；只有保存成功才切换设备推流并刷新列表标记。</summary>
        private void ApplyCurrentTheme()
        {
            if (_theme == null) return;
            string bgPath = J.Str(J.Get(_theme, "background"), "path");
            if (bgPath.Length == 0)
            {
                Ui.Message(this, Lang.T("theme.saveError"), Lang.T("theme.saveErrorMsg"));
                return;
            }
            RecordActive(_theme);
            if (!Save(true)) return;
            RefreshThemeList();
            SyncThemeListSelection();
            ApplyActiveTheme();
        }

        private void PersistStoreSilently()
        {
            if (_store == null || _storeSnapshot == null) return;
            string error;
            if (!StoreFile.Write(_storeSnapshot, _store, false, out error))
                Log.Warn("store", "device settings persist skipped: " + error);
        }

        private void RecordActive(Dictionary<string, object> theme)
        {
            string id = ThemeLibrary.RecordActive(_store, theme, _activeDeviceSn);
            if (id.Length > 0) _deviceThemeId = id;
            if (_homeCtrl != null) _homeCtrl.InvalidateThumbnail(id);
        }


        /// <summary>
        /// 应用当前打开的这个主题：这就是官方的那个动作（`themeCreator().changeTheme(sn, id)`），
        /// 不是另一步推送。会话会一直推它，直到换了别的主题或者编辑器退出。
        /// </summary>
        private void ApplyActiveTheme()
        {
            if (_theme == null) return;
            string id = J.Str(_theme, "id");
            if (id.Length == 0) return;
            Streamer session = Device.Ensure(_storePath, 2, _metrics);
            session.SetTheme(id, uploadBackground: true);
            ShowToast(Lang.T("正在推送"));
        }

        /// <summary>
        /// 接手设备上次在用的主题。对齐官方行为：启动接管只推 OSD 叠加层，
        /// 设备 Flash 中已有背景（mode==1）时不重复上传背景文件；若设备曾恢复出厂（mode==0）则自动补传。
        /// </summary>
        private void AdoptDeviceTheme()
        {
            // 命令行明确给的 --theme 优先：测试和脚本化运行不能被面板当时恰好在显示什么改掉。
            if (_initialPick != null) return;
            string id = _deviceThemeId;
            if (id.Length == 0 && _theme != null) id = J.Str(_theme, "id");
            if (id.Length == 0) return;
            Streamer session = Device.Ensure(_storePath, 2, _metrics);
            session.SetTheme(id, uploadBackground: false);
        }
    }
}

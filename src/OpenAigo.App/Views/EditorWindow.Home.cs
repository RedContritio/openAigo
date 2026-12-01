// Editor 与 HomeController 的薄桥接层：主题页交互状态全部收敛在 HomeController 中。

using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media.Imaging;
using OpenAigo.Core;
using OpenAigo.Render;

namespace OpenAigo.App
{
    public sealed partial class Editor
    {
        private UIElement BuildHome()
        {
            _homeCtrl = new HomeController(
                RecentScreenThemes,
                VisibleScreenThemes,
                HomeTheme,
                delegate { return _roundScreen; },
                RenderHomeThumbnail,
                UseThemeObject,
                SwitchBackground,
                DeleteThemeObject,
                ImportTheme,
                ExportTheme,
                EditThemeObject);
            return _homeCtrl.BuildView();
        }

        private void EditThemeObject(Dictionary<string, object> picked)
        {
            if (picked != null)
            {
                int storeIndex = FindThemeIndexById(J.Str(picked, "id"));
                if (storeIndex >= 0)
                {
                    SelectTheme(storeIndex);
                    RefreshThemeList();
                    SyncThemeListSelection();
                }
            }
            ShowPage("theme");
        }

        private List<Dictionary<string, object>> RecentScreenThemes()
        {
            return ThemeLibrary.RecentThemes(_store, _themes, _screenW, _screenH);
        }

        private List<Dictionary<string, object>> VisibleScreenThemes()
        {
            List<Dictionary<string, object>> list = new List<Dictionary<string, object>>();
            if (_themes == null) return list;
            foreach (int idx in ThemeLibrary.VisibleIndices(_themes, _screenW, _screenH))
            {
                Dictionary<string, object> t = J.Obj(_themes[idx]);
                if (t != null) list.Add(t);
            }
            return list;
        }

        private void RefreshHome()
        {
            if (_homeCtrl != null) _homeCtrl.Refresh();
        }

        public void HomeStep(int index)
        {
            if (_homeCtrl != null) _homeCtrl.SelectIndex(index);
        }

        public void HomeDrawer(bool open)
        {
            if (_homeCtrl != null) _homeCtrl.SetDrawerOpen(open);
        }

        private void UseThemeObject(Dictionary<string, object> picked)
        {
            if (_themes == null || picked == null) return;
            string id = J.Str(picked, "id");
            int storeIndex = FindThemeIndexById(id);
            if (storeIndex < 0) return;

            Dictionary<string, object> active = HomeTheme();
            if (active != null && J.Str(active, "id") == id)
            {
                Ui.Message(this, Lang.T("theme.tips"), Lang.T("theme.dialogTitle.themeIsUsing"));
                return;
            }
            if (!Ui.Confirm(this, Lang.T("theme.tips"), Lang.T("theme.dialogTitle.whetherToUseTheme"))) return;
            SelectTheme(storeIndex);
            ApplyCurrentTheme();
            if (_homeCtrl != null) _homeCtrl.Refresh();
        }

        private void DeleteThemeObject(Dictionary<string, object> picked)
        {
            if (picked == null) return;
            int storeIndex = FindThemeIndexById(J.Str(picked, "id"));
            if (storeIndex >= 0) DeleteThemeAt(storeIndex);
        }

        private int FindThemeIndexById(string id)
        {
            if (_themes == null || string.IsNullOrEmpty(id)) return -1;
            for (int i = 0; i < _themes.Count; i++)
            {
                Dictionary<string, object> t = J.Obj(_themes[i]);
                if (t != null && J.Str(t, "id") == id) return i;
            }
            return -1;
        }

        private void SwitchBackground()
        {
            Dictionary<string, object> active = HomeTheme();
            if (active == null)
            {
                Ui.Message(this, Lang.T("theme.tips"), Lang.T("theme.dialogTitle.chooseATheme"));
                return;
            }
            if (_theme != active && _themes != null)
            {
                int idx = _themes.IndexOf(active);
                if (idx >= 0) SelectTheme(idx);
            }
            ChooseBackdrop();
            Save();
            if (_homeCtrl != null) _homeCtrl.RefreshPreview();
        }

        private Dictionary<string, object> HomeTheme()
        {
            if (_deviceThemeId.Length > 0 && _themes != null)
            {
                foreach (object o in _themes)
                {
                    Dictionary<string, object> t = J.Obj(o);
                    if (t != null && J.Str(t, "id") == _deviceThemeId) return t;
                }
            }
            return _theme;
        }

        private BitmapSource RenderHomeThumbnail(Dictionary<string, object> theme)
        {
            if (theme == null) return null;
            try
            {
                // 首页大图最宽 480px、小卡片 88~134px；缩放到 640px 宽即可兼顾 HiDPI 清晰度，
                // 单张缓存从 3.55 MB 降至 ~0.39 MB（减少 ~89% 内存占用）。
                using (System.Drawing.Bitmap bmp = Renderer.RenderTheme(theme, _metrics))
                    return ToSourceScaled(bmp, 640);
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}

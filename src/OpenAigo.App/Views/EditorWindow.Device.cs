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
    /// <summary>固件升级与语言切换。</summary>
    public sealed partial class Editor
    {
        /// <summary>固件烧录依赖芯片原厂闭源工具（ArtInChip upgcmd），按要求已禁用。</summary>
        private void FlashFirmware()
        {
            Ui.Message(this, Lang.T("setting.firmwareUpdate"),
                Lang.T("固件升级已禁用（芯片烧录工具为闭源组件）。"));
        }

        /// <summary>在简体 / 繁體 之间切换，然后把全部页面文案重贴一遍。</summary>
        private void ToggleLanguage()
        {
            Lang.Toggle();
            RefreshLocalization();
        }

        /// <summary>按当前语言贴齐主题编辑器所有标题与按钮文案。</summary>
        private void LocalizeEditorChrome()
        {
            if (ThemeListHeader != null) ThemeListHeader.Text = Lang.T("theme.themeList");
            if (CurrentWidgetHeader != null) CurrentWidgetHeader.Text = Lang.T("theme.currentControlList");
            if (WidgetPaletteHeader != null) WidgetPaletteHeader.Text = Lang.T("theme.controlList");
            if (WidgetInfoHeader != null) WidgetInfoHeader.Text = Lang.T("theme.controlInfo");
            if (ThemeNameHeader != null) ThemeNameHeader.Text = Lang.T("theme.themeName");
            if (NewButton != null) NewButton.Content = Lang.T("theme.createNewTheme");
            if (SaveButton != null) SaveButton.Content = Lang.T("theme.saveTheme");
            if (DupButton != null) DupButton.Content = Lang.T("theme.copy");
            if (UndoButton != null) UndoButton.Content = Lang.T("theme.revoke");
            if (ResetButton != null) ResetButton.Content = Lang.T("theme.reset");
            if (DelButton != null) DelButton.Content = Lang.T("theme.delete");
            if (BackdropButton != null) BackdropButton.Content = Lang.T("theme.BgImgSet");
            if (UploadButton != null) UploadButton.Content = Lang.T("theme.addbackground");
            if (ImportButton != null) ImportButton.Content = Lang.T("theme.importTheme");
            if (ExportButton != null) ExportButton.Content = Lang.T("theme.exportTheme");
            if (ApplyButton != null) ApplyButton.Content = Lang.T("theme.useTheme");
            if (MinButton != null) MinButton.ToolTip = Lang.T("最小化");
            if (CloseWindowButton != null) CloseWindowButton.ToolTip = Lang.T("关闭");
        }

        /// <summary>语言变更后同步刷新左侧导航、所有已缓存页面、调色板与属性面板。</summary>
        private void RefreshLocalization()
        {
            Lang.Apply(this);
            LocalizeEditorChrome();
            if (NavHost != null) NavHost.Relocalize();
            if (_overview != null) _overview.Localize();
            if (_sysInfo != null) _sysInfo.Relocalize();
            UIElement devPage;
            if (_pages.TryGetValue("device", out devPage) && devPage is SerialPanel)
            {
                ((SerialPanel)devPage).Localize();
                ((SerialPanel)devPage).Reload();
            }
            UIElement setPage;
            if (_pages.TryGetValue("setting", out setPage) && setPage is SettingPanel)
            {
                ((SettingPanel)setPage).Localize();
            }
            RefreshThemeList();
            SyncThemeListSelection();
            BuildPalette();
            if (_page == "theme") Render();
            BuildInspector();
        }


        /// <summary>
        /// `.ops_left2_bottom--list` 的六行，顺序与官方一致（themeData-f850a538.js 的 st 表）：
        /// 文本 / 数据 / 弧形条 / 状态条 / 图表 / 图片。行高 34px、字号 16px、居中、白色，
        /// 悬停底色 #22232d（index-076548d4.css）。
        /// 官方列表里没有「分割线」，这里同样不放；已有主题里的 line 控件照旧能编辑。
        /// </summary>
        private static readonly string[][] PaletteEntries = new string[][] {
            new string[] { "text",  "theme.text" },
            new string[] { "data",  "theme.data" },
            new string[] { "arc",   "theme.arc" },
            new string[] { "bar",   "theme.bar" },
            new string[] { "chart", "theme.chart" },
            new string[] { "img",   "theme.img" } };

    }
}

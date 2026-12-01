using System;
using System.Windows;
using System.Windows.Input;

namespace OpenAigo.App
{
    public partial class InstallDialog : Window
    {
        public InstallDialog()
        {
            InitializeComponent();
            Frame.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
            {
                if (e.ChangedButton == MouseButton.Left) { try { DragMove(); } catch (InvalidOperationException) { } }
            };
        }

        private void BindOwner(Window owner)
        {
            Window resolved = Ui.ResolveOwner(owner);
            if (resolved != null)
            {
                Owner = resolved;
                WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            else
            {
                WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }
        }

        private bool RunModal()
        {
            bool confirmed = false;
            PrimaryButton.Click += delegate { confirmed = true; Close(); };
            CancelButton.Click += delegate { confirmed = false; Close(); };
            PreviewKeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Key == Key.Escape) { confirmed = false; e.Handled = true; Close(); }
            };
            ShowDialog();
            return confirmed;
        }

        /// <summary>弹出安装 / 更新确认框；覆盖更新时沿用现有快捷方式与自启设置，不重复询问。</summary>
        public static InstallOptions ShowInstall(Window owner, bool isUpdate, bool defaultStartup)
        {
            InstallDialog dlg = new InstallDialog();
            dlg.BindOwner(owner);
            dlg.Title = Lang.T(isUpdate ? "install.updateTitle" : "install.title");
            dlg.TitleText.Text = dlg.Title;
            dlg.PathCard.Visibility = Visibility.Visible;
            dlg.PathText.Text = AppInstaller.DefaultInstallDir;
            if (!isUpdate)
            {
                dlg.OptionsPanel.Visibility = Visibility.Visible;
                dlg.Option1Check.Visibility = Visibility.Visible;
                dlg.Option1Check.Content = Lang.T("install.optStartMenuShortcut");
                dlg.Option1Check.IsChecked = true;
                dlg.Option2Check.Visibility = Visibility.Visible;
                dlg.Option2Check.Content = Lang.T("install.optDesktopShortcut");
                dlg.Option2Check.IsChecked = false;
                dlg.Option3Check.Visibility = Visibility.Visible;
                dlg.Option3Check.Content = Lang.T("install.optStartup");
                dlg.Option3Check.IsChecked = defaultStartup;
            }
            dlg.CancelButton.Content = Lang.T("theme.cancel");
            dlg.PrimaryButton.Content = Lang.T(isUpdate ? "install.btnUpdateNow" : "install.btnInstallNow");

            if (!dlg.RunModal()) return null;
            if (isUpdate)
                return new InstallOptions { PreserveExistingOptions = true };

            return new InstallOptions
            {
                CreateStartMenuShortcut = dlg.Option1Check.IsChecked == true,
                CreateDesktopShortcut = dlg.Option2Check.IsChecked == true,
                EnableStartup = dlg.Option3Check.IsChecked == true,
                ImportOfficialData = false
            };
        }

        /// <summary>弹出卸载确认框（默认保留主题与设置）；确认返回 true 并通过 out 返回是否一并删除数据。</summary>
        public static bool ShowUninstall(Window owner, out bool deleteUserData)
        {
            deleteUserData = false;
            InstallDialog dlg = new InstallDialog();
            dlg.BindOwner(owner);
            dlg.Title = Lang.T("install.uninstallTitle");
            dlg.TitleText.Text = dlg.Title;
            dlg.OptionsPanel.Visibility = Visibility.Visible;
            dlg.Option1Check.Visibility = Visibility.Visible;
            dlg.Option1Check.Content = Lang.T("install.optDeleteData");
            dlg.Option1Check.IsChecked = false;
            dlg.CancelButton.Content = Lang.T("theme.cancel");
            dlg.PrimaryButton.Content = Lang.T("install.btnUninstallNow");

            if (!dlg.RunModal()) return false;
            deleteUserData = dlg.Option1Check.IsChecked == true;
            return true;
        }

        /// <summary>检测到当前主题库为空且存在官方 AIGO 主题时弹出一次一键导入引导。</summary>
        public static bool ShowOfficialImportPrompt(Window owner, OfficialStorePreview officialPreview)
        {
            if (officialPreview == null || officialPreview.TotalCount <= 0) return false;
            InstallDialog dlg = new InstallDialog();
            dlg.BindOwner(owner);
            dlg.Title = Lang.T("install.emptyLibraryTitleOfficial");
            dlg.TitleText.Text = dlg.Title;
            dlg.PathCard.Visibility = Visibility.Visible;
            dlg.PathText.FontFamily = dlg.FontFamily;

            string countLine = officialPreview.MatchingCount > 0
                ? string.Format(Lang.T("install.officialSummaryMatch"),
                    officialPreview.TotalCount, officialPreview.MatchingCount)
                : string.Format(Lang.T("install.officialSummaryTotal"),
                    officialPreview.TotalCount);

            if (officialPreview.SampleNames.Count > 0)
            {
                string sep = Lang.T("install.nameSeparator");
                string joined = string.Join(sep, officialPreview.SampleNames);
                if (officialPreview.HasMoreNames) joined += Lang.T("install.nameMoreSuffix");
                dlg.PathText.Text = countLine + "\n"
                    + string.Format(Lang.T("install.officialSummaryNames"), joined);
            }
            else
            {
                dlg.PathText.Text = countLine;
            }

            dlg.CancelButton.Content = Lang.T("install.btnLater");
            dlg.PrimaryButton.Content = Lang.T("install.btnImportOfficialNow");
            return dlg.RunModal();
        }
    }
}

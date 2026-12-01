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

        /// <summary>弹出安装 / 更新确认框；确认返回勾选的 InstallOptions，取消返回 null。</summary>
        public static InstallOptions ShowInstall(Window owner, bool isUpdate, bool defaultStartup)
        {
            InstallDialog dlg = new InstallDialog();
            dlg.BindOwner(owner);
            dlg.Title = Lang.T(isUpdate ? "install.updateTitle" : "install.title");
            dlg.TitleText.Text = dlg.Title;
            dlg.BodyText.Text = Lang.T(isUpdate ? "install.updateBody" : "install.body");
            dlg.PathCard.Visibility = Visibility.Visible;
            dlg.PathText.Text = AppInstaller.DefaultInstalledExePath;
            dlg.OptionsPanel.Visibility = Visibility.Visible;
            dlg.Option1Check.Visibility = Visibility.Visible;
            dlg.Option1Check.Content = Lang.T("install.optDesktopShortcut");
            dlg.Option1Check.IsChecked = true;
            dlg.Option2Check.Visibility = Visibility.Visible;
            dlg.Option2Check.Content = Lang.T("install.optStartup");
            dlg.Option2Check.IsChecked = defaultStartup;
            bool hasOfficial = OfficialMigrator.HasOfficialStore();
            if (hasOfficial)
            {
                dlg.Option3Check.Visibility = Visibility.Visible;
                dlg.Option3Check.Content = Lang.T("install.optImportOfficial");
                dlg.Option3Check.IsChecked = true;
            }
            dlg.CancelButton.Content = Lang.T("theme.cancel");
            dlg.PrimaryButton.Content = Lang.T(isUpdate ? "install.btnUpdateNow" : "install.btnInstallNow");

            bool confirmed = false;
            dlg.PrimaryButton.Click += delegate { confirmed = true; dlg.Close(); };
            dlg.CancelButton.Click += delegate { confirmed = false; dlg.Close(); };
            dlg.PreviewKeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Key == Key.Escape) { confirmed = false; e.Handled = true; dlg.Close(); }
            };
            dlg.ShowDialog();
            if (!confirmed) return null;
            return new InstallOptions
            {
                CreateDesktopShortcut = dlg.Option1Check.IsChecked == true,
                EnableStartup = dlg.Option2Check.IsChecked == true,
                ImportOfficialData = hasOfficial && dlg.Option3Check.IsChecked == true
            };
        }

        /// <summary>弹出卸载确认框（默认保留 %APPDATA%\aigo）；确认返回 true 并通过 out 返回是否删配置。</summary>
        public static bool ShowUninstall(Window owner, out bool deleteUserData)
        {
            deleteUserData = false;
            InstallDialog dlg = new InstallDialog();
            dlg.BindOwner(owner);
            dlg.Title = Lang.T("install.uninstallTitle");
            dlg.TitleText.Text = dlg.Title;
            dlg.BodyText.Text = Lang.T("install.uninstallBody");
            dlg.PathCard.Visibility = Visibility.Visible;
            dlg.PathText.Text = AppInstaller.DefaultInstallDir;
            dlg.OptionsPanel.Visibility = Visibility.Visible;
            dlg.Option1Check.Visibility = Visibility.Visible;
            dlg.Option1Check.Content = Lang.T("install.optDeleteData");
            dlg.Option1Check.IsChecked = false;
            dlg.CancelButton.Content = Lang.T("theme.cancel");
            dlg.PrimaryButton.Content = Lang.T("install.btnUninstallNow");

            bool confirmed = false;
            dlg.PrimaryButton.Click += delegate { confirmed = true; dlg.Close(); };
            dlg.CancelButton.Click += delegate { confirmed = false; dlg.Close(); };
            dlg.PreviewKeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Key == Key.Escape) { confirmed = false; e.Handled = true; dlg.Close(); }
            };
            dlg.ShowDialog();
            if (!confirmed) return false;
            deleteUserData = dlg.Option1Check.IsChecked == true;
            return true;
        }

        /// <summary>便携运行状态下开启开机自启时的安装引导框（不提供从当前路径自启）；取消返回 null。</summary>
        public static InstallOptions ShowPortableStartupInstall(Window owner, bool hasExistingInstall)
        {
            InstallDialog dlg = new InstallDialog();
            dlg.BindOwner(owner);
            dlg.Title = Lang.T("install.startupPromptTitle");
            dlg.TitleText.Text = dlg.Title;
            dlg.BodyText.Text = Lang.T("install.startupPromptBody");
            dlg.PathCard.Visibility = Visibility.Visible;
            dlg.PathText.Text = AppInstaller.DefaultInstalledExePath;
            dlg.OptionsPanel.Visibility = Visibility.Visible;
            dlg.Option1Check.Visibility = Visibility.Visible;
            dlg.Option1Check.Content = Lang.T("install.optDesktopShortcut");
            dlg.Option1Check.IsChecked = true;
            bool hasOfficial = OfficialMigrator.HasOfficialStore();
            if (hasOfficial)
            {
                dlg.Option2Check.Visibility = Visibility.Visible;
                dlg.Option2Check.Content = Lang.T("install.optImportOfficial");
                dlg.Option2Check.IsChecked = true;
            }
            dlg.CancelButton.Content = Lang.T("theme.cancel");
            dlg.PrimaryButton.Content = Lang.T(hasExistingInstall
                ? "install.btnUpdateAndStartup"
                : "install.btnInstallAndStartup");

            bool confirmed = false;
            dlg.PrimaryButton.Click += delegate { confirmed = true; dlg.Close(); };
            dlg.CancelButton.Click += delegate { confirmed = false; dlg.Close(); };
            dlg.PreviewKeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Key == Key.Escape) { confirmed = false; e.Handled = true; dlg.Close(); }
            };
            dlg.ShowDialog();
            if (!confirmed) return null;
            return new InstallOptions
            {
                CreateDesktopShortcut = dlg.Option1Check.IsChecked == true,
                EnableStartup = true,
                ImportOfficialData = hasOfficial && dlg.Option2Check.IsChecked == true
            };
        }

        /// <summary>检测到当前主题库为空时主动弹出引导：直观展示官方来源、主题数与代表名称；无官方库时引导导入本地文件。</summary>
        public static bool ShowEmptyLibraryPrompt(Window owner, OfficialStorePreview officialPreview)
        {
            bool hasOfficial = officialPreview != null && officialPreview.TotalCount > 0;
            InstallDialog dlg = new InstallDialog();
            dlg.BindOwner(owner);
            dlg.Title = Lang.T(hasOfficial ? "install.emptyLibraryTitleOfficial" : "install.emptyLibraryTitle");
            dlg.TitleText.Text = dlg.Title;
            dlg.BodyText.Text = Lang.T(hasOfficial
                ? "install.emptyLibraryBodyOfficial"
                : "install.emptyLibraryBodyLocal");
            if (hasOfficial)
            {
                dlg.PathCard.Visibility = Visibility.Visible;
                dlg.PathText.FontFamily = dlg.FontFamily;
                dlg.PathText.FontSize = 13;
                dlg.PathText.LineHeight = 20;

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
            }
            dlg.CancelButton.Content = Lang.T("install.btnLater");
            dlg.PrimaryButton.Content = Lang.T(hasOfficial
                ? "install.btnImportOfficialNow"
                : "install.btnImportFileNow");

            bool confirmed = false;
            dlg.PrimaryButton.Click += delegate { confirmed = true; dlg.Close(); };
            dlg.CancelButton.Click += delegate { confirmed = false; dlg.Close(); };
            dlg.PreviewKeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Key == Key.Escape) { confirmed = false; e.Handled = true; dlg.Close(); }
            };
            dlg.ShowDialog();
            return confirmed;
        }
    }
}

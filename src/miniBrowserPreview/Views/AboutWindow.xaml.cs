using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Navigation;
using System.Windows.Threading;
using MiniBrowserPreview.Interop;
using MiniBrowserPreview.Models;

namespace MiniBrowserPreview.Views;

public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();

        Title = $"关于 {AppInfo.ProductName}";
        ProductText.Text = AppInfo.ProductName;
        VersionText.Text = $"版本 {AppInfo.Version}";

        AuthorLink.NavigateUri = new Uri(AppInfo.AuthorProfileUrl);
        AuthorLink.Inlines.Add($"@{AppInfo.AuthorHandle}");

        GiteeLink.NavigateUri = new Uri(AppInfo.GiteeProfileUrl);
        GiteeLink.Inlines.Add($"@{AppInfo.GiteeHandle}");

        DouyinLink.NavigateUri = new Uri(AppInfo.DouyinProfileUrl);
        DouyinLink.Inlines.Add($"@{AppInfo.DouyinHandle}");

        RepoLink.NavigateUri = new Uri(AppInfo.RepositoryUrl);
        RepoLink.Inlines.Add(AppInfo.RepositoryUrl.Replace("https://", string.Empty));

        EmailLink.NavigateUri = new Uri($"mailto:{AppInfo.ContactEmail}");
        EmailLink.Inlines.Add(AppInfo.ContactEmail);

        LicenseLink.NavigateUri = new Uri(AppInfo.LicenseUrl);
        LicenseLink.Inlines.Add($"{AppInfo.LicenseName} License");

        AcknowledgementsText.Text = AppInfo.Acknowledgements;
        DisclaimerText.Text = AppInfo.Disclaimer;
        PrivacyText.Text = AppInfo.PrivacyNote;
        CopyrightText.Text = AppInfo.Copyright;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        var handle = new WindowInteropHelper(this).Handle;
        var enabled = 1;
        if (NativeMethods.DwmSetWindowAttribute(handle, 20, ref enabled, sizeof(int)) != 0)
        {
            NativeMethods.DwmSetWindowAttribute(handle, 19, ref enabled, sizeof(int));
        }
    }

    private void Hyperlink_RequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = e.Uri.ToString(),
                UseShellExecute = true,
            });
        }
        catch
        {
            // 打开链接失败时忽略。
        }

        e.Handled = true;
    }

    private void CopyButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText($"{AppInfo.ProductName} {AppInfo.Version}");
        }
        catch
        {
            // 剪贴板被占用时忽略。
        }

        CopyButton.Content = "已复制";
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            CopyButton.Content = "复制版本信息";
        };
        timer.Start();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}

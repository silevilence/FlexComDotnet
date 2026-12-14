using System.Diagnostics;
using System.Windows;
using System.Windows.Navigation;
using FlexComDotnet.Core.Features.Update.ViewModels;

namespace FlexComDotnet.Features.Update.Views;

/// <summary>
/// 更新窗口
/// </summary>
public partial class UpdateWindow : Window
{
    private readonly UpdateViewModel _viewModel;

    public UpdateWindow(UpdateViewModel viewModel)
    {
        InitializeComponent();
        
        _viewModel = viewModel;
        DataContext = _viewModel;

        // 窗口加载时自动检查更新
        _viewModel.InstallerStarted += OnInstallerStarted;
        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        // 自动检查更新
        if (_viewModel.CheckForUpdateCommand.CanExecute(null))
        {
            await _viewModel.CheckForUpdateCommand.ExecuteAsync(null);
        }
    }

    private void OnInstallerStarted(object? sender, EventArgs e)
    {
        var owner = Owner;
        Close();
        owner?.Close();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _viewModel.InstallerStarted -= OnInstallerStarted;
        _viewModel.Cleanup();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void ReleaseLink_RequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        e.Handled = true;
        if (!e.Uri.IsAbsoluteUri || e.Uri.Scheme is not ("https" or "http")) return;
        try
        {
            Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            MessageBox.Show(this, "无法打开浏览器，请检查默认浏览器设置。", "软件更新");
        }
    }
}

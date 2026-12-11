using System.ComponentModel;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Xml;
using FlexComDotnet.Core.Features.Protocol.Services;
using FlexComDotnet.Core.Features.Scripting.ViewModels;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Highlighting.Xshd;
using Microsoft.Extensions.DependencyInjection;

namespace FlexComDotnet.Features.Scripting.Views;

/// <summary>
/// ScriptingView.xaml 的交互逻辑
/// </summary>
public partial class ScriptingView : UserControl
{
    private readonly ScriptingViewModel _viewModel;


    public ScriptingView(ScriptingViewModel viewModel, ScriptMcpWorkspace? library = null)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;

        if (library != null)
        {
            library.DeletionRequested += (operationId, message) => Dispatcher.BeginInvoke(() =>
            {
                var accepted = MessageBox.Show(Window.GetWindow(this), message, "MCP 脚本删除请求",
                    MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
                try
                {
                    McpStatus.Text = library.ResolveDeletion(operationId, accepted).Status switch
                    {
                        "deleted" => "脚本已删除",
                        "cancelled" => "已取消删除",
                        "expired" => "删除请求已过期",
                        _ => "脚本、草稿或绑定已变化，请重新读取后再删除"
                    };
                }
                catch (Exception ex) { McpStatus.Text = $"删除失败：{ex.Message}"; }
            });
        }

        // 初始化代码预览编辑器
        InitializeCodePreviewEditor();

        // 注入 WPF Dispatcher 调度器（Invoke 自动判断线程：UI 线程直接执行，后台线程同步切换）
        viewModel.DispatcherAction = action => Dispatcher.Invoke(action);

        // 监听 EditorContent 变化以更新预览
        viewModel.PropertyChanged += OnViewModelPropertyChanged;

        // 订阅打开编辑器请求
        viewModel.OpenEditorRequested += OnOpenEditorRequested;

        // 注入确认删除回调
        viewModel.ConfirmAction = message =>
            System.Windows.MessageBox.Show(message, "确认删除",
                System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Warning) == System.Windows.MessageBoxResult.Yes;
    }

    private string? _credential;

    private async void ToggleMcp_Click(object sender, RoutedEventArgs e)
    {
        McpToggle.IsEnabled = false;
        var server = App.Services.GetRequiredService<ScriptMcpServer>();
        try
        {
            if (server.Endpoint == null)
            {
                _credential = ReadOrCreateCredential();
                await server.StartAsync(49372, _credential);
            }
            else await server.DisposeAsync();
            McpStatus.Text = server.Endpoint?.ToString() ?? string.Empty;
        }
        catch (Exception ex) when (ex.GetBaseException() is System.Net.Sockets.SocketException
            { SocketErrorCode: System.Net.Sockets.SocketError.AddressAlreadyInUse })
        {
            McpStatus.Text = "本机端口 49372 已占用。请检查是否已有 FlexComDotnet 实例开启 MCP，然后重试。";
        }
        catch (Exception ex) { McpStatus.Text = $"MCP 启动或停止失败：{ex.GetBaseException().Message}"; }
        finally
        {
            McpToggle.Content = server.Endpoint == null ? "开启本机 MCP" : "关闭本机 MCP";
            McpCopy.IsEnabled = server.Endpoint != null;
            McpToggle.IsEnabled = true;
        }
    }

    private static string ReadOrCreateCredential()
    {
        var configFile = App.Services.GetRequiredService<Core.Features.Serial.Services.IConfigurationService>().ConfigFilePath;
        var directory = System.IO.Path.GetDirectoryName(configFile)!;
        System.IO.Directory.CreateDirectory(directory);
        var scripts = App.Services.GetRequiredService<Core.Features.Scripting.Services.IScriptManager>().ScriptsDirectory;
        var libraryKey = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(System.IO.Path.GetFullPath(scripts).ToUpperInvariant()));
        var path = System.IO.Path.Combine(directory, $"mcp-{Convert.ToHexString(libraryKey)[..16]}.credential");
        if (System.IO.File.Exists(path))
            return Convert.ToBase64String(ProtectedData.Unprotect(System.IO.File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser));
        var token = RandomNumberGenerator.GetBytes(32);
        using var stream = new System.IO.FileStream(path, System.IO.FileMode.CreateNew, System.IO.FileAccess.Write, System.IO.FileShare.None);
        stream.Write(ProtectedData.Protect(token, null, DataProtectionScope.CurrentUser));
        return Convert.ToBase64String(token);
    }

    private void CopyMcp_Click(object sender, RoutedEventArgs e)
    {
        var endpoint = App.Services.GetRequiredService<ScriptMcpServer>().Endpoint;
        if (endpoint == null) return;
        var config = new { mcpServers = new { flexcom = new { url = endpoint, headers = new { Authorization = "Bearer " + _credential } } } };
        Clipboard.SetText(System.Text.Json.JsonSerializer.Serialize(config));
        McpStatus.Text = $"已复制含访问凭据的配置 · {endpoint}";
    }

    private void InitializeCodePreviewEditor()
    {
        LuaEditorTheme.Initialize(CodePreviewEditor);

        CodePreviewEditor.SetResourceReference(BackgroundProperty, "BackgroundBrush");
        CodePreviewEditor.SetResourceReference(ForegroundProperty, "TextPrimaryBrush");

        // 初始化内容
        CodePreviewEditor.Text = _viewModel.EditorContent;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ScriptingViewModel.EditorContent))
        {
            CodePreviewEditor.Text = _viewModel.EditorContent;
        }
    }

    private void OnOpenEditorRequested(object? sender, EventArgs e)
    {
        OpenEditorWindow();
    }

    private void OpenEditorWindow()
    {
        if (_viewModel.SelectedScript is { } script && Application.Current.MainWindow is MainWindow main)
            main.OpenScriptEditor(script.Id);
    }

    #region 脚本列表右键菜单

    private void RunScript_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedScript == null) return;
        
        if (_viewModel.RunScriptCommand.CanExecute(null))
        {
            _viewModel.RunScriptCommand.Execute(null);
        }
    }

    private void EditScript_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedScript == null) return;
        OpenEditorWindow();
    }

    private void RenameScript_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedScript == null) return;

        var currentName = _viewModel.SelectedScript.Name;
        
        // 使用简单的输入对话框
        var dialog = new RenameDialog(currentName)
        {
            Owner = Window.GetWindow(this)
        };

        if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.NewName))
        {
            var newName = dialog.NewName.Trim();
            if (newName != currentName)
            {
                _viewModel.RenameScript(newName);
            }
        }
    }

    private void DeleteScript_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedScript == null) return;

        var dialog = new DeleteConfirmDialog(_viewModel.SelectedScript.Name)
        {
            Owner = Window.GetWindow(this)
        };

        if (dialog.ShowDialog() == true)
        {
            _viewModel.DeleteScriptCommand.Execute(null);
        }
    }

    #endregion
}

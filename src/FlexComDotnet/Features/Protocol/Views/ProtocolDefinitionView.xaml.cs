using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using FlexComDotnet.Core.Features.Protocol.Models;
using FlexComDotnet.Core.Features.Protocol.ViewModels;

namespace FlexComDotnet.Features.Protocol.Views;

/// <summary>
/// 命令格式编辑器
/// </summary>
public partial class ProtocolDefinitionView : UserControl
{
    private readonly Func<MessageBoxResult> _confirmClose;

    public ProtocolDefinitionView(ProtocolParserViewModel viewModel, Func<MessageBoxResult>? confirmClose = null)
    {
        InitializeComponent();
        DataContext = viewModel;
        _confirmClose = confirmClose ?? (() => MessageBox.Show(Window.GetWindow(this),
            "命令格式尚未保存。是否保存后关闭？", "保存命令格式", MessageBoxButton.YesNoCancel, MessageBoxImage.Question));

        // 注册依赖拦截事件
        viewModel.SaveInterceptRequested += OnSaveInterceptRequested;
        viewModel.DeleteInterceptRequested += OnDeleteInterceptRequested;
    }

    public async Task<bool> RequestCloseAsync()
    {
        if (DataContext is not ProtocolParserViewModel vm || !vm.IsEditing || !vm.IsDirty) return true;
        var result = _confirmClose();
        if (result == MessageBoxResult.Cancel) return false;
        if (result == MessageBoxResult.No) return true;
        await vm.SaveDefinitionCommand.ExecuteAsync(null);
        return !vm.IsDirty && !vm.IsEditing;
    }

    public void Release()
    {
        if (DataContext is not ProtocolParserViewModel vm) return;
        vm.SaveInterceptRequested -= OnSaveInterceptRequested;
        vm.DeleteInterceptRequested -= OnDeleteInterceptRequested;
    }

    private Task<ProtocolSaveAction> OnSaveInterceptRequested(string protocolName, List<string> referencingScripts)
    {
        var dialog = new ProtocolSaveDependencyDialog(protocolName, referencingScripts)
        {
            Owner = Window.GetWindow(this)
        };
        dialog.ShowDialog();
        return Task.FromResult(dialog.SelectedAction);
    }

    private Task<bool> OnDeleteInterceptRequested(string protocolName, List<string> referencingScripts)
    {
        var dialog = new ProtocolDeleteDependencyDialog(protocolName, referencingScripts)
        {
            Owner = Window.GetWindow(this)
        };
        return Task.FromResult(dialog.ShowDialog() == true);
    }

    private void ListBox_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is ListBox listBox && listBox.ContextMenu != null)
        {
            listBox.ContextMenu.Placement = PlacementMode.MousePoint;
            listBox.ContextMenu.HorizontalOffset = 0;
        }
    }

    private void ProtocolList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is ProtocolParserViewModel vm && vm.SelectedDefinition != null)
        {
            if (vm.IsEditing && vm.IsDirty)
            {
                var result = MessageBox.Show(Window.GetWindow(this),
                    "当前编辑已修改，是否放弃修改并切换？",
                    "确认",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);

                if (result == MessageBoxResult.Yes)
                {
                    vm.ForceEditDefinitionCommand.Execute(vm.SelectedDefinition);
                }
                return;
            }

            vm.DoubleClickDefinitionCommand.Execute(null);
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ProtocolParserViewModel vm) return;

        if (vm.IsDirty)
        {
            var result = MessageBox.Show(Window.GetWindow(this),
                "当前编辑已修改，确定放弃修改？",
                "确认",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (result != MessageBoxResult.Yes)
                return;
        }

        vm.CancelEditCommand.Execute(null);
    }

    private void EditingPanel_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (DataContext is ProtocolParserViewModel vm && vm.IsEditing)
        {
            vm.MarkDirty();
        }
    }
}

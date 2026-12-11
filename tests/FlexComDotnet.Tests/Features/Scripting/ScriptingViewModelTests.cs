using FlexComDotnet.Core.Features.Scripting.Models;
using FlexComDotnet.Core.Features.Scripting.Services;
using FlexComDotnet.Core.Features.Scripting.ViewModels;
using FlexComDotnet.Core.Features.Serial.Models;
using FlexComDotnet.Core.Features.Serial.Services;
using FluentAssertions;
using Moq;

namespace FlexComDotnet.Tests.Features.Scripting;

/// <summary>
/// 脚本 ViewModel 测试
/// </summary>
public class ScriptingViewModelTests : IDisposable
{
    private readonly Mock<IScriptEngine> _mockEngine;
    private readonly Mock<IScriptManager> _mockManager;
    private readonly Mock<IScriptApiBridge> _mockBridge;
    private readonly ScriptingViewModel _viewModel;

    public ScriptingViewModelTests()
    {
        _mockEngine = new Mock<IScriptEngine>();
        _mockManager = new Mock<IScriptManager>();
        _mockBridge = new Mock<IScriptApiBridge>();

        _mockEngine.Setup(e => e.State).Returns(ScriptState.Idle);
        _mockManager.Setup(m => m.GetAllScripts()).Returns([]);
        _mockManager.Setup(m => m.GetDefaultTemplate()).Returns("-- default template");

        _viewModel = new ScriptingViewModel(
            _mockEngine.Object,
            _mockManager.Object,
            _mockBridge.Object);
    }

    public void Dispose()
    {
        _viewModel.Dispose();
        GC.SuppressFinalize(this);
    }

    #region 初始化测试

    [Fact]
    public void RefreshSavedScript_ShouldUpdatePreviewWithoutOverwritingDirtyBuffer()
    {
        _mockManager.Setup(m => m.ReadSnapshot("1")).Returns(new ScriptSnapshot("1", "one", "", "original", "v1"));
        _viewModel.SelectedScript = new ScriptFileInfo { Id = "1" };
        _mockManager.Setup(m => m.ReadSnapshot("1")).Returns(new ScriptSnapshot("1", "one", "", "saved in document", "v1"));
        _viewModel.RefreshSavedScript("1");
        _viewModel.EditorContent.Should().Be("saved in document");
        _viewModel.IsEditorDirty.Should().BeFalse();
        _viewModel.EditorContent = "local draft";
        _viewModel.RefreshSavedScript("1");
        _viewModel.EditorContent.Should().Be("local draft");
    }

    [Fact]
    public void SaveScript_WhenWriteFails_ShouldKeepDirtyDraft()
    {
        _mockManager.Setup(m => m.ReadSnapshot("1")).Returns(new ScriptSnapshot("1", "one", "", "saved", "v1"));
        _viewModel.SelectedScript = new ScriptFileInfo { Id = "1", Name = "one" };
        _viewModel.EditorContent = "draft";
        _viewModel.SaveScriptCommand.Execute(null);
        _viewModel.IsEditorDirty.Should().BeTrue();
        _viewModel.StatusText.Should().Contain("失败");
    }

    [Fact]
    public void SelectScript_ShouldRetainUnsavedDraftWhenSwitchingBack()
    {
        _mockManager.Setup(m => m.ReadSnapshot("1")).Returns(new ScriptSnapshot("1", "one", "", "saved", "v1"));
        var first = new ScriptFileInfo { Id = "1", Name = "one" };
        _viewModel.SelectedScript = first;
        _viewModel.EditorContent = "draft";
        _viewModel.SelectedScript = new ScriptFileInfo { Id = "2", Name = "two" };
        _viewModel.SelectedScript = first;
        _viewModel.EditorContent.Should().Be("draft");
        _viewModel.IsEditorDirty.Should().BeTrue();
    }

    [Fact]
    public void Constructor_ShouldLoadScriptList()
    {
        _mockManager.Verify(m => m.GetAllScripts(), Times.Once);
    }

    [Fact]
    public void Constructor_ShouldInitializeWithIdleState()
    {
        _viewModel.IsRunning.Should().BeFalse();
    }

    [Fact]
    public void Constructor_ShouldHaveEmptyEditor()
    {
        _viewModel.EditorContent.Should().BeEmpty();
    }

    [Fact]
    public void Constructor_ShouldHaveEmptyLogs()
    {
        _viewModel.LogEntries.Should().BeEmpty();
    }

    #endregion

    #region 脚本列表管理测试

    [Fact]
    public void CreateNewScript_ShouldCallManager()
    {
        _mockManager.Setup(m => m.CreateScript(It.IsAny<string>(), It.IsAny<string?>()))
            .Returns(new ScriptFileInfo { Id = "1", Name = "new_script", FilePath = "new_script.lua" });

        _viewModel.NewScriptName = "new_script";
        _viewModel.CreateNewScriptCommand.Execute(null);

        _mockManager.Verify(m => m.CreateScript("new_script", It.IsAny<string?>()), Times.Once);
    }

    [Fact]
    public void CreateNewScript_EmptyName_ShouldNotCreate()
    {
        _viewModel.NewScriptName = "";
        _viewModel.CreateNewScriptCommand.Execute(null);

        _mockManager.Verify(m => m.CreateScript(It.IsAny<string>(), It.IsAny<string?>()), Times.Never);
    }

    [Fact]
    public void DeleteScript_ShouldCallManager()
    {
        var scriptInfo = new ScriptFileInfo { Id = "1", Name = "to_delete" };
        _mockManager.Setup(m => m.DeleteScript("1")).Returns(true);

        _viewModel.SelectedScript = scriptInfo;
        _viewModel.DeleteScriptCommand.Execute(null);

        _mockManager.Verify(m => m.DeleteScript("1"), Times.Once);
    }

    [Fact]
    public void SelectScript_ShouldLoadContent()
    {
        var scriptInfo = new ScriptFileInfo { Id = "1", Name = "script1" };
        _mockManager.Setup(m => m.ReadSnapshot("1")).Returns(new ScriptSnapshot("1", "one", "", "print('hello')", "v1"));

        _viewModel.SelectedScript = scriptInfo;

        _viewModel.EditorContent.Should().Be("print('hello')");
    }

    #endregion

    #region 脚本执行测试

    [Fact]
    public async Task RunScript_ShouldCallEngine()
    {
        _mockEngine.Setup(e => e.ExecuteAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ScriptExecutionResult.Succeeded(100));

        var scriptInfo = new ScriptFileInfo { Id = "1", Name = "run_test" };
        _mockManager.Setup(m => m.ReadSnapshot("1")).Returns(new ScriptSnapshot("1", "one", "", "x = 1", "v1"));
        _viewModel.SelectedScript = scriptInfo;

        _viewModel.RunScriptCommand.Execute(null);

        // 让异步操作完成
        await Task.Delay(100);

        _mockEngine.Verify(e => e.ExecuteAsync(
            "x = 1",
            "run_test",
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public void StopScript_ShouldCallEngine()
    {
        _viewModel.StopScriptCommand.Execute(null);

        _mockEngine.Verify(e => e.Stop(), Times.Once);
    }

    #endregion

    #region 保存脚本测试

    [Fact]
    public void SaveScript_ShouldCallManager()
    {
        var scriptInfo = new ScriptFileInfo { Id = "1", Name = "save_test" };
        _mockManager.Setup(m => m.ReadSnapshot("1")).Returns(new ScriptSnapshot("1", "one", "", "original", "v1"));
        _mockManager.Setup(m => m.ChangeScript("1", "v1", It.IsAny<string>(), null, null, false)).Returns(new ScriptChangeResult("saved", "1", "v2"));

        _viewModel.SelectedScript = scriptInfo;
        _viewModel.EditorContent = "updated content";
        _viewModel.SaveScriptCommand.Execute(null);

        _mockManager.Verify(m => m.ChangeScript("1", "v1", "updated content", null, null, false), Times.Once);
    }

    [Fact]
    public void SaveScript_NoSelection_ShouldNotCall()
    {
        _viewModel.SelectedScript = null;
        _viewModel.SaveScriptCommand.Execute(null);

        _mockManager.Verify(m => m.SaveScriptContent(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    #endregion

    #region 日志测试

    [Fact]
    public void LogOutput_ShouldAddToLogEntries()
    {
        var logEntry = new ScriptLogEntry
        {
            Message = "test log",
            Level = ScriptLogLevel.Info,
            ScriptName = "test"
        };

        _mockEngine.Raise(e => e.LogOutput += null, this, logEntry);

        _viewModel.LogEntries.Should().HaveCount(1);
        _viewModel.LogEntries[0].Message.Should().Be("test log");
    }

    [Fact]
    public void ClearLogs_ShouldEmptyLogEntries()
    {
        var logEntry = new ScriptLogEntry { Message = "to_clear" };
        _mockEngine.Raise(e => e.LogOutput += null, this, logEntry);

        _viewModel.ClearLogsCommand.Execute(null);

        _viewModel.LogEntries.Should().BeEmpty();
    }

    #endregion

    #region 状态同步测试

    [Fact]
    public void StateChanged_Running_ShouldUpdateIsRunning()
    {
        _mockEngine.Raise(e => e.StateChanged += null, this, ScriptState.Running);

        _viewModel.IsRunning.Should().BeTrue();
    }

    [Fact]
    public void StateChanged_Idle_ShouldUpdateIsRunning()
    {
        _mockEngine.Raise(e => e.StateChanged += null, this, ScriptState.Running);
        _mockEngine.Raise(e => e.StateChanged += null, this, ScriptState.Idle);

        _viewModel.IsRunning.Should().BeFalse();
    }

    [Fact]
    public void StateChanged_ShouldUpdateStatusText()
    {
        _mockEngine.Raise(e => e.StateChanged += null, this, ScriptState.Running);

        _viewModel.StatusText.Should().NotBeNullOrEmpty();
    }

    #endregion

    #region ErrorOccurred 测试

    [Fact]
    public void ErrorOccurred_ShouldAddErrorLog()
    {
        _mockEngine.Raise(e => e.ErrorOccurred += null, this, "script error");

        _viewModel.LogEntries.Should().Contain(e => e.Level == ScriptLogLevel.Error);
    }

    #endregion
}

/// <summary>
/// 脚本 Hook 配置持久化测试
/// </summary>
public class ScriptingViewModelHookPersistenceTests : IDisposable
{
    private readonly Mock<IScriptEngine> _mockEngine;
    private readonly Mock<IScriptManager> _mockManager;
    private readonly Mock<IScriptApiBridge> _mockBridge;
    private readonly Mock<IScriptHookService> _mockHookService;
    private readonly Mock<IConfigurationService> _mockConfigService;
    private readonly ScriptingViewModel _viewModel;

    public ScriptingViewModelHookPersistenceTests()
    {
        _mockEngine = new Mock<IScriptEngine>();
        _mockManager = new Mock<IScriptManager>();
        _mockBridge = new Mock<IScriptApiBridge>();
        _mockHookService = new Mock<IScriptHookService>();
        _mockConfigService = new Mock<IConfigurationService>();

        _mockEngine.Setup(e => e.State).Returns(ScriptState.Idle);
        _mockManager.Setup(m => m.GetAllScripts()).Returns([]);

        var defaultSettings = new ScriptHookSettings();
        _mockHookService.Setup(h => h.Settings).Returns(defaultSettings);
        _mockConfigService.Setup(c => c.Load()).Returns(new AppConfig());

        _viewModel = new ScriptingViewModel(
            _mockEngine.Object,
            _mockManager.Object,
            _mockBridge.Object,
            _mockHookService.Object,
            null,
            _mockConfigService.Object);
    }

    public void Dispose()
    {
        _viewModel.Dispose();
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void Constructor_ShouldLoadHookSettingsFromConfig()
    {
        // Arrange
        var config = new AppConfig
        {
            ScriptHookConfig = new ScriptHookConfig
            {
                RxPreProcessorScriptId = "script-rx",
                TxPostProcessorScriptId = "script-tx",
                ReplyScriptId = "script-reply"
            }
        };
        _mockConfigService.Setup(c => c.Load()).Returns(config);

        var settings = new ScriptHookSettings
        {
            RxPreProcessor = new HookConfig { ScriptId = "script-rx" },
            TxPostProcessor = new HookConfig { ScriptId = "script-tx" },
            Reply = new HookConfig { ScriptId = "script-reply" }
        };
        _mockHookService.Setup(h => h.Settings).Returns(settings);

        // Act
        var vm = new ScriptingViewModel(
            _mockEngine.Object, _mockManager.Object, _mockBridge.Object,
            _mockHookService.Object, null, _mockConfigService.Object);

        // Assert
        vm.RxHookScriptId.Should().Be("script-rx");
        vm.TxHookScriptId.Should().Be("script-tx");
        vm.ReplyHookScriptId.Should().Be("script-reply");
        vm.RxHookEnabled.Should().BeFalse();
        vm.TxHookEnabled.Should().BeFalse();
        vm.ReplyHookEnabled.Should().BeFalse();

        vm.Dispose();
    }

    [Fact]
    public void SetRxHookScriptId_ShouldPersistToConfig()
    {
        _viewModel.RxHookScriptId = "new-script";

        _mockConfigService.Verify(c => c.Save(It.Is<AppConfig>(
            a => a.ScriptHookConfig.RxPreProcessorScriptId == "new-script")), Times.Once);
    }

    [Fact]
    public void SetTxHookScriptId_ShouldPersistToConfig()
    {
        _viewModel.TxHookScriptId = "new-tx-script";

        _mockConfigService.Verify(c => c.Save(It.Is<AppConfig>(
            a => a.ScriptHookConfig.TxPostProcessorScriptId == "new-tx-script")), Times.Once);
    }

    [Fact]
    public void SetReplyHookScriptId_ShouldPersistToConfig()
    {
        _viewModel.ReplyHookScriptId = "new-reply-script";

        _mockConfigService.Verify(c => c.Save(It.Is<AppConfig>(
            a => a.ScriptHookConfig.ReplyScriptId == "new-reply-script")), Times.Once);
    }

    [Fact]
    public void SetHookEnabled_ShouldNotPersist()
    {
        _viewModel.RxHookEnabled = true;
        _viewModel.TxHookEnabled = true;
        _viewModel.ReplyHookEnabled = true;

        // 启用状态不应触发 Save
        _mockConfigService.Verify(c => c.Save(It.IsAny<AppConfig>()), Times.Never);
    }

    [Fact]
    public void DeleteScript_WithHookBinding_UserConfirms_ShouldClearBinding()
    {
        var script = new ScriptFileInfo { Id = "bound-script", Name = "test" };
        _mockManager.Setup(m => m.DeleteScript("bound-script")).Returns(true);
        _viewModel.RxHookScriptId = "bound-script";
        _viewModel.RxHookEnabled = true;
        _viewModel.SelectedScript = script;

        // 用户确认删除
        _viewModel.ConfirmAction = _ => true;
        _viewModel.DeleteScriptCommand.Execute(null);

        _viewModel.RxHookScriptId.Should().BeNull();
        _viewModel.RxHookEnabled.Should().BeFalse();
        _mockManager.Verify(m => m.DeleteScript("bound-script"), Times.Once);
    }

    [Fact]
    public void FailedManualDeletionKeepsActiveBinding()
    {
        _viewModel.RxHookScriptId = "busy";
        _viewModel.RxHookEnabled = true;
        _viewModel.SelectedScript = new ScriptFileInfo { Id = "busy" };
        _viewModel.ConfirmAction = _ => true;
        _mockManager.Setup(m => m.DeleteScript("busy")).Returns(false);
        _viewModel.DeleteScriptCommand.Execute(null);
        Assert.Equal("busy", _viewModel.RxHookScriptId);
        Assert.True(_viewModel.RxHookEnabled);
        Assert.Equal("busy", _viewModel.SelectedScript?.Id);
    }

    [Fact]
    public void DeleteScript_WithHookBinding_UserCancels_ShouldNotDelete()
    {
        var script = new ScriptFileInfo { Id = "bound-script", Name = "test" };
        _viewModel.RxHookScriptId = "bound-script";
        _viewModel.SelectedScript = script;

        // 用户取消删除
        _viewModel.ConfirmAction = _ => false;
        _viewModel.DeleteScriptCommand.Execute(null);

        _viewModel.RxHookScriptId.Should().Be("bound-script");
        _mockManager.Verify(m => m.DeleteScript(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public void DeleteScript_WithMultipleHookBindings_ShouldClearAll()
    {
        var script = new ScriptFileInfo { Id = "multi-hook", Name = "multi" };
        _mockManager.Setup(m => m.DeleteScript("multi-hook")).Returns(true);
        _viewModel.RxHookScriptId = "multi-hook";
        _viewModel.TxHookScriptId = "multi-hook";
        _viewModel.ReplyHookScriptId = "multi-hook";
        _viewModel.RxHookEnabled = true;
        _viewModel.TxHookEnabled = true;
        _viewModel.SelectedScript = script;

        _viewModel.ConfirmAction = _ => true;
        _viewModel.DeleteScriptCommand.Execute(null);

        _viewModel.RxHookScriptId.Should().BeNull();
        _viewModel.TxHookScriptId.Should().BeNull();
        _viewModel.ReplyHookScriptId.Should().BeNull();
        _viewModel.RxHookEnabled.Should().BeFalse();
        _viewModel.TxHookEnabled.Should().BeFalse();
    }

    [Fact]
    public void DeleteScript_WithoutHookBinding_ShouldDeleteDirectly()
    {
        var script = new ScriptFileInfo { Id = "unbound", Name = "unbound" };
        _mockManager.Setup(m => m.DeleteScript("unbound")).Returns(true);
        _viewModel.SelectedScript = script;

        // 无 hook 绑定时不应询问确认
        var confirmCalled = false;
        _viewModel.ConfirmAction = _ => { confirmCalled = true; return true; };
        _viewModel.DeleteScriptCommand.Execute(null);

        confirmCalled.Should().BeFalse();
        _mockManager.Verify(m => m.DeleteScript("unbound"), Times.Once);
    }
}

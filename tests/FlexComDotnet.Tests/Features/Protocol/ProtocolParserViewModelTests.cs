using FlexComDotnet.Core.Features.Checksum.Services;
using FlexComDotnet.Core.Features.Protocol.Models;
using FlexComDotnet.Core.Features.Protocol.Services;
using FlexComDotnet.Core.Features.Protocol.ViewModels;
using FlexComDotnet.Core.Features.Scripting.Models;
using FlexComDotnet.Core.Features.Scripting.Services;
using FlexComDotnet.Core.Features.Serial.Models;
using FlexComDotnet.Core.Features.Serial.Services;
using FluentAssertions;
using Moq;

namespace FlexComDotnet.Tests.Features.Protocol;

public class ProtocolParserViewModelTests
{
    private readonly IChecksumService _checksumService = new ChecksumService();
    private readonly Mock<IConfigurationService> _mockConfigService;

    public ProtocolParserViewModelTests()
    {
        _mockConfigService = new Mock<IConfigurationService>();
        _mockConfigService.Setup(c => c.Load()).Returns(new AppConfig());
        _mockConfigService.Setup(c => c.Save(It.IsAny<AppConfig>())).Returns(true);
    }

    [Fact]
    public async Task SaveDefinition_WhenPersistenceFails_ShouldKeepDraftAndRegisteredDefinition()
    {
        var service = new ProtocolParserService(_checksumService);
        var original = new FrameDefinition { Name = "Existing", Header = "AA" };
        service.RegisterDefinition(original);
        var vm = CreateViewModel(service);
        vm.SelectedDefinition = original;
        vm.EditDefinitionCommand.Execute(null);
        vm.EditingDefinition.Header = "BB";
        vm.MarkDirty();
        _mockConfigService.Setup(c => c.Save(It.IsAny<AppConfig>())).Returns(false);
        await vm.SaveDefinitionCommand.ExecuteAsync(null);
        vm.IsDirty.Should().BeTrue();
        vm.IsEditing.Should().BeTrue();
        vm.StatusMessage.Should().Contain("失败");
        service.GetAllDefinitions().Single().Header.Should().Be("AA");
    }

    private ProtocolParserViewModel CreateViewModel(
        IProtocolParserService? parserService = null,
        IScriptManager? scriptManager = null)
    {
        parserService ??= new ProtocolParserService(_checksumService);
        return new ProtocolParserViewModel(parserService, _mockConfigService.Object, scriptManager);
    }

    #region 依赖检查测试

    [Fact]
    public async Task SaveDefinition_WithScriptReference_ShouldTriggerSaveIntercept()
    {
        var protocolService = new ProtocolParserService(_checksumService);
        var mockScriptManager = new Mock<IScriptManager>();

        var scriptInfo = new ScriptFileInfo
        {
            Id = "script1",
            Name = "MyScript",
            FilePath = "scripts/myscript.lua"
        };

        mockScriptManager.Setup(m => m.GetAllScripts()).Returns([scriptInfo]);
        mockScriptManager.Setup(m => m.ReadScriptContent("script1"))
            .Returns("local result = FCom.parse('TestProto', data)");

        var vm = CreateViewModel(protocolService, mockScriptManager.Object);

        bool interceptCalled = false;
        string? interceptedProtocolName = null;
        List<string>? interceptedScripts = null;

        vm.SaveInterceptRequested += (protocolName, scripts) =>
        {
            interceptCalled = true;
            interceptedProtocolName = protocolName;
            interceptedScripts = scripts;
            return Task.FromResult(ProtocolSaveAction.Cancel);
        };

        // Start editing
        vm.NewDefinitionCommand.Execute(null);
        vm.EditingDefinition.Name = "TestProto";

        // Try to save
        await vm.SaveDefinitionCommand.ExecuteAsync(null);

        interceptCalled.Should().BeTrue();
        interceptedProtocolName.Should().Be("TestProto");
        interceptedScripts.Should().Contain("MyScript");
    }

    [Fact]
    public async Task SaveDefinition_WithScriptReference_CancelAction_ShouldNotSave()
    {
        var protocolService = new ProtocolParserService(_checksumService);
        var mockScriptManager = new Mock<IScriptManager>();

        var scriptInfo = new ScriptFileInfo
        {
            Id = "script1",
            Name = "MyScript",
            FilePath = "scripts/myscript.lua"
        };

        mockScriptManager.Setup(m => m.GetAllScripts()).Returns([scriptInfo]);
        mockScriptManager.Setup(m => m.ReadScriptContent("script1"))
            .Returns("FCom.parse('TestProto', data)");

        var vm = CreateViewModel(protocolService, mockScriptManager.Object);

        vm.SaveInterceptRequested += (_, _) =>
            Task.FromResult(ProtocolSaveAction.Cancel);

        vm.NewDefinitionCommand.Execute(null);
        vm.EditingDefinition.Name = "TestProto";

        await vm.SaveDefinitionCommand.ExecuteAsync(null);

        vm.StatusMessage.Should().Contain("取消");
        vm.IsEditing.Should().BeTrue();
    }

    [Fact]
    public async Task SaveDefinition_WithScriptReference_ForceSave_ShouldSave()
    {
        var protocolService = new ProtocolParserService(_checksumService);
        var mockScriptManager = new Mock<IScriptManager>();

        var scriptInfo = new ScriptFileInfo
        {
            Id = "script1",
            Name = "MyScript",
            FilePath = "scripts/myscript.lua"
        };

        mockScriptManager.Setup(m => m.GetAllScripts()).Returns([scriptInfo]);
        mockScriptManager.Setup(m => m.ReadScriptContent("script1"))
            .Returns("FCom.parse('TestProto', data)");

        var vm = CreateViewModel(protocolService, mockScriptManager.Object);

        vm.SaveInterceptRequested += (_, _) =>
            Task.FromResult(ProtocolSaveAction.ForceSave);

        vm.NewDefinitionCommand.Execute(null);
        vm.EditingDefinition.Name = "TestProto";

        await vm.SaveDefinitionCommand.ExecuteAsync(null);

        vm.StatusMessage.Should().Contain("已保存");
        vm.IsEditing.Should().BeFalse();
    }

    [Fact]
    public async Task SaveDefinition_WithNoScriptReferences_ShouldSaveDirectly()
    {
        var protocolService = new ProtocolParserService(_checksumService);
        var mockScriptManager = new Mock<IScriptManager>();

        mockScriptManager.Setup(m => m.GetAllScripts()).Returns([]);

        var vm = CreateViewModel(protocolService, mockScriptManager.Object);

        bool interceptCalled = false;
        vm.SaveInterceptRequested += (_, _) =>
        {
            interceptCalled = true;
            return Task.FromResult(ProtocolSaveAction.Cancel);
        };

        vm.NewDefinitionCommand.Execute(null);
        vm.EditingDefinition.Name = "SafeProto";

        await vm.SaveDefinitionCommand.ExecuteAsync(null);

        interceptCalled.Should().BeFalse();
        vm.StatusMessage.Should().Contain("已保存");
    }

    [Fact]
    public async Task DeleteDefinition_WithScriptReference_ShouldTriggerDeleteIntercept()
    {
        var protocolService = new ProtocolParserService(_checksumService);
        protocolService.RegisterDefinition(new FrameDefinition { Name = "ToDelete" });

        var mockScriptManager = new Mock<IScriptManager>();
        var scriptInfo = new ScriptFileInfo
        {
            Id = "s1",
            Name = "RefScript",
            FilePath = "scripts/ref.lua"
        };

        mockScriptManager.Setup(m => m.GetAllScripts()).Returns([scriptInfo]);
        mockScriptManager.Setup(m => m.ReadScriptContent("s1"))
            .Returns("FCom.parse('ToDelete', hex)");

        var vm = CreateViewModel(protocolService, mockScriptManager.Object);
        vm.SelectedDefinition = protocolService.GetAllDefinitions().First();

        bool interceptCalled = false;
        vm.DeleteInterceptRequested += (protocolName, scripts) =>
        {
            interceptCalled = true;
            return Task.FromResult(false); // deny deletion
        };

        await vm.DeleteDefinitionCommand.ExecuteAsync(null);

        interceptCalled.Should().BeTrue();
        vm.StatusMessage.Should().Contain("取消");
    }

    [Fact]
    public async Task DeleteDefinition_WithNoScriptReferences_ShouldDeleteDirectly()
    {
        var protocolService = new ProtocolParserService(_checksumService);
        protocolService.RegisterDefinition(new FrameDefinition { Name = "SafeDelete" });

        var mockScriptManager = new Mock<IScriptManager>();
        mockScriptManager.Setup(m => m.GetAllScripts()).Returns([]);

        var vm = CreateViewModel(protocolService, mockScriptManager.Object);
        vm.SelectedDefinition = protocolService.GetAllDefinitions().First();

        bool interceptCalled = false;
        vm.DeleteInterceptRequested += (_, _) =>
        {
            interceptCalled = true;
            return Task.FromResult(false);
        };

        await vm.DeleteDefinitionCommand.ExecuteAsync(null);

        interceptCalled.Should().BeFalse();
        vm.StatusMessage.Should().Contain("已删除");
    }

    #endregion

    #region 基础操作测试

    [Theory]
    [InlineData(ProtocolType.Generic, "新命令格式")]
    [InlineData(ProtocolType.Dlt645, "DL/T 645-2007 命令格式")]
    [InlineData(ProtocolType.ModbusRtu, "Modbus-RTU 命令格式")]
    public void CreateNew_ShouldDistinguishCommandFormatNameFromProtocol(ProtocolType protocol, string formatName)
    {
        var vm = CreateViewModel();
        var create = protocol switch
        {
            ProtocolType.Dlt645 => vm.NewDlt645DefinitionCommand,
            ProtocolType.ModbusRtu => vm.NewModbusRtuDefinitionCommand,
            _ => vm.NewDefinitionCommand
        };

        create.Execute(null);

        vm.IsEditing.Should().BeTrue();
        vm.EditingDefinition.ProtocolType.Should().Be(protocol);
        vm.EditingDefinition.Name.Should().Be(formatName);
        vm.StatusMessage.Should().Contain("命令格式");
    }

    [Fact]
    public async Task CreateNew_WhenProtocolAlreadyHasDefaultFormat_ShouldKeepBothFormats()
    {
        var vm = CreateViewModel();
        vm.NewModbusRtuDefinitionCommand.Execute(null);
        await vm.SaveDefinitionCommand.ExecuteAsync(null);

        vm.NewModbusRtuDefinitionCommand.Execute(null);
        await vm.SaveDefinitionCommand.ExecuteAsync(null);

        vm.Definitions.Select(d => d.Name).Should().BeEquivalentTo("Modbus-RTU 命令格式", "Modbus-RTU 命令格式 2");
        vm.Definitions.Should().OnlyContain(d => d.ProtocolType == ProtocolType.ModbusRtu);
    }

    [Fact]
    public void CancelEdit_ShouldExitEditingMode()
    {
        var vm = CreateViewModel();

        vm.NewDefinitionCommand.Execute(null);
        vm.IsEditing.Should().BeTrue();

        vm.CancelEditCommand.Execute(null);
        vm.IsEditing.Should().BeFalse();
    }

    #endregion
}

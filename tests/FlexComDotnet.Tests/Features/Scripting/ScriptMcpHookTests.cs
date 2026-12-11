using FlexComDotnet.Core.Features.Scripting.Models;
using FlexComDotnet.Core.Features.Scripting.Services;
using FlexComDotnet.Features.Scripting;
using Moq;

namespace FlexComDotnet.Tests.Features.Scripting;

public class ScriptMcpHookTests
{
    [Fact]
    public async Task FailedDeleteRollsBackBindingsAndSimulatedFrameUsesOriginalSource()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var config = Path.Combine(dir.FullName, "config.json");
            var manager = new ScriptManager(Path.Combine(dir.FullName, "scripts"), config);
            var script = manager.CreateScript("rx", "function onReceive(data) return data end");
            var configText = System.Text.Json.JsonSerializer.Serialize(new { scriptHookConfig = new { rxPreProcessorScriptId = script.Id }, other = 42 });
            File.WriteAllText(config, configText);
            using var hooks = new ScriptHookService(manager, Mock.Of<IScriptApiBridge>(), Mock.Of<IScriptEngine>(),
                Mock.Of<FlexComDotnet.Core.Features.Serial.Services.ISerialPortService>());
            hooks.SetHookScript(HookType.RxPreProcessor, script.Id);
            hooks.SetHookEnabled(HookType.RxPreProcessor, true);
            var workspace = new ScriptMcpWorkspace(manager, hooks);
            var version = manager.ReadSnapshot(script.Id)!.Version;
            Assert.Equal("active_hook", workspace.Apply(new(Guid.NewGuid(), "write", script.Id, version, Content: "invalid")).Status);
            var frame = await hooks.ExecuteRxPreProcessorAsync([17, 34]);
            Assert.True(frame.Success, frame.ErrorMessage);
            Assert.Equal(new byte[] { 17, 34 }, frame.ProcessedData);
            var delete = new ScriptMutation(Guid.NewGuid(), "delete", script.Id, version);
            workspace.Apply(delete);
            using (File.Open(config, FileMode.Open, FileAccess.Read, FileShare.Read))
                Assert.True(Record.Exception(() => workspace.ResolveDeletion(delete.OperationId, true)) is IOException or UnauthorizedAccessException);
            Assert.Equal(script.Id, hooks.Settings.RxPreProcessor.ScriptId);
            Assert.Equal(configText, File.ReadAllText(config));
            Assert.NotNull(manager.ReadSnapshot(script.Id));
            Assert.Equal("deleted", workspace.ResolveDeletion(delete.OperationId, true).Status);
            Assert.Null(hooks.Settings.RxPreProcessor.ScriptId);
            Assert.DoesNotContain(script.Id, File.ReadAllText(config));
            Assert.Null(new ScriptManager(manager.ScriptsDirectory, config).ReadSnapshot(script.Id));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void ActiveHookAndPendingDeletionAreRechecked()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var manager = new ScriptManager(dir.FullName);
            var script = manager.CreateScript("rx", "function onReceive(data) return data end");
            var hooks = new Mock<IScriptHookService>();
            var settings = new ScriptHookSettings();
            hooks.SetupGet(h => h.Settings).Returns(settings);
            settings.RxPreProcessor.ScriptId = script.Id;
            settings.RxPreProcessor.IsEnabled = true;
            var workspace = new ScriptMcpWorkspace(manager, hooks.Object);
            var change = new ScriptMutation(Guid.NewGuid(), "write", script.Id, manager.ReadSnapshot(script.Id)!.Version, Content: "wrong");
            Assert.Equal("active_hook", workspace.Apply(change).Status);
            var delete = new ScriptMutation(Guid.NewGuid(), "delete", script.Id, change.Version);
            Assert.Equal("pending_confirmation", workspace.Apply(delete).Status);
            settings.Reply.ScriptId = script.Id;
            Assert.Equal("confirmation_invalid", workspace.ResolveDeletion(delete.OperationId, true).Status);
            Assert.NotNull(manager.ReadSnapshot(script.Id));
            delete = delete with { OperationId = Guid.NewGuid() };
            workspace.Apply(delete);
            Assert.Equal("cancelled", workspace.ResolveDeletion(delete.OperationId, false).Status);
            Assert.Equal("cancelled", workspace.Apply(delete).Status);
        }
        finally { dir.Delete(true); }
    }
}

using FlexComDotnet.Core.Features.Scripting.Models;
using FlexComDotnet.Core.Features.Scripting.Services;
using FlexComDotnet.Core.Features.Scripting.ViewModels;
using FlexComDotnet.Features.Scripting;
using Moq;

namespace FlexComDotnet.Tests.Features.Scripting;

public class ScriptEditorSyncTests
{
    [Fact]
    public void HiddenDraftProtectsSavedFileAndCleanPagesRefresh()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var manager = new ScriptManager(dir.FullName);
            var library = new ScriptMcpWorkspace(manager);
            var first = manager.CreateScript("first", "saved");
            var other = manager.CreateScript("second", "");
            using var editor = new ScriptingViewModel(Mock.Of<IScriptEngine>(), manager, Mock.Of<IScriptApiBridge>());
            library.Attach(editor);
            editor.SelectedScript = first;
            var request = new ScriptMutation(Guid.NewGuid(), "write", first.Id, manager.ReadSnapshot(first.Id)!.Version, Content: "remote");
            Assert.Equal("saved", library.Apply(request).Status);
            Assert.Equal("remote", editor.EditorContent);
            editor.EditorContent = "draft";
            editor.SelectedScript = other;
            var next = request with { OperationId = Guid.NewGuid(), Version = manager.ReadSnapshot(first.Id)!.Version };
            Assert.Equal("draft_conflict", library.Apply(next).Status);
            editor.SelectedScript = first;
            Assert.Equal("draft", editor.EditorContent);
        }
        finally { dir.Delete(true); }
    }
}

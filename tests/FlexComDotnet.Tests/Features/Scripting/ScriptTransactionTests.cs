using FlexComDotnet.Core.Features.Scripting.Services;

namespace FlexComDotnet.Tests.Features.Scripting;

public class ScriptTransactionTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory();

    [Fact]
    public void ConcurrentWritersOnlyOneCommits()
    {
        var manager = new ScriptManager(_directory.FullName);
        var id = manager.CreateScript("same", "old").Id;
        var revision = manager.ReadSnapshot(id)!.Version;
        var results = new[] { "one", "two" }.AsParallel().Select(content =>
            manager.ChangeScript(id, revision, content: content)).ToArray();
        Assert.Single(results, r => r.Status == "saved");
        Assert.Single(results, r => r.Status == "version_conflict");
    }

    [Fact]
    public void LockedIndexLeavesPreviousFileAndVersion()
    {
        var manager = new ScriptManager(_directory.FullName);
        var id = manager.CreateScript("s", "old").Id;
        var before = manager.ReadSnapshot(id)!;
        using (File.Open(Path.Combine(_directory.FullName, "_scripts.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.True(Record.Exception(() => manager.ChangeScript(id, before.Version, content: "new")) is IOException or UnauthorizedAccessException);
        Assert.Equal(before, new ScriptManager(_directory.FullName).ReadSnapshot(id));
    }

    [Fact]
    public void ReopenRollsBackInterruptedWrite()
    {
        var manager = new ScriptManager(_directory.FullName);
        var script = manager.CreateScript("s", "original");
        var index = Path.Combine(_directory.FullName, "_scripts.json");
        var source = Path.Combine(_directory.FullName, script.FilePath);
        var journal = new Dictionary<string, byte[]> { [script.FilePath] = File.ReadAllBytes(source), ["_scripts.json"] = File.ReadAllBytes(index) };
        File.WriteAllBytes(Path.Combine(_directory.FullName, "_pending.json"), System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(journal));
        File.WriteAllText(source, "partial write");
        Assert.Equal("original", new ScriptManager(_directory.FullName).ReadSnapshot(script.Id)!.Content);
    }

    [Fact]
    public void ReplayAndPatchAfterReconnect()
    {
        var manager = new ScriptManager(_directory.FullName);
        var request = new FlexComDotnet.Core.Features.Scripting.Models.ScriptMutation(Guid.NewGuid(), "create", Name: "同名", Content: "甲\r\n乙");
        var result = manager.Apply(request);
        manager = new ScriptManager(_directory.FullName);
        Assert.Equal(result, manager.Apply(request));
        Assert.Equal("operation_mismatch", manager.Apply(request with { Name = "其他" }).Status);
        Assert.Single(manager.GetAllScripts());
        var patch = request with { OperationId = Guid.NewGuid(), Kind = "patch", Id = result.Id, Version = result.Version, Match = "乙", Content = "甲" };
        Assert.Equal("saved", manager.Apply(patch).Status);
        var snapshot = manager.ReadSnapshot(result.Id)!;
        Assert.Equal("甲\r\n甲", snapshot.Content);
        var ambiguous = manager.Apply(patch with { OperationId = Guid.NewGuid(), Match = "甲", Version = snapshot.Version });
        Assert.Equal("match_count", ambiguous.Status);
        Assert.Equal("2", ambiguous.Detail);
        var failedId = Guid.NewGuid();
        var failed = patch with { OperationId = failedId, Match = "不存在", Version = snapshot.Version };
        Assert.Equal("match_count", manager.Apply(failed).Status);
        Assert.Equal("operation_mismatch", manager.Apply(failed with { Kind = "write" }).Status);
        Assert.Equal("match_count", manager.GetOperation(failedId)?.Status);
    }

    [Fact]
    public void SecondManagerCannotOverwriteNewerIndexFromSameLibrary()
    {
        var first = new ScriptManager(_directory.FullName);
        var second = new ScriptManager(_directory.FullName);
        var a = first.CreateScript("a", "one");
        var b = second.CreateScript("b", "two");
        var reopened = new ScriptManager(_directory.FullName);
        Assert.NotNull(reopened.ReadSnapshot(a.Id));
        Assert.NotNull(reopened.ReadSnapshot(b.Id));
    }

    public void Dispose() => _directory.Delete(true);
}

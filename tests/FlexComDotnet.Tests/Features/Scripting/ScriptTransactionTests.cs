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

    public void Dispose() => _directory.Delete(true);
}

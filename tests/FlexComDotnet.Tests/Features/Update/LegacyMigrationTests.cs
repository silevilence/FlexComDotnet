using FlexComDotnet.Core.Features.Scripting.Services;
using FlexComDotnet.Core.Features.Serial.Models;
using FlexComDotnet.Core.Features.Serial.Services;
using FlexComDotnet.Core.Features.Update.Services;
using FluentAssertions;

namespace FlexComDotnet.Tests.Features.Update;

public class LegacyMigrationTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("FlexComMigration-").FullName;
    private string Target => Path.Combine(_root, "Installed");
    private string Backups => Path.Combine(_root, "Backups");
    private string Source => Path.Combine(_root, "旧版 data");
    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static void Seed(string path, string value)
    {
        Directory.CreateDirectory(Path.Combine(path, "logs"));
        File.WriteAllText(Path.Combine(path, "logs", "session.log"), value);
        new JsonConfigurationService(Path.Combine(path, "config.json"))
            .Save(new AppConfig { SerialConfig = { PortName = value } }).Should().BeTrue();
        using var database = new LiteDbCommandStorageService(Path.Combine(path, "commands.db"));
        database.Add(new CommandItem { Name = "查询", Content = value });
        database.Add(new CommandItem { Name = "查询", Content = value });
        new ScriptManager(Path.Combine(path, "scripts")).CreateScript("测试", value);
    }

    [Fact]
    public void Migrate_ShouldBackUpAndReopenActualDataWithoutDuplicatingCommands()
    {
        Seed(Source, "COM23");
        var migration = new LegacyMigration(Target, Backups);
        var backup = migration.Migrate([Source]);
        migration.Migrate([Source]);
        Directory.GetFiles(backup, "session.log", SearchOption.AllDirectories).Should().ContainSingle();
        new JsonConfigurationService(Path.Combine(Target, "config.json")).Load().SerialConfig.PortName.Should().Be("COM23");
        using var database = new LiteDbCommandStorageService(Path.Combine(Target, "commands.db"));
        database.GetAll().Select(c => c.Content).Should().Equal("COM23", "COM23");
        var scripts = new ScriptManager(Path.Combine(Target, "scripts"));
        scripts.ReadScriptContent(scripts.GetAllScripts().Single().Id).Should().Be("COM23");
        File.ReadAllText(Path.Combine(Target, "logs", "session.log")).Should().Be("COM23");
    }

    [Fact]
    public void Migrate_WhenTargetExists_ShouldKeepBothLibrariesAndPreserveExistingSettings()
    {
        Seed(Source, "COM23");
        Seed(Target, "COM12");
        var migration = new LegacyMigration(Target, Backups);
        migration.Migrate([Source]);
        migration.Migrate([Source]);
        new JsonConfigurationService(Path.Combine(Target, "config.json")).Load().SerialConfig.PortName.Should().Be("COM12");
        Directory.GetFiles(Target, "config*.json").Should().HaveCount(2);
        using var database = new LiteDbCommandStorageService(Path.Combine(Target, "commands.db"));
        database.GetAll().Select(c => c.Content).Should().BeEquivalentTo("COM12", "COM12", "COM23", "COM23");
        var scripts = new ScriptManager(Path.Combine(Target, "scripts"));
        scripts.GetAllScripts().Select(s => scripts.ReadScriptContent(s.Id)).Should().BeEquivalentTo("COM12", "COM23");
        Directory.GetFiles(Path.Combine(Target, "logs")).Select(File.ReadAllText).Should().BeEquivalentTo("COM12", "COM23");
    }

    [Fact]
    public void Migrate_WhenConfigurationIsCorrupt_ShouldLeaveBackupAndAllowRetry()
    {
        Seed(Source, "COM23");
        var config = Path.Combine(Source, "config.json");
        var valid = File.ReadAllText(config);
        File.WriteAllText(config, "{");
        var migration = new LegacyMigration(Target, Backups);
        var attempt = () => migration.Migrate([Source]);
        attempt.Should().Throw<System.Text.Json.JsonException>();
        File.ReadAllText(Directory.GetFiles(Backups, "config.json", SearchOption.AllDirectories).Single()).Should().Be("{");
        File.WriteAllText(config, valid);
        attempt.Should().NotThrow();
    }

    [Fact]
    public void Migrate_WhenDatabaseIsOpen_ShouldNotImportUntilReleased()
    {
        Seed(Source, "COM23");
        var migration = new LegacyMigration(Target, Backups);
        var attempt = () => migration.Migrate([Source]);
        using (var database = new LiteDbCommandStorageService(Path.Combine(Source, "commands.db")))
            attempt.Should().Throw<IOException>();
        Directory.Exists(Target).Should().BeFalse();
        attempt.Should().NotThrow();
    }

    [Fact]
    public void FindSources_ShouldPrioritizeExplicitThenPackagePrivateThenOrdinaryAppData()
    {
        var package = Path.Combine(_root, @"Packages\FlexComDotnet_family");
        var cache = Path.Combine(package, @"LocalCache\Local\FlexComDotnet");
        var state = Path.Combine(package, "LocalState");
        var ordinary = Path.Combine(_root, "FlexComDotnet");
        foreach (var path in new[] { Source, cache, state, ordinary }) Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(Source, "config.json"), "{}");
        var sources = LegacyMigration.FindSources(_root, package, null, Source);
        sources.Should().ContainInOrder(Source, cache, state, ordinary);
    }

    [Fact]
    public void Migrate_WhenBackupIsCorruptOrScriptMissing_ShouldNotConfirmMigration()
    {
        Seed(Source, "COM23");
        File.Delete(Directory.GetFiles(Path.Combine(Source, "scripts"), "*.lua").Single());
        Action attempt = () => new LegacyMigration(Target, Backups).Migrate([Source]);
        attempt.Should().Throw<IOException>();
        Directory.GetFiles(Backups, "commands.db", SearchOption.AllDirectories).Should().NotBeEmpty();
    }

    [Fact]
    public void FindSources_WhenExplicitSourceEmpty_ShouldNotImportAnotherProfile()
    {
        Directory.CreateDirectory(Source);
        Seed(Path.Combine(_root, "FlexComDotnet"), "COM99");
        Action discover = () => LegacyMigration.FindSources(_root, null, null, Source).ToList();
        discover.Should().Throw<InvalidDataException>();
    }

    [Theory]
    [InlineData("")]
    [InlineData("LocalState")]
    public void Migrate_WhenDestinationInsidePackage_ShouldRejectBeforeCopy(string subdirectory)
    {
        Seed(Source, "COM23");
        var package = Path.Combine(_root, "package");
        var migration = new LegacyMigration(Path.Combine(package, subdirectory), Backups);
        Action attempt = () => migration.Migrate([Source], package);
        attempt.Should().Throw<IOException>();
        Directory.Exists(package).Should().BeFalse();
    }

    [Fact]
    public void Migrate_WhenScriptIdConflicts_ShouldKeepBindingToImportedContent()
    {
        Seed(Source, "COM23");
        var library = new ScriptManager(Path.Combine(Source, "scripts"));
        var script = library.GetAllScripts().Single();
        new JsonConfigurationService(Path.Combine(Source, "config.json"))
            .Save(new AppConfig { ScriptHookConfig = { ReplyScriptId = script.Id } }).Should().BeTrue();
        var destination = Directory.CreateDirectory(Path.Combine(Target, "scripts")).FullName;
        File.Copy(Path.Combine(Source, "scripts", "_scripts.json"), Path.Combine(destination, "_scripts.json"));
        File.WriteAllText(Path.Combine(destination, script.FilePath), "other");
        var migration = new LegacyMigration(Target, Backups);
        migration.Migrate([Source]);
        migration.Migrate([Source]);
        var config = new JsonConfigurationService(Path.Combine(Target, "config.json")).Load();
        var merged = new ScriptManager(destination);
        merged.GetAllScripts().Should().HaveCount(2);
        merged.ReadScriptContent(script.Id).Should().Be("other");
        merged.ReadScriptContent(config.ScriptHookConfig.ReplyScriptId!).Should().Be("COM23");
    }
}

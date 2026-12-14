using System.Security.Cryptography;
using System.Text.Json;
using FlexComDotnet.Core.Features.Serial.Models;
using LiteDatabase = LiteDB.LiteDatabase;
using FlexComDotnet.Core.Features.Scripting.Services;
using FlexComDotnet.Core.Features.Serial.Services;

namespace FlexComDotnet.Core.Features.Update.Services;

/// <summary>先完整备份所有来源，再从备份导入。原件始终只读。</summary>
public sealed class LegacyMigration(string target, string backups)
{
    public static IEnumerable<string> FindSources(string local, string? package, string? install, string? explicitPath)
    {
        if (explicitPath != null)
        {
            if (!Directory.Exists(explicitPath)) throw new DirectoryNotFoundException(explicitPath);
            yield return explicitPath;
        }
        if (package != null)
        {
            yield return Path.Combine(package, @"LocalCache\Local\FlexComDotnet");
            yield return Path.Combine(package, @"LocalState\FlexComDotnet");
            yield return Path.Combine(package, "LocalState");
            yield return Path.Combine(package, @"LocalCache\Local");
            yield return Path.Combine(package, "LocalCache");
            yield return Path.Combine(package, @"LocalCache\Local\Microsoft\WritablePackageRoot");
        }
        if (install != null) yield return install;
        yield return Path.Combine(local, "FlexComDotnet");
    }

    public string Migrate(IEnumerable<string> sources)
    {
        var backup = Directory.CreateDirectory(Path.Combine(backups, Guid.NewGuid().ToString("N"))).FullName;
        var snapshots = new List<string>();
        foreach (var source in sources.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var snapshot = Path.Combine(backup, snapshots.Count.ToString());
            foreach (var file in DataFiles(source))
            {
                var copy = Path.Combine(snapshot, Path.GetRelativePath(source, file));
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                if (File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint)) throw new IOException($"不支持链接文件：{file}");
                using var input = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None);
                using (var output = File.Create(copy)) input.CopyTo(output);
                input.Position = 0;
                if (Convert.ToHexString(SHA256.HashData(input)) != Hash(copy)) throw new IOException($"备份校验失败：{file}");
            }
            if (Directory.Exists(snapshot)) snapshots.Add(snapshot);
        }
        if (snapshots.Count == 0) throw new InvalidDataException("没有找到旧版数据。");

        foreach (var snapshot in snapshots)
        {
            var config = Path.Combine(snapshot, "config.json");
            if (File.Exists(config)) new JsonConfigurationService(config).LoadRequired();
            if (File.Exists(Path.Combine(snapshot, "scripts", "_pending.json")))
                throw new InvalidDataException("请先打开旧版完成脚本恢复，再关闭旧版重试。");
        }
        Directory.CreateDirectory(target);
        foreach (var snapshot in snapshots)
        {
            MergeCommands(snapshot);
            MergeScripts(snapshot);
            foreach (var file in DataFiles(snapshot))
            {
                var name = Path.GetRelativePath(snapshot, file);
                if (name is "commands.db" or "commands-log.db" or @"scripts\_scripts.json") continue;
                CopyDistinct(file, Path.Combine(target, name));
            }
        }
        Validate(target);
        return backup;
    }

    private static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static string CopyDistinct(string source, string destination)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var hash = Hash(source);
        var path = destination;
        for (var n = 1; File.Exists(path); n++)
        {
            if (Hash(path) == hash) return path;
            path = Path.Combine(Path.GetDirectoryName(destination)!,
                $"{Path.GetFileNameWithoutExtension(destination)}.msix-{n}{Path.GetExtension(destination)}");
        }
        File.Copy(source, path);
        if (Hash(path) != hash) throw new IOException($"复制校验失败：{path}");
        return path;
    }

    private void MergeScripts(string snapshot)
    {
        var source = Path.Combine(snapshot, "scripts");
        if (!File.Exists(Path.Combine(source, "_scripts.json"))) return;
        var directory = Path.Combine(target, "scripts");
        var existing = new ScriptManager(directory).GetAllScripts().ToList();
        var library = new ScriptManager(source);
        foreach (var script in library.GetAllScripts())
        {
            var file = Path.Combine(source, script.FilePath);
            var copy = CopyDistinct(file, Path.Combine(directory, script.FilePath));
            script.FilePath = Path.GetFileName(copy);
            if (existing.Any(s => s.Id == script.Id && s.FilePath == script.FilePath)) continue;
            if (existing.Any(s => s.Id == script.Id))
            {
                script.Id = Hash(file)[..16] + "-" + script.Id;
                if (existing.Any(s => s.Id == script.Id)) continue;
                script.Name += " (MSIX)";
            }
            existing.Add(script);
        }
        var index = Path.Combine(directory, "_scripts.json");
        File.WriteAllBytes(index + ".tmp", JsonSerializer.SerializeToUtf8Bytes(existing));
        File.Move(index + ".tmp", index, overwrite: true);
    }

    private void MergeCommands(string snapshot)
    {
        var source = Path.Combine(snapshot, "commands.db");
        if (!File.Exists(source)) return;
        // LiteDB can checkpoint its journal on open. Keep the original backup untouched.
        var work = Directory.CreateDirectory(Path.Combine(snapshot, "read")).FullName;
        foreach (var file in Directory.GetFiles(snapshot, "commands*.db"))
            File.Copy(file, Path.Combine(work, Path.GetFileName(file)));
        using var old = new LiteDbCommandStorageService(Path.Combine(work, "commands.db"));
        var path = Path.Combine(target, "commands.db");
        var incoming = old.GetAll();
        // Compare multiplicities, since two identical shortcuts may be intentional.
        static object Key(CommandItem item) => new
        {
            Name = item.Name ?? "", Content = item.Content ?? "", Description = item.Description ?? "",
            item.IsHexMode, item.IsEnabled, item.SortOrder
        };
        using (var db = new LiteDatabase(path))
        {
            var collection = db.GetCollection<CommandItem>("commands");
            var counts = collection.FindAll().CountBy(Key).ToDictionary();
            foreach (var group in incoming.GroupBy(Key))
            {
                foreach (var command in group.Skip(counts.GetValueOrDefault(group.Key)))
                {
                    if (collection.FindById(command.Id) != null) command.Id = 0;
                    collection.Insert(command);
                }
            }
        }
        using var reopened = new LiteDbCommandStorageService(path);
        var actual = reopened.GetAll().CountBy(Key).ToDictionary();
        if (incoming.CountBy(Key).Any(pair => actual.GetValueOrDefault(pair.Key) < pair.Value))
            throw new InvalidDataException("快捷指令内容校验失败。");
    }

    public static bool HasData(string root) => DataFiles(root).Any();

    private static IEnumerable<string> DataFiles(string root)
    {
        foreach (var name in new[] { "config.json", "commands.db", "commands-log.db", "crash.log", "workspace-layout.xml", "config.json.before-docking" })
        {
            var file = Path.Combine(root, name);
            if (File.Exists(file)) yield return file;
        }
        foreach (var name in new[] { "scripts", "logs" })
        {
            var directory = Path.Combine(root, name);
            if (!Directory.Exists(directory)) continue;
            if (File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint)) throw new IOException($"不支持链接目录：{directory}");
            foreach (var file in Directory.EnumerateFiles(directory, "*", new EnumerationOptions
            {
                RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false
            })) yield return file;
        }
    }

    private static void Validate(string root)
    {
        var config = Path.Combine(root, "config.json");
        if (File.Exists(config)) new JsonConfigurationService(config).LoadRequired();
        var database = Path.Combine(root, "commands.db");
        if (File.Exists(database))
        {
            using var commands = new LiteDbCommandStorageService(database);
            commands.GetAll();
        }
        var scripts = new ScriptManager(Path.Combine(root, "scripts"));
        foreach (var script in scripts.GetAllScripts())
            if (scripts.ReadScriptContent(script.Id) == null) throw new InvalidDataException($"缺少脚本 {script.Name}");
    }
}

using System.Text.Json;

namespace FlexComDotnet.Core.Features.Scripting.Services;

/// <summary>The undo record is durable before any library file changes. Removing it commits the set.</summary>
internal sealed class ScriptFileTransaction(string directory, string? configurationFile)
{
    private string Journal => Path.Combine(directory, "_pending.json");
    private readonly string _mutexName = "FlexCom.ScriptLibrary." + Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(directory).ToUpperInvariant())));

    internal IDisposable Enter()
    {
        var mutex = new Mutex(false, _mutexName);
        try
        {
            try { mutex.WaitOne(); }
            catch (AbandonedMutexException) { /* Ownership was transferred; Recover inspects the undo record. */ }
            return new Lease(mutex);
        }
        catch { mutex.Dispose(); throw; }
    }

    private sealed class Lease(Mutex mutex) : IDisposable
    {
        public void Dispose() { mutex.ReleaseMutex(); mutex.Dispose(); }
    }

    internal void Recover()
    {
        if (!File.Exists(Journal)) return;
        var before = JsonSerializer.Deserialize<Dictionary<string, byte[]?>>(File.ReadAllBytes(Journal))
            ?? throw new InvalidDataException("脚本库事务记录损坏");
        foreach (var (file, bytes) in before)
        {
            var path = Resolve(file);
            if (bytes == null) File.Delete(path);
            else if (!File.Exists(path) || !bytes.AsSpan().SequenceEqual(File.ReadAllBytes(path))) Write(path, bytes);
        }
        File.Delete(Journal);
    }

    internal string Resolve(string name)
    {
        if (name == "_hookConfig" && configurationFile != null) return configurationFile;
        if (name != Path.GetFileName(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            !(name.EndsWith(".lua", StringComparison.OrdinalIgnoreCase) || name == "_scripts.json" || name == "_operations.json"))
            throw new InvalidDataException("脚本库文件名无效");
        return Path.Combine(directory, name);
    }

    internal void Commit(Dictionary<string, byte[]?> files)
    {
        if (File.Exists(Journal)) throw new IOException("脚本库尚有待恢复的事务，请重新打开应用");
        var before = new Dictionary<string, byte[]?>();
        foreach (var key in files.Keys)
        {
            var path = Resolve(key);
            before[key] = File.Exists(path) ? File.ReadAllBytes(path) : null;
        }
        Write(Journal, JsonSerializer.SerializeToUtf8Bytes(before));
        try
        {
            foreach (var (file, bytes) in files)
            {
                if (bytes == null) File.Delete(Resolve(file));
                else Write(Resolve(file), bytes);
            }
            File.Delete(Journal);
        }
        catch
        {
            Recover();
            throw;
        }
    }

    private static void Write(string path, byte[] data)
    {
        var temp = path + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(data);
            stream.Flush(true);
        }
        File.Move(temp, path, overwrite: true);
    }
}

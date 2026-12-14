using System.Text.Json;
using FlexComDotnet.Core.Features.Scripting.Models;

namespace FlexComDotnet.Core.Features.Scripting.Services;

/// <summary>
/// 脚本管理器实现 - 负责脚本文件的增删改查
/// </summary>
public partial class ScriptManager : IScriptManager
{
    private readonly string _scriptsDirectory;
    private readonly string _metadataFilePath;
    private readonly List<ScriptFileInfo> _scripts = [];
    private readonly object _lock = new();
    private readonly ScriptFileTransaction _transaction;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    /// <inheritdoc />
    public string ScriptsDirectory => _scriptsDirectory;

    /// <inheritdoc />
    public event EventHandler? ScriptsChanged;

    private readonly string? _configurationFile;

    public ScriptManager(string scriptsDirectory, string? configurationFile = null)
    {
        _scriptsDirectory = scriptsDirectory;
        _metadataFilePath = Path.Combine(_scriptsDirectory, "_scripts.json");

        // 确保脚本目录存在
        if (!Directory.Exists(_scriptsDirectory))
        {
            Directory.CreateDirectory(_scriptsDirectory);
        }

        _configurationFile = configurationFile;
        _transaction = new ScriptFileTransaction(_scriptsDirectory, configurationFile);
        using var lease = OpenLibrary();
    }

    // A second app window/process may use the same library. Refresh the index before comparing versions.
    private IDisposable OpenLibrary()
    {
        var lease = _transaction.Enter();
        try
        {
            _transaction.Recover();
            LoadMetadata();
            _receipts = null;
            return lease;
        }
        catch { lease.Dispose(); throw; }
    }

    #region 查询操作

    /// <inheritdoc />
    public IReadOnlyList<ScriptFileInfo> GetAllScripts()
    {
        lock (_lock)
        {
            using var lease = OpenLibrary();
            return _scripts.Select(s => s.Clone()).ToList().AsReadOnly();
        }
    }

    /// <inheritdoc />
    public ScriptFileInfo? GetScript(string scriptId)
    {
        lock (_lock)
        {
            return _scripts.FirstOrDefault(s => s.Id == scriptId)?.Clone();
        }
    }

    /// <inheritdoc />
    public string? ReadScriptContent(string scriptId)
    {
        lock (_lock)
        {
            var script = _scripts.FirstOrDefault(s => s.Id == scriptId);
            if (script == null) return null;

            var fullPath = _transaction.Resolve(script.FilePath);
            if (!File.Exists(fullPath)) return null;

            return File.ReadAllText(fullPath);
        }
    }

    #endregion

    public ScriptSnapshot? ReadSnapshot(string scriptId)
    {
        lock (_lock)
        {
            using var lease = OpenLibrary();
            return SnapshotFromIndex(scriptId);
        }
    }

    private ScriptSnapshot? SnapshotFromIndex(string scriptId)
    {
        var script = GetScript(scriptId);
        var content = ReadScriptContent(scriptId);
        return script == null || content == null ? null : Snapshot(script, content);
    }

    private static ScriptSnapshot Snapshot(ScriptFileInfo script, string content)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { script.Id, script.Name, script.Description, content, script.LastModifiedAt });
        var version = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
        return new(script.Id, script.Name, script.Description, content, version);
    }

    public ScriptFileInfo CreateScript(string name, string? content = null)
    {
        ScriptFileInfo script;
        lock (_lock)
        {
            using var lease = OpenLibrary();
            script = NewScript(name);
            CommitScript(script, content ?? GetDefaultTemplate(), delete: false);
        }
        ScriptsChanged?.Invoke(this, EventArgs.Empty);
        return script.Clone();
    }

    private static ScriptFileInfo NewScript(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var script = new ScriptFileInfo { Name = name };
        script.FilePath = $"{SanitizeFileName(name)}_{script.Id}.lua";
        return script;
    }

    public ScriptChangeResult ChangeScript(string id, string version, string? content = null, string? name = null,
        string? description = null, bool delete = false)
        => Change(id, version, content, name, description, delete);

    private ScriptChangeResult Change(string id, string? version, string? content = null, string? name = null,
        string? description = null, bool delete = false)
    {
        ScriptChangeResult result;
        lock (_lock)
        {
            using var lease = OpenLibrary();
            var snapshot = SnapshotFromIndex(id);
            if (snapshot == null) return new("not_found", id);
            if (version != null && version != snapshot.Version) return new("version_conflict", id, snapshot.Version);
            var script = GetScript(id)!;
            if (name != null) script.Name = name;
            if (description != null) script.Description = description;
            script.LastModifiedAt = DateTime.Now;
            CommitScript(script, content, delete);
            result = delete ? new("deleted", id) : new("saved", id, Snapshot(script, content ?? snapshot.Content).Version);
        }
        ScriptsChanged?.Invoke(this, EventArgs.Empty);
        return result;
    }

    private void CommitScript(ScriptFileInfo script, string? content, bool delete, Dictionary<string, byte[]?>? additional = null)
    {
        var next = _scripts.ToList();
        var index = next.FindIndex(s => s.Id == script.Id);
        if (delete) next.RemoveAt(index);
        else if (index >= 0) next[index] = script;
        else next.Add(script);

        var files = new Dictionary<string, byte[]?>();
        if (delete)
        {
            files[script.FilePath] = null;
            if (_configurationFile != null && File.Exists(_configurationFile))
            {
                var config = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(_configurationFile));
                if (config?["scriptHookConfig"] is System.Text.Json.Nodes.JsonObject bindings)
                {
                    foreach (var key in bindings.Where(p => p.Value?.ToString() == script.Id).Select(p => p.Key).ToList())
                    {
                        bindings[key] = null;
                        files["_hookConfig"] = JsonSerializer.SerializeToUtf8Bytes(config, JsonOptions);
                    }
                }
            }
        }
        else if (content != null) files[script.FilePath] = System.Text.Encoding.UTF8.GetBytes(content);
        files["_scripts.json"] = JsonSerializer.SerializeToUtf8Bytes(next, JsonOptions);
        if (additional != null)
            foreach (var file in additional) files.Add(file.Key, file.Value);
        _transaction.Commit(files);
        _scripts.Clear();
        _scripts.AddRange(next);
    }

    internal string ImportScript(ScriptFileInfo script, string contentHash)
    {
        lock (_lock)
        {
            using var lease = OpenLibrary();
            var existing = _scripts.FirstOrDefault(s => s.Id == script.Id);
            if (existing?.FilePath == script.FilePath) return script.Id;
            if (existing != null)
            {
                script.Id = contentHash[..16] + "-" + script.Id;
                script.Name += " (MSIX)";
                if (_scripts.Any(s => s.Id == script.Id)) return script.Id;
            }
            CommitScript(script, null, delete: false);
            return script.Id;
        }
    }

    public bool UpdateScriptInfo(string scriptId, string? name = null, string? description = null)
        => Change(scriptId, null, name: name, description: description).Status == "saved";

    public bool SaveScriptContent(string scriptId, string content)
    {
        try { return Change(scriptId, null, content).Status == "saved"; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    public bool DeleteScript(string scriptId) => Change(scriptId, null, delete: true).Status == "deleted";

    #region 工具方法

    /// <inheritdoc />
    public bool IsNameExists(string name, string? excludeId = null)
    {
        lock (_lock)
        {
            return _scripts.Any(s =>
                s.Name.Equals(name, StringComparison.OrdinalIgnoreCase) &&
                s.Id != excludeId);
        }
    }

    /// <inheritdoc />
    public string GetDefaultTemplate()
    {
        return """
            -- FlexComDotnet Lua 脚本
            -- 可用 API:
            --   FCom.send(hexString)       发送十六进制数据 (如 "FF 01 02")
            --   FCom.sendText(text)        发送文本数据
            --   FCom.log(message)          输出日志
            --   FCom.logDebug(message)     输出调试日志
            --   FCom.logWarning(message)   输出警告日志
            --   FCom.logError(message)     输出错误日志
            --   FCom.delay(ms)             延时 (毫秒)
            --   FCom.crc16(hexString)      计算 CRC16-Modbus
            --   FCom.crc32(hexString)      计算 CRC32
            --   FCom.checksum(hexString)   计算 Checksum (Sum8)
            --   FCom.getTimestamp()        获取时间戳 (ms)
            --   FCom.hexToBytes(hexString) Hex 转字节数组
            --   FCom.bytesToHex(bytes)     字节数组转 Hex

            -- ============================================================
            -- 普通脚本示例 (手动执行)
            -- ============================================================
            FCom.log("脚本开始执行")

            -- 示例: 发送数据并等待
            -- FCom.send("01 03 00 00 00 01")
            -- FCom.delay(100)

            FCom.log("脚本执行完成")

            -- ============================================================
            -- Hook 脚本示例
            -- Hook 脚本必须定义特定函数，参数为十六进制字符串，返回处理后的十六进制字符串
            -- ============================================================

            --[[ Rx Hook 示例: 接收数据预处理
            -- 函数名必须为 onReceive，参数 data 为接收到的十六进制字符串
            -- 返回处理后的十六进制字符串
            function onReceive(data)
                -- 示例: 去掉帧头 AA 55
                if string.sub(data, 1, 5) == "AA 55" then
                    return string.sub(data, 7)
                end
                return data
            end
            ]]

            --[[ Tx Hook 示例: 发送数据后处理
            -- 函数名必须为 onSend，参数 data 为待发送的十六进制字符串
            -- 返回处理后的十六进制字符串
            function onSend(data)
                -- 示例: 自动追加 CRC16 校验
                local crc = FCom.crc16(data)
                return data .. " " .. crc
            end
            ]]

            --[[ Reply Hook 示例: 自动应答
            -- 函数名必须为 onReceive，参数 data 为接收到的十六进制字符串
            -- 返回要回复的十六进制字符串，返回空字符串或 nil 表示不回复
            function onReceive(data)
                -- 示例: 收到 "01 03" 开头的数据时自动回复 "OK"
                if string.sub(data, 1, 5) == "01 03" then
                    return "4F 4B"  -- "OK" 的十六进制
                end
                return ""  -- 不回复
            end
            ]]
            """;
    }

    #endregion

    #region 私有方法

    private void LoadMetadata()
    {
        if (!File.Exists(_metadataFilePath)) { _scripts.Clear(); return; }

        var scripts = JsonSerializer.Deserialize<List<ScriptFileInfo>>(File.ReadAllBytes(_metadataFilePath), JsonOptions)
            ?? throw new InvalidDataException("脚本索引损坏");
        foreach (var script in scripts)
        {
            if (!script.FilePath.EndsWith(".lua", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("脚本扩展名无效");
            _transaction.Resolve(script.FilePath);
        }
        _scripts.Clear();
        _scripts.AddRange(scripts);
    }

    private static string SanitizeFileName(string name)
    {
        var invalidChars = Path.GetInvalidFileNameChars();
        var sanitized = new string(name
            .Select(c => invalidChars.Contains(c) ? '_' : c)
            .ToArray());

        // 限制长度
        if (sanitized.Length > 50)
        {
            sanitized = sanitized[..50];
        }

        return sanitized;
    }

    #endregion
}

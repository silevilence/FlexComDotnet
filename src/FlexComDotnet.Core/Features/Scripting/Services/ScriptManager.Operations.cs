using System.Security.Cryptography;
using System.Text.Json;
using FlexComDotnet.Core.Features.Scripting.Models;

namespace FlexComDotnet.Core.Features.Scripting.Services;

public partial class ScriptManager
{
    private sealed record Receipt(string Fingerprint, ScriptChangeResult Result);
    private Dictionary<Guid, Receipt>? _receipts;
    private Dictionary<Guid, Receipt> Receipts
    {
        get
        {
            var path = _transaction.Resolve("_operations.json");
            return _receipts ??= File.Exists(path)
                ? JsonSerializer.Deserialize<Dictionary<Guid, Receipt>>(File.ReadAllBytes(path)) ?? throw new InvalidDataException("操作记录损坏")
                : [];
        }
    }

    public ScriptChangeResult? GetOperation(Guid operationId)
    {
        lock (_lock)
        {
            using var lease = OpenLibrary();
            return Receipts.GetValueOrDefault(operationId)?.Result;
        }
    }

    private static string Fingerprint(ScriptMutation request) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(request)));

    public ScriptChangeResult RecordDecision(ScriptMutation request, string status, string? detail = null) =>
        RecordOutcome(request, new(status, request.Id, request.Version, detail));

    private ScriptChangeResult RecordOutcome(ScriptMutation request, ScriptChangeResult result)
    {
        lock (_lock)
        {
            if (request.OperationId == Guid.Empty) throw new ArgumentException("需要非空操作 UUID");
            using var lease = OpenLibrary();
            var signature = Fingerprint(request);
            if (Receipts.TryGetValue(request.OperationId, out var prior))
            {
                if (prior.Fingerprint != signature) return new("operation_mismatch", request.Id);
                if (prior.Result.Status != "pending_confirmation") return prior.Result;
            }
            var next = new Dictionary<Guid, Receipt>(Receipts) { [request.OperationId] = new(signature, result) };
            _transaction.Commit(new() { ["_operations.json"] = JsonSerializer.SerializeToUtf8Bytes(next) });
            _receipts = next;
            return result;
        }
    }

    public ScriptChangeResult Apply(ScriptMutation request, bool confirmedDelete = false)
    {
        ScriptChangeResult result;
        lock (_lock)
        {
            if (request.OperationId == Guid.Empty) throw new ArgumentException("需要非空操作 UUID");
            using var lease = OpenLibrary();
            var fingerprint = Fingerprint(request);
            if (Receipts.TryGetValue(request.OperationId, out var previous))
            {
                if (previous.Fingerprint != fingerprint) return new("operation_mismatch", request.Id);
                if (!(confirmedDelete && request.Kind == "delete" && previous.Result.Status == "pending_confirmation"))
                    return previous.Result;
            }

            var snapshot = SnapshotFromIndex(request.Id);
            var create = request.Kind == "create";
            if (!create && snapshot == null) return RecordOutcome(request, new("not_found", request.Id));
            if (!create && request.Version != snapshot!.Version) return RecordOutcome(request, new("version_conflict", request.Id, snapshot.Version));
            var script = create ? NewScript(request.Name!) : GetScript(request.Id)!;
            string? content = null;
            switch (request.Kind)
            {
                case "create": content = request.Content ?? GetDefaultTemplate(); break;
                case "write": content = request.Content ?? throw new ArgumentException("缺少源码"); break;
                case "patch":
                    ArgumentException.ThrowIfNullOrEmpty(request.Match);
                    ArgumentNullException.ThrowIfNull(request.Content);
                    var source = snapshot!.Content;
                    var first = source.IndexOf(request.Match, StringComparison.Ordinal);
                    var count = 0;
                    for (var offset = first; offset >= 0; offset = source.IndexOf(request.Match, offset + 1, StringComparison.Ordinal)) count++;
                    if (count != 1) return RecordOutcome(request, new("match_count", script.Id, snapshot.Version, count.ToString()));
                    content = source.Remove(first, request.Match.Length).Insert(first, request.Content);
                    break;
                case "metadata":
                    if (request.Name != null)
                    {
                        ArgumentException.ThrowIfNullOrWhiteSpace(request.Name);
                        script.Name = request.Name;
                    }
                    if (request.Description != null) script.Description = request.Description;
                    break;
                case "delete": break;
                default: throw new ArgumentException("未知脚本操作");
            }
            var delete = request.Kind == "delete";
            script.LastModifiedAt = DateTime.Now;
            result = delete ? new("deleted", script.Id) : new("saved", script.Id, Snapshot(script, content ?? snapshot!.Content).Version);
            var next = new Dictionary<Guid, Receipt>(Receipts) { [request.OperationId] = new(fingerprint, result) };
            CommitScript(script, content, delete, new() { ["_operations.json"] = JsonSerializer.SerializeToUtf8Bytes(next) });
            _receipts = next;
        }
        ScriptsChanged?.Invoke(this, EventArgs.Empty);
        return result;
    }
}

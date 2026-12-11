using System.Windows.Threading;
using FlexComDotnet.Core.Features.Scripting.Models;
using FlexComDotnet.Core.Features.Scripting.Services;
using FlexComDotnet.Core.Features.Scripting.ViewModels;

namespace FlexComDotnet.Features.Scripting;

/// <summary>Serializes external edits with WPF input, including edits in background documents.</summary>
public sealed class ScriptMcpWorkspace(IScriptManager manager, IScriptHookService? hooks = null)
{
    private readonly HashSet<ScriptingViewModel> _editors = [];
    public Dispatcher? Dispatcher { get; set; }
    public void Attach(ScriptingViewModel editor) => _editors.Add(editor);
    public void Detach(ScriptingViewModel editor) => _editors.Remove(editor);

    internal T OnEditorThread<T>(Func<T> action) =>
        Dispatcher != null && !Dispatcher.CheckAccess() ? Dispatcher.Invoke(action) : action();

    public object Read(string id) => OnEditorThread(() =>
    {
        var saved = manager.ReadSnapshot(id) ?? throw new InvalidOperationException("脚本不存在");
        return new { saved.Id, saved.Name, saved.Description, saved.Content, saved.Version, HasDraft = HasDraft(id), Hooks = Bindings(id) };
    });

    private bool HasDraft(string id) => _editors.Any(editor => editor.HasDraft(id));

    public ScriptChangeResult Apply(ScriptMutation request) => OnEditorThread(() =>
    {
        var prior = GetOperation(request.OperationId);
        if (prior != null)
        {
            var replay = manager.Apply(request);
            return replay.Status == "pending_confirmation" ? prior : replay;
        }
        if (HasDraft(request.Id)) return manager.RecordDecision(request, "draft_conflict");
        var bindings = Bindings(request.Id);
        if (request.Kind is "patch" or "write" && bindings.Any(b => b.Enabled))
            return manager.RecordDecision(request, "active_hook", string.Join("、", bindings.Where(b => b.Enabled).Select(b => b.Name)));
        if (request.Kind != "delete" || bindings.Length == 0) return manager.Apply(request);
        var saved = manager.ReadSnapshot(request.Id);
        if (saved == null || saved.Version != request.Version)
            return manager.RecordDecision(request, saved == null ? "not_found" : "version_conflict");
        ExpirePending();
        if (_pending != null) return manager.RecordDecision(request, "confirmation_busy");
        var result = manager.RecordDecision(request, "pending_confirmation");
        _pending = new(request, bindings, DateTimeOffset.UtcNow.AddMinutes(2));
        DeletionRequested?.Invoke(request.OperationId, $"删除脚本“{saved!.Name}”并解除绑定：{string.Join("、", bindings.Select(b => b.Name))}？");
        return result;
    });

    private sealed record Binding(HookType Type, string Name, bool Enabled);
    private sealed record Confirmation(ScriptMutation Request, Binding[] Bindings, DateTimeOffset Expires);
    private Confirmation? _pending;
    public event Action<Guid, string>? DeletionRequested;

    private Binding[] Bindings(string id)
    {
        if (hooks == null) return [];
        var settings = hooks.Settings;
        return new[] { settings.RxPreProcessor, settings.TxPostProcessor, settings.Reply }
            .Where(b => b.ScriptId == id).Select(b => new Binding(b.Type, b.DisplayName, b.IsEnabled)).ToArray();
    }

    private void ExpirePending()
    {
        if (_pending != null && DateTimeOffset.UtcNow >= _pending.Expires)
        {
            manager.RecordDecision(_pending.Request, "expired");
            _pending = null;
        }
    }

    public ScriptChangeResult? GetOperation(Guid id) => OnEditorThread(() =>
    {
        ExpirePending();
        var result = manager.GetOperation(id);
        return result?.Status == "pending_confirmation" && _pending?.Request.OperationId != id
            ? result with { Status = "expired" } : result;
    });

    public ScriptChangeResult ResolveDeletion(Guid operationId, bool accepted) => OnEditorThread(() =>
    {
        ExpirePending();
        if (_pending == null || _pending.Request.OperationId != operationId)
            return GetOperation(operationId) ?? new ScriptChangeResult("unknown_operation", "");
        var pending = _pending;
        var request = pending.Request;
        var valid = manager.ReadSnapshot(request.Id)?.Version == request.Version && !HasDraft(request.Id)
            && pending.Bindings.SequenceEqual(Bindings(request.Id));
        if (!accepted || !valid)
        {
            var decision = manager.RecordDecision(request, accepted ? "confirmation_invalid" : "cancelled");
            _pending = null;
            return decision;
        }
        var result = manager.Apply(request, confirmedDelete: true);
        if (result.Status == "deleted")
        {
            foreach (var binding in pending.Bindings)
            {
                hooks!.SetHookEnabled(binding.Type, false);
                hooks.SetHookScript(binding.Type, null);
            }
        }
        _pending = null;
        return result;
    });
}

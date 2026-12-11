using System.Windows.Threading;
using FlexComDotnet.Core.Features.Scripting.Models;
using FlexComDotnet.Core.Features.Scripting.Services;
using FlexComDotnet.Core.Features.Scripting.ViewModels;

namespace FlexComDotnet.Features.Scripting;

/// <summary>Serializes external edits with WPF input, including edits in background documents.</summary>
public sealed class ScriptMcpWorkspace(IScriptManager manager)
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
        return new { saved.Id, saved.Name, saved.Description, saved.Content, saved.Version, HasDraft = HasDraft(id) };
    });

    private bool HasDraft(string id) => _editors.Any(editor => editor.HasDraft(id));

    public ScriptChangeResult Apply(ScriptMutation request) => OnEditorThread(() =>
    {
        if (manager.GetOperation(request.OperationId) != null) return manager.Apply(request);
        if (HasDraft(request.Id)) return new ScriptChangeResult("draft_conflict", request.Id);
        return manager.Apply(request);
    });
}

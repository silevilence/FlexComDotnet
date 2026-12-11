using System.ComponentModel;
using FlexComDotnet.Core.Features.Scripting.Models;
using FlexComDotnet.Core.Features.Scripting.Services;
using ModelContextProtocol.Server;

namespace FlexComDotnet.Features.Scripting;

public sealed class ScriptMcpTools(IScriptManager manager, ScriptMcpWorkspace workspace,
    Core.Features.Protocol.Services.IProtocolParserService? protocols = null)
{
    [McpServerTool(Name = "list_scripts", ReadOnly = true), Description("List saved Lua scripts. Address scripts by ID, including scripts sharing a name.")]
    public object ListScripts() => manager.GetAllScripts().Select(s => new { s.Id, s.Name, s.Description }).ToArray();

    [McpServerTool(Name = "read_script", ReadOnly = true), Description("Read saved Lua source, metadata and revision for one script ID.")]
    public object ReadScript(string id) => workspace.Read(id);

    [McpServerTool(Name = "create_script"), Description("Create a Lua script. Supply a fresh operation UUID. Retry the identical request with that UUID after a lost response.")]
    public ScriptChangeResult Create(Guid operationId, string name, string? content = null)
        => Apply(new(operationId, "create", Name: name, Content: content));

    [McpServerTool(Name = "write_script"), Description("Replace all saved source at the version returned by read_script.")]
    public ScriptChangeResult Write(Guid operationId, string id, string version, string content)
        => Apply(new(operationId, "write", id, version, Content: content));

    [McpServerTool(Name = "edit_script"), Description("Replace one unique literal match. Whitespace and line endings are significant.")]
    public ScriptChangeResult Edit(Guid operationId, string id, string version, string match, string replacement)
        => Apply(new(operationId, "patch", id, version, Content: replacement, Match: match));

    [McpServerTool(Name = "update_script_info"), Description("Rename a script or update its description while preserving its ID.")]
    public ScriptChangeResult UpdateInfo(Guid operationId, string id, string version, string? name = null, string? description = null)
        => Apply(new(operationId, "metadata", id, version, Name: name, Description: description));

    [McpServerTool(Name = "get_operation", ReadOnly = true), Description("Look up an operation by UUID. Replay identical requests with their original UUID. After resolving a conflict, read the script again and submit a new operation UUID.")]
    public ScriptChangeResult GetOperation(Guid operationId) => workspace.GetOperation(operationId) ?? new("unknown_operation", "");

    [McpServerTool(Name = "delete_script", Destructive = true), Description("Delete by ID and saved version. Poll get_operation when the application requests confirmation.")]
    public ScriptChangeResult Delete(Guid operationId, string id, string version) => Apply(new(operationId, "delete", id, version));

    [McpServerTool(Name = "get_script_reference", ReadOnly = true), Description("Return the FCom API signatures and the application's Lua template with receive, send and reply hook examples.")]
    public string GetReference()
    {
        var api = Completion.FComCompletionData.GetFComApiCompletions().Select(item => item.ApiReference);
        return string.Join(Environment.NewLine, api) + Environment.NewLine + manager.GetDefaultTemplate();
    }

    [McpServerTool(Name = "test_script", ReadOnly = true), Description(
        "Simulate a saved Lua revision without hardware. mode: script (top-level, inputHex is a Lua global), " +
        "rx/reply (onReceive), tx (onSend). inputHex feeds one frame. expectedOutputHex compares the returned Hook frame " +
        "(empty for no reply). expectedSentHex compares simulated wire frames in order, including tx output or a reply; [] expects silence. " +
        "Omit expectations to observe. Returns status, revision, expected and actual frames, logs and errors. " +
        "Each call has a fresh Lua state. delay advances a virtual clock starting at 0 ms. File, OS, and CLR APIs " +
        "and live Hook bindings are unavailable. After editing, test again with the new version.")]
    public Task<ScriptTestResult> TestScript(string id, string version, string mode, string? inputHex = null,
        string? expectedOutputHex = null, string[]? expectedSentHex = null, CancellationToken cancellationToken = default)
        => new ScriptSimulationClient(manager, protocols).TestAsync(id, version, mode, inputHex, expectedOutputHex, expectedSentHex, cancellationToken);

    private ScriptChangeResult Apply(ScriptMutation request) => workspace.Apply(request);
}

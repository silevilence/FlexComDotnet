using System.ComponentModel;
using FlexComDotnet.Core.Features.Scripting.Models;
using FlexComDotnet.Core.Features.Scripting.Services;
using ModelContextProtocol.Server;

namespace FlexComDotnet.Features.Scripting;

public sealed class ScriptMcpTools(IScriptManager manager)
{
    [McpServerTool(Name = "list_scripts", ReadOnly = true), Description("List saved Lua scripts. Address scripts by ID, including scripts sharing a name.")]
    public object ListScripts() => manager.GetAllScripts().Select(s => new { s.Id, s.Name, s.Description }).ToArray();

    [McpServerTool(Name = "read_script", ReadOnly = true), Description("Read saved Lua source, metadata and revision for one script ID.")]
    public object ReadScript(string id) => manager.ReadSnapshot(id) ?? throw new InvalidOperationException("脚本不存在");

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

    [McpServerTool(Name = "get_operation", ReadOnly = true), Description("Look up the outcome of a previous script operation by UUID.")]
    public ScriptChangeResult GetOperation(Guid operationId) => manager.GetOperation(operationId) ?? new("unknown_operation", "");

    private ScriptChangeResult Apply(ScriptMutation request) => manager.Apply(request);
}

using System.ComponentModel;
using FlexComDotnet.Core.Features.Scripting.Services;
using ModelContextProtocol.Server;

namespace FlexComDotnet.Features.Scripting;

public sealed class ScriptMcpTools(IScriptManager manager)
{
    [McpServerTool(Name = "list_scripts", ReadOnly = true), Description("List saved Lua scripts. Address scripts by ID, including scripts sharing a name.")]
    public object ListScripts() => manager.GetAllScripts().Select(s => new { s.Id, s.Name, s.Description }).ToArray();

    [McpServerTool(Name = "read_script", ReadOnly = true), Description("Read saved Lua source, metadata and revision for one script ID.")]
    public object ReadScript(string id) => manager.ReadSnapshot(id) ?? throw new InvalidOperationException("脚本不存在");
}

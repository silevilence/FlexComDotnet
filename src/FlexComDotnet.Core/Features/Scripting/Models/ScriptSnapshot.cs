namespace FlexComDotnet.Core.Features.Scripting.Models;

public sealed record ScriptSnapshot(string Id, string Name, string Description, string Content, string Version);

namespace FlexComDotnet.Core.Features.Scripting.Models;

public sealed record ScriptChangeResult(string Status, string Id, string? Version = null, string? Detail = null);

namespace FlexComDotnet.Core.Features.Scripting.Models;

public sealed record ScriptMutation(Guid OperationId, string Kind, string Id = "", string? Version = null,
    string? Content = null, string? Match = null, string? Name = null, string? Description = null);

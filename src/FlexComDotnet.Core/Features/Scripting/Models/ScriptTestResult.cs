using FlexComDotnet.Core.Features.Protocol.Models;

namespace FlexComDotnet.Core.Features.Scripting.Models;

public sealed record ScriptTestResult(string Status, string Id, string? Version, string Mode, string? InputHex,
    string? ExpectedOutputHex, string? ActualOutputHex, string[]? ExpectedSentHex, string[] ActualSentHex,
    string[] Logs, string? Error);

public sealed record ScriptSimulationInput(string Source, string Mode, string InputHex, IReadOnlyList<FrameDefinition> Protocols);

public sealed record ScriptSimulationOutput(string? OutputHex, string[] SentHex, string[] Logs, string? Error);

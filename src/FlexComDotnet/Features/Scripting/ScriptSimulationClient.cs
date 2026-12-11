using System.Diagnostics;
using System.IO;
using System.Text.Json;
using FlexComDotnet.Core.Features.Protocol.Services;
using FlexComDotnet.Core.Features.Scripting.Models;
using FlexComDotnet.Core.Features.Scripting.Services;
using FlexComDotnet.Core.Features.Serial.Helpers;

namespace FlexComDotnet.Features.Scripting;

internal sealed class ScriptSimulationClient(IScriptManager manager, IProtocolParserService? protocols)
{
    internal const string WorkerArgument = "--simulate-lua-stdio";
    private static readonly SemaphoreSlim Workers = new(2);

    internal async Task<ScriptTestResult> TestAsync(string id, string version, string mode, string? inputHex,
        string? expectedOutputHex, string[]? expectedSentHex, CancellationToken cancellationToken)
    {
        var snapshot = manager.ReadSnapshot(id);
        ScriptTestResult Result(string status, string? error, ScriptSimulationOutput? actual = null) =>
            new(status, id, snapshot?.Version, mode, inputHex, expectedOutputHex, actual?.OutputHex, expectedSentHex,
                actual?.SentHex ?? [], actual?.Logs ?? [], error);
        if (snapshot == null) return Result("not_found", "脚本不存在");
        if (snapshot.Version != version) return Result("version_conflict", "请读取最新版本后重测");
        if (mode is not ("script" or "rx" or "tx" or "reply"))
            return Result("invalid_case", "mode 应为 script、rx、tx 或 reply");
        if (mode != "script" && inputHex == null) return Result("invalid_case", "Hook 测试需要 inputHex");
        if (mode == "script" && expectedOutputHex != null)
            return Result("invalid_case", "普通脚本请用 expectedSentHex 比较发送记录");
        if (expectedSentHex is { Length: > 1024 } || expectedSentHex?.Sum(frame => (long)(frame?.Length ?? 0)) > 1024 * 1024)
            return Result("invalid_case", "预期发送记录超过模拟输出限制");
        try
        {
            inputHex = Normalize(inputHex ?? "");
            if (expectedOutputHex != null) expectedOutputHex = Normalize(expectedOutputHex);
            if (expectedSentHex != null) expectedSentHex = expectedSentHex.Select(Normalize).ToArray();
        }
        catch (ArgumentException ex) { return Result("invalid_case", ex.Message); }

        var request = new ScriptSimulationInput(snapshot.Content, mode, inputHex, protocols?.GetAllDefinitions() ?? []);
        await Workers.WaitAsync(cancellationToken);
        try
        {
            var actual = await RunWorkerAsync(request, cancellationToken);
            if (actual.Error != null) return Result("script_error", actual.Error, actual);
            var differences = new List<string>();
            if (expectedOutputHex != null && expectedOutputHex != actual.OutputHex) differences.Add("输出帧与预期不同");
            if (expectedSentHex != null && !expectedSentHex.SequenceEqual(actual.SentHex)) differences.Add("模拟发送的帧或顺序与预期不同");
            if (differences.Count > 0) return Result("mismatch", string.Join("；", differences), actual);
            return Result(expectedOutputHex != null || expectedSentHex != null ? "passed" : "observed", null, actual);
        }
        catch (TimeoutException ex) { return Result("timeout", ex.Message); }
        catch (Exception ex) when (ex is IOException or JsonException or System.ComponentModel.Win32Exception)
        {
            return Result("worker_error", $"模拟器未完成测试：{ex.Message}");
        }
        finally { Workers.Release(); }
    }

    private static string Normalize(string hex)
    {
        if (hex?.Length > 262144) throw new ArgumentException("用例帧超过大小限制");
        if (hex == null || !HexHelper.IsValidHexString(hex)) throw new ArgumentException("用例帧应为十六进制字节，可用空格分隔");
        return HexHelper.BytesToHexString(HexHelper.HexStringToBytes(hex));
    }

    private static async Task<ScriptSimulationOutput> RunWorkerAsync(ScriptSimulationInput input, CancellationToken cancellationToken)
    {
        var exe = System.Reflection.Assembly.GetEntryAssembly() == typeof(App).Assembly
            ? Environment.ProcessPath! : Path.Combine(AppContext.BaseDirectory, "FlexComDotnet.exe");
        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true
        };
        if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(App).Assembly.Location);
        start.ArgumentList.Add(WorkerArgument);
        using var process = Process.Start(start) ?? throw new IOException("无法启动脚本模拟器");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        var token = deadline.Token;
        try
        {
            await JsonSerializer.SerializeAsync(process.StandardInput.BaseStream, input, cancellationToken: token);
            process.StandardInput.Close();
            var result = await JsonSerializer.DeserializeAsync<ScriptSimulationOutput>(process.StandardOutput.BaseStream, cancellationToken: token);
            await process.WaitForExitAsync(token);
            if (result == null || process.ExitCode != 0) throw new IOException($"模拟器退出码 {process.ExitCode}");
            return result;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("脚本模拟超过 5 秒，已终止");
        }
        finally
        {
            if (!process.HasExited) process.Kill();
            await process.WaitForExitAsync();
        }
    }
}

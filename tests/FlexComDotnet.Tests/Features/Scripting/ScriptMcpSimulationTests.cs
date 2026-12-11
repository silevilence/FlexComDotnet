using System.Text.Json;
using FlexComDotnet.Core.Features.Scripting.Services;
using FlexComDotnet.Features.Scripting;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace FlexComDotnet.Tests.Features.Scripting;

public class ScriptMcpSimulationTests
{
    [Fact]
    public async Task ScriptRecordsHexUtf8AndRawBytesInOrderAndKeepsOutputOnFailure()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var manager = new ScriptManager(directory.FullName);
            var tools = new ScriptMcpTools(manager, new ScriptMcpWorkspace(manager));
            var script = manager.CreateScript("send", """
                assert(FCom.send(inputHex))
                assert(FCom.sendText("中"))
                assert(FCom.sendBytes(FCom.hexToBytes("00 FF")))
                FCom.log("发送完成")
                """);
            var version = manager.ReadSnapshot(script.Id)!.Version;
            string[] expected = ["01 02", "E4 B8 AD", "00 FF"];
            var passed = await tools.TestScript(script.Id, version, "script", "0102", expectedSentHex: expected);
            Assert.Equal("passed", passed.Status);
            Assert.Equal(expected, passed.ActualSentHex);
            Assert.Contains("Info: 发送完成", passed.Logs);
            var mismatch = await tools.TestScript(script.Id, version, "script", "0102", expectedSentHex: []);
            Assert.Equal("mismatch", mismatch.Status);
            Assert.Equal(expected, mismatch.ActualSentHex);
            var edit = manager.ChangeScript(script.Id, version, content: "FCom.send('FE')\nerror('bad frame')");
            var error = await tools.TestScript(script.Id, edit.Version!, "script");
            Assert.Equal("script_error", error.Status);
            Assert.Contains("script.lua:2", error.Error);
            Assert.Contains("bad frame", error.Error);
            Assert.Equal(["FE"], error.ActualSentHex);
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task LoopTimesOutAndNextTestCanRun()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var manager = new ScriptManager(directory.FullName);
            var tools = new ScriptMcpTools(manager, new ScriptMcpWorkspace(manager));
            var script = manager.CreateScript("loop", "while true do end");
            var version = manager.ReadSnapshot(script.Id)!.Version;
            Assert.Equal("timeout", (await tools.TestScript(script.Id, version, "script")).Status);
            var changed = manager.ChangeScript(script.Id, version, content: "assert(io == nil and os == nil and require == nil and luanet == nil)");
            Assert.Equal("passed", (await tools.TestScript(script.Id, changed.Version!, "script", expectedSentHex: [])).Status);
        }
        finally { directory.Delete(true); }
    }

    [Theory]
    [InlineData("rx", "function onReceive(data) end", "11 22")]
    [InlineData("tx", "function onSend(data) return 'aa' .. data end", "AA 11 22")]
    [InlineData("reply", "function onReceive(data) return nil end", "")]
    [InlineData("reply", "function onReceive(data) return FCom.checksum(data) end", "33")]
    public void HookUsesTheSelectedEntryAndExposesReturnedFrame(string mode, string script, string expected)
    {
        var result = ScriptSimulation.Execute(new(script, mode, "11 22", []));
        Assert.Null(result.Error);
        Assert.Equal(expected, result.OutputHex);
        if (mode == "tx" || (mode == "reply" && expected.Length > 0)) Assert.Equal([expected], result.SentHex);
        else Assert.Empty(result.SentHex);
    }

    [Fact]
    public async Task InvalidCaseAndOutputLimitsReturnDiagnostics()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var manager = new ScriptManager(directory.FullName);
            var script = manager.CreateScript("large", "FCom.sendText(string.rep('a', 262145))");
            var version = manager.ReadSnapshot(script.Id)!.Version;
            var tools = new ScriptMcpTools(manager, new ScriptMcpWorkspace(manager));
            Assert.Equal("invalid_case", (await tools.TestScript(script.Id, version, "rx", "GG")).Status);
            var result = await tools.TestScript(script.Id, version, "script");
            Assert.Equal("script_error", result.Status);
            Assert.Contains("limit", result.Error);
            Assert.Empty(result.ActualSentHex);
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task WorkerUsesACopyOfConfiguredProtocolsAndVirtualTime()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var manager = new ScriptManager(directory.FullName);
            var protocols = new FlexComDotnet.Core.Features.Protocol.Services.ProtocolParserService(
                new FlexComDotnet.Core.Features.Checksum.Services.ChecksumService());
            protocols.RegisterDefinition(new()
            {
                Name = "P",
                Fields = [new() { Name = "X", DataType = FlexComDotnet.Core.Features.Protocol.Models.DataType.UInt8,
                    Length = 1, StartIndex = 0, IsEnabled = true }]
            });
            var tools = new ScriptMcpTools(manager, new ScriptMcpWorkspace(manager), protocols);
            var script = manager.CreateScript("协议", """
                local first = FCom.getTimestamp()
                FCom.delay(8000)
                assert(FCom.getTimestamp() - first == 8000)
                assert(FCom.getProtocols()[1] == "P")
                assert(FCom.getProtocolFields("P")[1].name == "X")
                local parsed = FCom.parse("P", inputHex)
                assert(parsed.isValid and tonumber(parsed.X) == 18)
                assert(FCom.send(FCom.build("P", {X = 19})))
                """);
            var result = await tools.TestScript(script.Id, manager.ReadSnapshot(script.Id)!.Version, "script",
                "12", expectedSentHex: ["13"]);
            Assert.True(result.Status == "passed", result.Error);
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public void InvalidLuaAndMissingHookAreReported()
    {
        var syntax = ScriptSimulation.Execute(new("local =", "script", "", []));
        Assert.Contains("script.lua:1", syntax.Error);
        var missing = ScriptSimulation.Execute(new("function onReceive() end", "tx", "11", []));
        Assert.Contains("onSend", missing.Error);
    }

    [Fact]
    public async Task AgentCanCompareEditAndRetestWithoutHardware()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var manager = new ScriptManager(directory.FullName);
            var saved = manager.CreateScript("接收", "function onReceive(data) return data end");
            var revision = manager.ReadSnapshot(saved.Id)!.Version;
            await using var server = new ScriptMcpServer(manager, new ScriptMcpWorkspace(manager));
            await server.StartAsync(0, "test");
            await using var transport = new HttpClientTransport(new()
            {
                Endpoint = server.Endpoint!, AdditionalHeaders = new Dictionary<string,string> { ["Authorization"] = "Bearer test" }
            });
            await using var client = await McpClient.CreateAsync(transport);
            Assert.Contains(await client.ListToolsAsync(), tool => tool.Name == "test_script");
            async Task<JsonElement> Call(string tool, object args)
            {
                var inputs = JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(args));
                var result = await client.CallToolAsync(tool, inputs);
                var json = Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;
                Assert.False(result.IsError == true, json);
                return JsonDocument.Parse(json).RootElement.Clone();
            }
            object Case(string version) => new { id = saved.Id, version, mode = "rx", inputHex = "aa550102", expectedOutputHex = "0102" };
            var failed = await Call("test_script", Case(revision));
            Assert.Equal("mismatch", failed.GetProperty("status").GetString());
            Assert.Equal("AA 55 01 02", failed.GetProperty("actualOutputHex").GetString());
            var changed = await Call("edit_script", new { operationId = Guid.NewGuid(), id = saved.Id, version = revision,
                match = "return data", replacement = "return data:sub(7)" });
            var version = changed.GetProperty("version").GetString()!;
            Assert.Equal("version_conflict", (await Call("test_script", Case(revision))).GetProperty("status").GetString());
            var passed = await Call("test_script", Case(version));
            Assert.Equal("passed", passed.GetProperty("status").GetString());
            Assert.Equal("01 02", passed.GetProperty("actualOutputHex").GetString());
            Assert.Equal(version, manager.ReadSnapshot(saved.Id)!.Version);
        }
        finally { directory.Delete(true); }
    }
}

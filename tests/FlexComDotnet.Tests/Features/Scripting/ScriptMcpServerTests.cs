using System.Net;
using System.Text.Json;
using FlexComDotnet.Core.Features.Scripting.Services;
using FlexComDotnet.Features.Scripting;
using ModelContextProtocol.Client;

namespace FlexComDotnet.Tests.Features.Scripting;

public class ScriptMcpServerTests
{
    [Fact]
    public async Task RealClientReadsSavedScriptAndEndpointRequiresCredential()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var manager = new ScriptManager(dir.FullName);
            var script = manager.CreateScript("日志", "FCom.log('你好')");
            await using var server = new ScriptMcpServer(manager, new ScriptMcpWorkspace(manager));
            await server.StartAsync(0, "test-credential");
            await using var conflicting = new ScriptMcpServer(manager, new ScriptMcpWorkspace(manager));
            await Assert.ThrowsAsync<IOException>(() => conflicting.StartAsync(server.Endpoint!.Port, "other"));
            using var http = new HttpClient();
            Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync(server.Endpoint)).StatusCode);
            using var crossOrigin = new HttpRequestMessage(HttpMethod.Post, server.Endpoint);
            crossOrigin.Headers.Add("Origin", "https://unrelated.invalid");
            crossOrigin.Headers.Add("Authorization", "Bearer test-credential");
            Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(crossOrigin)).StatusCode);
            await using var transport = new HttpClientTransport(new HttpClientTransportOptions
            {
                Endpoint = server.Endpoint!,
                AdditionalHeaders = new Dictionary<string,string> { ["Authorization"] = "Bearer test-credential" }
            });
            await using var client = await McpClient.CreateAsync(transport);
            Assert.Contains(await client.ListToolsAsync(), t => t.Name == "list_scripts");
            var reference = await client.CallToolAsync("get_script_reference");
            var referenceText = Assert.IsType<ModelContextProtocol.Protocol.TextContentBlock>(Assert.Single(reference.Content)).Text;
            Assert.Contains("FCom.log", referenceText);
            Assert.Contains("onReceive", referenceText);
            var result = await client.CallToolAsync("read_script", new Dictionary<string,object?> { ["id"] = script.Id });
            Assert.False(result.IsError == true);
            Assert.Contains(script.Id, JsonSerializer.Serialize(result.Content));
        }
        finally { dir.Delete(true); }
    }
}

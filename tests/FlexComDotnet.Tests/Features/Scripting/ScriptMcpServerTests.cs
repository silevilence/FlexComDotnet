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
            using var http = new HttpClient();
            Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync(server.Endpoint)).StatusCode);
            await using var transport = new HttpClientTransport(new HttpClientTransportOptions
            {
                Endpoint = server.Endpoint!,
                AdditionalHeaders = new Dictionary<string,string> { ["Authorization"] = "Bearer test-credential" }
            });
            await using var client = await McpClient.CreateAsync(transport);
            Assert.Contains(await client.ListToolsAsync(), t => t.Name == "list_scripts");
            var result = await client.CallToolAsync("read_script", new Dictionary<string,object?> { ["id"] = script.Id });
            Assert.False(result.IsError == true);
            Assert.Contains(script.Id, JsonSerializer.Serialize(result.Content));
        }
        finally { dir.Delete(true); }
    }
}

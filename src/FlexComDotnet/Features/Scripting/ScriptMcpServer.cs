using System.Net;
using System.Security.Cryptography;
using System.Text;
using FlexComDotnet.Core.Features.Scripting.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FlexComDotnet.Features.Scripting;

public sealed class ScriptMcpServer(IScriptManager manager, ScriptMcpWorkspace workspace,
    Core.Features.Protocol.Services.IProtocolParserService? protocols = null) : IAsyncDisposable
{
    private WebApplication? _app;
    public Uri? Endpoint { get; private set; }

    public async Task StartAsync(int port, string credential)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(credential);
        if (_app != null) throw new InvalidOperationException("MCP 服务已启动");
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [] });
        builder.Configuration.Sources.Clear();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, port));
        builder.Services.AddMcpServer().WithHttpTransport(options => options.Stateless = true)
            .WithTools(new ScriptMcpTools(manager, workspace, protocols));
        var app = builder.Build();
        var expected = Encoding.UTF8.GetBytes("Bearer " + credential);
        app.Use(async (context, next) =>
        {
            var authority = $"127.0.0.1:{context.Connection.LocalPort}";
            var headers = context.Request.Headers;
            if (context.Request.Host.Value != authority ||
                (headers.ContainsKey("Origin") && headers.Origin != "http://" + authority))
            {
                context.Response.StatusCode = 403;
                return;
            }
            if (!CryptographicOperations.FixedTimeEquals(expected, Encoding.UTF8.GetBytes(headers.Authorization.ToString())))
            {
                context.Response.StatusCode = 401;
                return;
            }
            await next();
        });
        app.MapMcp("/mcp");
        try
        {
            await app.StartAsync();
            Endpoint = new Uri(new Uri(app.Urls.Single()), "/mcp");
            _app = app;
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_app == null) return;
        await _app.StopAsync();
        await _app.DisposeAsync();
        _app = null;
        Endpoint = null;
    }
}

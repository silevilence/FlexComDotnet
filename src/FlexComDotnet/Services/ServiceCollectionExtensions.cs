using Microsoft.Extensions.DependencyInjection;
using FlexComDotnet.Core.Features.Serial.Services;
using FlexComDotnet.Core.Features.Serial.ViewModels;
using FlexComDotnet.Core.Features.Layout.Services;
using FlexComDotnet.Core.Features.Checksum.Services;
using FlexComDotnet.Core.Features.Checksum.ViewModels;
using FlexComDotnet.Core.Features.AutoReply.Services;
using FlexComDotnet.Core.Features.AutoReply.ViewModels;
using FlexComDotnet.Core.Features.Network.Services;
using FlexComDotnet.Core.Features.Network.ViewModels;
using FlexComDotnet.Core.Features.Update.Services;
using FlexComDotnet.Core.Features.Update.ViewModels;
using FlexComDotnet.Core.Features.Scripting.Services;
using FlexComDotnet.Core.Features.Scripting.ViewModels;
using FlexComDotnet.Core.Features.Protocol.Services;
using FlexComDotnet.Core.Features.Protocol.ViewModels;
using FlexComDotnet.Core.Features.Visualization.Services;
using FlexComDotnet.Core.Features.Visualization.ViewModels;
using FlexComDotnet.Core.Features.Logging.Services;
using FlexComDotnet.Core.Features.EmojiSupport.Services;
using FlexComDotnet.Core.Features.Driver.Services;
using FlexComDotnet.Core.Features.Driver.ViewModels;

namespace FlexComDotnet.Services;

/// <summary>
/// 服务容器配置
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// 注册应用程序服务
    /// </summary>
    public static IServiceCollection AddAppServices(this IServiceCollection services, string? dataDirectory = null)
    {
        if (dataDirectory != null) System.IO.Directory.CreateDirectory(dataDirectory);
        // Emoji 服务 (单例)
        services.AddSingleton<IEmojiService, EmojiService>();

        // 主题服务 (单例)
        services.AddSingleton<IThemeService, ThemeService>();

        // 驱动生命周期服务 (单例)
        services.AddSingleton<DriverLifecycleService>();
        services.AddSingleton<SerialMonitorService>();
        services.AddSingleton<Core.Features.ProcessMonitor.Services.ProcessMonitorTargets>();
        services.AddSingleton<Core.Features.ProcessMonitor.Services.ProcessMonitorSession>(_ =>
            new(new Core.Features.ProcessMonitor.Services.NativeProcessMonitorTransport()));
        services.AddTransient<Core.Features.ProcessMonitor.ViewModels.ProcessMonitorViewModel>();
        services.AddTransient<Core.Features.UsbCapture.ViewModels.UsbCaptureViewModel>();

        // 配置服务 (单例)
        services.AddSingleton<IConfigurationService>(_ => new JsonConfigurationService(
            dataDirectory == null ? null : System.IO.Path.Combine(dataDirectory, "config.json")));
        
        // 串口服务 (单例)
        services.AddSingleton<ISerialPortService, SerialPortService>();

        // 网络服务 (单例)
        services.AddSingleton<ITcpClientService, TcpClientService>();
        services.AddSingleton<ITcpServerService, TcpServerService>();
        services.AddSingleton<IUdpService, UdpService>();

        // 日志保存服务 (单例)
        services.AddSingleton<ILogSaveService, LogSaveService>();

        // 指令存储服务 (单例)
        services.AddSingleton<ICommandStorageService>(_ => new LiteDbCommandStorageService(
            dataDirectory == null ? null : System.IO.Path.Combine(dataDirectory, "commands.db")));

        // 面板管理器 (单例)
        services.AddSingleton<IPanelManager, PanelManager>();

        // 校验和服务 (单例)
        services.AddSingleton<IChecksumService, ChecksumService>();

        // 协议解析服务 (单例)
        services.AddSingleton<IProtocolParserService, ProtocolParserService>();

        // 数据可视化服务 (单例)
        services.AddSingleton<IVisualizationService, VisualizationService>();

        // 统一日志服务 (单例)
        services.AddSingleton<ILogPersistenceService>(sp =>
        {
            var logsDir = System.IO.Path.Combine(dataDirectory ?? AppDomain.CurrentDomain.BaseDirectory, "logs");
            return new LogPersistenceService(logsDir);
        });
        services.AddSingleton<ILoggingService>(sp =>
        {
            var persistence = sp.GetRequiredService<ILogPersistenceService>();
            return new LoggingService(persistence);
        });

        // 更新服务 (单例)
        services.AddSingleton<IVersionService, VersionService>();
        services.AddSingleton<IGitHubReleaseService, GitHubReleaseService>();
        services.AddSingleton<IDownloadService, DownloadService>();
        services.AddSingleton<IUpdateService, UpdateService>();

        // 脚本服务 (单例)
        services.AddSingleton<IScriptApiBridge>(sp =>
        {
            var serialPortService = sp.GetRequiredService<ISerialPortService>();
            var checksumService = sp.GetRequiredService<IChecksumService>();
            var protocolParserService = sp.GetRequiredService<IProtocolParserService>();
            return new ScriptApiBridge(serialPortService, checksumService, protocolParserService);
        });
        services.AddSingleton<IScriptEngine>(sp =>
        {
            var engine = new ScriptEngine();
            var bridge = sp.GetRequiredService<IScriptApiBridge>();
            engine.RegisterApiBridge(bridge);
            return engine;
        });
        services.AddSingleton<IScriptManager>(sp =>
        {
            var scriptsDir = System.IO.Path.Combine(dataDirectory ?? AppDomain.CurrentDomain.BaseDirectory, "scripts");
            return new ScriptManager(scriptsDir, sp.GetRequiredService<IConfigurationService>().ConfigFilePath);
        });
        services.AddSingleton<Features.Scripting.ScriptMcpWorkspace>();
        services.AddSingleton<Features.Scripting.ScriptMcpServer>();
        services.AddSingleton<IScriptHookService>(sp =>
        {
            var scriptManager = sp.GetRequiredService<IScriptManager>();
            var apiBridge = sp.GetRequiredService<IScriptApiBridge>();
            var scriptEngine = sp.GetRequiredService<IScriptEngine>();
            var serialPortService = sp.GetRequiredService<ISerialPortService>();
            return new ScriptHookService(scriptManager, apiBridge, scriptEngine, serialPortService);
        });

        // 自动回复服务 (单例) - 需要在脚本服务之后注册
        services.AddSingleton<IAutoReplyService>(sp =>
        {
            var serialPortService = sp.GetRequiredService<ISerialPortService>();
            var scriptHookService = sp.GetRequiredService<IScriptHookService>();
            var protocolParserService = sp.GetRequiredService<IProtocolParserService>();
            return new AutoReplyService(serialPortService, scriptHookService, protocolParserService);
        });

        // ViewModels (瞬态)
        services.AddTransient<SerialCommunicationViewModel>(sp =>
        {
            var serialPortService = sp.GetRequiredService<ISerialPortService>();
            var configService = sp.GetRequiredService<IConfigurationService>();
            var logSaveService = sp.GetRequiredService<ILogSaveService>();
            var scriptHookService = sp.GetRequiredService<IScriptHookService>();
            var autoReplyService = sp.GetRequiredService<IAutoReplyService>();
            return new SerialCommunicationViewModel(serialPortService, configService, logSaveService, scriptHookService, autoReplyService);
        });
        services.AddTransient<CommandListViewModel>();
        services.AddTransient<ChecksumCalculatorViewModel>();
        services.AddTransient<AutoReplyViewModel>(sp =>
        {
            var autoReplyService = sp.GetRequiredService<IAutoReplyService>();
            var configService = sp.GetRequiredService<IConfigurationService>();
            var loggingService = sp.GetRequiredService<ILoggingService>();
            var protocolParserService = sp.GetRequiredService<IProtocolParserService>();
            return new AutoReplyViewModel(autoReplyService, configService, loggingService, protocolParserService);
        });
        services.AddTransient<ConnectionConfigViewModel>();
        services.AddTransient<UpdateViewModel>();
        services.AddTransient<ScriptingViewModel>(sp =>
        {
            var engine = sp.GetRequiredService<IScriptEngine>();
            var manager = sp.GetRequiredService<IScriptManager>();
            var bridge = sp.GetRequiredService<IScriptApiBridge>();
            var hookService = sp.GetRequiredService<IScriptHookService>();
            var loggingService = sp.GetRequiredService<ILoggingService>();
            var configService = sp.GetRequiredService<IConfigurationService>();
            return new ScriptingViewModel(engine, manager, bridge, hookService, loggingService, configService);
        });
        services.AddTransient<ProtocolParserViewModel>(sp =>
        {
            var parserService = sp.GetRequiredService<IProtocolParserService>();
            var configService = sp.GetRequiredService<IConfigurationService>();
            var scriptManager = sp.GetService<IScriptManager>();
            return new ProtocolParserViewModel(parserService, configService, scriptManager);
        });
        services.AddTransient<DataVisualizationViewModel>();
        services.AddTransient<SerialMonitorViewModel>();

        return services;
    }
}

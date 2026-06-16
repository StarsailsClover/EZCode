using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using EZCode.Host.Services;
using Serilog;

namespace EZCode.Host;

/// <summary>
/// EZCode Console Host - 架构验证版本
/// </summary>
class Program
{
    private static IServiceProvider? _serviceProvider;
    private static EzCodeMcpServer? _mcpServer;
    
    static async Task Main(string[] args)
    {
        var interactiveMode = IsInteractiveMode(args);

        try
        {
            InitializeServices(interactiveMode);

            var extensionManager = _serviceProvider!.GetRequiredService<ExtensionManager>();
            _mcpServer = _serviceProvider.GetRequiredService<EzCodeMcpServer>();

            if (interactiveMode)
            {
                extensionManager.ExtensionLoaded += (_, e) =>
                    Console.WriteLine($"      ✓ Extension loaded: {e.Extension.Id} v{e.Extension.Version}");
                extensionManager.ExtensionError += (_, e) =>
                    Console.WriteLine($"      ✗ Extension error: {e.Exception.Message}");
            }

            await extensionManager.LoadAllExtensionsAsync();
            await _mcpServer.StartAsync(CancellationToken.None);

            if (interactiveMode)
            {
                await RunInteractiveAsync(extensionManager);
            }
            else
            {
                await WaitForShutdownAsync();
            }
        }
        finally
        {
            if (_mcpServer != null)
            {
                await _mcpServer.StopAsync();
            }

            (_serviceProvider as IDisposable)?.Dispose();
            Log.CloseAndFlush();
        }
    }

    static void InitializeServices(bool interactiveMode)
    {
        var services = new ServiceCollection();
        
        // 配置日志
        var logDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "EZCode", "Logs");
        Directory.CreateDirectory(logDir);
        
        var loggerConfiguration = new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.File(
                Path.Combine(logDir, "ezcode-.log"),
                rollingInterval: RollingInterval.Day,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss} [{Level}] {Message}{NewLine}{Exception}");

        if (interactiveMode)
        {
            loggerConfiguration = loggerConfiguration.WriteTo.Console();
        }

        Log.Logger = loggerConfiguration.CreateLogger();
        
        services.AddLogging(builder => builder.AddSerilog());
        
        // 注册核心服务
        services.AddSingleton<ExtensionManager>();
        services.AddSingleton<IExtensionManager>(sp => sp.GetRequiredService<ExtensionManager>());
        
        services.AddSingleton<MarketClient>();
        services.AddSingleton<IMarketClient>(sp => sp.GetRequiredService<MarketClient>());
        
        services.AddSingleton<EzCodeMcpServer>();
        
        _serviceProvider = services.BuildServiceProvider();
    }

    static bool IsInteractiveMode(string[] args)
    {
        if (args.Contains("--mcp", StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        if (args.Contains("--interactive", StringComparer.OrdinalIgnoreCase))
        {
            return true;
        }

        return !Console.IsInputRedirected && !Console.IsOutputRedirected;
    }

    static async Task RunInteractiveAsync(ExtensionManager extensionManager)
    {
        Console.WriteLine("╔════════════════════════════════════════════════╗");
        Console.WriteLine("║     EZCode v2.0 - Architecture Verification   ║");
        Console.WriteLine("╚════════════════════════════════════════════════╝");
        Console.WriteLine();

        Console.WriteLine("[1/3] Extensions loaded:");
        var extensions = extensionManager.LoadedExtensions.ToList();
        Console.WriteLine($"      Total extensions loaded: {extensions.Count}");
        foreach (var ext in extensions)
        {
            Console.WriteLine($"      - {ext.Name} ({ext.Id}) v{ext.Version}");
        }

        Console.WriteLine("[2/3] MCP server started");
        Console.WriteLine("[3/3] EZCode Host is running");
        Console.WriteLine();
        Console.WriteLine("Commands:");
        Console.WriteLine("  list     - List loaded extensions");
        Console.WriteLine("  quit     - Exit");
        Console.WriteLine();

        while (true)
        {
            Console.Write("ezcode> ");
            var input = Console.ReadLine()?.Trim().ToLowerInvariant();

            switch (input)
            {
                case "list":
                    ListExtensions(extensionManager);
                    break;
                case "quit":
                case "exit":
                    Console.WriteLine();
                    Console.WriteLine("Shutting down...");
                    Console.WriteLine("Goodbye!");
                    return;
                default:
                    if (!string.IsNullOrEmpty(input))
                    {
                        Console.WriteLine("Unknown command. Use: list, quit");
                    }
                    break;
            }
        }
    }

    static async Task WaitForShutdownAsync()
    {
        if (_mcpServer == null)
        {
            return;
        }

        while (_mcpServer.IsRunning)
        {
            await Task.Delay(200);
        }
    }
    
    static void ListExtensions(ExtensionManager manager)
    {
        var extensions = manager.LoadedExtensions.ToList();
        if (extensions.Count == 0)
        {
            Console.WriteLine("No extensions loaded.");
            return;
        }
        
        Console.WriteLine();
        Console.WriteLine("Loaded Extensions:");
        Console.WriteLine("────────────────────");
        foreach (var ext in extensions)
        {
            Console.WriteLine($"  📦 {ext.Name}");
            Console.WriteLine($"     ID:      {ext.Id}");
            Console.WriteLine($"     Version: {ext.Version}");
            Console.WriteLine($"     Author:  {ext.Author ?? "Unknown"}");
            if (!string.IsNullOrEmpty(ext.Description))
            {
                Console.WriteLine($"     Desc:    {ext.Description}");
            }
            Console.WriteLine();
        }
    }
}

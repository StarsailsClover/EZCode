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
        Console.WriteLine("╔════════════════════════════════════════════════╗");
        Console.WriteLine("║     EZCode v2.0 - Architecture Verification   ║");
        Console.WriteLine("╚════════════════════════════════════════════════╝");
        Console.WriteLine();
        
        // 1. 初始化服务
        Console.WriteLine("[1/5] Initializing services...");
        InitializeServices();
        
        // 2. 启动MCP服务器
        Console.WriteLine("[2/5] Starting MCP server...");
        _mcpServer = _serviceProvider!.GetRequiredService<EzCodeMcpServer>();
        await _mcpServer.StartAsync(CancellationToken.None);
        Console.WriteLine("      ✓ MCP Server started");
        
        // 3. 加载扩展包
        Console.WriteLine("[3/5] Loading extensions...");
        var extensionManager = _serviceProvider.GetRequiredService<ExtensionManager>();
        
        // 订阅扩展包加载事件
        extensionManager.ExtensionLoaded += (s, e) =>
        {
            Console.WriteLine($"      ✓ Extension loaded: {e.Extension.Id} v{e.Extension.Version}");
        };
        
        extensionManager.ExtensionError += (s, e) =>
        {
            Console.WriteLine($"      ✗ Extension error: {e.Exception.Message}");
        };
        
        await extensionManager.LoadAllExtensionsAsync();
        
        // 4. 显示加载状态
        Console.WriteLine("[4/5] Extension load status:");
        var extensions = extensionManager.LoadedExtensions.ToList();
        Console.WriteLine($"      Total extensions loaded: {extensions.Count}");
        foreach (var ext in extensions)
        {
            Console.WriteLine($"      - {ext.Name} ({ext.Id}) v{ext.Version}");
        }
        
        // 5. 启动交互模式
        Console.WriteLine();
        Console.WriteLine("[5/5] EZCode Host is running!");
        Console.WriteLine();
        Console.WriteLine("Commands:");
        Console.WriteLine("  list     - List loaded extensions");
        Console.WriteLine("  mcp      - Test MCP tool call");
        Console.WriteLine("  quit     - Exit");
        Console.WriteLine();
        
        // 交互循环
        while (true)
        {
            Console.Write("ezcode> ");
            var input = Console.ReadLine()?.Trim().ToLower();
            
            switch (input)
            {
                case "list":
                    ListExtensions(extensionManager);
                    break;
                    
                case "mcp":
                    await TestMcpAsync();
                    break;
                    
                case "quit":
                case "exit":
                    goto cleanup;
                    
                default:
                    if (!string.IsNullOrEmpty(input))
                    {
                        Console.WriteLine("Unknown command. Use: list, mcp, quit");
                    }
                    break;
            }
        }
        
    cleanup:
        Console.WriteLine();
        Console.WriteLine("Shutting down...");
        await _mcpServer.StopAsync();
        (extensionManager as IDisposable)?.Dispose();
        Console.WriteLine("Goodbye!");
    }
    
    static void InitializeServices()
    {
        var services = new ServiceCollection();
        
        // 配置日志
        var logDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "EZCode", "Logs");
        Directory.CreateDirectory(logDir);
        
        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.Console()
            .WriteTo.File(
                Path.Combine(logDir, "ezcode-.log"),
                rollingInterval: RollingInterval.Day,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss} [{Level}] {Message}{NewLine}{Exception}")
            .CreateLogger();
        
        services.AddLogging(builder => builder.AddSerilog());
        
        // 注册核心服务
        services.AddSingleton<ExtensionManager>();
        services.AddSingleton<IExtensionManager>(sp => sp.GetRequiredService<ExtensionManager>());
        
        services.AddSingleton<MarketClient>();
        services.AddSingleton<IMarketClient>(sp => sp.GetRequiredService<MarketClient>());
        
        services.AddSingleton<EzCodeMcpServer>();
        
        _serviceProvider = services.BuildServiceProvider();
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
    
    static async Task TestMcpAsync()
    {
        Console.WriteLine();
        Console.WriteLine("Testing MCP functionality...");
        Console.WriteLine("(In a real scenario, this would call MCP tools via stdio)");
        Console.WriteLine();
    }
}

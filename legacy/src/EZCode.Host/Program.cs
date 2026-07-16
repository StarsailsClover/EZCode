using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using EZCode.Host.Services;
using EZCode.Host.ViewModels;
using Serilog;
using Avalonia;

namespace EZCode.Host;

class Program
{
    private static IServiceProvider? _serviceProvider;
    private static EzCodeMcpServer? _mcpServer;

    [STAThread]
    static async Task Main(string[] args)
    {
        var mode = DetectMode(args);

        switch (mode)
        {
            case RunMode.Gui:
                StartGui(args);
                break;
            case RunMode.Mcp:
                await StartMcpAsync(args);
                break;
            case RunMode.Interactive:
                await StartInteractiveAsync(args);
                break;
        }
    }

    enum RunMode { Gui, Mcp, Interactive }

    static RunMode DetectMode(string[] args)
    {
        if (args.Contains("--mcp", StringComparer.OrdinalIgnoreCase))
            return RunMode.Mcp;
        if (args.Contains("--interactive", StringComparer.OrdinalIgnoreCase))
            return RunMode.Interactive;
        return RunMode.Gui;
    }

    // ==================== GUI Mode ====================

    static void StartGui(string[] args)
    {
        InitializeServices(interactiveMode: false);
        App.SetServices(_serviceProvider!);
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();

    // ==================== MCP Mode ====================

    static async Task StartMcpAsync(string[] args)
    {
        try
        {
            InitializeServices(interactiveMode: false);
            var extensionManager = _serviceProvider!.GetRequiredService<ExtensionManager>();
            _mcpServer = _serviceProvider.GetRequiredService<EzCodeMcpServer>();

            await extensionManager.LoadAllExtensionsAsync();
            await _mcpServer.StartAsync(CancellationToken.None, useStdio: true);

            await WaitForShutdownAsync();
        }
        finally
        {
            if (_mcpServer != null) await _mcpServer.StopAsync();
            (_serviceProvider as IDisposable)?.Dispose();
            Log.CloseAndFlush();
        }
    }

    // ==================== Interactive Mode ====================

    static async Task StartInteractiveAsync(string[] args)
    {
        try
        {
            InitializeServices(interactiveMode: true);

            var extensionManager = _serviceProvider!.GetRequiredService<ExtensionManager>();
            _mcpServer = _serviceProvider.GetRequiredService<EzCodeMcpServer>();

            extensionManager.ExtensionLoaded += (_, e) =>
                Console.WriteLine($"      ✓ Extension loaded: {e.Extension.Id} v{e.Extension.Version}");
            extensionManager.ExtensionError += (_, e) =>
                Console.WriteLine($"      ✗ Extension error: {e.Exception.Message}");

            await extensionManager.LoadAllExtensionsAsync();
            await _mcpServer.StartAsync(CancellationToken.None, useStdio: false);

            await RunInteractiveConsoleAsync(extensionManager);
        }
        finally
        {
            if (_mcpServer != null) await _mcpServer.StopAsync();
            (_serviceProvider as IDisposable)?.Dispose();
            Log.CloseAndFlush();
        }
    }

    // ==================== Service Initialization ====================

    static void InitializeServices(bool interactiveMode)
    {
        var services = new ServiceCollection();

        var logDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "EZCode", "Logs");

        try { Directory.CreateDirectory(logDir); } catch { }

        var loggerConfiguration = new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.File(
                Path.Combine(logDir, "ezcode-.log"),
                rollingInterval: RollingInterval.Day,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss} [{Level}] {Message}{NewLine}{Exception}");

        if (interactiveMode)
            loggerConfiguration = loggerConfiguration.WriteTo.Console();

        Log.Logger = loggerConfiguration.CreateLogger();
        services.AddLogging(builder => builder.AddSerilog());

        // 核心服务
        services.AddSingleton<ExtensionManager>();
        services.AddSingleton<IExtensionManager>(sp => sp.GetRequiredService<ExtensionManager>());
        services.AddSingleton<MarketClient>();
        services.AddSingleton<IMarketClient>(sp => sp.GetRequiredService<MarketClient>());
        services.AddSingleton<EzCodeMcpServer>();

        // ViewModels (for GUI binding)
        services.AddSingleton<MainWindowViewModel>();

        _serviceProvider = services.BuildServiceProvider();
    }

    // ==================== Helpers ====================

    static async Task RunInteractiveConsoleAsync(ExtensionManager extensionManager)
    {
        Console.WriteLine("╔════════════════════════════════════════════════╗");
        Console.WriteLine("║     EZCode v2.0 - Interactive Console         ║");
        Console.WriteLine("╚════════════════════════════════════════════════╝");
        Console.WriteLine();

        var extensions = extensionManager.LoadedExtensions.ToList();
        Console.WriteLine($"Extensions loaded: {extensions.Count}");
        foreach (var ext in extensions)
            Console.WriteLine($"  - {ext.Name} ({ext.Id}) v{ext.Version}");

        Console.WriteLine();
        Console.WriteLine("Commands: list, quit");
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
                    Console.WriteLine("Shutting down...");
                    return;
                default:
                    if (!string.IsNullOrEmpty(input))
                        Console.WriteLine("Unknown command. Use: list, quit");
                    break;
            }
        }
    }

    static async Task WaitForShutdownAsync()
    {
        if (_mcpServer == null) return;
        while (_mcpServer.IsRunning)
            await Task.Delay(200);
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
        foreach (var ext in extensions)
            Console.WriteLine($"  {ext.Name} | {ext.Id} | v{ext.Version} | {ext.Author ?? "Unknown"}");
        Console.WriteLine();
    }
}

using System;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Microsoft.Extensions.DependencyInjection;
using EZCode.Host.Services;
using EZCode.Host.ViewModels;

namespace EZCode.Host;

public partial class App : Application
{
    public static IServiceProvider? Services { get; private set; }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // 加载扩展和启动 MCP 服务
            LoadExtensionsAsync().GetAwaiter().GetResult();

            desktop.MainWindow = new MainWindow
            {
                DataContext = Services?.GetRequiredService<MainWindowViewModel>()
            };
        }
        base.OnFrameworkInitializationCompleted();
    }

    private async System.Threading.Tasks.Task LoadExtensionsAsync()
    {
        if (Services == null) return;

        var extensionManager = Services.GetRequiredService<ExtensionManager>();
        var mcpServer = Services.GetRequiredService<EzCodeMcpServer>();

        await extensionManager.LoadAllExtensionsAsync();
        await mcpServer.StartAsync(System.Threading.CancellationToken.None, useStdio: false);
    }

    public static void SetServices(IServiceProvider services)
    {
        Services = services;
    }
}

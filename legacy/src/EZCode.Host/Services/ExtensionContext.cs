using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using EZCode.Plugins.Abstractions;
using Microsoft.Extensions.Logging;

namespace EZCode.Host.Services;

/// <summary>
/// 扩展包上下文实现
/// </summary>
public class ExtensionContext : IExtensionContext
{
    private readonly IServiceProvider _serviceProvider;
    private readonly string _extensionId;
    private readonly ILogger _logger;
    
    public IServiceProvider Services => _serviceProvider;
    
    public IEventAggregator Events { get; }
    
    public ISettingsManager Settings { get; }
    
    public ILogger Logger => _logger;
    
    public IWindowManager Windows { get; }
    
    public IMcpServerBuilder Mcp { get; }
    
    public string DataDirectory { get; }
    
    public string ExtensionDirectory { get; }

    internal ExtensionMcpBuilder McpBuilder => (ExtensionMcpBuilder)Mcp;
    
    public ExtensionContext(
        IServiceProvider serviceProvider,
        string extensionDirectory,
        string extensionId,
        ILogger logger)
    {
        _serviceProvider = serviceProvider;
        _extensionId = extensionId;
        _logger = logger;
        
        ExtensionDirectory = extensionDirectory;
        DataDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "EZCode",
            "Data",
            extensionId);
        
        try
        {
            Directory.CreateDirectory(DataDirectory);
        }
        catch
        {
            // Fallback: use extension directory for data if AppData is unavailable
            DataDirectory = Path.Combine(extensionDirectory, "Data");
            Directory.CreateDirectory(DataDirectory);
        }
        
        // 初始化子服务
        Events = new EventAggregator();
        Settings = new ExtensionSettingsManager(DataDirectory);
        Windows = new WindowManager(serviceProvider);
        Mcp = new ExtensionMcpBuilder(extensionId, serviceProvider);
    }
}

/// <summary>
/// 事件聚合器实现
/// </summary>
public class EventAggregator : IEventAggregator
{
    private readonly Dictionary<Type, List<Delegate>> _handlers = new();
    
    public void Publish<TEvent>(TEvent eventData) where TEvent : class
    {
        var eventType = typeof(TEvent);
        if (_handlers.TryGetValue(eventType, out var handlers))
        {
            foreach (var handler in handlers.ToList())
            {
                try
                {
                    ((Action<TEvent>)handler)(eventData);
                }
                catch
                {
                    // 忽略处理异常
                }
            }
        }
    }
    
    public IDisposable Subscribe<TEvent>(Action<TEvent> handler) where TEvent : class
    {
        var eventType = typeof(TEvent);
        if (!_handlers.ContainsKey(eventType))
        {
            _handlers[eventType] = new List<Delegate>();
        }
        
        _handlers[eventType].Add(handler);
        
        return new Subscription(() =>
        {
            if (_handlers.TryGetValue(eventType, out var handlers))
            {
                handlers.Remove(handler);
            }
        });
    }
    
    private class Subscription : IDisposable
    {
        private readonly Action _unsubscribe;
        
        public Subscription(Action unsubscribe)
        {
            _unsubscribe = unsubscribe;
        }
        
        public void Dispose()
        {
            _unsubscribe();
        }
    }
}

/// <summary>
/// 扩展包设置管理器
/// </summary>
public class ExtensionSettingsManager : ISettingsManager
{
    private readonly string _settingsPath;
    private readonly Dictionary<string, JsonElement> _settings;
    
    public ExtensionSettingsManager(string dataDirectory)
    {
        _settingsPath = Path.Combine(dataDirectory, "settings.json");
        _settings = LoadSettings();
    }
    
    public T? Get<T>(string key)
    {
        if (_settings.TryGetValue(key, out var value))
        {
            try
            {
                return value.Deserialize<T>();
            }
            catch
            {
                return default;
            }
        }
        return default;
    }
    
    public void Set<T>(string key, T value)
    {
        _settings[key] = JsonSerializer.SerializeToElement(value);
    }
    
    public async Task SaveAsync()
    {
        var json = JsonSerializer.Serialize(_settings, new JsonSerializerOptions
        {
            WriteIndented = true
        });
        await File.WriteAllTextAsync(_settingsPath, json);
    }
    
    private Dictionary<string, JsonElement> LoadSettings()
    {
        if (File.Exists(_settingsPath))
        {
            try
            {
                var json = File.ReadAllText(_settingsPath);
                return JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json) ?? new();
            }
            catch
            {
                return new();
            }
        }
        return new();
    }
}

/// <summary>
/// 窗口管理器实现 - 基于 Avalonia
/// </summary>
public class WindowManager : IWindowManager
{
    private readonly IServiceProvider _serviceProvider;
    
    public WindowManager(IServiceProvider serviceProvider)
    {
        _serviceProvider = serviceProvider;
    }
    
    public void ShowWindow<T>(T viewModel) where T : class
    {
        var window = new Avalonia.Controls.Window
        {
            Title = $"EZCode - {typeof(T).Name.Replace("ViewModel", "")}",
            Width = 800,
            Height = 600,
            WindowStartupLocation = Avalonia.Controls.WindowStartupLocation.CenterOwner,
            DataContext = viewModel
        };
        window.Show();
    }
    
    public void ShowNotification(string title, string message)
    {
        var dialog = new Avalonia.Controls.Window
        {
            Title = title,
            Width = 400,
            Height = 200,
            WindowStartupLocation = Avalonia.Controls.WindowStartupLocation.CenterScreen,
            Content = new Avalonia.Controls.StackPanel
            {
                Margin = new Avalonia.Thickness(20),
                Spacing = 12,
                Children =
                {
                    new Avalonia.Controls.TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                    new Avalonia.Controls.Button { Content = "OK", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center }
                }
            }
        };
        ((Avalonia.Controls.Button)((Avalonia.Controls.StackPanel)dialog.Content).Children[1]).Click += (_, _) => dialog.Close();
        dialog.Show();
    }
    
    public void ShowDialog<T>(T viewModel) where T : class
    {
        var dialog = new Avalonia.Controls.Window
        {
            Title = $"EZCode - {typeof(T).Name.Replace("ViewModel", "")}",
            Width = 600,
            Height = 400,
            WindowStartupLocation = Avalonia.Controls.WindowStartupLocation.CenterOwner,
            DataContext = viewModel
        };
        dialog.ShowDialog(Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.MainWindow
            : dialog);
    }
}

/// <summary>
/// 扩展包MCP构建器
/// </summary>
public class ExtensionMcpBuilder : IMcpServerBuilder
{
    private readonly string _extensionId;
    private readonly IServiceProvider _serviceProvider;
    private readonly List<McpToolRegistration> _tools = new();
    private readonly List<McpResourceRegistration> _resources = new();
    private readonly List<McpPromptRegistration> _prompts = new();
    
    public ExtensionMcpBuilder(string extensionId, IServiceProvider serviceProvider)
    {
        _extensionId = extensionId;
        _serviceProvider = serviceProvider;
    }
    
    public IMcpServerBuilder AddTool(string name, string description, Delegate handler)
    {
        _tools.Add(new McpToolRegistration
        {
            Name = name,
            Description = description,
            Handler = handler
        });
        return this;
    }
    
    public IMcpServerBuilder AddResource(string uri, string description, Func<Uri, Task<ResourceContent>> handler)
    {
        _resources.Add(new McpResourceRegistration
        {
            Uri = uri,
            Description = description,
            Handler = handler
        });
        return this;
    }
    
    public IMcpServerBuilder AddPrompt(string name, string description, Func<Task<PromptMessage>> handler)
    {
        _prompts.Add(new McpPromptRegistration
        {
            Name = name,
            Description = description,
            Handler = handler
        });
        return this;
    }
    
    internal IEnumerable<McpToolRegistration> GetTools() => _tools;
    internal IEnumerable<McpResourceRegistration> GetResources() => _resources;
    internal IEnumerable<McpPromptRegistration> GetPrompts() => _prompts;
}

internal class McpToolRegistration
{
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public Delegate Handler { get; set; } = null!;
}

internal class McpResourceRegistration
{
    public string Uri { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public Func<Uri, Task<ResourceContent>> Handler { get; set; } = null!;
}

internal class McpPromptRegistration
{
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public Func<Task<PromptMessage>> Handler { get; set; } = null!;
}

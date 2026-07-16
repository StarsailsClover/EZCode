using EZCode.Plugins.Abstractions;
using Microsoft.Extensions.Logging;

namespace EZCode.HelloWorld;

/// <summary>
/// Hello World 测试扩展包
/// 用于验证EZCode扩展架构
/// </summary>
public class HelloWorldPlugin : IExtensionPackage
{
    private IExtensionContext? _context;
    private int _callCount = 0;
    private readonly List<IDisposable> _subscriptions = new();
    
    public string Id => "ezcode.demo.helloworld";
    public string Name => "Hello World";
    public string Version => "1.0.0";
    public string? Description => "EZCode扩展架构验证包 - 测试MCP工具注册、事件发布、设置存储";
    public string? Author => "EZCode Team";
    public ExtensionManifest Manifest { get; set; } = null!;
    
    public async Task<InitializationResult> InitializeAsync(IExtensionContext context)
    {
        _context = context;
        
        context.Logger.LogInformation("╔════════════════════════════════════╗");
        context.Logger.LogInformation("║     Hello World Plugin Loaded!     ║");
        context.Logger.LogInformation("╚════════════════════════════════════╝");
        context.Logger.LogInformation($"Data Directory: {context.DataDirectory}");
        
        // 测试1: 注册MCP工具
        RegisterMcpTools(context);
        
        // 测试2: 设置存储
        await TestSettingsAsync(context);
        
        // 测试3: 事件发布/订阅
        TestEvents(context);
        
        // 测试4: 模拟一些工作
        await DoSomeWorkAsync(context);
        
        return InitializationResult.Ok(new Dictionary<string, object>
        {
            ["testStatus"] = "passed",
            ["toolsRegistered"] = 3,
            ["timestamp"] = DateTime.UtcNow
        });
    }
    
    private void RegisterMcpTools(IExtensionContext context)
    {
        // 工具1: 简单的问候
        context.Mcp.AddTool("hello_greet", "向用户问好", (string name) =>
        {
            _callCount++;
            return $"👋 Hello, {name}! This is call #{_callCount} from HelloWorld plugin.";
        });
        
        // 工具2: 获取系统信息
        context.Mcp.AddTool("hello_system_info", "获取系统信息", () =>
        {
            return new
            {
                os = Environment.OSVersion.ToString(),
                machineName = Environment.MachineName,
                userName = Environment.UserName,
                processorCount = Environment.ProcessorCount,
                workingSet = Environment.WorkingSet,
                pluginVersion = Version
            };
        });
        
        // 工具3: 调用计数器
        context.Mcp.AddTool("hello_get_stats", "获取插件统计信息", () =>
        {
            return new
            {
                callCount = _callCount,
                pluginId = Id,
                initializedAt = DateTime.UtcNow
            };
        });
        
        context.Logger.LogInformation("✅ Registered 3 MCP tools");
    }
    
    private async Task TestSettingsAsync(IExtensionContext context)
    {
        // 写入设置
        context.Settings.Set("testValue", "Hello from plugin!");
        context.Settings.Set("initializedAt", DateTime.UtcNow);
        context.Settings.Set("randomNumber", Random.Shared.Next(1000));
        
        // 保存
        await context.Settings.SaveAsync();
        
        // 读取验证
        var testValue = context.Settings.Get<string>("testValue");
        context.Logger.LogInformation($"✅ Settings test: {testValue}");
    }
    
    private void TestEvents(IExtensionContext context)
    {
        // 发布一个测试事件
        context.Events.Publish(new PluginLoadedEvent
        {
            PluginId = Id,
            PluginName = Name,
            Timestamp = DateTime.UtcNow
        });
        
        // 订阅事件
        var subscription = context.Events.Subscribe<TestEvent>(evt =>
        {
            context.Logger.LogInformation($"📨 Received event: {evt.Message}");
        });
        _subscriptions.Add(subscription);
        
        // 触发测试事件
        context.Events.Publish(new TestEvent { Message = "Hello from HelloWorld plugin!" });
        
        context.Logger.LogInformation("✅ Event system test passed");
    }
    
    private async Task DoSomeWorkAsync(IExtensionContext context)
    {
        // 模拟异步工作
        context.Logger.LogInformation("🔄 Doing some async work...");
        await Task.Delay(100);
        
        // 在数据目录创建测试文件
        var testFile = Path.Combine(context.DataDirectory, "test.txt");
        await File.WriteAllTextAsync(testFile, $"Hello World plugin initialized at {DateTime.UtcNow}");
        
        context.Logger.LogInformation($"✅ Created test file: {testFile}");
    }
    
    public Task ShutdownAsync()
    {
        foreach (var subscription in _subscriptions)
        {
            subscription.Dispose();
        }
        _subscriptions.Clear();

        _context?.Logger.LogInformation("👋 Hello World plugin shutting down...");
        return Task.CompletedTask;
    }
    
    public ValueTask DisposeAsync()
    {
        _context?.Logger.LogInformation("🗑️ Hello World plugin disposed");
        return ValueTask.CompletedTask;
    }

    private void OnPluginLoad(IExtensionContext context)
    {
        context.Logger.LogInformation("HelloWorld onLoad hook executed");
    }

    private void OnPluginUnload(IExtensionContext context)
    {
        context.Logger.LogInformation("HelloWorld onUnload hook executed");
    }
    
    // 可返回的MCP工具描述符
    public IEnumerable<IMcpToolDescriptor>? GetMcpTools()
    {
        return new[]
        {
            new McpToolDescriptor
            {
                Name = "hello_advanced",
                Description = "高级问候功能",
                Handler = (string name, string? greeting) => 
                    $"{greeting ?? "Hello"}, {name}! [Advanced]"
            }
        };
    }
}

// 事件定义
public class PluginLoadedEvent
{
    public string PluginId { get; set; } = string.Empty;
    public string PluginName { get; set; } = string.Empty;
    public DateTime Timestamp { get; set; }
}

public class TestEvent
{
    public string Message { get; set; } = string.Empty;
}

// MCP工具描述符实现
public class McpToolDescriptor : IMcpToolDescriptor
{
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public Delegate Handler { get; set; } = null!;
}

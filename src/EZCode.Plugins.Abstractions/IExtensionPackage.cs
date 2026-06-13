using Microsoft.Extensions.Logging;

namespace EZCode.Plugins.Abstractions;

/// <summary>
/// 扩展包核心接口 - 所有扩展包必须实现
/// </summary>
public interface IExtensionPackage : IAsyncDisposable
{
    /// <summary>
    /// 扩展包唯一标识符 (如: ezcode.core.git)
    /// </summary>
    string Id { get; }
    
    /// <summary>
    /// 扩展包显示名称
    /// </summary>
    string Name { get; }
    
    /// <summary>
    /// 扩展包版本
    /// </summary>
    string Version { get; }
    
    /// <summary>
    /// 扩展包描述
    /// </summary>
    string? Description { get; }
    
    /// <summary>
    /// 扩展包作者
    /// </summary>
    string? Author { get; }
    
    /// <summary>
    /// 扩展包清单 (原始JSON)
    /// </summary>
    ExtensionManifest Manifest { get; }
    
    /// <summary>
    /// 初始化扩展包
    /// </summary>
    /// <param name="context">扩展上下文</param>
    /// <returns>初始化结果</returns>
    Task<InitializationResult> InitializeAsync(IExtensionContext context);
    
    /// <summary>
    /// 关闭扩展包
    /// </summary>
    Task ShutdownAsync();
    
    /// <summary>
    /// 获取扩展包提供的MCP工具 (可选)
    /// </summary>
    IEnumerable<IMcpToolDescriptor>? GetMcpTools() => null;
    
    /// <summary>
    /// 获取扩展包提供的UI组件 (可选)
    /// </summary>
    IEnumerable<IUiComponentDescriptor>? GetUiComponents() => null;
}

/// <summary>
/// 扩展包初始化结果
/// </summary>
public record InitializationResult
{
    public bool Success { get; init; }
    public string? ErrorMessage { get; init; }
    public Dictionary<string, object>? Metadata { get; init; }
    
    public static InitializationResult Ok(Dictionary<string, object>? metadata = null) => 
        new() { Success = true, Metadata = metadata };
    
    public static InitializationResult Failed(string error) => 
        new() { Success = false, ErrorMessage = error };
}

/// <summary>
/// 扩展包上下文 - 提供宿主程序的服务访问
/// </summary>
public interface IExtensionContext
{
    /// <summary>
    /// 服务提供者
    /// </summary>
    IServiceProvider Services { get; }
    
    /// <summary>
    /// 事件聚合器 - 跨扩展包通信
    /// </summary>
    IEventAggregator Events { get; }
    
    /// <summary>
    /// 设置管理器
    /// </summary>
    ISettingsManager Settings { get; }
    
    /// <summary>
    /// 日志记录器
    /// </summary>
    ILogger Logger { get; }
    
    /// <summary>
    /// 窗口管理器
    /// </summary>
    IWindowManager Windows { get; }
    
    /// <summary>
    /// MCP服务器构建器 - 注册MCP工具
    /// </summary>
    IMcpServerBuilder Mcp { get; }
    
    /// <summary>
    /// 扩展包自身的数据目录
    /// </summary>
    string DataDirectory { get; }
    
    /// <summary>
    /// 扩展包安装目录
    /// </summary>
    string ExtensionDirectory { get; }
}

/// <summary>
/// 事件聚合器接口
/// </summary>
public interface IEventAggregator
{
    void Publish<TEvent>(TEvent eventData) where TEvent : class;
    IDisposable Subscribe<TEvent>(Action<TEvent> handler) where TEvent : class;
}

/// <summary>
/// 设置管理器接口
/// </summary>
public interface ISettingsManager
{
    T? Get<T>(string key);
    void Set<T>(string key, T value);
    Task SaveAsync();
}

/// <summary>
/// 窗口管理器接口
/// </summary>
public interface IWindowManager
{
    void ShowWindow<T>(T viewModel) where T : class;
    void ShowNotification(string title, string message);
    void ShowDialog<T>(T viewModel) where T : class;
}

/// <summary>
/// MCP服务器构建器接口
/// </summary>
public interface IMcpServerBuilder
{
    IMcpServerBuilder AddTool(string name, string description, Delegate handler);
    IMcpServerBuilder AddResource(string uri, string description, Func<Uri, Task<ResourceContent>> handler);
    IMcpServerBuilder AddPrompt(string name, string description, Func<Task<PromptMessage>> handler);
}

/// <summary>
/// MCP工具描述符
/// </summary>
public interface IMcpToolDescriptor
{
    string Name { get; }
    string Description { get; }
    Delegate Handler { get; }
}

/// <summary>
/// UI组件描述符
/// </summary>
public interface IUiComponentDescriptor
{
    string Id { get; }
    string Type { get; }
    Dictionary<string, object> Properties { get; }
}

/// <summary>
/// 资源内容
/// </summary>
public record ResourceContent
{
    public required string MimeType { get; init; }
    public string? Text { get; init; }
    public byte[]? Binary { get; init; }
}

/// <summary>
/// 提示消息
/// </summary>
public record PromptMessage
{
    public required string Role { get; init; }
    public required PromptContent Content { get; init; }
}

public record PromptContent
{
    public string? Text { get; init; }
    public string? Type { get; init; } // text, image
}

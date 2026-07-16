using System.Text.Json.Serialization;

namespace EZCode.Plugins.Abstractions;

/// <summary>
/// 扩展包清单 - ezcode.json的强类型表示
/// </summary>
public class ExtensionManifest
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;
    
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;
    
    [JsonPropertyName("version")]
    public string Version { get; set; } = "1.0.0";
    
    [JsonPropertyName("description")]
    public string? Description { get; set; }
    
    [JsonPropertyName("author")]
    public string? Author { get; set; }
    
    [JsonPropertyName("license")]
    public string? License { get; set; }
    
    [JsonPropertyName("icon")]
    public string? Icon { get; set; }
    
    [JsonPropertyName("minAppVersion")]
    public string MinAppVersion { get; set; } = "1.0.0";
    
    [JsonPropertyName("maxAppVersion")]
    public string? MaxAppVersion { get; set; }
    
    [JsonPropertyName("type")]
    public string Type { get; set; } = "core";
    
    [JsonPropertyName("entryAssembly")]
    public string EntryAssembly { get; set; } = string.Empty;
    
    [JsonPropertyName("entryClass")]
    public string EntryClass { get; set; } = string.Empty;
    
    [JsonPropertyName("dependencies")]
    public Dictionary<string, string> Dependencies { get; set; } = new();
    
    [JsonPropertyName("permissions")]
    public List<string> Permissions { get; set; } = new();
    
    [JsonPropertyName("features")]
    public List<string> Features { get; set; } = new();
    
    [JsonPropertyName("mcp")]
    public McpConfiguration? Mcp { get; set; }
    
    [JsonPropertyName("resources")]
    public ResourceConfiguration Resources { get; set; } = new();
    
    [JsonPropertyName("ui")]
    public UiConfiguration? Ui { get; set; }
    
    [JsonPropertyName("hooks")]
    public HookConfiguration? Hooks { get; set; }
}

/// <summary>
/// MCP配置
/// </summary>
public class McpConfiguration
{
    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; }
    
    [JsonPropertyName("tools")]
    public List<string> Tools { get; set; } = new();
}

/// <summary>
/// 资源配置
/// </summary>
public class ResourceConfiguration
{
    [JsonPropertyName("dlls")]
    public List<string> Dlls { get; set; } = new();
    
    [JsonPropertyName("assets")]
    public List<string> Assets { get; set; } = new();
    
    [JsonPropertyName("native")]
    public List<string> Native { get; set; } = new();
}

/// <summary>
/// UI配置
/// </summary>
public class UiConfiguration
{
    [JsonPropertyName("sidebarItems")]
    public List<SidebarItemConfiguration> SidebarItems { get; set; } = new();
    
    [JsonPropertyName("commands")]
    public List<CommandConfiguration> Commands { get; set; } = new();
}

/// <summary>
/// 侧边栏项目配置
/// </summary>
public class SidebarItemConfiguration
{
    [JsonPropertyName("icon")]
    public string Icon { get; set; } = string.Empty;
    
    [JsonPropertyName("label")]
    public string Label { get; set; } = string.Empty;
    
    [JsonPropertyName("page")]
    public string Page { get; set; } = string.Empty;
}

/// <summary>
/// 命令配置
/// </summary>
public class CommandConfiguration
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;
    
    [JsonPropertyName("label")]
    public string Label { get; set; } = string.Empty;
    
    [JsonPropertyName("shortcut")]
    public string? Shortcut { get; set; }
}

/// <summary>
/// 钩子配置
/// </summary>
public class HookConfiguration
{
    [JsonPropertyName("onInstall")]
    public string? OnInstall { get; set; }
    
    [JsonPropertyName("onUninstall")]
    public string? OnUninstall { get; set; }
    
    [JsonPropertyName("onUpdate")]
    public string? OnUpdate { get; set; }
    
    [JsonPropertyName("onLoad")]
    public string? OnLoad { get; set; }
    
    [JsonPropertyName("onUnload")]
    public string? OnUnload { get; set; }
}

/// <summary>
/// 扩展包类型枚举
/// </summary>
public static class ExtensionTypes
{
    public const string Core = "core";
    public const string Service = "svc";
    public const string AI = "ai";
    public const string IDE = "ide";
    public const string Productivity = "prod";
    public const string Theme = "theme";
    public const string Demo = "demo";
}

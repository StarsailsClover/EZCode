using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading.Tasks;
using EZCode.Plugins.Abstractions;
using Microsoft.Extensions.Logging;

namespace EZCode.Host.Services;

/// <summary>
/// 扩展包管理器 - 核心服务
/// </summary>
public class ExtensionManager : IExtensionManager, IDisposable
{
    private readonly ILogger<ExtensionManager> _logger;
    private readonly IServiceProvider _serviceProvider;
    private readonly ConcurrentDictionary<string, LoadedExtension> _extensions = new();
    private readonly string _installedExtensionsDirectory;
    
    public event EventHandler<ExtensionEventArgs>? ExtensionLoaded;
    public event EventHandler<ExtensionEventArgs>? ExtensionUnloaded;
    public event EventHandler<ExtensionErrorEventArgs>? ExtensionError;
    
    public IEnumerable<IExtensionPackage> LoadedExtensions => 
        _extensions.Values.Select(e => e.Instance);
    
    public ExtensionManager(
        ILogger<ExtensionManager> logger,
        IServiceProvider serviceProvider)
    {
        _logger = logger;
        _serviceProvider = serviceProvider;
        _installedExtensionsDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "EZCode",
            "Extensions");
        
        Directory.CreateDirectory(_installedExtensionsDirectory);
    }
    
    /// <summary>
    /// 加载所有已安装的扩展包
    /// </summary>
    public async Task LoadAllExtensionsAsync()
    {
        var extensionDirs = GetExtensionDirectories();
        
        foreach (var dir in extensionDirs)
        {
            var manifestPath = Path.Combine(dir, "ezcode.json");
            if (File.Exists(manifestPath))
            {
                try
                {
                    await LoadExtensionAsync(dir);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, $"Failed to load extension from {dir}");
                    ExtensionError?.Invoke(this, new ExtensionErrorEventArgs(dir, ex));
                }
            }
        }
    }
    
    /// <summary>
    /// 加载单个扩展包
    /// </summary>
    public async Task<ExtensionLoadResult> LoadExtensionAsync(string extensionPath)
    {
        var manifestPath = Path.Combine(extensionPath, "ezcode.json");
        if (!File.Exists(manifestPath))
        {
            return ExtensionLoadResult.CreateFailed("Manifest file not found");
        }
        
        // 读取清单
        var manifestJson = await File.ReadAllTextAsync(manifestPath);
        var manifest = System.Text.Json.JsonSerializer.Deserialize<ExtensionManifest>(manifestJson);
        
        if (manifest == null)
        {
            return ExtensionLoadResult.CreateFailed("Failed to parse manifest");
        }
        
        // 检查是否已加载
        if (_extensions.ContainsKey(manifest.Id))
        {
            _logger.LogWarning($"Extension {manifest.Id} is already loaded");
            return ExtensionLoadResult.CreateFailed("Extension already loaded");
        }
        
        // 检查兼容性
        if (!CheckCompatibility(manifest))
        {
            return ExtensionLoadResult.CreateFailed("Incompatible with current app version");
        }

        var runtimePath = ResolveRuntimePath(extensionPath, manifest);
        
        try
        {
            // 加载入口程序集
            var entryAssemblyPath = Path.Combine(runtimePath, manifest.EntryAssembly);
            if (!File.Exists(entryAssemblyPath))
            {
                return ExtensionLoadResult.CreateFailed($"Entry assembly not found: {manifest.EntryAssembly}");
            }

            // 创建隔离加载上下文
            var loadContext = new ExtensionLoadContext(entryAssemblyPath, manifest.Id);
            
            var assembly = loadContext.LoadFromAssemblyPath(entryAssemblyPath);
            
            // 创建扩展包实例
            var entryType = assembly.GetType(manifest.EntryClass);
            if (entryType == null)
            {
                return ExtensionLoadResult.CreateFailed($"Entry class not found: {manifest.EntryClass}");
            }
            
            var instance = (IExtensionPackage)Activator.CreateInstance(entryType)!;
            AssignManifest(instance, entryType, manifest);
            
            // 创建扩展上下文
            var context = new ExtensionContext(
                _serviceProvider,
                runtimePath,
                manifest.Id,
                _logger);
            
            // 初始化扩展包
            var initResult = await instance.InitializeAsync(context);
            if (!initResult.Success)
            {
                loadContext.Unload();
                return ExtensionLoadResult.CreateFailed(initResult.ErrorMessage ?? "Initialization failed");
            }
            
            // 保存到字典
            var loadedExtension = new LoadedExtension
            {
                Context = loadContext,
                Instance = instance,
                Manifest = manifest,
                HostContext = context,
                Path = runtimePath,
                InitializedAt = DateTime.UtcNow
            };
            
            _extensions[manifest.Id] = loadedExtension;

            if (!string.IsNullOrWhiteSpace(manifest.Hooks?.OnLoad))
            {
                await ExecuteHookAsync(loadedExtension, manifest.Hooks.OnLoad);
            }
            
            ExtensionLoaded?.Invoke(this, new ExtensionEventArgs(instance));
            _logger.LogInformation($"Extension loaded: {manifest.Id} v{manifest.Version}");
            
            return ExtensionLoadResult.CreateSuccess(instance);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, $"Failed to load extension: {manifest.Id}");
            return ExtensionLoadResult.CreateFailed(ex.Message);
        }
    }
    
    /// <summary>
    /// 卸载扩展包
    /// </summary>
    public async Task<bool> UnloadExtensionAsync(string extensionId)
    {
        if (!_extensions.TryRemove(extensionId, out var extension))
        {
            return false;
        }
        
        try
        {
            // 执行卸载钩子
            if (!string.IsNullOrEmpty(extension.Manifest.Hooks?.OnUnload))
            {
                await ExecuteHookAsync(extension, extension.Manifest.Hooks.OnUnload);
            }
            
            // 关闭扩展包
            await extension.Instance.ShutdownAsync();
            
            // 卸载上下文
            extension.Context.Unload();
            
            // 强制垃圾回收
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            
            ExtensionUnloaded?.Invoke(this, new ExtensionEventArgs(extension.Instance));
            _logger.LogInformation($"Extension unloaded: {extensionId}");
            
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, $"Failed to unload extension: {extensionId}");
            ExtensionError?.Invoke(this, new ExtensionErrorEventArgs(extensionId, ex));
            return false;
        }
    }
    
    /// <summary>
    /// 获取指定类型的功能扩展
    /// </summary>
    public T? GetFeature<T>() where T : class, IExtensionPackage
    {
        return _extensions.Values
            .Select(e => e.Instance)
            .OfType<T>()
            .FirstOrDefault();
    }
    
    /// <summary>
    /// 获取所有实现了指定接口的扩展包
    /// </summary>
    public IEnumerable<T> GetFeatures<T>() where T : class, IExtensionPackage
    {
        return _extensions.Values
            .Select(e => e.Instance)
            .OfType<T>();
    }
    
    /// <summary>
    /// 检查扩展包是否存在
    /// </summary>
    public bool IsExtensionLoaded(string extensionId) => _extensions.ContainsKey(extensionId);
    
    /// <summary>
    /// 获取扩展包信息
    /// </summary>
    public ExtensionInfo? GetExtensionInfo(string extensionId)
    {
        if (_extensions.TryGetValue(extensionId, out var extension))
        {
            return new ExtensionInfo
            {
                Id = extension.Manifest.Id,
                Name = extension.Manifest.Name,
                Version = extension.Manifest.Version,
                Description = extension.Manifest.Description,
                Author = extension.Manifest.Author,
                Type = extension.Manifest.Type,
                LoadedAt = extension.InitializedAt,
                Path = extension.Path,
                HasMcpTools = extension.Manifest.Mcp?.Enabled ?? false,
                Features = extension.Manifest.Features
            };
        }
        return null;
    }
    
    private bool CheckCompatibility(ExtensionManifest manifest)
    {
        var appVersion = GetAppVersion();
        if (!TryParseVersion(manifest.MinAppVersion, out var minVersion))
        {
            _logger.LogWarning("Extension {ExtensionId} has invalid minimum app version: {Version}", manifest.Id, manifest.MinAppVersion);
            return false;
        }
        
        if (appVersion < minVersion)
        {
            _logger.LogWarning($"Extension {manifest.Id} requires app version >= {minVersion}");
            return false;
        }
        
        if (!string.IsNullOrEmpty(manifest.MaxAppVersion))
        {
            if (!TryParseVersion(manifest.MaxAppVersion, out var maxVersion))
            {
                _logger.LogWarning("Extension {ExtensionId} has invalid maximum app version: {Version}", manifest.Id, manifest.MaxAppVersion);
                return false;
            }

            if (appVersion > maxVersion)
            {
                _logger.LogWarning($"Extension {manifest.Id} requires app version <= {maxVersion}");
                return false;
            }
        }
        
        return true;
    }
    
    private async Task ExecuteHookAsync(LoadedExtension extension, string hookName)
    {
        var method = extension.Instance.GetType().GetMethod(hookName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        if (method == null)
        {
            throw new MissingMethodException(extension.Instance.GetType().FullName, hookName);
        }

        var parameters = method.GetParameters();
        object?[] args = parameters.Length switch
        {
            0 => Array.Empty<object?>(),
            1 when typeof(IExtensionContext).IsAssignableFrom(parameters[0].ParameterType) => new object?[] { extension.HostContext },
            _ => throw new InvalidOperationException($"Hook '{hookName}' on extension '{extension.Manifest.Id}' has an unsupported signature")
        };

        var result = method.Invoke(extension.Instance, args);
        if (result is Task task)
        {
            await task;
        }
    }
    
    private Version GetAppVersion()
    {
        return Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0, 0);
    }

    internal IReadOnlyCollection<LoadedExtension> GetLoadedExtensions() =>
        _extensions.Values.ToList();

    private IEnumerable<string> GetExtensionDirectories()
    {
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            _installedExtensionsDirectory
        };

        var currentDirectoryExtensions = Path.Combine(Directory.GetCurrentDirectory(), "src", "Extensions");
        if (Directory.Exists(currentDirectoryExtensions))
        {
            roots.Add(currentDirectoryExtensions);
        }

        var baseDirectoryExtensions = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Extensions"));
        if (Directory.Exists(baseDirectoryExtensions))
        {
            roots.Add(baseDirectoryExtensions);
        }

        foreach (var root in roots)
        {
            foreach (var dir in Directory.GetDirectories(root))
            {
                yield return dir;
            }
        }
    }

    private string ResolveRuntimePath(string extensionPath, ExtensionManifest manifest)
    {
        if (File.Exists(Path.Combine(extensionPath, manifest.EntryAssembly)))
        {
            return extensionPath;
        }

        var candidatePaths = new[]
        {
            Path.Combine(extensionPath, "bin", "Debug", "net8.0"),
            Path.Combine(extensionPath, "bin", "Release", "net8.0"),
            Path.Combine(extensionPath, "bin", "Debug", "net8.0-windows10.0.19041.0"),
            Path.Combine(extensionPath, "bin", "Release", "net8.0-windows10.0.19041.0")
        };

        var runtimePath = candidatePaths.FirstOrDefault(path => File.Exists(Path.Combine(path, manifest.EntryAssembly)));
        return runtimePath ?? extensionPath;
    }

    private static void AssignManifest(IExtensionPackage instance, Type entryType, ExtensionManifest manifest)
    {
        var manifestProperty = entryType.GetProperty(nameof(IExtensionPackage.Manifest), BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        if (manifestProperty?.CanWrite == true)
        {
            manifestProperty.SetValue(instance, manifest);
        }
    }

    private static bool TryParseVersion(string version, out Version parsedVersion)
    {
        if (Version.TryParse(version, out parsedVersion))
        {
            return true;
        }

        var normalized = version.StartsWith("v", StringComparison.OrdinalIgnoreCase) ? version[1..] : version;
        return Version.TryParse(normalized, out parsedVersion);
    }
    
    public void Dispose()
    {
        var extensionIds = _extensions.Keys.ToList();
        foreach (var id in extensionIds)
        {
            UnloadExtensionAsync(id).Wait();
        }
    }
}

/// <summary>
/// 扩展包加载结果
/// </summary>
public record ExtensionLoadResult
{
    public bool IsSuccess { get; init; }
    public string? ErrorMessage { get; init; }
    public IExtensionPackage? Extension { get; init; }
    
    public static ExtensionLoadResult CreateSuccess(IExtensionPackage extension) => 
        new() { IsSuccess = true, Extension = extension };
    
    public static ExtensionLoadResult CreateFailed(string error) => 
        new() { IsSuccess = false, ErrorMessage = error };
}

/// <summary>
/// 扩展包隔离加载上下文
/// </summary>
public class ExtensionLoadContext : AssemblyLoadContext
{
    private readonly AssemblyDependencyResolver _resolver;
    private readonly string _extensionId;
    
    public string ExtensionId => _extensionId;
    
    public ExtensionLoadContext(string extensionPath, string extensionId) : base(isCollectible: true)
    {
        _extensionId = extensionId;
        _resolver = new AssemblyDependencyResolver(extensionPath);
    }
    
    protected override Assembly? Load(AssemblyName assemblyName)
    {
        // 关键：共享程序集必须使用默认上下文，保证 Host 和扩展看到同一个类型
        if (assemblyName.Name == "EZCode.Plugins.Abstractions")
        {
            return null; // 让默认上下文处理
        }
        
        // 首先尝试从扩展包目录解析
        var assemblyPath = _resolver.ResolveAssemblyToPath(assemblyName);
        if (assemblyPath != null)
        {
            return LoadFromAssemblyPath(assemblyPath);
        }
        
        // 如果找不到，尝试从默认上下文加载（共享依赖）
        return null; // 让默认上下文处理
    }
    
    protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
    {
        var libraryPath = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
        if (libraryPath != null)
        {
            return LoadUnmanagedDllFromPath(libraryPath);
        }
        return IntPtr.Zero;
    }
}

/// <summary>
/// 已加载的扩展包信息
/// </summary>
public class LoadedExtension
{
    public required ExtensionLoadContext Context { get; init; }
    public required IExtensionPackage Instance { get; init; }
    public required ExtensionManifest Manifest { get; init; }
    public required ExtensionContext HostContext { get; init; }
    public required string Path { get; init; }
    public DateTime InitializedAt { get; init; }
}

/// <summary>
/// 扩展包信息
/// </summary>
public class ExtensionInfo
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string? Author { get; set; }
    public string Type { get; set; } = string.Empty;
    public DateTime LoadedAt { get; set; }
    public string Path { get; set; } = string.Empty;
    public bool HasMcpTools { get; set; }
    public List<string> Features { get; set; } = new();
}

/// <summary>
/// 扩展管理器接口
/// </summary>
public interface IExtensionManager
{
    event EventHandler<ExtensionEventArgs>? ExtensionLoaded;
    event EventHandler<ExtensionEventArgs>? ExtensionUnloaded;
    
    Task<ExtensionLoadResult> LoadExtensionAsync(string extensionPath);
    Task<bool> UnloadExtensionAsync(string extensionId);
    Task LoadAllExtensionsAsync();
    
    T? GetFeature<T>() where T : class, IExtensionPackage;
    IEnumerable<T> GetFeatures<T>() where T : class, IExtensionPackage;
    
    bool IsExtensionLoaded(string extensionId);
    ExtensionInfo? GetExtensionInfo(string extensionId);
    IEnumerable<IExtensionPackage> LoadedExtensions { get; }
}

/// <summary>
/// 扩展事件参数
/// </summary>
public class ExtensionEventArgs : EventArgs
{
    public IExtensionPackage Extension { get; }
    
    public ExtensionEventArgs(IExtensionPackage extension)
    {
        Extension = extension;
    }
}

/// <summary>
/// 扩展错误事件参数
/// </summary>
public class ExtensionErrorEventArgs : EventArgs
{
    public string ExtensionId { get; }
    public Exception Exception { get; }
    
    public ExtensionErrorEventArgs(string extensionId, Exception exception)
    {
        ExtensionId = extensionId;
        Exception = exception;
    }
}

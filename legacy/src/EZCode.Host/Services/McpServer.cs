using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using EZCode.Plugins.Abstractions;
using Microsoft.Extensions.Logging;

namespace EZCode.Host.Services;

/// <summary>
/// MCP Server with REAL implementations (no fake data)
/// </summary>
public class EzCodeMcpServer : IDisposable
{
    private readonly ILogger<EzCodeMcpServer> _logger;
    private readonly IExtensionManager _extensions;
    private readonly List<McpTool> _tools = new();
    private readonly RealProjectScanner _scanner = new();
    private readonly RealCodeAnalyzer _analyzer = new();
    
    private CancellationTokenSource _cts = new();
    private Task? _serverTask;
    private bool _useStdio;
    
    public bool IsRunning { get; private set; }
    
    public EzCodeMcpServer(ILogger<EzCodeMcpServer> logger, IExtensionManager extensions)
    {
        _logger = logger;
        _extensions = extensions;
        _extensions.ExtensionLoaded += (_, args) => RegisterExtensionTools(args.Extension);
        _extensions.ExtensionUnloaded += (_, args) => RemoveExtensionTools(args.Extension.Id);
    }
    
    public Task StartAsync(CancellationToken cancellationToken, bool useStdio = false)
    {
        if (IsRunning) return Task.CompletedTask;

        _cts = new CancellationTokenSource();
        _useStdio = useStdio;
        _tools.Clear();
        
        RegisterBuiltinTools();
        foreach (var extension in _extensions.LoadedExtensions)
        {
            RegisterExtensionTools(extension);
        }
        
        _serverTask = RunServerAsync(_cts.Token);
        IsRunning = true;
        
        var mode = useStdio ? "stdio" : "embedded";
        _logger.LogInformation("MCP Server started ({Mode}) with {Count} tools", mode, _tools.Count);
        return Task.CompletedTask;
    }
    
    public async Task StopAsync()
    {
        if (!IsRunning) return;
        
        _cts.Cancel();
        if (_serverTask != null)
        {
            await Task.WhenAny(_serverTask, Task.Delay(1000));
        }
        IsRunning = false;
    }
    
    private async Task RunServerAsync(CancellationToken ct)
    {
        if (!_useStdio)
        {
            // Embedded mode: just wait until cancelled
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            catch (OperationCanceledException) { }
            finally
            {
                IsRunning = false;
            }
            return;
        }

        try
        {
            using var reader = new StreamReader(Console.OpenStandardInput());
            
            while (!ct.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(ct);
                if (line == null) break;
                
                try
                {
                    var request = JsonSerializer.Deserialize<McpRequest>(line);
                    if (request != null)
                    {
                        var response = await ProcessRequestAsync(request);
                        if (response != null)
                        {
                            var json = JsonSerializer.Serialize(response);
                            Console.WriteLine(json);
                            await Console.Out.FlushAsync();
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error processing request");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Ignore cancellation during shutdown.
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "MCP server loop terminated unexpectedly");
        }
        finally
        {
            IsRunning = false;
        }
    }
    
    private async Task<McpResponse> ProcessRequestAsync(McpRequest request)
    {
        if (request.Method == "initialize")
        {
            return new McpResponse
            {
                Id = request.Id ?? "",
                Result = new
                {
                    protocolVersion = "2024-11-05",
                    capabilities = new { },
                    serverInfo = new { name = "ezcode", version = "26.3.20260608" }
                }
            };
        }
        
        if (request.Method == "tools/list")
        {
            return new McpResponse
            {
                Id = request.Id ?? "",
                Result = new { tools = _tools.Select(t => new { name = t.Name, description = t.Description }) }
            };
        }
        
        if (request.Method == "tools/call")
        {
            return await HandleToolCallAsync(request);
        }
        
        return new McpResponse { Id = request.Id ?? "" };
    }
    
    private async Task<McpResponse> HandleToolCallAsync(McpRequest request)
    {
        var response = new McpResponse { Id = request.Id ?? "" };
        
        try
        {
            var toolName = request.Params?.GetProperty("name").GetString() ?? "";
            var arguments = request.Params?.GetProperty("arguments");
            
            var tool = _tools.FirstOrDefault(t => t.Name == toolName);
            if (tool == null)
            {
                response.Error = new McpError { Code = -32602, Message = $"Tool not found: {toolName}" };
                return response;
            }
            
            _logger.LogInformation("Executing tool: {ToolName}", toolName);
            var result = await tool.Handler(arguments ?? new JsonElement());
            response.Result = new { content = new[] { new { type = "text", text = result } } };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Tool execution failed");
            response.Error = new McpError { Code = -32603, Message = ex.Message };
        }
        
        return response;
    }
    
    private void RegisterBuiltinTools()
    {
        // Tool 1: REAL project scanner
        _tools.Add(new McpTool
        {
            Name = "ezcode_scan_projects",
            Description = "Scan directory for projects - REAL implementation (detects Git repos, project types)",
            Handler = async (args) =>
            {
                try
                {
                    string? path = null;
                    int maxDepth = 3;
                    
                    if (args.ValueKind == JsonValueKind.Object)
                    {
                        if (args.TryGetProperty("path", out var pathElement))
                            path = pathElement.GetString();
                        if (args.TryGetProperty("maxDepth", out var depthElement))
                            int.TryParse(depthElement.ToString(), out maxDepth);
                    }
                    
                    path ??= Environment.CurrentDirectory;
                    
                    _logger.LogInformation("Scanning directory: {Path}, maxDepth: {Depth}", path, maxDepth);
                    
                    if (!Directory.Exists(path))
                    {
                        return JsonSerializer.Serialize(new { error = $"Directory not found: {path}" });
                    }
                    
                    var result = await _scanner.ScanAsync(path, maxDepth);
                    return result.ToJson();
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Scan failed");
                    return JsonSerializer.Serialize(new { error = ex.Message });
                }
            }
        });
        
        // Tool 2: REAL directory lister
        _tools.Add(new McpTool
        {
            Name = "ezcode_list_directory",
            Description = "List directory contents - REAL implementation",
            Handler = async (args) =>
            {
                try
                {
                    string? path = null;
                    
                    if (args.ValueKind == JsonValueKind.Object && args.TryGetProperty("path", out var pathElement))
                    {
                        path = pathElement.GetString();
                    }
                    
                    path ??= Environment.CurrentDirectory;
                    
                    if (!Directory.Exists(path))
                    {
                        return JsonSerializer.Serialize(new { error = $"Directory not found: {path}" });
                    }
                    
                    var entries = new List<object>();
                    
                    // Directories
                    foreach (var dir in Directory.GetDirectories(path))
                    {
                        try
                        {
                            var info = new DirectoryInfo(dir);
                            if (!IsExcluded(info.Name))
                            {
                                entries.Add(new
                                {
                                    name = info.Name,
                                    type = "directory",
                                    lastModified = info.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss"),
                                    size = 0L
                                });
                            }
                        }
                        catch { }
                    }
                    
                    // Files
                    foreach (var file in Directory.GetFiles(path))
                    {
                        try
                        {
                            var info = new FileInfo(file);
                            entries.Add(new
                            {
                                name = info.Name,
                                type = "file",
                                lastModified = info.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss"),
                                size = info.Length
                            });
                        }
                        catch { }
                    }
                    
                    return JsonSerializer.Serialize(new 
                    { 
                        path, 
                        count = entries.Count,
                        entries 
                    });
                }
                catch (Exception ex)
                {
                    return JsonSerializer.Serialize(new { error = ex.Message });
                }
            }
        });
        
        // Tool 3: REAL file reader
        _tools.Add(new McpTool
        {
            Name = "ezcode_read_file",
            Description = "Read file content - REAL implementation",
            Handler = async (args) =>
            {
                try
                {
                    string? path = null;
                    int offset = 0;
                    int limit = int.MaxValue;
                    
                    if (args.ValueKind == JsonValueKind.Object)
                    {
                        if (args.TryGetProperty("path", out var pathElement))
                            path = pathElement.GetString();
                        if (args.TryGetProperty("offset", out var offsetElement))
                            int.TryParse(offsetElement.ToString(), out offset);
                        if (args.TryGetProperty("limit", out var limitElement))
                            int.TryParse(limitElement.ToString(), out limit);
                    }
                    
                    if (string.IsNullOrEmpty(path) || !File.Exists(path))
                    {
                        return JsonSerializer.Serialize(new { error = $"File not found: {path}" });
                    }
                    
                    var lines = await File.ReadAllLinesAsync(path);
                    var totalLines = lines.Length;
                    var selectedLines = lines
                        .Skip(offset)
                        .Take(limit == 0 || limit > 1000 ? 1000 : limit) // Limit to 1000 lines max
                        .ToArray();
                    
                    var content = string.Join("\n", selectedLines);
                    
                    return JsonSerializer.Serialize(new
                    {
                        path,
                        totalLines,
                        returnedLines = selectedLines.Length,
                        offset,
                        content
                    });
                }
                catch (Exception ex)
                {
                    return JsonSerializer.Serialize(new { error = ex.Message });
                }
            }
        });
    }
    
    private bool IsExcluded(string name)
    {
        var excluded = new[] { ".git", ".vs", ".vscode", ".idea", 
            "bin", "obj", "node_modules", "packages", "__pycache__",
            "dist", "build", "out", "target" };
        return excluded.Contains(name, StringComparer.OrdinalIgnoreCase);
    }
    
    private void RegisterExtensionTools(IExtensionPackage extension)
    {
        if (extension is null)
        {
            return;
        }

        if (_extensions is ExtensionManager extensionManager)
        {
            var loadedExtension = extensionManager
                .GetLoadedExtensions()
                .FirstOrDefault(item => item.Manifest.Id == extension.Id);

            if (loadedExtension != null)
            {
                foreach (var tool in loadedExtension.HostContext.McpBuilder.GetTools())
                {
                    AddOrReplaceTool(new McpTool
                    {
                        Name = tool.Name,
                        Description = tool.Description,
                        Handler = args => InvokeDelegateAsync(tool.Handler, args),
                        ExtensionId = extension.Id
                    });
                }
            }
        }

        var mcpTools = extension.GetMcpTools();
        if (mcpTools == null)
        {
            return;
        }

        foreach (var tool in mcpTools)
        {
            AddOrReplaceTool(new McpTool
            {
                Name = tool.Name,
                Description = tool.Description,
                Handler = args => InvokeDelegateAsync(tool.Handler, args),
                ExtensionId = extension.Id
            });
        }
    }

    private void AddOrReplaceTool(McpTool tool)
    {
        var existing = _tools.FindIndex(t => string.Equals(t.Name, tool.Name, StringComparison.OrdinalIgnoreCase));
        if (existing >= 0)
        {
            _logger.LogWarning("Replacing MCP tool registration: {ToolName}", tool.Name);
            _tools[existing] = tool;
            return;
        }

        _tools.Add(tool);
    }

    private void RemoveExtensionTools(string extensionId)
    {
        _tools.RemoveAll(tool => string.Equals(tool.ExtensionId, extensionId, StringComparison.OrdinalIgnoreCase));
    }

    private static async Task<string> InvokeDelegateAsync(Delegate handler, JsonElement args)
    {
        var parameters = handler.Method.GetParameters();
        var values = new object?[parameters.Length];

        for (int i = 0; i < parameters.Length; i++)
        {
            values[i] = BindParameter(parameters[i], args);
        }

        var result = handler.DynamicInvoke(values);
        return await NormalizeDelegateResultAsync(result);
    }

    private static object? BindParameter(System.Reflection.ParameterInfo parameter, JsonElement args)
    {
        if (parameter.ParameterType == typeof(JsonElement))
        {
            return args;
        }

        if (args.ValueKind == JsonValueKind.Object && args.TryGetProperty(parameter.Name, out var property))
        {
            return DeserializeParameterValue(property, parameter.ParameterType);
        }

        if (parameter.HasDefaultValue)
        {
            return parameter.DefaultValue;
        }

        return parameter.ParameterType.IsValueType
            ? Activator.CreateInstance(parameter.ParameterType)
            : null;
    }

    private static object? DeserializeParameterValue(JsonElement value, Type parameterType)
    {
        var rawText = value.GetRawText();
        return JsonSerializer.Deserialize(rawText, parameterType, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        });
    }

    private static async Task<string> NormalizeDelegateResultAsync(object? result)
    {
        if (result is Task task)
        {
            await task;
            var resultProperty = task.GetType().GetProperty("Result");
            var awaitedResult = resultProperty?.GetValue(task);
            return NormalizeObject(awaitedResult);
        }

        return NormalizeObject(result);
    }

    private static string NormalizeObject(object? value)
    {
        if (value == null)
        {
            return string.Empty;
        }

        return value switch
        {
            string text => text,
            JsonElement element => element.GetRawText(),
            _ => JsonSerializer.Serialize(value)
        };
    }
    
    public void Dispose()
    {
        StopAsync().Wait();
        _cts.Dispose();
    }
}

public class McpTool
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public Func<JsonElement, Task<string>> Handler { get; set; } = _ => Task.FromResult("");
    public string? ExtensionId { get; set; }
}

public class McpRequest
{
    [JsonPropertyName("jsonrpc")]
    public string JsonRpc { get; set; } = "";
    
    [JsonPropertyName("id")]
    public string? Id { get; set; }
    
    [JsonPropertyName("method")]
    public string Method { get; set; } = "";
    
    [JsonPropertyName("params")]
    public JsonElement? Params { get; set; }
}

public class McpResponse
{
    [JsonPropertyName("jsonrpc")]
    public string JsonRpc { get; set; } = "2.0";
    
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";
    
    [JsonPropertyName("result")]
    public object? Result { get; set; }
    
    [JsonPropertyName("error")]
    public McpError? Error { get; set; }
}

public class McpError
{
    [JsonPropertyName("code")]
    public int Code { get; set; }
    
    [JsonPropertyName("message")]
    public string Message { get; set; } = "";
}

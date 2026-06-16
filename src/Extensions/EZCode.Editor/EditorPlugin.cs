using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using EZCode.Plugins.Abstractions;
using Microsoft.Extensions.Logging;

namespace EZCode.Editor;

/// <summary>
/// 编辑器核心扩展包
/// 提供代码编辑、文件操作、智能提示等功能
/// </summary>
public class EditorPlugin : IExtensionPackage
{
    private IExtensionContext? _context;
    private readonly Dictionary<string, OpenFile> _openFiles = new();
    
    public string Id => "ezcode.ide.editor";
    public string Name => "Code Editor";
    public string Version => "2.0.0";
    public string? Description => "Code editor with syntax highlighting and IntelliSense";
    public string? Author => "EZCode Team";
    public ExtensionManifest Manifest { get; set; } = null!;
    
    public async Task<InitializationResult> InitializeAsync(IExtensionContext context)
    {
        _context = context;
        context.Logger.LogInformation("Code Editor plugin loaded");
        
        RegisterMcpTools(context);
        
        return InitializationResult.Ok();
    }
    
    private void RegisterMcpTools(IExtensionContext context)
    {
        // Tool 1: Open file
        context.Mcp.AddTool("editor_open", "Open a file in the editor", (string path) =>
        {
            if (!File.Exists(path))
                return $"Error: File not found: {path}";
            
            var content = File.ReadAllText(path);
            var file = new OpenFile
            {
                Path = path,
                Name = Path.GetFileName(path),
                Content = content,
                Language = DetectLanguage(path),
                IsModified = false
            };
            
            _openFiles[path] = file;
            
            return JsonSerializer.Serialize(new
            {
                path = file.Path,
                name = file.Name,
                language = file.Language,
                lines = content.Split('\n').Length,
                characters = content.Length
            });
        });
        
        // Tool 2: Get file content
        context.Mcp.AddTool("editor_get_content", "Get file content", (string path) =>
        {
            if (!_openFiles.TryGetValue(path, out var file))
                return "Error: File not open";
            
            return file.Content;
        });
        
        // Tool 3: Edit file content
        context.Mcp.AddTool("editor_edit", "Edit file content", (string path, string content) =>
        {
            if (!_openFiles.TryGetValue(path, out var file))
                return "Error: File not open";
            
            file.Content = content;
            file.IsModified = true;
            file.LastModified = DateTime.UtcNow;
            
            return "Content updated";
        });
        
        // Tool 4: Save file
        context.Mcp.AddTool("editor_save", "Save file", (string path) =>
        {
            if (!_openFiles.TryGetValue(path, out var file))
                return "Error: File not open";
            
            try
            {
                File.WriteAllText(path, file.Content);
                file.IsModified = false;
                return "File saved successfully";
            }
            catch (Exception ex)
            {
                return $"Error saving file: {ex.Message}";
            }
        });
        
        // Tool 5: Create new file
        context.Mcp.AddTool("editor_create", "Create new file", (string path, string? content) =>
        {
            try
            {
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);
                
                File.WriteAllText(path, content ?? "");
                
                return $"File created: {path}";
            }
            catch (Exception ex)
            {
                return $"Error creating file: {ex.Message}";
            }
        });
        
        // Tool 6: Get open files
        context.Mcp.AddTool("editor_list_open", "List all open files", () =>
        {
            var files = _openFiles.Values.Select(f => new
            {
                path = f.Path,
                name = f.Name,
                language = f.Language,
                is_modified = f.IsModified,
                lines = f.Content.Split('\n').Length
            }).ToList();
            
            return JsonSerializer.Serialize(files);
        });
        
        // Tool 7: Close file
        context.Mcp.AddTool("editor_close", "Close a file", (string path) =>
        {
            if (_openFiles.Remove(path))
                return "File closed";
            return "File was not open";
        });
        
        // Tool 8: Search and replace
        context.Mcp.AddTool("editor_replace", "Search and replace in file", (string path, string search, string replace, bool? replaceAll) =>
        {
            if (!_openFiles.TryGetValue(path, out var file))
                return "Error: File not open";

            if (string.IsNullOrEmpty(search))
                return "Error: Search term cannot be empty";
            
            if (replaceAll == true)
            {
                var count = file.Content.Split(search).Length - 1;
                file.Content = file.Content.Replace(search, replace);
                file.IsModified = true;
                file.LastModified = DateTime.UtcNow;
                return $"Replaced {count} occurrences";
            }
            else
            {
                var index = file.Content.IndexOf(search);
                if (index >= 0)
                {
                    file.Content = file.Content.Substring(0, index) + replace + file.Content.Substring(index + search.Length);
                    file.IsModified = true;
                    file.LastModified = DateTime.UtcNow;
                    return "Replaced 1 occurrence";
                }
                return "Search term not found";
            }
        });
        
        // Tool 9: Get line at position
        context.Mcp.AddTool("editor_get_line", "Get specific line from file", (string path, int line) =>
        {
            if (!_openFiles.TryGetValue(path, out var file))
                return "Error: File not open";
            
            var lines = file.Content.Split('\n');
            if (line < 1 || line > lines.Length)
                return $"Error: Line {line} out of range (1-{lines.Length})";
            
            return lines[line - 1];
        });
        
        // Tool 10: Insert line
        context.Mcp.AddTool("editor_insert_line", "Insert line at position", (string path, int line, string content) =>
        {
            if (!_openFiles.TryGetValue(path, out var file))
                return "Error: File not open";

            if (line < 1)
                return "Error: Line number must be greater than or equal to 1";
            
            var lines = file.Content.Split('\n').ToList();
            var insertIndex = Math.Min(line - 1, lines.Count);
            lines.Insert(insertIndex, content);
            file.Content = string.Join("\n", lines);
            file.IsModified = true;
            file.LastModified = DateTime.UtcNow;
            
            return $"Line inserted at position {line}";
        });

        // Tool 11: Search within file
        context.Mcp.AddTool("editor_search_in_file", "Search text in an open file", (string path, string query, bool? caseSensitive) =>
        {
            if (!_openFiles.TryGetValue(path, out var file))
                return "Error: File not open";

            if (string.IsNullOrEmpty(query))
                return "Error: Search query cannot be empty";

            var comparison = caseSensitive == true
                ? StringComparison.Ordinal
                : StringComparison.OrdinalIgnoreCase;

            var matches = file.Content
                .Split('\n')
                .Select((lineContent, index) => new { line = index + 1, content = lineContent })
                .Where(entry => entry.content.Contains(query, comparison))
                .Take(200)
                .ToList();

            return JsonSerializer.Serialize(new
            {
                path,
                query,
                case_sensitive = caseSensitive == true,
                count = matches.Count,
                matches
            });
        });

        // Tool 12: Append content
        context.Mcp.AddTool("editor_append", "Append content to the end of an open file", (string path, string content) =>
        {
            if (!_openFiles.TryGetValue(path, out var file))
                return "Error: File not open";

            file.Content = string.IsNullOrEmpty(file.Content)
                ? content
                : $"{file.Content}\n{content}";
            file.IsModified = true;
            file.LastModified = DateTime.UtcNow;
            return "Content appended";
        });

        // Tool 13: Delete line
        context.Mcp.AddTool("editor_delete_line", "Delete a specific line from an open file", (string path, int line) =>
        {
            if (!_openFiles.TryGetValue(path, out var file))
                return "Error: File not open";

            var lines = file.Content.Split('\n').ToList();
            if (line < 1 || line > lines.Count)
                return $"Error: Line {line} out of range (1-{lines.Count})";

            lines.RemoveAt(line - 1);
            file.Content = string.Join("\n", lines);
            file.IsModified = true;
            file.LastModified = DateTime.UtcNow;
            return $"Line {line} deleted";
        });
    }
    
    private static string DetectLanguage(string path)
    {
        var ext = Path.GetExtension(path).ToLower();
        return ext switch
        {
            ".cs" => "csharp",
            ".js" => "javascript",
            ".ts" => "typescript",
            ".html" or ".htm" => "html",
            ".css" => "css",
            ".json" => "json",
            ".xml" => "xml",
            ".md" => "markdown",
            ".py" => "python",
            ".java" => "java",
            ".cpp" or ".cxx" or ".cc" => "cpp",
            ".c" => "c",
            ".h" or ".hpp" => "cpp",
            ".rs" => "rust",
            ".go" => "go",
            ".rb" => "ruby",
            ".php" => "php",
            ".swift" => "swift",
            ".kt" => "kotlin",
            ".scala" => "scala",
            ".dart" => "dart",
            ".sh" => "shell",
            ".ps1" => "powershell",
            ".sql" => "sql",
            ".yaml" or ".yml" => "yaml",
            ".toml" => "toml",
            ".ini" => "ini",
            ".dockerfile" => "dockerfile",
            _ => "plaintext"
        };
    }
    
    public Task ShutdownAsync()
    {
        _context?.Logger.LogInformation("Code Editor plugin shutting down");
        return Task.CompletedTask;
    }
    
    public ValueTask DisposeAsync()
    {
        return ValueTask.CompletedTask;
    }
}

public class OpenFile
{
    public string Path { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public string Language { get; set; } = "plaintext";
    public bool IsModified { get; set; }
    public DateTime OpenedAt { get; set; } = DateTime.UtcNow;
    public DateTime LastModified { get; set; } = DateTime.UtcNow;
}

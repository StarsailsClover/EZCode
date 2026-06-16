using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using EZCode.Plugins.Abstractions;
using Microsoft.Extensions.Logging;

namespace EZCode.Analysis;

/// <summary>
/// 代码分析扩展包
/// 提供项目代码统计、语言占比、目录分析等功能
/// </summary>
public class AnalysisPlugin : IExtensionPackage
{
    private IExtensionContext? _context;
    private readonly Dictionary<string, LanguageInfo> _languageMap = new(StringComparer.OrdinalIgnoreCase);
    
    public string Id => "ezcode.core.analysis";
    public string Name => "Code Analysis";
    public string Version => "2.0.0";
    public string? Description => "Project code analysis and statistics";
    public string? Author => "EZCode Team";
    public ExtensionManifest Manifest { get; set; } = null!;
    
    public AnalysisPlugin()
    {
        InitializeLanguageMap();
    }
    
    public async Task<InitializationResult> InitializeAsync(IExtensionContext context)
    {
        _context = context;
        context.Logger.LogInformation("Code Analysis plugin loaded");
        
        RegisterMcpTools(context);
        
        return InitializationResult.Ok();
    }
    
    private void InitializeLanguageMap()
    {
        // 语言扩展名映射
        _languageMap[".cs"] = new LanguageInfo("C#", "csharp", "#239120");
        _languageMap[".cshtml"] = new LanguageInfo("Razor", "razor", "#512BD4");
        _languageMap[".vb"] = new LanguageInfo("VB.NET", "vbnet", "#945DB7");
        _languageMap[".fs"] = new LanguageInfo("F#", "fsharp", "#378BBA");
        
        _languageMap[".js"] = new LanguageInfo("JavaScript", "javascript", "#F7DF1E");
        _languageMap[".mjs"] = new LanguageInfo("JavaScript", "javascript", "#F7DF1E");
        _languageMap[".ts"] = new LanguageInfo("TypeScript", "typescript", "#3178C6");
        _languageMap[".tsx"] = new LanguageInfo("TSX", "tsx", "#3178C6");
        _languageMap[".jsx"] = new LanguageInfo("JSX", "jsx", "#F7DF1E");
        
        _languageMap[".html"] = new LanguageInfo("HTML", "html", "#E34F26");
        _languageMap[".htm"] = new LanguageInfo("HTML", "html", "#E34F26");
        _languageMap[".css"] = new LanguageInfo("CSS", "css", "#1572B6");
        _languageMap[".scss"] = new LanguageInfo("SCSS", "scss", "#CC6699");
        _languageMap[".sass"] = new LanguageInfo("Sass", "sass", "#CC6699");
        _languageMap[".less"] = new LanguageInfo("Less", "less", "#1D365D");
        
        _languageMap[".vue"] = new LanguageInfo("Vue", "vue", "#4FC08D");
        _languageMap[".svelte"] = new LanguageInfo("Svelte", "svelte", "#FF3E00");
        
        _languageMap[".py"] = new LanguageInfo("Python", "python", "#3776AB");
        _languageMap[".pyw"] = new LanguageInfo("Python", "python", "#3776AB");
        _languageMap[".ipynb"] = new LanguageInfo("Jupyter", "jupyter", "#F37626");
        
        _languageMap[".java"] = new LanguageInfo("Java", "java", "#007396");
        _languageMap[".kt"] = new LanguageInfo("Kotlin", "kotlin", "#7F52FF");
        _languageMap[".scala"] = new LanguageInfo("Scala", "scala", "#DC322F");
        _languageMap[".groovy"] = new LanguageInfo("Groovy", "groovy", "#4298B8");
        
        _languageMap[".cpp"] = new LanguageInfo("C++", "cpp", "#00599C");
        _languageMap[".cxx"] = new LanguageInfo("C++", "cpp", "#00599C");
        _languageMap[".cc"] = new LanguageInfo("C++", "cpp", "#00599C");
        _languageMap[".c"] = new LanguageInfo("C", "c", "#A8B9CC");
        _languageMap[".h"] = new LanguageInfo("C Header", "c-header", "#A8B9CC");
        _languageMap[".hpp"] = new LanguageInfo("C++ Header", "cpp-header", "#00599C");
        
        _languageMap[".rs"] = new LanguageInfo("Rust", "rust", "#DEA584");
        _languageMap[".go"] = new LanguageInfo("Go", "go", "#00ADD8");
        _languageMap[".swift"] = new LanguageInfo("Swift", "swift", "#F05138");
        _languageMap[".dart"] = new LanguageInfo("Dart", "dart", "#00B4AB");
        
        _languageMap[".php"] = new LanguageInfo("PHP", "php", "#777BB4");
        _languageMap[".rb"] = new LanguageInfo("Ruby", "ruby", "#CC342D");
        
        _languageMap[".sql"] = new LanguageInfo("SQL", "sql", "#F29111");
        _languageMap[".sh"] = new LanguageInfo("Shell", "shell", "#89E051");
        _languageMap[".ps1"] = new LanguageInfo("PowerShell", "powershell", "#5391FE");
        _languageMap[".bat"] = new LanguageInfo("Batch", "batch", "#C1F12E");
        
        _languageMap[".md"] = new LanguageInfo("Markdown", "markdown", "#083FA1");
        _languageMap[".json"] = new LanguageInfo("JSON", "json", "#292929");
        _languageMap[".xml"] = new LanguageInfo("XML", "xml", "#0060AC");
        _languageMap[".yaml"] = new LanguageInfo("YAML", "yaml", "#CB171E");
        _languageMap[".yml"] = new LanguageInfo("YAML", "yaml", "#CB171E");
        _languageMap[".toml"] = new LanguageInfo("TOML", "toml", "#9C4121");
        _languageMap[".ini"] = new LanguageInfo("INI", "ini", "#6E7681");
        
        _languageMap[".dockerfile"] = new LanguageInfo("Dockerfile", "dockerfile", "#2496ED");
    }
    
    private void RegisterMcpTools(IExtensionContext context)
    {
        // Tool 1: Analyze project
        context.Mcp.AddTool("analysis_project", "Analyze project and get statistics", (string path) =>
        {
            if (!Directory.Exists(path))
                return $"Error: Directory not found: {path}";
            
            var result = AnalyzeDirectory(path);
            return JsonSerializer.Serialize(result);
        });
        
        // Tool 2: Get language breakdown
        context.Mcp.AddTool("analysis_languages", "Get language statistics", (string path) =>
        {
            if (!Directory.Exists(path))
                return $"Error: Directory not found: {path}";
            
            var stats = GetLanguageStats(path);
            return JsonSerializer.Serialize(stats);
        });
        
        // Tool 3: Get directory tree
        context.Mcp.AddTool("analysis_tree", "Get directory structure", (string path, int maxDepth) =>
        {
            if (!Directory.Exists(path))
                return $"Error: Directory not found: {path}";
            
            var tree = GetDirectoryTree(path, maxDepth);
            return JsonSerializer.Serialize(tree);
        });
        
        // Tool 4: Search code patterns
        context.Mcp.AddTool("analysis_search", "Search for patterns in code", (string path, string pattern) =>
        {
            if (!Directory.Exists(path))
                return $"Error: Directory not found: {path}";
            
            var results = SearchPattern(path, pattern);
            return JsonSerializer.Serialize(results);
        });
        
        // Tool 5: Get file info
        context.Mcp.AddTool("analysis_file_info", "Get detailed file information", (string filePath) =>
        {
            if (!File.Exists(filePath))
                return $"Error: File not found: {filePath}";
            
            var info = GetFileInfo(filePath);
            return JsonSerializer.Serialize(info);
        });
        
        // Tool 6: Count lines of code
        context.Mcp.AddTool("analysis_loc", "Count lines of code", (string path) =>
        {
            if (!Directory.Exists(path))
                return $"Error: Directory not found: {path}";
            
            var loc = CountLinesOfCode(path);
            return JsonSerializer.Serialize(loc);
        });

        // Tool 7: Summarize project health
        context.Mcp.AddTool("analysis_summary", "Get compact project summary", (string path) =>
        {
            if (!Directory.Exists(path))
                return $"Error: Directory not found: {path}";

            var project = AnalyzeDirectory(path);
            var loc = CountLinesOfCode(path);
            var summary = new
            {
                path,
                total_files = project.TotalFiles,
                total_size = project.TotalSize,
                primary_language = project.PrimaryLanguage,
                language_count = project.Languages.Count,
                total_lines = loc.Total,
                code_lines = loc.Code,
                comment_lines = loc.Comments,
                blank_lines = loc.Blank,
                top_languages = project.Languages.Take(5).Select(language => new
                {
                    name = language.Language,
                    files = language.FileCount,
                    size = language.TotalSize
                })
            };
            return JsonSerializer.Serialize(summary);
        });

        // Tool 8: Find large files
        context.Mcp.AddTool("analysis_large_files", "Find the largest files in a directory", (string path, int? count) =>
        {
            if (!Directory.Exists(path))
                return $"Error: Directory not found: {path}";

            var files = GetAllFiles(path)
                .OrderByDescending(file => file.Length)
                .Take(Math.Clamp(count ?? 20, 1, 200))
                .Select(file => new
                {
                    path = file.FullName,
                    name = file.Name,
                    size = file.Length,
                    extension = GetLanguageKey(file) ?? file.Extension,
                    modified = file.LastWriteTimeUtc
                });

            return JsonSerializer.Serialize(files);
        });

        // Tool 9: Scan TODO markers
        context.Mcp.AddTool("analysis_todo_scan", "Scan source files for TODO-like markers", (string path) =>
        {
            if (!Directory.Exists(path))
                return $"Error: Directory not found: {path}";

            var markers = new[] { "TODO", "FIXME", "HACK", "XXX", "BUG" };
            var results = new List<object>();

            foreach (var file in GetAllFiles(path).Where(IsTextFile))
            {
                try
                {
                    var lines = File.ReadAllLines(file.FullName);
                    for (int i = 0; i < lines.Length; i++)
                    {
                        var line = lines[i];
                        var marker = markers.FirstOrDefault(item => line.Contains(item, StringComparison.OrdinalIgnoreCase));
                        if (marker != null)
                        {
                            results.Add(new
                            {
                                file = file.FullName,
                                line = i + 1,
                                marker,
                                content = line.Trim()
                            });
                        }

                        if (results.Count >= 200)
                        {
                            return JsonSerializer.Serialize(results);
                        }
                    }
                }
                catch
                {
                    // Ignore unreadable files.
                }
            }

            return JsonSerializer.Serialize(results);
        });
    }
    
    private ProjectAnalysis AnalyzeDirectory(string path)
    {
        var result = new ProjectAnalysis
        {
            Path = path,
            Name = Path.GetFileName(path),
            AnalyzedAt = DateTime.UtcNow
        };
        
        var files = GetAllFiles(path);
        result.TotalFiles = files.Count;
        result.TotalSize = files.Sum(f => f.Length);
        
        var languageStats = new Dictionary<string, LanguageStats>();
        
        foreach (var file in files)
        {
            var ext = GetLanguageKey(file);
            if (ext != null && _languageMap.TryGetValue(ext, out var langInfo))
            {
                if (!languageStats.ContainsKey(langInfo.Name))
                {
                    languageStats[langInfo.Name] = new LanguageStats
                    {
                        Language = langInfo.Name,
                        Color = langInfo.Color
                    };
                }
                
                var stats = languageStats[langInfo.Name];
                stats.FileCount++;
                stats.TotalSize += file.Length;
            }
        }
        
        // Calculate percentages
        foreach (var stats in languageStats.Values)
        {
            stats.SizePercentage = result.TotalSize > 0 ? (double)stats.TotalSize / result.TotalSize * 100 : 0;
            stats.FilePercentage = result.TotalFiles > 0 ? (double)stats.FileCount / result.TotalFiles * 100 : 0;
        }
        
        result.Languages = languageStats.Values.OrderByDescending(l => l.TotalSize).ToList();
        result.PrimaryLanguage = result.Languages.FirstOrDefault()?.Language ?? "Unknown";
        
        return result;
    }
    
    private List<FileInfo> GetAllFiles(string path)
    {
        var excludeDirs = new[] { ".git", ".vs", ".idea", "node_modules", "bin", "obj", 
            "packages", "vendor", "__pycache__", ".next", ".nuxt",
            "dist", "build", "target", "out", "Debug", "Release" };
        
        var files = new List<FileInfo>();
        
        try
        {
            var dirInfo = new DirectoryInfo(path);
            
            foreach (var file in dirInfo.GetFiles())
            {
                files.Add(file);
            }
            
            foreach (var subDir in dirInfo.GetDirectories())
            {
                if (!excludeDirs.Contains(subDir.Name, StringComparer.OrdinalIgnoreCase))
                {
                    files.AddRange(GetAllFiles(subDir.FullName));
                }
            }
        }
        catch (UnauthorizedAccessException) { }
        
        return files;
    }
    
    private List<LanguageBreakdown> GetLanguageStats(string path)
    {
        var files = GetAllFiles(path);
        var languageStats = new Dictionary<string, LanguageBreakdown>();
        
        foreach (var file in files)
        {
            var ext = GetLanguageKey(file);
            if (ext != null && _languageMap.TryGetValue(ext, out var langInfo))
            {
                if (!languageStats.ContainsKey(langInfo.Name))
                {
                    languageStats[langInfo.Name] = new LanguageBreakdown
                    {
                        Name = langInfo.Name,
                        Color = langInfo.Color
                    };
                }
                
                var stats = languageStats[langInfo.Name];
                stats.Files++;
                stats.Size += file.Length;
                stats.Extensions.Add(ext);
            }
        }
        
        return languageStats.Values.OrderByDescending(l => l.Size).ToList();
    }
    
    private DirectoryNode GetDirectoryTree(string path, int maxDepth, int currentDepth = 0)
    {
        var node = new DirectoryNode
        {
            Name = Path.GetFileName(path),
            Path = path,
            Type = "directory"
        };
        
        if (currentDepth >= maxDepth) return node;
        
        try
        {
            var dirInfo = new DirectoryInfo(path);
            
            // Add subdirectories
            foreach (var subDir in dirInfo.GetDirectories()
                .Where(d => !IsExcludedDirectory(d.Name))
                .OrderBy(d => d.Name))
            {
                node.Children.Add(GetDirectoryTree(subDir.FullName, maxDepth, currentDepth + 1));
            }
            
            // Add files
            foreach (var file in dirInfo.GetFiles()
                .Where(f => !IsExcludedFile(f.Name))
                .OrderBy(f => f.Name))
            {
                var languageKey = GetLanguageKey(file);
                var language = languageKey != null && _languageMap.TryGetValue(languageKey, out var lang) ? lang.Name : "Unknown";
                
                node.Children.Add(new DirectoryNode
                {
                    Name = file.Name,
                    Path = file.FullName,
                    Type = "file",
                    Size = file.Length,
                    Language = language
                });
            }
        }
        catch (UnauthorizedAccessException) { }
        
        return node;
    }
    
    private bool IsExcludedDirectory(string name)
    {
        var excluded = new[] { ".git", ".vs", ".idea", "node_modules", "bin", "obj", 
            "packages", "vendor", "__pycache__", ".next", ".nuxt",
            "dist", "build", "target", "out" };
        return excluded.Contains(name, StringComparer.OrdinalIgnoreCase);
    }
    
    private bool IsExcludedFile(string name)
    {
        var excluded = new[] { ".DS_Store", "Thumbs.db", ".env", ".env.local" };
        return excluded.Contains(name, StringComparer.OrdinalIgnoreCase);
    }
    
    private List<SearchResult> SearchPattern(string path, string pattern)
    {
        var results = new List<SearchResult>();
        var files = GetAllFiles(path).Where(IsTextFile).ToList();
        
        foreach (var file in files)
        {
            try
            {
                var lines = File.ReadAllLines(file.FullName);
                for (int i = 0; i < lines.Length; i++)
                {
                    if (lines[i].Contains(pattern, StringComparison.OrdinalIgnoreCase))
                    {
                        results.Add(new SearchResult
                        {
                            File = file.FullName,
                            Line = i + 1,
                            Content = lines[i].Trim()
                        });
                        
                        if (results.Count >= 100) return results; // Limit results
                    }
                }
            }
            catch { }
        }
        
        return results;
    }
    
    private bool IsTextFile(FileInfo file)
    {
        var extension = file.Extension;
        var textExtensions = new[] { ".cs", ".js", ".ts", ".html", ".css", ".json", ".xml", ".md",
            ".txt", ".yml", ".yaml", ".sql", ".sh", ".ps1", ".py", ".java", ".cpp", ".h" };
        if (textExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
        {
            return true;
        }

        return GetLanguageKey(file) is ".dockerfile";
    }
    
    private FileDetails GetFileInfo(string filePath)
    {
        var fileInfo = new FileInfo(filePath);
        var ext = GetLanguageKey(fileInfo) ?? Path.GetExtension(filePath).ToLowerInvariant();
        
        var details = new FileDetails
        {
            Name = fileInfo.Name,
            Path = fileInfo.FullName,
            Size = fileInfo.Length,
            Created = fileInfo.CreationTime,
            Modified = fileInfo.LastWriteTime,
            Extension = ext
        };
        
        if (_languageMap.TryGetValue(ext, out var langInfo))
        {
            details.Language = langInfo.Name;
            details.LanguageColor = langInfo.Color;
        }
        
        if (IsTextFile(fileInfo))
        {
            try
            {
                var lines = File.ReadAllLines(filePath);
                details.Lines = lines.Length;
                details.Characters = lines.Sum(l => l.Length);
            }
            catch { }
        }
        
        return details;
    }
    
    private LinesOfCodeResult CountLinesOfCode(string path)
    {
        var result = new LinesOfCodeResult();
        var files = GetAllFiles(path).Where(IsTextFile).ToList();
        
        foreach (var file in files)
        {
            try
            {
                var lines = File.ReadAllLines(file.FullName);
                var loc = new FileLinesOfCode
                {
                    Path = file.FullName,
                    Total = lines.Length,
                    Code = lines.Count(l => !string.IsNullOrWhiteSpace(l) && !IsComment(l)),
                    Blank = lines.Count(string.IsNullOrWhiteSpace),
                    Comments = lines.Count(l => IsComment(l))
                };
                
                result.Files.Add(loc);
                result.Total += loc.Total;
                result.Code += loc.Code;
                result.Blank += loc.Blank;
                result.Comments += loc.Comments;
            }
            catch { }
        }
        
        return result;
    }
    
    private bool IsComment(string line)
    {
        var trimmed = line.Trim();
        return trimmed.StartsWith("//") || 
               trimmed.StartsWith("#") || 
               trimmed.StartsWith("/*") || 
               trimmed.StartsWith("*") ||
               trimmed.StartsWith("<!--");
    }

    private static string? GetLanguageKey(FileInfo file)
    {
        var extension = file.Extension.ToLowerInvariant();
        if (!string.IsNullOrEmpty(extension))
        {
            return extension;
        }

        return file.Name.Equals("Dockerfile", StringComparison.OrdinalIgnoreCase) ? ".dockerfile" : null;
    }
    
    public Task ShutdownAsync()
    {
        _context?.Logger.LogInformation("Code Analysis plugin shutting down");
        return Task.CompletedTask;
    }
    
    public ValueTask DisposeAsync()
    {
        return ValueTask.CompletedTask;
    }
}

// Data models
public class LanguageInfo
{
    public string Name { get; }
    public string Identifier { get; }
    public string Color { get; }
    
    public LanguageInfo(string name, string identifier, string color)
    {
        Name = name;
        Identifier = identifier;
        Color = color;
    }
}

public class ProjectAnalysis
{
    public string Path { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public int TotalFiles { get; set; }
    public long TotalSize { get; set; }
    public string PrimaryLanguage { get; set; } = string.Empty;
    public List<LanguageStats> Languages { get; set; } = new();
    public DateTime AnalyzedAt { get; set; }
}

public class LanguageStats
{
    public string Language { get; set; } = string.Empty;
    public int FileCount { get; set; }
    public long TotalSize { get; set; }
    public double SizePercentage { get; set; }
    public double FilePercentage { get; set; }
    public string Color { get; set; } = string.Empty;
}

public class LanguageBreakdown
{
    public string Name { get; set; } = string.Empty;
    public int Files { get; set; }
    public long Size { get; set; }
    public string Color { get; set; } = string.Empty;
    public HashSet<string> Extensions { get; set; } = new();
}

public class DirectoryNode
{
    public string Name { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public long? Size { get; set; }
    public string? Language { get; set; }
    public List<DirectoryNode> Children { get; set; } = new();
}

public class SearchResult
{
    public string File { get; set; } = string.Empty;
    public int Line { get; set; }
    public string Content { get; set; } = string.Empty;
}

public class FileDetails
{
    public string Name { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public string Extension { get; set; } = string.Empty;
    public long Size { get; set; }
    public DateTime Created { get; set; }
    public DateTime Modified { get; set; }
    public string? Language { get; set; }
    public string? LanguageColor { get; set; }
    public int? Lines { get; set; }
    public int? Characters { get; set; }
}

public class LinesOfCodeResult
{
    public int Total { get; set; }
    public int Code { get; set; }
    public int Blank { get; set; }
    public int Comments { get; set; }
    public List<FileLinesOfCode> Files { get; set; } = new();
}

public class FileLinesOfCode
{
    public string Path { get; set; } = string.Empty;
    public int Total { get; set; }
    public int Code { get; set; }
    public int Blank { get; set; }
    public int Comments { get; set; }
}

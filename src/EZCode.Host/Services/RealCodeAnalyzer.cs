using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace EZCode.Host.Services;

/// <summary>
/// Real code analysis service - counts actual lines of code
/// </summary>
public class RealCodeAnalyzer
{
    // Language definitions with comment patterns
    private static readonly Dictionary<string, LanguageDefinition> Languages = new()
    {
        [".cs"] = new() { Name = "C#", LineComment = "//", BlockCommentStart = "/*", BlockCommentEnd = "*/" },
        [".js"] = new() { Name = "JavaScript", LineComment = "//", BlockCommentStart = "/*", BlockCommentEnd = "*/" },
        [".ts"] = new() { Name = "TypeScript", LineComment = "//", BlockCommentStart = "/*", BlockCommentEnd = "*/" },
        [".py"] = new() { Name = "Python", LineComment = "#", BlockCommentStart = "\"\"\"", BlockCommentEnd = "\"\"\"" },
        [".java"] = new() { Name = "Java", LineComment = "//", BlockCommentStart = "/*", BlockCommentEnd = "*/" },
        [".cpp"] = new() { Name = "C++", LineComment = "//", BlockCommentStart = "/*", BlockCommentEnd = "*/" },
        [".c"] = new() { Name = "C", LineComment = "//", BlockCommentStart = "/*", BlockCommentEnd = "*/" },
        [".h"] = new() { Name = "C/C++ Header", LineComment = "//", BlockCommentStart = "/*", BlockCommentEnd = "*/" },
        [".rs"] = new() { Name = "Rust", LineComment = "//", BlockCommentStart = "/*", BlockCommentEnd = "*/" },
        [".go"] = new() { Name = "Go", LineComment = "//", BlockCommentStart = "/*", BlockCommentEnd = "*/" },
        [".rb"] = new() { Name = "Ruby", LineComment = "#", BlockCommentStart = "=begin", BlockCommentEnd = "=end" },
        [".php"] = new() { Name = "PHP", LineComment = "//", BlockCommentStart = "/*", BlockCommentEnd = "*/" },
        [".swift"] = new() { Name = "Swift", LineComment = "//", BlockCommentStart = "/*", BlockCommentEnd = "*/" },
        [".kt"] = new() { Name = "Kotlin", LineComment = "//", BlockCommentStart = "/*", BlockCommentEnd = "*/" },
        [".scala"] = new() { Name = "Scala", LineComment = "//", BlockCommentStart = "/*", BlockCommentEnd = "*/" },
        [".dart"] = new() { Name = "Dart", LineComment = "//", BlockCommentStart = "/*", BlockCommentEnd = "*/" },
        [".html"] = new() { Name = "HTML", BlockCommentStart = "<!--", BlockCommentEnd = "-->" },
        [".css"] = new() { Name = "CSS", BlockCommentStart = "/*", BlockCommentEnd = "*/" },
        [".scss"] = new() { Name = "SCSS", LineComment = "//", BlockCommentStart = "/*", BlockCommentEnd = "*/" },
        [".json"] = new() { Name = "JSON" },
        [".xml"] = new() { Name = "XML", BlockCommentStart = "<!--", BlockCommentEnd = "-->" },
        [".md"] = new() { Name = "Markdown" },
        [".yaml"] = new() { Name = "YAML", LineComment = "#" },
        [".yml"] = new() { Name = "YAML", LineComment = "#" },
        [".sh"] = new() { Name = "Shell", LineComment = "#" },
        [".ps1"] = new() { Name = "PowerShell", LineComment = "#" },
        [".sql"] = new() { Name = "SQL", LineComment = "--", BlockCommentStart = "/*", BlockCommentEnd = "*/" },
    };

    private static readonly string[] ExcludeDirs = {
        ".git", ".vs", ".vscode", ".idea",
        "bin", "obj", "node_modules", "packages",
        "__pycache__", "vendor", "dist", "build",
        "out", "target", ".next", ".nuxt"
    };

    /// <summary>
    /// Analyze a directory for code statistics
    /// </summary>
    public async Task<CodeAnalysisResult> AnalyzeAsync(string path, int maxDepth = 3)
    {
        var result = new CodeAnalysisResult
        {
            Path = path,
            AnalyzedAt = DateTime.UtcNow,
            Languages = new Dictionary<string, LanguageStats>(),
            Errors = new List<string>()
        };

        if (!Directory.Exists(path))
        {
            result.Errors.Add($"Directory not found: {path}");
            return result;
        }

        try
        {
            await AnalyzeDirectoryRecursive(path, result, 0, maxDepth);
            CalculatePercentages(result);
        }
        catch (Exception ex)
        {
            result.Errors.Add($"Analysis error: {ex.Message}");
        }

        return result;
    }

    private async Task AnalyzeDirectoryRecursive(string path, CodeAnalysisResult result, int depth, int maxDepth)
    {
        if (depth > maxDepth) return;

        try
        {
            // Analyze files in current directory
            foreach (var file in Directory.GetFiles(path))
            {
                await AnalyzeFile(file, result);
            }

            // Recurse into subdirectories
            foreach (var dir in Directory.GetDirectories(path))
            {
                if (!ShouldSkipDirectory(dir))
                {
                    await AnalyzeDirectoryRecursive(dir, result, depth + 1, maxDepth);
                }
            }
        }
        catch (UnauthorizedAccessException)
        {
            // Skip directories we can't access
        }
    }

    private async Task AnalyzeFile(string filePath, CodeAnalysisResult result)
    {
        var ext = Path.GetExtension(filePath).ToLower();
        if (!Languages.ContainsKey(ext)) return;

        try
        {
            var lines = await File.ReadAllLinesAsync(filePath);
            var langDef = Languages[ext];
            var stats = CountLines(lines, langDef);

            // Add to result
            if (!result.Languages.ContainsKey(langDef.Name))
            {
                result.Languages[langDef.Name] = new LanguageStats { Name = langDef.Name };
            }

            var langStats = result.Languages[langDef.Name];
            langStats.Files++;
            langStats.Code += stats.Code;
            langStats.Comments += stats.Comments;
            langStats.Blank += stats.Blank;
            langStats.Total += stats.Total;

            result.TotalFiles++;
            result.TotalCode += stats.Code;
            result.TotalComments += stats.Comments;
            result.TotalBlank += stats.Blank;
            result.TotalLines += stats.Total;
        }
        catch (Exception ex)
        {
            result.Errors.Add($"Error analyzing {filePath}: {ex.Message}");
        }
    }

    private LineStats CountLines(string[] lines, LanguageDefinition lang)
    {
        var stats = new LineStats();
        bool inBlockComment = false;

        foreach (var line in lines)
        {
            var trimmed = line.Trim();
            stats.Total++;

            // Empty line
            if (string.IsNullOrWhiteSpace(trimmed))
            {
                stats.Blank++;
                continue;
            }

            // Block comment handling
            if (!string.IsNullOrEmpty(lang.BlockCommentStart))
            {
                if (inBlockComment)
                {
                    stats.Comments++;
                    if (trimmed.Contains(lang.BlockCommentEnd))
                    {
                        inBlockComment = false;
                    }
                    continue;
                }

                if (trimmed.Contains(lang.BlockCommentStart))
                {
                    if (trimmed.Contains(lang.BlockCommentEnd) && 
                        trimmed.IndexOf(lang.BlockCommentEnd) > trimmed.IndexOf(lang.BlockCommentStart))
                    {
                        // Single line block comment
                        stats.Comments++;
                        continue;
                    }
                    else
                    {
                        // Start of multi-line block comment
                        inBlockComment = true;
                        stats.Comments++;
                        continue;
                    }
                }
            }

            // Line comment
            if (!string.IsNullOrEmpty(lang.LineComment) && trimmed.StartsWith(lang.LineComment))
            {
                stats.Comments++;
                continue;
            }

            // Code line
            stats.Code++;
        }

        return stats;
    }

    private void CalculatePercentages(CodeAnalysisResult result)
    {
        foreach (var lang in result.Languages.Values)
        {
            lang.Percentage = result.TotalLines > 0 
                ? (double)lang.Total / result.TotalLines * 100 
                : 0;
        }
    }

    private bool ShouldSkipDirectory(string path)
    {
        var name = Path.GetFileName(path);
        return ExcludeDirs.Contains(name, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Get directory tree structure
    /// </summary>
    public DirectoryNode GetDirectoryTree(string path, int maxDepth = 3)
    {
        var root = new DirectoryNode
        {
            Name = Path.GetFileName(path) ?? path,
            Path = path,
            Type = "directory"
        };

        try
        {
            BuildTreeRecursive(root, 0, maxDepth);
        }
        catch (Exception ex)
        {
            root.Error = ex.Message;
        }

        return root;
    }

    private void BuildTreeRecursive(DirectoryNode node, int depth, int maxDepth)
    {
        if (depth > maxDepth) return;

        try
        {
            // Add subdirectories
            foreach (var dir in Directory.GetDirectories(node.Path))
            {
                if (ShouldSkipDirectory(dir)) continue;

                var child = new DirectoryNode
                {
                    Name = Path.GetFileName(dir),
                    Path = dir,
                    Type = "directory",
                    Parent = node
                };

                BuildTreeRecursive(child, depth + 1, maxDepth);
                node.Children.Add(child);
            }

            // Add files
            foreach (var file in Directory.GetFiles(node.Path))
            {
                var info = new FileInfo(file);
                node.Children.Add(new DirectoryNode
                {
                    Name = Path.GetFileName(file),
                    Path = file,
                    Type = "file",
                    Size = info.Length,
                    Parent = node
                });
            }

            // Calculate directory size
            node.Size = node.Children.Sum(c => c.Size);
        }
        catch (UnauthorizedAccessException)
        {
            // Skip
        }
    }
}

public class LanguageDefinition
{
    public string Name { get; set; } = "";
    public string? LineComment { get; set; }
    public string? BlockCommentStart { get; set; }
    public string? BlockCommentEnd { get; set; }
}

public class LineStats
{
    public int Code { get; set; }
    public int Comments { get; set; }
    public int Blank { get; set; }
    public int Total { get; set; }
}

public class CodeAnalysisResult
{
    public string Path { get; set; } = "";
    public DateTime AnalyzedAt { get; set; }
    public int TotalFiles { get; set; }
    public int TotalCode { get; set; }
    public int TotalComments { get; set; }
    public int TotalBlank { get; set; }
    public int TotalLines { get; set; }
    public Dictionary<string, LanguageStats> Languages { get; set; } = new();
    public List<string> Errors { get; set; } = new();

    public string ToJson()
    {
        return JsonSerializer.Serialize(this, new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        });
    }
}

public class LanguageStats
{
    public string Name { get; set; } = "";
    public int Files { get; set; }
    public int Code { get; set; }
    public int Comments { get; set; }
    public int Blank { get; set; }
    public int Total { get; set; }
    public double Percentage { get; set; }
}

public class DirectoryNode
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public string Type { get; set; } = "";
    public long Size { get; set; }
    public DirectoryNode? Parent { get; set; }
    public List<DirectoryNode> Children { get; set; } = new();
    public string? Error { get; set; }
}

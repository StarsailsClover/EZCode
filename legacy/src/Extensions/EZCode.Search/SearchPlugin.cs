using System.Text.RegularExpressions;
using System.Text.Json;
using EZCode.Plugins.Abstractions;
using Microsoft.Extensions.Logging;

namespace EZCode.Search;

public class SearchPlugin : IExtensionPackage
{
    public string Id => "ezcode.core.search";
    public string Name => "Code Search";
    public string Version => "2.0.0";
    public string? Description => "Fast project text, symbol and file search tools";
    public string? Author => "EZCode Team";
    public ExtensionManifest Manifest { get; set; } = null!;

    public Task<InitializationResult> InitializeAsync(IExtensionContext context)
    {
        context.Logger.LogInformation("Code Search plugin loaded");
        RegisterTools(context);
        return Task.FromResult(InitializationResult.Ok());
    }

    private static void RegisterTools(IExtensionContext context)
    {
        context.Mcp.AddTool("search_text", "Search literal text in files", (string path, string query, int? limit) =>
            Search(path, file => LinesContaining(file, query, regex: false), limit));

        context.Mcp.AddTool("search_files", "Search files by name pattern", (string path, string pattern, int? limit) =>
        {
            if (!Directory.Exists(path)) return Error("Directory not found", path);
            var regex = WildcardToRegex(pattern);
            var files = Files(path).Where(f => regex.IsMatch(Path.GetFileName(f))).Take(limit ?? 100).Select(f => Rel(path, f));
            return Json(new { path, pattern, files });
        });

        context.Mcp.AddTool("search_regex", "Search regular expression in files", (string path, string pattern, int? limit) =>
            Search(path, file => LinesContaining(file, pattern, regex: true), limit));

        context.Mcp.AddTool("search_symbol", "Search class/function/interface symbols", (string path, string name, int? limit) =>
            Search(path, file => LinesContaining(file, $"(class|interface|record|struct|enum|function|def)\\s+{Regex.Escape(name)}", regex: true), limit));

        context.Mcp.AddTool("search_todos", "Find TODO/FIXME/HACK comments", (string path, int? limit) =>
            Search(path, file => LinesContaining(file, "TODO|FIXME|HACK|BUG", regex: true), limit));

        context.Mcp.AddTool("search_references", "Find references to a token", (string path, string token, int? limit) =>
            Search(path, file => LinesContaining(file, $"\\b{Regex.Escape(token)}\\b", regex: true), limit));

        context.Mcp.AddTool("search_large_files", "Find large files", (string path, long? minBytes, int? limit) =>
        {
            if (!Directory.Exists(path)) return Error("Directory not found", path);
            var files = Files(path).Select(f => new FileInfo(f)).Where(f => f.Exists && f.Length >= (minBytes ?? 1024 * 1024))
                .OrderByDescending(f => f.Length).Take(limit ?? 50).Select(f => new { path = Rel(path, f.FullName), bytes = f.Length });
            return Json(new { path, files });
        });

        context.Mcp.AddTool("search_by_extension", "List files by extension", (string path, string extension, int? limit) =>
        {
            if (!Directory.Exists(path)) return Error("Directory not found", path);
            var ext = extension.StartsWith('.') ? extension : "." + extension;
            var files = Files(path).Where(f => string.Equals(Path.GetExtension(f), ext, StringComparison.OrdinalIgnoreCase)).Take(limit ?? 200).Select(f => Rel(path, f));
            return Json(new { path, extension = ext, files });
        });

        context.Mcp.AddTool("search_empty_files", "Find empty files", (string path, int? limit) =>
        {
            if (!Directory.Exists(path)) return Error("Directory not found", path);
            var files = Files(path).Select(f => new FileInfo(f)).Where(f => f.Exists && f.Length == 0).Take(limit ?? 100).Select(f => Rel(path, f.FullName));
            return Json(new { path, files });
        });
    }

    private static string Search(string path, Func<string, IEnumerable<object>> searchFile, int? limit)
    {
        if (!Directory.Exists(path)) return Error("Directory not found", path);
        var results = new List<object>();
        foreach (var file in Files(path))
        {
            results.AddRange(searchFile(file));
            if (results.Count >= (limit ?? 100)) break;
        }
        return Json(new { path, results = results.Take(limit ?? 100) });
    }

    private static IEnumerable<object> LinesContaining(string file, string query, bool regex)
    {
        string[] lines;
        try { lines = File.ReadAllLines(file); } catch { yield break; }
        var re = regex ? new Regex(query, RegexOptions.IgnoreCase | RegexOptions.Compiled) : null;
        for (var i = 0; i < lines.Length; i++)
        {
            var match = regex ? re!.IsMatch(lines[i]) : lines[i].Contains(query, StringComparison.OrdinalIgnoreCase);
            if (match) yield return new { file, line = i + 1, text = lines[i].Trim() };
        }
    }

    private static IEnumerable<string> Files(string path)
    {
        try
        {
            return Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
                .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}.git{Path.DirectorySeparatorChar}")
                    && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                    && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                    && !f.Contains($"{Path.DirectorySeparatorChar}node_modules{Path.DirectorySeparatorChar}"));
        }
        catch { return Enumerable.Empty<string>(); }
    }

    public Task ShutdownAsync() => Task.CompletedTask;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static Regex WildcardToRegex(string pattern) => new("^" + Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$", RegexOptions.IgnoreCase);
    private static string Rel(string root, string file) => Path.GetRelativePath(root, file);
    private static string Json(object value) => JsonSerializer.Serialize(value);
    private static string Error(string message, string path) => Json(new { error = message, path });
}

using System.Text.Json;
using System.Text.RegularExpressions;
using EZCode.Plugins.Abstractions;
using Microsoft.Extensions.Logging;

namespace EZCode.Docs;

public class DocsPlugin : IExtensionPackage
{
    public string Id => "ezcode.core.docs";
    public string Name => "Documentation Tools";
    public string Version => "2.0.0";
    public string? Description => "Documentation discovery, headings, links and statistics tools";
    public string? Author => "EZCode Team";
    public ExtensionManifest Manifest { get; set; } = null!;

    public Task<InitializationResult> InitializeAsync(IExtensionContext context)
    {
        context.Logger.LogInformation("Documentation Tools plugin loaded");
        RegisterTools(context);
        return Task.FromResult(InitializationResult.Ok());
    }

    private static void RegisterTools(IExtensionContext context)
    {
        context.Mcp.AddTool("docs_find", "Find documentation files", (string path, int? limit) =>
        {
            if (!Directory.Exists(path)) return Error("Directory not found", path);
            var files = DocFiles(path).Take(limit ?? 200).Select(f => new { file = Rel(path, f), bytes = new FileInfo(f).Length });
            return Json(new { path, files });
        });

        context.Mcp.AddTool("docs_headings", "Scan markdown headings", (string path, int? limit) =>
        {
            if (!Directory.Exists(path)) return Error("Directory not found", path);
            var results = new List<object>();
            foreach (var file in MarkdownFiles(path))
            {
                foreach (var item in Headings(path, file))
                {
                    results.Add(item);
                    if (results.Count >= (limit ?? 200)) return Json(new { path, headings = results });
                }
            }
            return Json(new { path, headings = results });
        });

        context.Mcp.AddTool("docs_links", "Scan markdown links", (string path, int? limit) =>
        {
            if (!Directory.Exists(path)) return Error("Directory not found", path);
            var results = new List<object>();
            var regex = new Regex(@"\[([^\]]+)\]\(([^\)]+)\)", RegexOptions.Compiled);
            foreach (var file in MarkdownFiles(path))
            {
                string[] lines;
                try { lines = File.ReadAllLines(file); } catch { continue; }
                for (var i = 0; i < lines.Length; i++)
                {
                    foreach (Match match in regex.Matches(lines[i]))
                    {
                        results.Add(new { file = Rel(path, file), line = i + 1, text = match.Groups[1].Value, url = match.Groups[2].Value });
                        if (results.Count >= (limit ?? 200)) return Json(new { path, links = results });
                    }
                }
            }
            return Json(new { path, links = results });
        });

        context.Mcp.AddTool("docs_stats", "Return documentation statistics", (string path) =>
        {
            if (!Directory.Exists(path)) return Error("Directory not found", path);
            var files = DocFiles(path).Select(f => new FileInfo(f)).Where(f => f.Exists).ToList();
            return Json(new { path, documentFiles = files.Count, totalBytes = files.Sum(f => f.Length), markdownFiles = files.Count(f => string.Equals(f.Extension, ".md", StringComparison.OrdinalIgnoreCase)) });
        });

        context.Mcp.AddTool("docs_index", "Return documentation files with level 1 and 2 headings", (string path, int? limit) =>
        {
            if (!Directory.Exists(path)) return Error("Directory not found", path);
            var files = MarkdownFiles(path).Take(limit ?? 100).Select(f => new { file = Rel(path, f), headings = Headings(path, f).Where(h => h.Level <= 2) });
            return Json(new { path, files });
        });
    }

    private static IEnumerable<Heading> Headings(string root, string file)
    {
        string[] lines;
        try { lines = File.ReadAllLines(file); } catch { yield break; }
        for (var i = 0; i < lines.Length; i++)
        {
            var match = Regex.Match(lines[i], "^(#{1,6})\\s+(.+?)\\s*$");
            if (match.Success) yield return new Heading(Rel(root, file), i + 1, match.Groups[1].Value.Length, match.Groups[2].Value.Trim());
        }
    }

    private static IEnumerable<string> DocFiles(string path) => Files(path).Where(IsDocFile);
    private static IEnumerable<string> MarkdownFiles(string path) => DocFiles(path).Where(f => string.Equals(Path.GetExtension(f), ".md", StringComparison.OrdinalIgnoreCase));

    private static bool IsDocFile(string file)
    {
        var name = Path.GetFileName(file);
        var ext = Path.GetExtension(file);
        if (name.StartsWith("README", StringComparison.OrdinalIgnoreCase) || name.StartsWith("CHANGELOG", StringComparison.OrdinalIgnoreCase) || name.StartsWith("CONTRIBUTING", StringComparison.OrdinalIgnoreCase) || name.StartsWith("LICENSE", StringComparison.OrdinalIgnoreCase)) return true;
        return IsUnderDocs(file) && new[] { ".md", ".txt", ".rst" }.Contains(ext, StringComparer.OrdinalIgnoreCase);
    }

    private static bool IsUnderDocs(string file) => file.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(p => string.Equals(p, "docs", StringComparison.OrdinalIgnoreCase));

    private static IEnumerable<string> Files(string path)
    {
        try { return Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Where(f => !Excluded(f)); }
        catch { return Enumerable.Empty<string>(); }
    }

    private static bool Excluded(string path) => path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(p => new[] { "bin", "obj", ".git", "node_modules" }.Contains(p, StringComparer.OrdinalIgnoreCase));
    public Task ShutdownAsync() => Task.CompletedTask;
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    private static string Rel(string root, string file) => Path.GetRelativePath(root, file);
    private static string Json(object value) => JsonSerializer.Serialize(value);
    private static string Error(string message, string path) => Json(new { error = message, path });
    private record Heading(string File, int Line, int Level, string Text);
}

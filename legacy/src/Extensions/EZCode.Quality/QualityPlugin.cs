using System.Text.Json;
using System.Text.RegularExpressions;
using EZCode.Plugins.Abstractions;
using Microsoft.Extensions.Logging;

namespace EZCode.Quality;

public class QualityPlugin : IExtensionPackage
{
    public string Id => "ezcode.core.quality";
    public string Name => "Code Quality";
    public string Version => "2.0.0";
    public string? Description => "Code quality scanning, metrics and validation tools";
    public string? Author => "EZCode Team";
    public ExtensionManifest Manifest { get; set; } = null!;

    public Task<InitializationResult> InitializeAsync(IExtensionContext context)
    {
        context.Logger.LogInformation("Code Quality plugin loaded");
        RegisterTools(context);
        return Task.FromResult(InitializationResult.Ok());
    }

    private static void RegisterTools(IExtensionContext context)
    {
        context.Mcp.AddTool("quality_scan", "Scan trailing whitespace, tab indentation and long lines", (string path, int? maxLineLength, int? limit) =>
        {
            if (!Directory.Exists(path)) return Error("Directory not found", path);
            var results = new List<object>();
            var max = maxLineLength ?? 120;
            var cap = limit ?? 200;
            foreach (var file in Files(path))
            {
                string[] lines;
                try { lines = File.ReadAllLines(file); } catch { continue; }
                for (var i = 0; i < lines.Length; i++)
                {
                    if (lines[i].Length > 0 && char.IsWhiteSpace(lines[i][^1])) results.Add(new { file = Rel(path, file), line = i + 1, issue = "trailing_whitespace" });
                    if (lines[i].StartsWith('\t')) results.Add(new { file = Rel(path, file), line = i + 1, issue = "tab_indentation" });
                    if (lines[i].Length > max) results.Add(new { file = Rel(path, file), line = i + 1, issue = "long_line", length = lines[i].Length, maxLineLength = max });
                    if (results.Count >= cap) return Json(new { path, results });
                }
            }
            return Json(new { path, results });
        });

        context.Mcp.AddTool("quality_metrics", "Return code metrics", (string path) =>
        {
            if (!Directory.Exists(path)) return Error("Directory not found", path);
            var files = Files(path).ToList();
            var codeLines = 0;
            var blankLines = 0;
            var commentLines = 0;
            foreach (var file in files)
            {
                string[] lines;
                try { lines = File.ReadAllLines(file); } catch { continue; }
                foreach (var line in lines)
                {
                    var trimmed = line.Trim();
                    if (trimmed.Length == 0) blankLines++;
                    else if (IsCommentLine(trimmed)) commentLines++;
                    else codeLines++;
                }
            }
            var byExtension = files.GroupBy(f => string.IsNullOrEmpty(Path.GetExtension(f)) ? "[none]" : Path.GetExtension(f).ToLowerInvariant()).ToDictionary(g => g.Key, g => g.Count());
            return Json(new { path, files = files.Count, codeLines, blankLines, commentLines, byExtension });
        });

        context.Mcp.AddTool("quality_todos", "Find TODO/FIXME/HACK/BUG markers", (string path, int? limit) =>
            SearchLines(path, new Regex("TODO|FIXME|HACK|BUG", RegexOptions.IgnoreCase | RegexOptions.Compiled), limit ?? 200, "todos"));

        context.Mcp.AddTool("quality_duplicates", "Find duplicate non-empty lines", (string path, int? minLength, int? limit) =>
        {
            if (!Directory.Exists(path)) return Error("Directory not found", path);
            var min = minLength ?? 20;
            var occurrences = new Dictionary<string, List<object>>(StringComparer.Ordinal);
            foreach (var file in Files(path))
            {
                string[] lines;
                try { lines = File.ReadAllLines(file); } catch { continue; }
                for (var i = 0; i < lines.Length; i++)
                {
                    var text = lines[i].Trim();
                    if (text.Length < min) continue;
                    if (!occurrences.TryGetValue(text, out var list)) occurrences[text] = list = new List<object>();
                    list.Add(new { file = Rel(path, file), line = i + 1 });
                }
            }
            var duplicates = occurrences.Where(p => p.Value.Count > 1).Take(limit ?? 100).Select(p => new { text = p.Key, count = p.Value.Count, occurrences = p.Value });
            return Json(new { path, duplicates });
        });

        context.Mcp.AddTool("quality_json", "Validate JSON files", (string path, int? limit) =>
        {
            if (!Directory.Exists(path)) return Error("Directory not found", path);
            var errors = new List<object>();
            foreach (var file in Files(path).Where(f => string.Equals(Path.GetExtension(f), ".json", StringComparison.OrdinalIgnoreCase)).Take(limit ?? 200))
            {
                try { using var stream = File.OpenRead(file); JsonDocument.Parse(stream); }
                catch (JsonException ex) { errors.Add(new { file = Rel(path, file), line = ex.LineNumber, bytePosition = ex.BytePositionInLine, message = ex.Message }); }
                catch (Exception ex) { errors.Add(new { file = Rel(path, file), message = ex.Message }); }
            }
            return Json(new { path, errors });
        });
    }

    private static string SearchLines(string path, Regex regex, int limit, string key)
    {
        if (!Directory.Exists(path)) return Error("Directory not found", path);
        var results = new List<object>();
        foreach (var file in Files(path))
        {
            string[] lines;
            try { lines = File.ReadAllLines(file); } catch { continue; }
            for (var i = 0; i < lines.Length; i++)
            {
                if (regex.IsMatch(lines[i]))
                {
                    results.Add(new { file = Rel(path, file), line = i + 1, text = lines[i].Trim() });
                    if (results.Count >= limit) return Json(new Dictionary<string, object> { ["path"] = path, [key] = results });
                }
            }
        }
        return Json(new Dictionary<string, object> { ["path"] = path, [key] = results });
    }

    private static bool IsCommentLine(string trimmed)
    {
        return trimmed.StartsWith("//") || trimmed.StartsWith("#") || trimmed.StartsWith("--") ||
               trimmed.StartsWith("/*") || trimmed.StartsWith("*") || trimmed.StartsWith("<!--") ||
               trimmed.StartsWith(";") || trimmed.StartsWith("'") || trimmed.StartsWith("rem ", StringComparison.OrdinalIgnoreCase);
    }

    private static IEnumerable<string> Files(string path)
    {
        try
        {
            return Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
                .Where(f => !f.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    .Any(p => new[] { "bin", "obj", ".git", "node_modules" }.Contains(p, StringComparer.OrdinalIgnoreCase)));
        }
        catch { return Enumerable.Empty<string>(); }
    }

    public Task ShutdownAsync() => Task.CompletedTask;
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static string Rel(string root, string file) => Path.GetRelativePath(root, file);
    private static string Json(object value) => JsonSerializer.Serialize(value);
    private static string Error(string message, string path) => Json(new { error = message, path });
}
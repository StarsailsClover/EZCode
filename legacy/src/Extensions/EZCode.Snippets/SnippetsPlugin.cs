using System.Text.Json;
using EZCode.Plugins.Abstractions;
using Microsoft.Extensions.Logging;

namespace EZCode.Snippets;

public class SnippetsPlugin : IExtensionPackage
{
    private IExtensionContext? _context;
    private List<Snippet> _snippets = new();
    private string? _dataFile;

    public string Id => "ezcode.core.snippets";
    public string Name => "Snippet Library";
    public string Version => "2.0.0";
    public string? Description => "Persistent code snippet library tools";
    public string? Author => "EZCode Team";
    public ExtensionManifest Manifest { get; set; } = null!;

    public Task<InitializationResult> InitializeAsync(IExtensionContext context)
    {
        _context = context;
        _dataFile = Path.Combine(context.DataDirectory, "snippets.json");
        _snippets = LoadSnippets();

        context.Logger.LogInformation("Snippet Library plugin loaded with {Count} snippets", _snippets.Count);
        RegisterTools(context);
        return Task.FromResult(InitializationResult.Ok(new Dictionary<string, object>
        {
            ["snippetsLoaded"] = _snippets.Count
        }));
    }

    private void RegisterTools(IExtensionContext context)
    {
        context.Mcp.AddTool("snippets_list", "List all snippets, optionally filtered by language", (string? language) =>
        {
            var items = string.IsNullOrEmpty(language)
                ? _snippets
                : _snippets.Where(s => string.Equals(s.Language, language, StringComparison.OrdinalIgnoreCase));
            return Json(new { count = items.Count(), snippets = items.Select(s => new { s.Id, s.Title, s.Language, s.Description, s.Tags, s.CreatedAt, s.UpdatedAt }) });
        });

        context.Mcp.AddTool("snippets_get", "Get a snippet by ID", (string id) =>
        {
            var snippet = _snippets.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));
            if (snippet == null) return Error("Snippet not found", id);
            return Json(snippet);
        });

        context.Mcp.AddTool("snippets_add", "Add a new snippet", (string title, string language, string code, string? description, string? tags) =>
        {
            var snippet = new Snippet
            {
                Id = Guid.NewGuid().ToString("N")[..12],
                Title = title,
                Language = language,
                Code = code,
                Description = description,
                Tags = tags?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList() ?? new List<string>(),
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };
            _snippets.Add(snippet);
            SaveSnippets();
            _context?.Logger.LogInformation("Snippet added: {Id} - {Title}", snippet.Id, snippet.Title);
            return Json(new { added = true, snippet });
        });

        context.Mcp.AddTool("snippets_remove", "Remove a snippet by ID", (string id) =>
        {
            var removed = _snippets.RemoveAll(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));
            if (removed == 0) return Error("Snippet not found", id);
            SaveSnippets();
            _context?.Logger.LogInformation("Snippet removed: {Id}", id);
            return Json(new { removed = true, id });
        });

        context.Mcp.AddTool("snippets_search", "Search snippets by title, description, language, tags or code", (string query, int? limit) =>
        {
            var q = query.ToLowerInvariant();
            var results = _snippets.Where(s =>
                (s.Title?.ToLowerInvariant().Contains(q) == true) ||
                (s.Description?.ToLowerInvariant().Contains(q) == true) ||
                (s.Language?.ToLowerInvariant().Contains(q) == true) ||
                (s.Tags?.Any(t => t.ToLowerInvariant().Contains(q)) == true) ||
                (s.Code?.ToLowerInvariant().Contains(q) == true)
            ).Take(limit ?? 50);
            return Json(new { query, results });
        });
    }

    private List<Snippet> LoadSnippets()
    {
        try
        {
            if (_dataFile != null && File.Exists(_dataFile))
            {
                var json = File.ReadAllText(_dataFile);
                return JsonSerializer.Deserialize<List<Snippet>>(json) ?? new List<Snippet>();
            }
        }
        catch (Exception ex)
        {
            _context?.Logger.LogWarning("Failed to load snippets: {Message}", ex.Message);
        }
        return new List<Snippet>();
    }

    private void SaveSnippets()
    {
        try
        {
            if (_dataFile != null)
            {
                var dir = Path.GetDirectoryName(_dataFile);
                if (dir != null) Directory.CreateDirectory(dir);
                File.WriteAllText(_dataFile, JsonSerializer.Serialize(_snippets, new JsonSerializerOptions { WriteIndented = true }));
            }
        }
        catch (Exception ex)
        {
            _context?.Logger.LogWarning("Failed to save snippets: {Message}", ex.Message);
        }
    }

    public Task ShutdownAsync()
    {
        _context?.Logger.LogInformation("Snippet Library plugin shutting down");
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static string Json(object value) => JsonSerializer.Serialize(value);
    private static string Error(string message, string id) => Json(new { error = message, id });
}

public class Snippet
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Language { get; set; } = "";
    public string Code { get; set; } = "";
    public string? Description { get; set; }
    public List<string> Tags { get; set; } = new();
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}
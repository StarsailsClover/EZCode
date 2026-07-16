using System.Text.Json;
using EZCode.Plugins.Abstractions;
using Microsoft.Extensions.Logging;

namespace EZCode.Project;

public class ProjectPlugin : IExtensionPackage
{
    public string Id => "ezcode.core.project";
    public string Name => "Project Explorer";
    public string Version => "2.0.0";
    public string? Description => "Project workspace, file tree and project metadata tools";
    public string? Author => "EZCode Team";
    public ExtensionManifest Manifest { get; set; } = null!;

    public Task<InitializationResult> InitializeAsync(IExtensionContext context)
    {
        context.Logger.LogInformation("Project Explorer plugin loaded");
        RegisterTools(context);
        return Task.FromResult(InitializationResult.Ok());
    }

    private static void RegisterTools(IExtensionContext context)
    {
        context.Mcp.AddTool("project_info", "Get basic project information", (string path) => Json(new
        {
            path,
            exists = Directory.Exists(path),
            name = Path.GetFileName(Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar)),
            files = Directory.Exists(path) ? SafeFiles(path).Count() : 0,
            directories = Directory.Exists(path) ? SafeDirs(path).Count() : 0,
            isGitRepo = Directory.Exists(Path.Combine(path, ".git"))
        }));

        context.Mcp.AddTool("project_tree", "Get project directory tree", (string path, int? depth) =>
        {
            if (!Directory.Exists(path)) return Error("Directory not found", path);
            return Json(BuildTree(path, depth ?? 3, 0));
        });

        context.Mcp.AddTool("project_files", "List project files", (string path, string? pattern, int? limit) =>
        {
            if (!Directory.Exists(path)) return Error("Directory not found", path);
            var files = SafeFiles(path, pattern ?? "*", SearchOption.AllDirectories)
                .Take(limit ?? 200)
                .Select(f => Relative(path, f));
            return Json(new { path, pattern = pattern ?? "*", files });
        });

        context.Mcp.AddTool("project_readme", "Find README files", (string path) =>
        {
            if (!Directory.Exists(path)) return Error("Directory not found", path);
            var files = SafeFiles(path, "README*", SearchOption.AllDirectories).Select(f => Relative(path, f));
            return Json(new { path, files });
        });

        context.Mcp.AddTool("project_configs", "Find common config files", (string path) =>
        {
            if (!Directory.Exists(path)) return Error("Directory not found", path);
            var names = new[] { "package.json", "*.csproj", "*.sln", "tsconfig.json", "vite.config.*", "appsettings*.json", "Dockerfile", "docker-compose*.yml" };
            var files = names.SelectMany(n => SafeFiles(path, n, SearchOption.AllDirectories)).Distinct().Select(f => Relative(path, f));
            return Json(new { path, files });
        });

        context.Mcp.AddTool("project_detect", "Detect project types", (string path) =>
        {
            if (!Directory.Exists(path)) return Error("Directory not found", path);
            var types = new List<string>();
            if (SafeFiles(path, "*.sln", SearchOption.TopDirectoryOnly).Any() || SafeFiles(path, "*.csproj", SearchOption.AllDirectories).Any()) types.Add("dotnet");
            if (File.Exists(Path.Combine(path, "package.json"))) types.Add("node");
            if (File.Exists(Path.Combine(path, "requirements.txt")) || File.Exists(Path.Combine(path, "pyproject.toml"))) types.Add("python");
            if (File.Exists(Path.Combine(path, "Cargo.toml"))) types.Add("rust");
            if (File.Exists(Path.Combine(path, "go.mod"))) types.Add("go");
            return Json(new { path, types });
        });

        context.Mcp.AddTool("project_size", "Calculate project size", (string path) =>
        {
            if (!Directory.Exists(path)) return Error("Directory not found", path);
            var files = SafeFiles(path, "*", SearchOption.AllDirectories).Select(f => new FileInfo(f)).Where(f => f.Exists).ToList();
            return Json(new { path, files = files.Count, bytes = files.Sum(f => f.Length) });
        });

        context.Mcp.AddTool("project_recent", "List recently modified files", (string path, int? limit) =>
        {
            if (!Directory.Exists(path)) return Error("Directory not found", path);
            var files = SafeFiles(path, "*", SearchOption.AllDirectories)
                .Select(f => new FileInfo(f))
                .Where(f => f.Exists)
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Take(limit ?? 50)
                .Select(f => new { path = Relative(path, f.FullName), modified = f.LastWriteTimeUtc });
            return Json(new { path, files });
        });

        context.Mcp.AddTool("project_ignore_patterns", "Detect ignore patterns", (string path) =>
        {
            if (!Directory.Exists(path)) return Error("Directory not found", path);
            var files = new[] { ".gitignore", ".dockerignore", ".npmignore", ".eslintignore" }
                .Where(f => File.Exists(Path.Combine(path, f)))
                .Select(f => new { file = f, lines = File.ReadAllLines(Path.Combine(path, f)).Where(l => !string.IsNullOrWhiteSpace(l) && !l.TrimStart().StartsWith("#")) });
            return Json(new { path, files });
        });
    }

    private static object BuildTree(string path, int maxDepth, int currentDepth) => new
    {
        name = Path.GetFileName(path),
        path,
        directories = currentDepth >= maxDepth ? Array.Empty<object>() : SafeDirs(path).Select(d => BuildTree(d, maxDepth, currentDepth + 1)).ToArray(),
        files = currentDepth >= maxDepth ? Array.Empty<string>() : SafeFiles(path).Select(Path.GetFileName).ToArray()
    };

    private static IEnumerable<string> SafeFiles(string path, string pattern = "*", SearchOption option = SearchOption.TopDirectoryOnly)
    {
        try { return Directory.EnumerateFiles(path, pattern, option).Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")); }
        catch { return Enumerable.Empty<string>(); }
    }

    private static IEnumerable<string> SafeDirs(string path)
    {
        try { return Directory.EnumerateDirectories(path).Where(d => !new[] { ".git", "bin", "obj", "node_modules" }.Contains(Path.GetFileName(d))); }
        catch { return Enumerable.Empty<string>(); }
    }

    public Task ShutdownAsync() => Task.CompletedTask;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static string Relative(string root, string path) => Path.GetRelativePath(root, path);
    private static string Json(object value) => JsonSerializer.Serialize(value);
    private static string Error(string message, string path) => Json(new { error = message, path });
}

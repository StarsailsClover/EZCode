using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace EZCode.Host.Services;

/// <summary>
/// Real project scanner - no fake data, actual file system operations
/// </summary>
public class RealProjectScanner
{
    private static readonly string[] ExcludeDirs = {
        ".git", ".vs", ".vscode", ".idea",
        "bin", "obj", "node_modules",
        "packages", "vendor", "__pycache__",
        "dist", "build", "out", "target",
        ".next", ".nuxt", ".svelte-kit"
    };

    private static readonly Dictionary<string, string> ProjectIndicators = new()
    {
        [".csproj"] = "csharp",
        [".sln"] = "csharp-solution",
        ["package.json"] = "javascript",
        ["Cargo.toml"] = "rust",
        ["pom.xml"] = "java-maven",
        ["build.gradle"] = "java-gradle",
        ["go.mod"] = "go",
        ["requirements.txt"] = "python",
        ["setup.py"] = "python",
        ["pyproject.toml"] = "python",
        ["Dockerfile"] = "docker",
        ["docker-compose.yml"] = "docker-compose",
        ["composer.json"] = "php",
        ["Gemfile"] = "ruby",
    };

    public async Task<ScanResult> ScanAsync(string rootPath, int maxDepth = 3)
    {
        var result = new ScanResult
        {
            RootPath = rootPath,
            ScannedAt = DateTime.UtcNow,
            Projects = new List<ProjectInfo>(),
            Errors = new List<string>()
        };

        if (!Directory.Exists(rootPath))
        {
            result.Errors.Add($"Directory not found: {rootPath}");
            return result;
        }

        try
        {
            await ScanDirectoryRecursive(rootPath, result, 0, maxDepth);
        }
        catch (Exception ex)
        {
            result.Errors.Add($"Scan error: {ex.Message}");
        }

        result.TotalProjects = result.Projects.Count;
        result.GitRepositories = result.Projects.Count(p => p.IsGitRepository);

        return result;
    }

    private async Task ScanDirectoryRecursive(string path, ScanResult result, int depth, int maxDepth)
    {
        if (depth > maxDepth) return;

        try
        {
            var isGitRepo = Directory.Exists(Path.Combine(path, ".git"));
            var projectTypes = DetectProjectTypes(path);

            if (isGitRepo || projectTypes.Any())
            {
                var projectInfo = new ProjectInfo
                {
                    Path = path,
                    Name = Path.GetFileName(path),
                    IsGitRepository = isGitRepo,
                    ProjectTypes = projectTypes,
                    LastModified = Directory.GetLastWriteTime(path),
                    Depth = depth
                };

                if (isGitRepo)
                {
                    projectInfo.GitInfo = await GetGitInfoAsync(path);
                }

                result.Projects.Add(projectInfo);
            }

            var subdirs = Directory.GetDirectories(path)
                .Where(d => !ShouldSkipDirectory(d))
                .ToArray();

            foreach (var subdir in subdirs)
            {
                await ScanDirectoryRecursive(subdir, result, depth + 1, maxDepth);
            }
        }
        catch (UnauthorizedAccessException)
        {
            // Skip
        }
        catch (Exception ex)
        {
            result.Errors.Add($"Error scanning {path}: {ex.Message}");
        }
    }

    private bool ShouldSkipDirectory(string path)
    {
        var name = Path.GetFileName(path);
        return ExcludeDirs.Contains(name, StringComparer.OrdinalIgnoreCase);
    }

    private List<string> DetectProjectTypes(string path)
    {
        var types = new List<string>();

        foreach (var indicator in ProjectIndicators)
        {
            var fullPath = Path.Combine(path, indicator.Key);
            if (File.Exists(fullPath))
            {
                types.Add(indicator.Value);
            }
        }

        var files = Directory.GetFiles(path, "*.*", SearchOption.TopDirectoryOnly);
        var extensions = files.Select(f => Path.GetExtension(f).ToLower()).Distinct();

        if (extensions.Any(e => new[] { ".cs", ".cshtml", ".csproj" }.Contains(e)))
            types.Add("csharp-files");
        if (extensions.Any(e => new[] { ".js", ".mjs", ".cjs", ".ts", ".tsx", ".jsx" }.Contains(e)))
            types.Add("javascript-files");
        if (extensions.Any(e => new[] { ".py", ".pyw", ".ipynb" }.Contains(e)))
            types.Add("python-files");
        if (extensions.Any(e => new[] { ".java", ".kt", ".scala", ".groovy" }.Contains(e)))
            types.Add("jvm-files");
        if (extensions.Any(e => new[] { ".rs", ".toml" }.Contains(e)))
            types.Add("rust-files");
        if (extensions.Any(e => new[] { ".go" }.Contains(e)))
            types.Add("go-files");
        if (extensions.Any(e => new[] { ".cpp", ".cxx", ".cc", ".h", ".hpp", ".c" }.Contains(e)))
            types.Add("cpp-files");
        if (extensions.Any(e => new[] { ".php" }.Contains(e)))
            types.Add("php-files");
        if (extensions.Any(e => new[] { ".rb" }.Contains(e)))
            types.Add("ruby-files");

        return types.Distinct().ToList();
    }

    private async Task<GitInfo> GetGitInfoAsync(string repoPath)
    {
        var info = new GitInfo();

        try
        {
            var gitDir = Path.Combine(repoPath, ".git");
            var headPath = Path.Combine(gitDir, "HEAD");
            
            if (File.Exists(headPath))
            {
                var head = await File.ReadAllTextAsync(headPath);
                info.CurrentBranch = head.Trim().Replace("ref: refs/heads/", "");
            }

            var configPath = Path.Combine(gitDir, "config");
            if (File.Exists(configPath))
            {
                var config = await File.ReadAllTextAsync(configPath);
                var lines = config.Split('\n');
                string? currentSection = null;

                foreach (var line in lines)
                {
                    var trimmed = line.Trim();
                    if (trimmed.StartsWith("[remote \"") && trimmed.EndsWith("\"]"))
                    {
                        currentSection = trimmed[9..^2];
                    }
                    else if (currentSection == "origin" && trimmed.StartsWith("url = "))
                    {
                        info.RemoteUrl = trimmed[6..].Trim();
                        info.RepositoryName = ExtractRepoName(info.RemoteUrl);
                        break;
                    }
                }
            }
        }
        catch { }

        return info;
    }

    private string? ExtractRepoName(string? url)
    {
        if (string.IsNullOrEmpty(url)) return null;

        try
        {
            if (url.Contains("github.com"))
            {
                var parts = url.Split('/');
                if (parts.Length >= 2)
                {
                    return parts[^1].Replace(".git", "");
                }
            }
        }
        catch { }

        return null;
    }
}

public class ScanResult
{
    public string RootPath { get; set; } = "";
    public DateTime ScannedAt { get; set; }
    public int TotalProjects { get; set; }
    public int GitRepositories { get; set; }
    public List<ProjectInfo> Projects { get; set; } = new();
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

public class ProjectInfo
{
    public string Path { get; set; } = "";
    public string Name { get; set; } = "";
    public bool IsGitRepository { get; set; }
    public List<string> ProjectTypes { get; set; } = new();
    public DateTime LastModified { get; set; }
    public int Depth { get; set; }
    public GitInfo? GitInfo { get; set; }
}

public class GitInfo
{
    public string? CurrentBranch { get; set; }
    public string? RemoteUrl { get; set; }
    public string? RepositoryName { get; set; }
}

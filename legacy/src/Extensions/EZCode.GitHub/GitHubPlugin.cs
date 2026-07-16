using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using EZCode.Plugins.Abstractions;
using Microsoft.Extensions.Logging;

namespace EZCode.GitHub;

/// <summary>
/// GitHub集成扩展包
/// 提供GitHub API集成、仓库管理、克隆等功能
/// </summary>
public class GitHubPlugin : IExtensionPackage
{
    private IExtensionContext? _context;
    private GitHubClient? _client;
    
    public string Id => "ezcode.core.github";
    public string Name => "GitHub Integration";
    public string Version => "2.0.0";
    public string? Description => "GitHub API integration and repository management";
    public string? Author => "EZCode Team";
    public ExtensionManifest Manifest { get; set; } = null!;
    
    public async Task<InitializationResult> InitializeAsync(IExtensionContext context)
    {
        _context = context;
        
        // Load saved token
        var token = context.Settings.Get<string>("github_token");
        if (!string.IsNullOrEmpty(token))
        {
            _client = new GitHubClient(token);
        }
        
        context.Logger.LogInformation("GitHub Integration plugin loaded");
        
        RegisterMcpTools(context);
        
        return InitializationResult.Ok();
    }
    
    private void RegisterMcpTools(IExtensionContext context)
    {
        // Tool 1: Set GitHub token
        context.Mcp.AddTool("github_set_token", "Set GitHub Personal Access Token", async (string token) =>
        {
            if (string.IsNullOrEmpty(token))
                return "Error: Token is required";
            
            _client = new GitHubClient(token);
            var user = await _client.GetCurrentUserAsync();
            
            if (user == null)
                return "Error: Invalid token or API error";
            
            context.Settings.Set("github_token", token);
            await context.Settings.SaveAsync();
            
            return $"Authenticated as {user.Login} ({user.Name})";
        });
        
        // Tool 2: Get current user
        context.Mcp.AddTool("github_user", "Get current user info", async () =>
        {
            if (_client == null)
                return "Error: Not authenticated. Use github_set_token first.";
            
            var user = await _client.GetCurrentUserAsync();
            if (user == null)
                return "Error: Failed to get user info";
            
            return JsonSerializer.Serialize(new
            {
                login = user.Login,
                name = user.Name,
                email = user.Email,
                avatar = user.AvatarUrl,
                bio = user.Bio,
                public_repos = user.PublicRepos,
                followers = user.Followers,
                following = user.Following
            });
        });
        
        // Tool 3: List repositories
        context.Mcp.AddTool("github_repos", "List user repositories", async (int? perPage) =>
        {
            if (_client == null)
                return "Error: Not authenticated. Use github_set_token first.";
            
            var repos = await _client.GetUserRepositoriesAsync(perPage ?? 100);
            
            var result = repos.Select(r => new
            {
                name = r.Name,
                full_name = r.FullName,
                description = r.Description,
                url = r.HtmlUrl,
                language = r.Language,
                stars = r.Stars,
                forks = r.Forks,
                private_repo = r.IsPrivate,
                updated_at = r.UpdatedAt
            }).ToList();
            
            return JsonSerializer.Serialize(result);
        });
        
        // Tool 4: Get repository details
        context.Mcp.AddTool("github_repo", "Get repository details", async (string owner, string repo) =>
        {
            if (_client == null)
                return "Error: Not authenticated. Use github_set_token first.";
            
            var repository = await _client.GetRepositoryAsync(owner, repo);
            if (repository == null)
                return "Error: Repository not found";
            
            return JsonSerializer.Serialize(new
            {
                name = repository.Name,
                full_name = repository.FullName,
                description = repository.Description,
                url = repository.HtmlUrl,
                clone_url = repository.CloneUrl,
                language = repository.Language,
                stars = repository.Stars,
                forks = repository.Forks,
                open_issues = repository.OpenIssues,
                default_branch = repository.DefaultBranch,
                private_repo = repository.IsPrivate,
                created_at = repository.CreatedAt,
                updated_at = repository.UpdatedAt
            });
        });
        
        // Tool 5: Get repository languages
        context.Mcp.AddTool("github_languages", "Get repository language breakdown", async (string owner, string repo) =>
        {
            if (_client == null)
                return "Error: Not authenticated. Use github_set_token first.";
            
            var languages = await _client.GetRepositoryLanguagesAsync(owner, repo);
            if (languages == null)
                return "Error: Failed to get languages";
            
            var total = languages.Values.Sum();
            var result = languages.Select(l => new
            {
                language = l.Key,
                bytes = l.Value,
                percentage = total > 0 ? Math.Round((double)l.Value / total * 100, 2) : 0
            }).OrderByDescending(l => l.bytes);
            
            return JsonSerializer.Serialize(result);
        });
        
        // Tool 6: Clone repository
        context.Mcp.AddTool("github_clone", "Clone a GitHub repository", (string url, string targetPath) =>
        {
            if (string.IsNullOrEmpty(url) || string.IsNullOrEmpty(targetPath))
                return "Error: URL and target path are required";
            
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "git",
                    Arguments = $"clone \"{url}\" \"{targetPath}\"",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false
                };
                
                using var process = Process.Start(psi);
                if (process == null) return "Error: Failed to start git";
                
                process.WaitForExit();
                
                if (process.ExitCode != 0)
                {
                    var error = process.StandardError.ReadToEnd();
                    return $"Error: {error}";
                }
                
                return $"Successfully cloned to {targetPath}";
            }
            catch (Exception ex)
            {
                return $"Error: {ex.Message}";
            }
        });
        
        // Tool 7: Get recent commits
        context.Mcp.AddTool("github_commits", "Get recent commits", async (string owner, string repo, int? count) =>
        {
            if (_client == null)
                return "Error: Not authenticated. Use github_set_token first.";
            
            var commits = await _client.GetRecentCommitsAsync(owner, repo, count ?? 10);
            
            var result = commits.Select(c => new
            {
                sha = c.Sha.Substring(0, 7),
                message = c.Commit?.Message,
                author = c.Commit?.Author?.Name,
                date = c.Commit?.Author?.Date
            }).ToList();
            
            return JsonSerializer.Serialize(result);
        });
        
        // Tool 8: Search repositories
        context.Mcp.AddTool("github_search", "Search GitHub repositories", async (string query, string? language, int? perPage) =>
        {
            if (_client == null)
                return "Error: Not authenticated. Use github_set_token first.";
            
            var results = await _client.SearchRepositoriesAsync(query, language, perPage ?? 30);
            
            return JsonSerializer.Serialize(results.Items.Select(r => new
            {
                name = r.Name,
                full_name = r.FullName,
                description = r.Description,
                url = r.HtmlUrl,
                language = r.Language,
                stars = r.Stars
            }));
        });
    }
    
    public Task ShutdownAsync()
    {
        _context?.Logger.LogInformation("GitHub Integration plugin shutting down");
        _client?.Dispose();
        return Task.CompletedTask;
    }
    
    public ValueTask DisposeAsync()
    {
        _client?.Dispose();
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// GitHub API Client
/// </summary>
public class GitHubClient : IDisposable
{
    private readonly HttpClient _httpClient;
    private readonly string _token;
    
    public GitHubClient(string token)
    {
        _token = token;
        _httpClient = new HttpClient();
        _httpClient.BaseAddress = new Uri("https://api.github.com/");
        _httpClient.DefaultRequestHeaders.Add("User-Agent", "EZCode/2.0");
        _httpClient.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
        _httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        _httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
    }
    
    public async Task<GitHubUser?> GetCurrentUserAsync()
    {
        try
        {
            return await _httpClient.GetFromJsonAsync<GitHubUser>("user");
        }
        catch
        {
            return null;
        }
    }
    
    public async Task<List<GitHubRepository>> GetUserRepositoriesAsync(int perPage = 100)
    {
        try
        {
            var repos = new List<GitHubRepository>();
            var page = 1;
            
            while (true)
            {
                var pageRepos = await _httpClient.GetFromJsonAsync<List<GitHubRepository>>($"user/repos?per_page={perPage}&page={page}&sort=updated");
                if (pageRepos == null || pageRepos.Count == 0) break;
                
                repos.AddRange(pageRepos);
                if (pageRepos.Count < perPage) break;
                page++;
            }
            
            return repos;
        }
        catch
        {
            return new List<GitHubRepository>();
        }
    }
    
    public async Task<GitHubRepository?> GetRepositoryAsync(string owner, string repo)
    {
        try
        {
            return await _httpClient.GetFromJsonAsync<GitHubRepository>($"repos/{owner}/{repo}");
        }
        catch
        {
            return null;
        }
    }
    
    public async Task<Dictionary<string, long>?> GetRepositoryLanguagesAsync(string owner, string repo)
    {
        try
        {
            return await _httpClient.GetFromJsonAsync<Dictionary<string, long>>($"repos/{owner}/{repo}/languages");
        }
        catch
        {
            return null;
        }
    }
    
    public async Task<List<GitHubCommit>> GetRecentCommitsAsync(string owner, string repo, int count = 10)
    {
        try
        {
            return await _httpClient.GetFromJsonAsync<List<GitHubCommit>>($"repos/{owner}/{repo}/commits?per_page={count}") ?? new List<GitHubCommit>();
        }
        catch
        {
            return new List<GitHubCommit>();
        }
    }
    
    public async Task<GitHubSearchResult<GitHubRepository>> SearchRepositoriesAsync(string query, string? language, int perPage = 30)
    {
        try
        {
            var q = language != null ? $"{query}+language:{language}" : query;
            return await _httpClient.GetFromJsonAsync<GitHubSearchResult<GitHubRepository>>($"search/repositories?q={Uri.EscapeDataString(q)}&per_page={perPage}") ?? new GitHubSearchResult<GitHubRepository>();
        }
        catch
        {
            return new GitHubSearchResult<GitHubRepository>();
        }
    }
    
    public void Dispose()
    {
        _httpClient.Dispose();
    }
}

// GitHub API Models
public class GitHubUser
{
    [JsonPropertyName("login")]
    public string Login { get; set; } = string.Empty;
    
    [JsonPropertyName("id")]
    public long Id { get; set; }
    
    [JsonPropertyName("avatar_url")]
    public string AvatarUrl { get; set; } = string.Empty;
    
    [JsonPropertyName("name")]
    public string? Name { get; set; }
    
    [JsonPropertyName("email")]
    public string? Email { get; set; }
    
    [JsonPropertyName("bio")]
    public string? Bio { get; set; }
    
    [JsonPropertyName("public_repos")]
    public int PublicRepos { get; set; }
    
    [JsonPropertyName("followers")]
    public int Followers { get; set; }
    
    [JsonPropertyName("following")]
    public int Following { get; set; }
}

public class GitHubRepository
{
    [JsonPropertyName("id")]
    public long Id { get; set; }
    
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;
    
    [JsonPropertyName("full_name")]
    public string FullName { get; set; } = string.Empty;
    
    [JsonPropertyName("description")]
    public string? Description { get; set; }
    
    [JsonPropertyName("private")]
    public bool IsPrivate { get; set; }
    
    [JsonPropertyName("html_url")]
    public string HtmlUrl { get; set; } = string.Empty;
    
    [JsonPropertyName("clone_url")]
    public string CloneUrl { get; set; } = string.Empty;
    
    [JsonPropertyName("stargazers_count")]
    public int Stars { get; set; }
    
    [JsonPropertyName("forks_count")]
    public int Forks { get; set; }
    
    [JsonPropertyName("open_issues_count")]
    public int OpenIssues { get; set; }
    
    [JsonPropertyName("language")]
    public string? Language { get; set; }
    
    [JsonPropertyName("default_branch")]
    public string DefaultBranch { get; set; } = "main";
    
    [JsonPropertyName("created_at")]
    public DateTime CreatedAt { get; set; }
    
    [JsonPropertyName("updated_at")]
    public DateTime UpdatedAt { get; set; }
}

public class GitHubCommit
{
    [JsonPropertyName("sha")]
    public string Sha { get; set; } = string.Empty;
    
    [JsonPropertyName("commit")]
    public CommitDetail? Commit { get; set; }
}

public class CommitDetail
{
    [JsonPropertyName("message")]
    public string Message { get; set; } = string.Empty;
    
    [JsonPropertyName("author")]
    public CommitAuthor? Author { get; set; }
}

public class CommitAuthor
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;
    
    [JsonPropertyName("date")]
    public DateTime Date { get; set; }
}

public class GitHubSearchResult<T>
{
    [JsonPropertyName("total_count")]
    public int TotalCount { get; set; }
    
    [JsonPropertyName("items")]
    public List<T> Items { get; set; } = new();
}

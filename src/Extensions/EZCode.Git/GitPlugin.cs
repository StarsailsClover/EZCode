using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using EZCode.Plugins.Abstractions;
using Microsoft.Extensions.Logging;

namespace EZCode.Git;

/// <summary>
/// Git Core Plugin - REAL implementation using git CLI
/// </summary>
public class GitPlugin : IExtensionPackage
{
    private IExtensionContext? _context;
    
    public string Id => "ezcode.core.git";
    public string Name => "Git Core";
    public string Version => "2.0.0";
    public string? Description => "Git repository management with real git operations";
    public string? Author => "EZCode Team";
    public ExtensionManifest Manifest { get; set; } = null!;
    
    public async Task<InitializationResult> InitializeAsync(IExtensionContext context)
    {
        _context = context;
        context.Logger.LogInformation("Git Core plugin loaded (REAL implementation)");
        
        RegisterMcpTools(context);
        
        return InitializationResult.Ok(new Dictionary<string, object>
        {
            ["implementation"] = "real",
            ["uses_git_cli"] = true
        });
    }
    
    private void RegisterMcpTools(IExtensionContext context)
    {
        // Tool 1: Check if directory is git repo - REAL
        context.Mcp.AddTool("git_is_repo", "Check if path is a git repository (real)", (string path) =>
        {
            var gitDir = Path.Combine(path, ".git");
            var isRepo = Directory.Exists(gitDir) || File.Exists(gitDir);
            return JsonSerializer.Serialize(new { path, isRepo });
        });
        
        // Tool 2: Get repository status - REAL
        context.Mcp.AddTool("git_status", "Get git repository status (real implementation)", (string path) =>
        {
            if (!IsGitRepo(path))
                return JsonSerializer.Serialize(new { error = "Not a git repository" });
            
            var result = ExecuteGitCommand(path, "status --porcelain -b");
            if (result.ExitCode != 0)
                return JsonSerializer.Serialize(new { error = result.Error });
            
            var status = ParseGitStatus(result.Output);
            status.Path = path;
            return JsonSerializer.Serialize(status);
        });
        
        // Tool 3: Get commit log - REAL
        context.Mcp.AddTool("git_log", "Get commit history (real implementation)", (string path, int count) =>
        {
            if (!IsGitRepo(path))
                return JsonSerializer.Serialize(new { error = "Not a git repository" });
            
            var format = "%H%x1f%s%x1f%an%x1f%ad%x1e";
            var result = ExecuteGitCommand(path, $"log -{count} --pretty=format:\"{format}\" --date=short");
            
            if (result.ExitCode != 0)
                return JsonSerializer.Serialize(new { error = result.Error });
            
            var commits = ParseGitLog(result.Output);
            return JsonSerializer.Serialize(new { path, count, commits });
        });
        
        // Tool 4: List branches - REAL
        context.Mcp.AddTool("git_branches", "List all branches (real implementation)", (string path) =>
        {
            if (!IsGitRepo(path))
                return JsonSerializer.Serialize(new { error = "Not a git repository" });
            
            var result = ExecuteGitCommand(path, "branch -a --format=%(refname:short)|%(HEAD)");
            
            if (result.ExitCode != 0)
                return JsonSerializer.Serialize(new { error = result.Error });
            
            var branches = result.Output.Split('\n')
                .Where(l => !string.IsNullOrWhiteSpace(l))
                .Select(l =>
                {
                    var parts = l.Split('|');
                    return new
                    {
                        name = parts[0],
                        isCurrent = parts.Length > 1 && parts[1] == "*"
                    };
                })
                .ToList();
            
            return JsonSerializer.Serialize(new { path, branches });
        });
        
        // Tool 5: Get remote URL - REAL
        context.Mcp.AddTool("git_remote", "Get remote repository URL (real implementation)", (string path) =>
        {
            if (!IsGitRepo(path))
                return JsonSerializer.Serialize(new { error = "Not a git repository" });
            
            var result = ExecuteGitCommand(path, "remote get-url origin");
            
            if (result.ExitCode != 0)
                return JsonSerializer.Serialize(new { url = (string?)null, error = result.Error });
            
            var url = result.Output.Trim();
            var repoName = ExtractRepoName(url);
            
            return JsonSerializer.Serialize(new { url, repoName });
        });
        
        // Tool 6: Get diff - REAL
        context.Mcp.AddTool("git_diff", "Get unstaged changes (real implementation)", (string path, bool? staged) =>
        {
            if (!IsGitRepo(path))
                return JsonSerializer.Serialize(new { error = "Not a git repository" });
            
            var cmd = staged == true ? "diff --staged" : "diff";
            var result = ExecuteGitCommand(path, cmd);
            
            return JsonSerializer.Serialize(new 
            { 
                path, 
                staged = staged == true,
                diff = result.ExitCode == 0 ? result.Output : result.Error 
            });
        });

        // Tool 7: Get current branch
        context.Mcp.AddTool("git_current_branch", "Get current checked out branch", (string path) =>
        {
            if (!IsGitRepo(path))
                return JsonSerializer.Serialize(new { error = "Not a git repository" });

            var result = ExecuteGitCommand(path, "branch --show-current");
            if (result.ExitCode != 0)
                return JsonSerializer.Serialize(new { error = result.Error });

            return JsonSerializer.Serialize(new
            {
                path,
                branch = result.Output.Trim()
            });
        });

        // Tool 8: Show commit details
        context.Mcp.AddTool("git_show_commit", "Show details for a specific commit", (string path, string sha) =>
        {
            if (!IsGitRepo(path))
                return JsonSerializer.Serialize(new { error = "Not a git repository" });

            if (string.IsNullOrWhiteSpace(sha))
                return JsonSerializer.Serialize(new { error = "Commit sha is required" });

            var format = "%H%x1f%an%x1f%ae%x1f%ad%x1f%s%x1e";
            var summaryResult = ExecuteGitCommand(path, $"show --quiet --date=iso --pretty=format:\"{format}\" {sha}");
            if (summaryResult.ExitCode != 0)
                return JsonSerializer.Serialize(new { error = summaryResult.Error });

            var diffResult = ExecuteGitCommand(path, $"show --stat --oneline --no-color {sha}");
            var fields = summaryResult.Output.Split('\u001f', '\u001e', StringSplitOptions.RemoveEmptyEntries);

            return JsonSerializer.Serialize(new
            {
                path,
                sha = fields.ElementAtOrDefault(0),
                author = fields.ElementAtOrDefault(1),
                email = fields.ElementAtOrDefault(2),
                date = fields.ElementAtOrDefault(3),
                subject = fields.ElementAtOrDefault(4),
                summary = diffResult.ExitCode == 0 ? diffResult.Output : diffResult.Error
            });
        });
    }
    
    private bool IsGitRepo(string path)
    {
        var gitDir = Path.Combine(path, ".git");
        return Directory.Exists(gitDir) || File.Exists(gitDir);
    }
    
    private static GitCommandResult ExecuteGitCommand(string workingDir, string args)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "git",
                Arguments = args,
                WorkingDirectory = workingDir,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            
            using var process = Process.Start(psi);
            if (process == null)
                return new GitCommandResult { ExitCode = -1, Error = "Failed to start git" };
            
            var output = process.StandardOutput.ReadToEnd();
            var error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            
            return new GitCommandResult
            {
                ExitCode = process.ExitCode,
                Output = output,
                Error = error
            };
        }
        catch (Exception ex)
        {
            return new GitCommandResult { ExitCode = -1, Error = ex.Message };
        }
    }
    
    private GitStatus ParseGitStatus(string output)
    {
        var status = new GitStatus();
        var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        
        foreach (var line in lines)
        {
            if (line.StartsWith("##"))
            {
                var branchInfo = line[3..].Trim();
                var parts = branchInfo.Split(new[] { "..." }, StringSplitOptions.None);
                status.Branch = parts[0];
                
                if (parts.Length > 1)
                {
                    var tracking = parts[1];
                    var aheadMatch = System.Text.RegularExpressions.Regex.Match(tracking, @"ahead\s+(\d+)");
                    if (aheadMatch.Success) status.Ahead = int.Parse(aheadMatch.Groups[1].Value);
                    
                    var behindMatch = System.Text.RegularExpressions.Regex.Match(tracking, @"behind\s+(\d+)");
                    if (behindMatch.Success) status.Behind = int.Parse(behindMatch.Groups[1].Value);
                }
            }
            else if (line.Length >= 2)
            {
                var index = line[0];
                var workTree = line[1];
                
                if (index == 'M') status.StagedModified++;
                if (index == 'A') status.StagedAdded++;
                if (index == 'D') status.StagedDeleted++;
                if (workTree == 'M') status.Modified++;
                if (workTree == 'D') status.Deleted++;
                if (workTree == '?') status.Untracked++;
            }
        }
        
        return status;
    }
    
    private List<GitCommit> ParseGitLog(string output)
    {
        var commits = new List<GitCommit>();
        var records = output.Split('\u001e', StringSplitOptions.RemoveEmptyEntries);

        foreach (var record in records)
        {
            var fields = record.Split('\u001f');
            if (fields.Length < 4)
            {
                continue;
            }

            commits.Add(new GitCommit
            {
                Sha = fields[0].Substring(0, Math.Min(7, fields[0].Length)),
                Message = fields[1],
                Author = fields[2],
                Date = fields[3]
            });
        }
        
        return commits;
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
                    return parts[^1].Replace(".git", "");
            }
        }
        catch { }
        
        return null;
    }
    
    public Task ShutdownAsync()
    {
        _context?.Logger.LogInformation("Git Core plugin shutting down");
        return Task.CompletedTask;
    }
    
    public ValueTask DisposeAsync()
    {
        return ValueTask.CompletedTask;
    }
}

public class GitStatus
{
    public string Path { get; set; } = "";
    public string? Branch { get; set; }
    public int Ahead { get; set; }
    public int Behind { get; set; }
    public int Modified { get; set; }
    public int StagedModified { get; set; }
    public int StagedAdded { get; set; }
    public int StagedDeleted { get; set; }
    public int Deleted { get; set; }
    public int Untracked { get; set; }
}

public class GitCommit
{
    public string Sha { get; set; } = "";
    public string Message { get; set; } = "";
    public string Author { get; set; } = "";
    public string Date { get; set; } = "";
}

public class GitCommandResult
{
    public int ExitCode { get; set; }
    public string Output { get; set; } = "";
    public string Error { get; set; } = "";
}

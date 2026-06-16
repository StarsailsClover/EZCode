using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using EZCode.Plugins.Abstractions;
using Microsoft.Extensions.Logging;

namespace EZCode.Terminal;

/// <summary>
/// 终端扩展包
/// 提供集成终端、命令执行、输出捕获等功能
/// </summary>
public class TerminalPlugin : IExtensionPackage
{
    private IExtensionContext? _context;
    private readonly Dictionary<string, TerminalSession> _sessions = new();
    private int _sessionCounter = 0;
    
    public string Id => "ezcode.ide.terminal";
    public string Name => "Integrated Terminal";
    public string Version => "2.0.0";
    public string? Description => "Integrated terminal with command execution";
    public string? Author => "EZCode Team";
    public ExtensionManifest Manifest { get; set; } = null!;
    
    public async Task<InitializationResult> InitializeAsync(IExtensionContext context)
    {
        _context = context;
        context.Logger.LogInformation("Terminal plugin loaded");
        
        RegisterMcpTools(context);
        
        return InitializationResult.Ok();
    }
    
    private void RegisterMcpTools(IExtensionContext context)
    {
        // Tool 1: Create terminal session
        context.Mcp.AddTool("terminal_create", "Create new terminal session", (string? workingDirectory) =>
        {
            var resolvedDirectory = string.IsNullOrWhiteSpace(workingDirectory)
                ? Environment.CurrentDirectory
                : workingDirectory;

            if (!Directory.Exists(resolvedDirectory))
            {
                return JsonSerializer.Serialize(new { error = $"Directory not found: {resolvedDirectory}" });
            }

            var sessionId = $"terminal_{++_sessionCounter}";
            var session = new TerminalSession
            {
                Id = sessionId,
                WorkingDirectory = resolvedDirectory,
                CreatedAt = DateTime.UtcNow
            };
            
            _sessions[sessionId] = session;
            
            return JsonSerializer.Serialize(new
            {
                session_id = sessionId,
                working_directory = session.WorkingDirectory,
                shell = GetDefaultShell()
            });
        });
        
        // Tool 2: Execute command
        context.Mcp.AddTool("terminal_execute", "Execute command in terminal", (string sessionId, string command, int? timeout) =>
        {
            if (!_sessions.TryGetValue(sessionId, out var session))
                return "Error: Session not found";
            
            var result = ExecuteCommand(session, command, timeout ?? 30000);
            return JsonSerializer.Serialize(result);
        });
        
        // Tool 3: Execute command (simple, no session)
        context.Mcp.AddTool("terminal_run", "Execute command without session", (string command, string? workingDirectory, int? timeout) =>
        {
            var result = ExecuteCommandSimple(command, workingDirectory, timeout ?? 30000);
            return JsonSerializer.Serialize(result);
        });
        
        // Tool 4: Get terminal output
        context.Mcp.AddTool("terminal_get_output", "Get terminal output", (string sessionId, int? lines) =>
        {
            if (!_sessions.TryGetValue(sessionId, out var session))
                return "Error: Session not found";
            
            var output = session.GetOutput(lines ?? 100);
            return output;
        });
        
        // Tool 5: Clear terminal
        context.Mcp.AddTool("terminal_clear", "Clear terminal output", (string sessionId) =>
        {
            if (!_sessions.TryGetValue(sessionId, out var session))
                return "Error: Session not found";
            
            session.ClearOutput();
            return "Terminal cleared";
        });
        
        // Tool 6: Change directory
        context.Mcp.AddTool("terminal_cd", "Change working directory", (string sessionId, string path) =>
        {
            if (!_sessions.TryGetValue(sessionId, out var session))
                return "Error: Session not found";
            
            if (!Directory.Exists(path))
                return $"Error: Directory not found: {path}";
            
            session.WorkingDirectory = path;
            return $"Changed directory to: {path}";
        });
        
        // Tool 7: List sessions
        context.Mcp.AddTool("terminal_list", "List all terminal sessions", () =>
        {
            var sessions = _sessions.Values.Select(s => new
            {
                id = s.Id,
                working_directory = s.WorkingDirectory,
                created_at = s.CreatedAt,
                command_count = s.CommandCount,
                is_running = s.IsRunning
            }).ToList();
            
            return JsonSerializer.Serialize(sessions);
        });
        
        // Tool 8: Close session
        context.Mcp.AddTool("terminal_close", "Close terminal session", (string sessionId) =>
        {
            if (_sessions.Remove(sessionId))
            {
                return "Session closed";
            }
            return "Session not found";
        });
        
        // Tool 9: Get current directory
        context.Mcp.AddTool("terminal_pwd", "Get current directory", (string sessionId) =>
        {
            if (!_sessions.TryGetValue(sessionId, out var session))
                return "Error: Session not found";
            
            return session.WorkingDirectory;
        });
        
        // Tool 10: Execute git command
        context.Mcp.AddTool("terminal_git", "Execute git command", (string sessionId, string args) =>
        {
            if (!_sessions.TryGetValue(sessionId, out var session))
                return "Error: Session not found";
            
            var result = ExecuteCommand(session, $"git {args}", 60000);
            return JsonSerializer.Serialize(result);
        });
        
        // Tool 11: Execute dotnet command
        context.Mcp.AddTool("terminal_dotnet", "Execute dotnet command", (string sessionId, string args) =>
        {
            if (!_sessions.TryGetValue(sessionId, out var session))
                return "Error: Session not found";
            
            var result = ExecuteCommand(session, $"dotnet {args}", 120000);
            return JsonSerializer.Serialize(result);
        });
        
        // Tool 12: Execute npm command
        context.Mcp.AddTool("terminal_npm", "Execute npm command", (string sessionId, string args) =>
        {
            if (!_sessions.TryGetValue(sessionId, out var session))
                return "Error: Session not found";
            
            var result = ExecuteCommand(session, $"npm {args}", 120000);
            return JsonSerializer.Serialize(result);
        });
    }
    
    private TerminalResult ExecuteCommand(TerminalSession session, string command, int timeoutMs)
    {
        var result = new TerminalResult
        {
            Command = command,
            Timestamp = DateTime.UtcNow
        };
        
        try
        {
            if (!Directory.Exists(session.WorkingDirectory))
            {
                result.Success = false;
                result.Error = $"Working directory not found: {session.WorkingDirectory}";
                return result;
            }

            session.IsRunning = true;
            var shell = GetDefaultShell();
            var args = GetShellArgs(command);
            
            var psi = new ProcessStartInfo
            {
                FileName = shell,
                Arguments = args,
                WorkingDirectory = session.WorkingDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            
            using var process = Process.Start(psi);
            if (process == null)
            {
                result.Success = false;
                result.Error = "Failed to start process";
                return result;
            }
            
            // Read output
            var outputTask = process.StandardOutput.ReadToEndAsync();
            var errorTask = process.StandardError.ReadToEndAsync();
            
            var completed = process.WaitForExit(timeoutMs);
            if (!completed)
            {
                process.Kill();
                result.Success = false;
                result.Error = "Command timed out";
            }
            else
            {
                result.Success = process.ExitCode == 0;
                result.ExitCode = process.ExitCode;
                result.Output = outputTask.Result;
                result.Error = errorTask.Result;
            }
            
            // Store in session
            session.AddOutput($"> {command}");
            if (!string.IsNullOrEmpty(result.Output))
                session.AddOutput(result.Output);
            if (!string.IsNullOrEmpty(result.Error))
                session.AddOutput($"ERROR: {result.Error}");
            
            session.CommandCount++;
        }
        catch (Exception ex)
        {
            result.Success = false;
            result.Error = ex.Message;
        }
        finally
        {
            session.IsRunning = false;
        }
        
        return result;
    }
    
    private TerminalResult ExecuteCommandSimple(string command, string? workingDirectory, int timeoutMs)
    {
        var result = new TerminalResult
        {
            Command = command,
            Timestamp = DateTime.UtcNow
        };
        
        try
        {
            var resolvedWorkingDirectory = workingDirectory ?? Environment.CurrentDirectory;
            if (!Directory.Exists(resolvedWorkingDirectory))
            {
                result.Success = false;
                result.Error = $"Working directory not found: {resolvedWorkingDirectory}";
                return result;
            }

            var shell = GetDefaultShell();
            var args = GetShellArgs(command);
            
            var psi = new ProcessStartInfo
            {
                FileName = shell,
                Arguments = args,
                WorkingDirectory = resolvedWorkingDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            
            using var process = Process.Start(psi);
            if (process == null)
            {
                result.Success = false;
                result.Error = "Failed to start process";
                return result;
            }
            
            var outputTask = process.StandardOutput.ReadToEndAsync();
            var errorTask = process.StandardError.ReadToEndAsync();
            
            var completed = process.WaitForExit(timeoutMs);
            if (!completed)
            {
                process.Kill();
                result.Success = false;
                result.Error = "Command timed out";
            }
            else
            {
                result.Success = process.ExitCode == 0;
                result.ExitCode = process.ExitCode;
                result.Output = outputTask.Result;
                result.Error = errorTask.Result;
            }
        }
        catch (Exception ex)
        {
            result.Success = false;
            result.Error = ex.Message;
        }
        
        return result;
    }
    
    private static string GetDefaultShell()
    {
        if (OperatingSystem.IsWindows())
        {
            return "powershell.exe";
        }
        return "/bin/bash";
    }
    
    private static string GetShellArgs(string command)
    {
        if (OperatingSystem.IsWindows())
        {
            return $"-Command \"{command.Replace("\"", "`\"")}\"";
        }
        return $"-c \"{command.Replace("\"", "\\\"")}\"";
    }
    
    public Task ShutdownAsync()
    {
        _context?.Logger.LogInformation("Terminal plugin shutting down");
        
        // Close all sessions
        foreach (var session in _sessions.Values)
        {
            session.Dispose();
        }
        _sessions.Clear();
        
        return Task.CompletedTask;
    }
    
    public async ValueTask DisposeAsync()
    {
        await ShutdownAsync();
    }
}

public class TerminalSession : IDisposable
{
    public string Id { get; set; } = string.Empty;
    public string WorkingDirectory { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public int CommandCount { get; set; }
    public bool IsRunning { get; set; }
    
    private readonly StringBuilder _output = new();
    private readonly List<string> _outputLines = new();
    
    public void AddOutput(string line)
    {
        _output.AppendLine(line);
        _outputLines.Add(line);
        
        // Limit output size
        if (_outputLines.Count > 10000)
        {
            _outputLines.RemoveAt(0);
        }
    }
    
    public string GetOutput(int lines)
    {
        var start = Math.Max(0, _outputLines.Count - lines);
        return string.Join("\n", _outputLines.Skip(start).Take(lines));
    }
    
    public void ClearOutput()
    {
        _output.Clear();
        _outputLines.Clear();
    }
    
    public void Dispose()
    {
        ClearOutput();
    }
}

public class TerminalResult
{
    public bool Success { get; set; }
    public string Command { get; set; } = string.Empty;
    public string Output { get; set; } = string.Empty;
    public string Error { get; set; } = string.Empty;
    public int ExitCode { get; set; }
    public DateTime Timestamp { get; set; }
}

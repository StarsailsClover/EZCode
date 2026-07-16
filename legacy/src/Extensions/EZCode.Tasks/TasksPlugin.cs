using System.Diagnostics;
using System.Text.Json;
using EZCode.Plugins.Abstractions;
using Microsoft.Extensions.Logging;

namespace EZCode.Tasks;

public class TasksPlugin : IExtensionPackage
{
    public string Id => "ezcode.core.tasks";
    public string Name => "Task Runner";
    public string Version => "2.0.0";
    public string? Description => "Detect and run common project tasks";
    public string? Author => "EZCode Team";
    public ExtensionManifest Manifest { get; set; } = null!;

    public Task<InitializationResult> InitializeAsync(IExtensionContext context)
    {
        context.Logger.LogInformation("Task Runner plugin loaded");
        RegisterTools(context);
        return Task.FromResult(InitializationResult.Ok());
    }

    private static void RegisterTools(IExtensionContext context)
    {
        context.Mcp.AddTool("tasks_detect", "Detect available project tasks", (string path) =>
        {
            if (!Directory.Exists(path)) return Error("Directory not found", path);
            return Json(new
            {
                path,
                npm = File.Exists(Path.Combine(path, "package.json")),
                dotnet = Directory.EnumerateFiles(path, "*.sln", SearchOption.TopDirectoryOnly).Any() || Directory.EnumerateFiles(path, "*.csproj", SearchOption.AllDirectories).Any(),
                cargo = File.Exists(Path.Combine(path, "Cargo.toml")),
                go = File.Exists(Path.Combine(path, "go.mod")),
                python = File.Exists(Path.Combine(path, "pyproject.toml")) || File.Exists(Path.Combine(path, "requirements.txt"))
            });
        });

        context.Mcp.AddTool("tasks_npm_scripts", "List npm scripts", (string path) =>
        {
            var packageJson = Path.Combine(path, "package.json");
            if (!File.Exists(packageJson)) return Error("package.json not found", path);
            using var doc = JsonDocument.Parse(File.ReadAllText(packageJson));
            if (!doc.RootElement.TryGetProperty("scripts", out var scripts)) return Json(new { path, scripts = Array.Empty<string>() });
            return Json(new { path, scripts = scripts.EnumerateObject().Select(p => new { name = p.Name, command = p.Value.GetString() }) });
        });

        context.Mcp.AddTool("tasks_dotnet_projects", "List .NET projects", (string path) =>
        {
            if (!Directory.Exists(path)) return Error("Directory not found", path);
            var projects = Directory.EnumerateFiles(path, "*.csproj", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(path, p));
            var solutions = Directory.EnumerateFiles(path, "*.sln", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(path, p));
            return Json(new { path, solutions, projects });
        });

        context.Mcp.AddTool("tasks_run", "Run a command in project directory", (string path, string command, int? timeoutSeconds) => Run(path, command, timeoutSeconds ?? 30));
        context.Mcp.AddTool("tasks_test", "Run test task", (string path) => RunAuto(path, "test"));
        context.Mcp.AddTool("tasks_build", "Run build task", (string path) => RunAuto(path, "build"));
        context.Mcp.AddTool("tasks_clean", "Run clean task", (string path) => RunAuto(path, "clean"));

        context.Mcp.AddTool("tasks_env", "Get task environment summary", (string path) => Json(new
        {
            path,
            os = Environment.OSVersion.ToString(),
            machine = Environment.MachineName,
            user = Environment.UserName,
            processorCount = Environment.ProcessorCount,
            currentDirectory = Environment.CurrentDirectory
        }));

        context.Mcp.AddTool("tasks_processes", "List current user processes", (int? limit) => Json(new
        {
            processes = Process.GetProcesses()
                .OrderBy(p => p.ProcessName)
                .Take(limit ?? 50)
                .Select(p => new { p.Id, p.ProcessName })
        }));
    }

    private static string RunAuto(string path, string task)
    {
        if (File.Exists(Path.Combine(path, "package.json"))) return Run(path, $"npm run {task}", 60);
        if (Directory.EnumerateFiles(path, "*.sln", SearchOption.TopDirectoryOnly).Any() || Directory.EnumerateFiles(path, "*.csproj", SearchOption.AllDirectories).Any())
            return Run(path, $"dotnet {task}", 60);
        if (File.Exists(Path.Combine(path, "Cargo.toml"))) return Run(path, $"cargo {task}", 60);
        if (File.Exists(Path.Combine(path, "go.mod")) && task == "test") return Run(path, "go test ./...", 60);
        return Error($"No known {task} task found", path);
    }

    private static string Run(string path, string command, int timeoutSeconds)
    {
        if (!Directory.Exists(path)) return Error("Directory not found", path);
        var shell = OperatingSystem.IsWindows() ? "powershell" : "/bin/sh";
        var args = OperatingSystem.IsWindows() ? $"-NoProfile -Command \"{command}\"" : $"-c \"{command}\"";
        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = shell,
            Arguments = args,
            WorkingDirectory = path,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        });
        if (process == null) return Error("Failed to start process", path);
        if (!process.WaitForExit(timeoutSeconds * 1000))
        {
            try { process.Kill(true); } catch { }
            return Json(new { path, command, timeout = true });
        }
        return Json(new
        {
            path,
            command,
            exitCode = process.ExitCode,
            stdout = process.StandardOutput.ReadToEnd(),
            stderr = process.StandardError.ReadToEnd()
        });
    }

    public Task ShutdownAsync() => Task.CompletedTask;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static string Json(object value) => JsonSerializer.Serialize(value);
    private static string Error(string message, string path) => Json(new { error = message, path });
}

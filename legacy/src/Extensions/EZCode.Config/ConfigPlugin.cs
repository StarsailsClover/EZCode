using System.Text.Json;
using System.Text.RegularExpressions;
using EZCode.Plugins.Abstractions;
using Microsoft.Extensions.Logging;

namespace EZCode.Config;

public class ConfigPlugin : IExtensionPackage
{
    public string Id => "ezcode.core.config";
    public string Name => "Configuration Inspector";
    public string Version => "2.0.0";
    public string? Description => "Configuration discovery, key inspection and secret detection tools";
    public string? Author => "EZCode Team";
    public ExtensionManifest Manifest { get; set; } = null!;

    public Task<InitializationResult> InitializeAsync(IExtensionContext context)
    {
        context.Logger.LogInformation("Configuration Inspector plugin loaded");
        RegisterTools(context);
        return Task.FromResult(InitializationResult.Ok());
    }

    private static void RegisterTools(IExtensionContext context)
    {
        context.Mcp.AddTool("config_find", "Find configuration files", (string path, int? limit) =>
        {
            if (!Directory.Exists(path)) return Error("Directory not found", path);
            var files = ConfigFiles(path).Take(limit ?? 200).Select(f => new { file = Rel(path, f), type = CategorizeConfig(f), bytes = new FileInfo(f).Length });
            return Json(new { path, files });
        });

        context.Mcp.AddTool("config_json_keys", "Recursively list keys in a JSON file", (string path) =>
        {
            if (!File.Exists(path)) return Error("File not found", path);
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                var keys = new List<string>();
                WalkJson(doc.RootElement, "", keys);
                return Json(new { path, keys });
            }
            catch (Exception ex) { return Error(ex.Message, path); }
        });

        context.Mcp.AddTool("config_env_keys", "List keys from .env files without values", (string path) =>
        {
            if (!Directory.Exists(path)) return Error("Directory not found", path);
            var results = new List<object>();
            foreach (var file in SafeFiles(path, ".env", SearchOption.AllDirectories))
            {
                string[] lines;
                try { lines = File.ReadAllLines(file); } catch { continue; }
                var keys = new List<string>();
                foreach (var line in lines)
                {
                    var trimmed = line.Trim();
                    if (trimmed.Length == 0 || trimmed.StartsWith("#")) continue;
                    var eq = trimmed.IndexOf('=');
                    if (eq > 0) keys.Add(trimmed[..eq].Trim());
                }
                results.Add(new { file = Rel(path, file), keys });
            }
            return Json(new { path, files = results });
        });

        context.Mcp.AddTool("config_detect_secrets", "Detect potential secrets in config files", (string path, int? limit) =>
        {
            if (!Directory.Exists(path)) return Error("Directory not found", path);
            var results = new List<object>();
            var patterns = new Dictionary<string, Regex>
            {
                ["api_key"] = new Regex("api[_-]?key|api[_-]?secret|secret[_-]?key|auth[_-]?token", RegexOptions.IgnoreCase | RegexOptions.Compiled),
                ["password"] = new Regex("password|passwd|pwd", RegexOptions.IgnoreCase | RegexOptions.Compiled),
                ["token"] = new Regex("access[_-]?token|refresh[_-]?token|jwt[_-]?token|bearer", RegexOptions.IgnoreCase | RegexOptions.Compiled),
                ["connection_string"] = new Regex("connection[_-]?string|conn[_-]?str", RegexOptions.IgnoreCase | RegexOptions.Compiled),
                ["private_key"] = new Regex("-----BEGIN\\s+(RSA|EC|OPENSSH|PGP|DSA)\\s+PRIVATE\\s+KEY", RegexOptions.Compiled),
                ["generic_secret"] = new Regex("secret|credential|private[_-]?key", RegexOptions.IgnoreCase | RegexOptions.Compiled)
            };
            foreach (var file in ConfigFiles(path))
            {
                string[] lines;
                try { lines = File.ReadAllLines(file); } catch { continue; }
                for (var i = 0; i < lines.Length; i++)
                {
                    foreach (var (category, regex) in patterns)
                    {
                        if (regex.IsMatch(lines[i]))
                        {
                            var snippet = lines[i].Trim();
                            if (snippet.Length > 120) snippet = snippet[..117] + "...";
                            results.Add(new { file = Rel(path, file), line = i + 1, category, snippet });
                            break;
                        }
                    }
                    if (results.Count >= (limit ?? 200)) return Json(new { path, findings = results });
                }
            }
            return Json(new { path, findings = results });
        });

        context.Mcp.AddTool("config_summary", "Return configuration file summary", (string path) =>
        {
            if (!Directory.Exists(path)) return Error("Directory not found", path);
            var files = ConfigFiles(path).ToList();
            var byType = files.GroupBy(CategorizeConfig).ToDictionary(g => g.Key, g => g.Count());
            return Json(new { path, totalConfigFiles = files.Count, byType });
        });
    }

    private static void WalkJson(JsonElement element, string prefix, List<string> keys)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var prop in element.EnumerateObject())
                {
                    var key = string.IsNullOrEmpty(prefix) ? prop.Name : $"{prefix}.{prop.Name}";
                    keys.Add(key);
                    WalkJson(prop.Value, key, keys);
                }
                break;
            case JsonValueKind.Array:
                var idx = 0;
                foreach (var item in element.EnumerateArray())
                {
                    WalkJson(item, $"{prefix}[{idx}]", keys);
                    idx++;
                }
                break;
        }
    }

    private static string CategorizeConfig(string file)
    {
        var name = Path.GetFileName(file).ToLowerInvariant();
        if (name.StartsWith("appsettings")) return "dotnet_appsettings";
        if (name.EndsWith(".config") || name == "web.config") return "dotnet_config";
        if (name.StartsWith(".env")) return "env";
        if (name == "package.json") return "node_package";
        if (name == "tsconfig.json" || name.StartsWith("tsconfig.")) return "typescript";
        if (name == "dockerfile" || name.StartsWith("dockerfile.")) return "docker";
        if (name.StartsWith("docker-compose")) return "docker_compose";
        if (name.EndsWith(".props") || name.EndsWith(".targets")) return "msbuild";
        if (name == "makefile" || name == "cmakelists.txt") return "build";
        if (name.EndsWith(".json") || name.EndsWith(".yaml") || name.EndsWith(".yml") || name.EndsWith(".toml") || name.EndsWith(".ini") || name.EndsWith(".cfg"))
            return Path.GetExtension(file).TrimStart('.').ToLowerInvariant();
        return "other";
    }

    private static IEnumerable<string> ConfigFiles(string path)
    {
        var names = new[] { "appsettings*.json", "*.config", "web.config", ".env", ".env.*", "package.json",
            "tsconfig.json", "tsconfig.*.json", "Dockerfile", "Dockerfile.*", "docker-compose.yml", "docker-compose.yaml",
            "docker-compose.*.yml", "docker-compose.*.yaml", "*.props", "*.targets", "Makefile",
            "*.json", "*.yaml", "*.yml", "*.toml", "*.ini", "*.cfg" };
        return names.SelectMany(n => SafeFiles(path, n, SearchOption.AllDirectories)).Distinct()
            .Where(f => !Excluded(f));
    }

    private static IEnumerable<string> SafeFiles(string path, string pattern, SearchOption option)
    {
        try { return Directory.EnumerateFiles(path, pattern, option); }
        catch { return Enumerable.Empty<string>(); }
    }

    private static bool Excluded(string path) => path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
        .Any(p => new[] { "bin", "obj", ".git", "node_modules" }.Contains(p, StringComparer.OrdinalIgnoreCase));

    public Task ShutdownAsync() => Task.CompletedTask;
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static string Rel(string root, string file) => Path.GetRelativePath(root, file);
    private static string Json(object value) => JsonSerializer.Serialize(value);
    private static string Error(string message, string path) => Json(new { error = message, path });
}
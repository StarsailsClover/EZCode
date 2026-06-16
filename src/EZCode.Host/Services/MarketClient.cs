using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using EZCode.Plugins.Abstractions;
using Microsoft.Extensions.Logging;

namespace EZCode.Host.Services;

/// <summary>
/// 扩展包市场客户端
/// </summary>
public class MarketClient : IMarketClient
{
    private readonly HttpClient _httpClient;
    private readonly ILogger<MarketClient> _logger;
    private readonly string _cacheDirectory;
    
    public MarketClient(ILogger<MarketClient> logger)
    {
        _logger = logger;
        _httpClient = new HttpClient();
        _httpClient.DefaultRequestHeaders.Add("User-Agent", "EZCode/2.0");
        
        _cacheDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "EZCode",
            "Cache",
            "Market");
        Directory.CreateDirectory(_cacheDirectory);
    }
    
    /// <summary>
    /// 从GitHub Release获取扩展包列表
    /// </summary>
    public async Task<IEnumerable<MarketExtension>> GetExtensionsAsync(
        string? category = null,
        bool includePreRelease = false)
    {
        var extensions = new List<MarketExtension>();
        
        // 支持多个市场源
        var sources = new[]
        {
            "https://api.github.com/repos/ezcode/extensions/releases",
            "https://api.github.com/repos/ezcode/community-extensions/releases"
        };
        
        foreach (var source in sources)
        {
            try
            {
                if (includePreRelease)
                {
                    var response = await _httpClient.GetFromJsonAsync<List<GitHubRelease>>($"{source}?per_page=100");
                    if (response == null)
                    {
                        continue;
                    }

                    foreach (var release in response.Where(r => !r.Draft && (includePreRelease || !r.Prerelease)))
                    {
                        AddReleaseIfMatch(extensions, category, release);
                    }
                }
                else
                {
                    var release = await _httpClient.GetFromJsonAsync<GitHubRelease>($"{source}/latest");
                    if (release != null && !release.Draft && !release.Prerelease)
                    {
                        AddReleaseIfMatch(extensions, category, release);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, $"Failed to fetch from {source}");
            }
        }
        
        return extensions.OrderByDescending(e => e.DownloadCount);
    }
    
    /// <summary>
    /// 获取扩展包最新版本
    /// </summary>
    public async Task<Version?> GetLatestVersionAsync(string extensionId)
    {
        var releases = await GetExtensionsAsync(includePreRelease: true);
        var extension = releases.FirstOrDefault(e => e.Id == extensionId);
        return extension?.Version;
    }
    
    /// <summary>
    /// 下载扩展包
    /// </summary>
    public async Task<string> DownloadExtensionAsync(
        string extensionId,
        Version version,
        IProgress<double>? progress = null)
    {
        var extensions = await GetExtensionsAsync(includePreRelease: true);
        var extension = extensions.FirstOrDefault(e => 
            e.Id == extensionId && e.Version == version);
        
        if (extension?.DownloadUrl == null)
        {
            throw new InvalidOperationException($"Extension {extensionId} v{version} not found");
        }
        
        var tempFile = Path.Combine(Path.GetTempPath(), $"{extensionId}_{version}.ezpkg");
        
        // 下载文件
        using var response = await _httpClient.GetAsync(extension.DownloadUrl, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        var totalBytes = response.Content.Headers.ContentLength ?? -1L;
        
        using var stream = await response.Content.ReadAsStreamAsync();
        using var fileStream = new FileStream(tempFile, FileMode.Create, FileAccess.Write, FileShare.None);
        
        var buffer = new byte[8192];
        var totalRead = 0L;
        int read;
        
        while ((read = await stream.ReadAsync(buffer, 0, buffer.Length)) > 0)
        {
            await fileStream.WriteAsync(buffer, 0, read);
            totalRead += read;
            
            if (totalBytes > 0 && progress != null)
            {
                progress.Report((double)totalRead / totalBytes * 100);
            }
        }
        
        // 验证下载完整性
        if (extension.Checksum != null)
        {
            if (!await VerifyChecksumAsync(tempFile, extension.Checksum))
            {
                File.Delete(tempFile);
                throw new InvalidOperationException("Download verification failed");
            }
        }
        
        return tempFile;
    }
    
    /// <summary>
    /// 安装扩展包
    /// </summary>
    public async Task<string> InstallExtensionAsync(string packagePath, string? targetDirectory = null)
    {
        var extensionDir = targetDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "EZCode",
            "Extensions");
        
        // 解压.ezpkg文件 (ZIP格式)
        var extractDir = Path.Combine(Path.GetTempPath(), $"ezcode_ext_{Guid.NewGuid()}");
        System.IO.Compression.ZipFile.ExtractToDirectory(packagePath, extractDir);
        
        // 读取清单
        var manifestPath = Path.Combine(extractDir, "ezcode.json");
        if (!File.Exists(manifestPath))
        {
            Directory.Delete(extractDir, true);
            throw new InvalidOperationException("Invalid extension package: manifest not found");
        }
        
        var manifest = JsonSerializer.Deserialize<ExtensionManifest>(
            await File.ReadAllTextAsync(manifestPath));
        
        if (manifest == null)
        {
            Directory.Delete(extractDir, true);
            throw new InvalidOperationException("Invalid extension package: manifest parse failed");
        }
        
        // 移动到最终目录
        var finalDir = Path.Combine(extensionDir, manifest.Id);
        Directory.CreateDirectory(Path.GetDirectoryName(finalDir)!);
        var backupDir = $"{finalDir}.bak.{Guid.NewGuid():N}";

        try
        {
            if (Directory.Exists(finalDir))
            {
                Directory.Move(finalDir, backupDir);
            }

            Directory.Move(extractDir, finalDir);

            if (Directory.Exists(backupDir))
            {
                Directory.Delete(backupDir, true);
            }
        }
        catch
        {
            if (Directory.Exists(finalDir))
            {
                Directory.Delete(finalDir, true);
            }

            if (Directory.Exists(backupDir))
            {
                Directory.Move(backupDir, finalDir);
            }

            if (Directory.Exists(extractDir))
            {
                Directory.Delete(extractDir, true);
            }

            throw;
        }
        
        // 清理临时文件
        File.Delete(packagePath);
        
        _logger.LogInformation($"Extension installed: {manifest.Id} v{manifest.Version} to {finalDir}");
        
        return finalDir;
    }
    
    /// <summary>
    /// 卸载扩展包
    /// </summary>
    public Task<bool> UninstallExtensionAsync(string extensionId)
    {
        var extensionDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "EZCode",
            "Extensions",
            extensionId);
        
        if (Directory.Exists(extensionDir))
        {
            Directory.Delete(extensionDir, true);
            _logger.LogInformation($"Extension uninstalled: {extensionId}");
            return Task.FromResult(true);
        }
        
        return Task.FromResult(false);
    }
    
    /// <summary>
    /// 检查扩展包更新
    /// </summary>
    public async Task<IEnumerable<ExtensionUpdate>> CheckForUpdatesAsync(
        IEnumerable<(string Id, Version CurrentVersion)> installedExtensions)
    {
        var updates = new List<ExtensionUpdate>();
        
        foreach (var (id, currentVersion) in installedExtensions)
        {
            var latestVersion = await GetLatestVersionAsync(id);
            if (latestVersion != null && latestVersion > currentVersion)
            {
                updates.Add(new ExtensionUpdate
                {
                    Id = id,
                    CurrentVersion = currentVersion,
                    NewVersion = latestVersion
                });
            }
        }
        
        return updates;
    }
    
    private MarketExtension? ParseRelease(GitHubRelease release)
    {
        // 从Release名称解析扩展包信息
        // 格式: ezcode.core.git-1.0.0
        var match = System.Text.RegularExpressions.Regex.Match(
            release.TagName, 
            @"^(?<id>[\w.]+)-(?<version>[\d.]+)$");
        
        if (!match.Success) return null;
        
        var id = match.Groups["id"].Value;
        var version = Version.Parse(match.Groups["version"].Value);
        
        // 从Release Asset获取下载链接
        var asset = release.Assets?.FirstOrDefault(a => 
            a.Name.EndsWith(".ezpkg") || a.Name.EndsWith(".zip"));
        
        if (asset == null) return null;
        
        return new MarketExtension
        {
            Id = id,
            Name = release.Name ?? id,
            Version = version,
            Description = release.Body,
            DownloadUrl = asset.DownloadUrl,
            DownloadCount = asset.DownloadCount,
            PublishedAt = release.PublishedAt,
            IsPreRelease = release.Prerelease,
            Checksum = asset.Label // 可以使用label存储校验和
        };
    }

    private void AddReleaseIfMatch(List<MarketExtension> extensions, string? category, GitHubRelease release)
    {
        var extension = ParseRelease(release);
        if (extension != null && (category == null || extension.Category == category))
        {
            extensions.Add(extension);
        }
    }
    
    private async Task<bool> VerifyChecksumAsync(string filePath, string expectedChecksum)
    {
        using var sha256 = System.Security.Cryptography.SHA256.Create();
        using var stream = File.OpenRead(filePath);
        var hash = await sha256.ComputeHashAsync(stream);
        var actualChecksum = BitConverter.ToString(hash).Replace("-", "").ToLower();
        return actualChecksum == expectedChecksum.ToLower();
    }
}

/// <summary>
/// GitHub Release API响应
/// </summary>
public class GitHubRelease
{
    [JsonPropertyName("id")]
    public long Id { get; set; }
    
    [JsonPropertyName("tag_name")]
    public string TagName { get; set; } = string.Empty;
    
    [JsonPropertyName("name")]
    public string? Name { get; set; }
    
    [JsonPropertyName("body")]
    public string? Body { get; set; }
    
    [JsonPropertyName("prerelease")]
    public bool Prerelease { get; set; }
    
    [JsonPropertyName("draft")]
    public bool Draft { get; set; }
    
    [JsonPropertyName("published_at")]
    public DateTime PublishedAt { get; set; }
    
    [JsonPropertyName("assets")]
    public List<GitHubAsset>? Assets { get; set; }
}

public class GitHubAsset
{
    [JsonPropertyName("id")]
    public long Id { get; set; }
    
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;
    
    [JsonPropertyName("label")]
    public string? Label { get; set; }
    
    [JsonPropertyName("download_count")]
    public int DownloadCount { get; set; }
    
    [JsonPropertyName("browser_download_url")]
    public string DownloadUrl { get; set; } = string.Empty;
}

/// <summary>
/// 市场扩展包信息
/// </summary>
public class MarketExtension
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public Version Version { get; set; } = new(1, 0, 0);
    public string? Description { get; set; }
    public string? Category { get; set; }
    public string? DownloadUrl { get; set; }
    public string? Checksum { get; set; }
    public int DownloadCount { get; set; }
    public DateTime PublishedAt { get; set; }
    public bool IsPreRelease { get; set; }
    public string? Author { get; set; }
}

/// <summary>
/// 扩展包更新信息
/// </summary>
public class ExtensionUpdate
{
    public string Id { get; set; } = string.Empty;
    public Version CurrentVersion { get; set; } = new(1, 0, 0);
    public Version NewVersion { get; set; } = new(1, 0, 0);
}

/// <summary>
/// 市场客户端接口
/// </summary>
public interface IMarketClient
{
    Task<IEnumerable<MarketExtension>> GetExtensionsAsync(
        string? category = null, 
        bool includePreRelease = false);
    
    Task<Version?> GetLatestVersionAsync(string extensionId);
    
    Task<string> DownloadExtensionAsync(
        string extensionId, 
        Version version,
        IProgress<double>? progress = null);
    
    Task<string> InstallExtensionAsync(string packagePath, string? targetDirectory = null);
    Task<bool> UninstallExtensionAsync(string extensionId);
    
    Task<IEnumerable<ExtensionUpdate>> CheckForUpdatesAsync(
        IEnumerable<(string Id, Version CurrentVersion)> installedExtensions);
}

using System.Diagnostics;
using System.IO.Compression;
using FlexComDotnet.Core.Features.Update.Models;

namespace FlexComDotnet.Core.Features.Update.Services;

/// <summary>
/// 更新服务实现 - 整合版本检查、下载和安装功能
/// </summary>
public class UpdateService : IUpdateService
{
    private string? _downloadedPackage;
    private readonly IVersionService _versionService;
    private readonly IGitHubReleaseService _releaseService;
    private readonly IDownloadService _downloadService;

    /// <summary>
    /// 更新检查进行中事件
    /// </summary>
    public event EventHandler<bool>? CheckingForUpdate;

    /// <summary>
    /// 下载状态变更事件
    /// </summary>
    public event EventHandler<DownloadStatus>? DownloadStatusChanged;

    /// <summary>
    /// 获取当前版本
    /// </summary>
    public VersionInfo CurrentVersion => _versionService.GetCurrentVersion();

    /// <summary>
    /// 获取当前安装类型
    /// </summary>
    public InstallationType InstallationType => _versionService.GetInstallationType();

    public UpdateService(
        IVersionService versionService,
        IGitHubReleaseService releaseService,
        IDownloadService downloadService)
    {
        _versionService = versionService;
        _releaseService = releaseService;
        _downloadService = downloadService;
    }

    /// <summary>
    /// 检查更新
    /// </summary>
    public async Task<UpdateCheckResult> CheckForUpdateAsync(CancellationToken cancellationToken = default)
    {
        var currentVersion = _versionService.GetCurrentVersion();

        try
        {
            CheckingForUpdate?.Invoke(this, true);

            var latestRelease = await _releaseService.GetLatestReleaseAsync(cancellationToken);

            if (latestRelease is null)
            {
                return UpdateCheckResult.Failed(currentVersion, "无法获取最新版本信息，请检查网络连接。");
            }

            var isUpdateAvailable = _versionService.IsUpdateAvailable(latestRelease.Version);

            if (isUpdateAvailable || (InstallationType == InstallationType.Msix &&
                latestRelease.Version.CompareTo(currentVersion) == 0))
            {
                var result = UpdateCheckResult.Available(currentVersion, latestRelease);
                if (FindDownloadAsset(latestRelease) != null) return result;
                return result with
                {
                    ErrorMessage = PackageName(latestRelease) is { } name
                        ? $"发布页缺少 {name}，请在浏览器中查看。"
                        : "无法识别安装类型，请在浏览器中查看。"
                };
            }

            return UpdateCheckResult.NoUpdate(currentVersion);
        }
        catch (Exception ex)
        {
            return UpdateCheckResult.Failed(currentVersion, $"检查更新时发生错误: {ex.Message}");
        }
        finally
        {
            CheckingForUpdate?.Invoke(this, false);
        }
    }

    /// <summary>
    /// 下载更新包
    /// </summary>
    public async Task<string?> DownloadUpdateAsync(
        ReleaseInfo releaseInfo,
        Action<DownloadProgress>? progressCallback = null,
        CancellationToken cancellationToken = default)
    {
        // 根据当前安装类型查找合适的下载资源
        _downloadedPackage = null;
        var asset = FindDownloadAsset(releaseInfo);

        if (asset is null)
        {
            return null;
        }

        var downloadDir = _downloadService.GetDownloadDirectory();
        var destinationPath = Path.Combine(downloadDir, asset.Name);

        try
        {
            DownloadStatusChanged?.Invoke(this, DownloadStatus.Downloading);

            var success = await _downloadService.DownloadFileAsync(
                asset.DownloadUrl,
                destinationPath,
                progressCallback,
                cancellationToken);

            if (success)
            {
                DownloadStatusChanged?.Invoke(this, DownloadStatus.Completed);
                _downloadedPackage = destinationPath;
                return destinationPath;
            }

            DownloadStatusChanged?.Invoke(this, DownloadStatus.Failed);
            return null;
        }
        catch (OperationCanceledException)
        {
            DownloadStatusChanged?.Invoke(this, DownloadStatus.Cancelled);
            return null;
        }
        catch (Exception)
        {
            DownloadStatusChanged?.Invoke(this, DownloadStatus.Failed);
            return null;
        }
    }

    public bool TryLaunchInstaller(string installerPath)
    {
        if (installerPath != _downloadedPackage || !File.Exists(installerPath)) return false;
        try
        {
            var start = InstallationType == InstallationType.Portable
                ? PreparePortableUpdate(installerPath)
                : new ProcessStartInfo(installerPath) { UseShellExecute = true };
            if (InstallationType == InstallationType.Msix)
            {
                var args = Environment.GetCommandLineArgs();
                var index = Array.IndexOf(args, "--data-directory");
                if (index >= 0 && index + 1 < args.Length)
                    start.Arguments = $"/MIGRATEFROM=\"{Path.GetFullPath(args[index + 1])}\"";
            }
            using var process = Process.Start(start);
            return process != null;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static ProcessStartInfo PreparePortableUpdate(string zipPath)
    {
        var staging = Directory.CreateTempSubdirectory("FlexComUpdate-").FullName;
        ZipFile.ExtractToDirectory(zipPath, staging);
        if (!File.Exists(Path.Combine(staging, "FlexComDotnet.exe")))
            throw new InvalidDataException("便携包缺少主程序。");

        // Pass paths as data, and wait only for the updating instance to release its files.
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true
        };
        start.Environment["FLEXCOM_PID"] = Environment.ProcessId.ToString();
        start.Environment["FLEXCOM_STAGE"] = staging;
        start.Environment["FLEXCOM_APP"] = AppContext.BaseDirectory;
        start.Environment["FLEXCOM_ZIP"] = zipPath;
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-Command");
        start.ArgumentList.Add("""
            $ErrorActionPreference = 'Stop'
            $parent = Get-Process -Id $env:FLEXCOM_PID -ErrorAction SilentlyContinue
            if ($parent) { $parent.WaitForExit() }
            Get-ChildItem -LiteralPath $env:FLEXCOM_STAGE | Copy-Item -Destination $env:FLEXCOM_APP -Recurse -Force
            Remove-Item -LiteralPath $env:FLEXCOM_STAGE -Recurse -ErrorAction Stop
            Remove-Item -LiteralPath $env:FLEXCOM_ZIP -ErrorAction Stop
            """);
        return start;
    }

    private string? PackageName(ReleaseInfo release) => InstallationType switch
    {
        InstallationType.Msix or InstallationType.Nsis => $"FlexComDotnet_{release.Version}_Setup.exe",
        InstallationType.Portable => $"FlexComDotnet_{release.Version}.zip",
        _ => null
    };

    private ReleaseAsset? FindDownloadAsset(ReleaseInfo release)
    {
        var name = PackageName(release);
        return release.Assets.FirstOrDefault(asset => name != null &&
            string.Equals(asset.Name, name, StringComparison.OrdinalIgnoreCase));
    }
}

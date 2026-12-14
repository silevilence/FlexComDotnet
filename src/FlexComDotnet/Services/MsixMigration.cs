using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using FlexComDotnet.Core.Features.Update.Services;
using Microsoft.Win32;

namespace FlexComDotnet.Services;

internal sealed record MsixMigration(string? PackageName, string Backup)
{
    private const string Query = """
        $package = Get-AppxPackage -Name FlexComDotnet | Where-Object Publisher -eq 'CN=FlexComDotnet'
        """;

    private static string[] RunPackageCommand(string command, string? packageName = null)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            StandardOutputEncoding = Encoding.UTF8
        };
        start.Environment["FLEXCOM_PACKAGE"] = packageName;
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-Command");
        start.ArgumentList.Add("$ErrorActionPreference='Stop'; [Console]::OutputEncoding=[Text.Encoding]::UTF8; " +
            Query + "; " + command);
        using var process = Process.Start(start) ?? throw new IOException("无法查询 MSIX。");
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0) throw new IOException("Windows 未能完成 MSIX 操作，请在系统设置中检查旧版。");
        return output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
    }

    public static MsixMigration? Import(string local, string target, string? explicitSource)
    {
        var marker = Path.Combine(target, ".msix-imported");
        using var key = Registry.CurrentUser.OpenSubKey(VersionService.UninstallKey, writable: true);
        var pending = key?.GetValue("MigrationSource") as string;
        if (explicitSource == null && pending == null && File.Exists(marker)) return null;
        if (pending != null && explicitSource == null && !LegacyMigration.HasData(pending))
        {
            key?.DeleteValue("MigrationSource", throwOnMissingValue: false);
            throw new InvalidDataException($"找不到旧数据：{pending}。请使用 --migrate-from 指定正确的目录。");
        }
        explicitSource ??= pending;
        var packages = Path.Combine(local, "Packages");
        var identity = Directory.Exists(packages) && Directory.EnumerateDirectories(packages, "FlexComDotnet_*").Any()
            ? RunPackageCommand("$package.PackageFullName; $package.PackageFamilyName; $package.InstallLocation")
            : [];
        if (identity.Length == 0 && explicitSource == null) return null;
        if (identity.Length is not (0 or 3)) throw new IOException("无法确认旧版包身份。");
        var package = identity.Length == 3 ? Path.Combine(packages, identity[1]) : null;
        var install = identity.ElementAtOrDefault(2);
        var sources = LegacyMigration.FindSources(local, package, install, explicitSource).ToArray();
        if (explicitSource == null && !sources.Any(LegacyMigration.HasData)) return null;

        var choice = MessageBox.Show(
            $"将备份并导入旧版数据到\n{target}\n\n请先保存旧版工作。选择“是”将请求关闭旧版并迁移，选择“否”暂时跳过，取消将退出。",
            "迁移 FlexComDotnet 数据", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (choice == MessageBoxResult.Cancel) throw new OperationCanceledException();
        if (choice != MessageBoxResult.Yes) return null;
        if (install != null) CloseOldApplication(install);
        var backup = new LegacyMigration(target, Path.Combine(local, "FlexComDotnet", "MigrationBackups")).Migrate(sources, package);
        File.WriteAllText(marker, backup);
        key?.DeleteValue("MigrationSource", throwOnMissingValue: false);
        return new MsixMigration(identity.FirstOrDefault(), backup);
    }

    private static void CloseOldApplication(string install)
    {
        foreach (var process in Process.GetProcessesByName("FlexComDotnet"))
        {
            using (process)
            {
                if (process.Id == Environment.ProcessId || process.SessionId != Process.GetCurrentProcess().SessionId) continue;
                if (!string.Equals(process.MainModule?.FileName, Path.Combine(install, "FlexComDotnet.exe"),
                    StringComparison.OrdinalIgnoreCase)) continue;
                if (!process.CloseMainWindow() || !process.WaitForExit(15000))
                    throw new IOException("请保存并关闭旧版应用，然后重新启动新版。");
            }
        }
    }

    public void OfferRemoval(Window owner)
    {
        var message = $"已读取迁移数据。原文件备份在\n{Backup}\n\n同名配置保留新版设置，旧配置另存为 config.msix-*.json。";
        if (PackageName == null)
        {
            MessageBox.Show(owner, message, "迁移完成");
            return;
        }
        if (MessageBox.Show(owner, message + "\n\n是否卸载当前用户的旧 MSIX？如需先核对数据，请选“否”。",
            "迁移完成", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        try
        {
            RunPackageCommand("if ($package.PackageFullName -eq $env:FLEXCOM_PACKAGE) { Remove-AppxPackage -Package $env:FLEXCOM_PACKAGE }", PackageName);
        }
        catch (Exception error) { MessageBox.Show(owner, error.Message, "旧版卸载失败"); }
    }
}

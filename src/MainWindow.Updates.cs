using Microsoft.Win32;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace Ssmcp.Windows;

public partial class MainWindow
{
    private static readonly HttpClient UpdateHttp = ReleaseUpdates.CreateHttp();
    private readonly CancellationTokenSource updateDuringWindow = new();
    private bool updateInProgress;
    private bool startupUpdateChecked;

    private static Version DesktopVersion()
    {
        var version = typeof(MainWindow).Assembly.GetName().Version
            ?? throw new InvalidOperationException("无法读取客户端版本。");
        return new(version.Major, version.Minor, version.Build);
    }

    private static UpdateFlavor? InstalledFlavor()
    {
        const string key = @"HKEY_CURRENT_USER\Software\LIghtJUNction\SSMCP Desktop\Installer";
        var installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SSMCP Desktop", "SSMCP.exe");
        if (!string.Equals(Environment.ProcessPath, installed, StringComparison.OrdinalIgnoreCase) ||
            Registry.GetValue(key, "file_ac105c3eebc25fde9b6ba8eae1eb9798", null) is not 1)
            return null;
        // Existing 0.2.4 installations were full and have no flavor marker.
        return Registry.GetValue(key, "PackageFlavor", null) as string == "light"
            ? UpdateFlavor.Light : UpdateFlavor.Full;
    }

    internal FormDialog CreateUpdateOffer(Version current, DesktopUpdate release, bool installed)
        => BuildUpdateOffer(current, release, installed, cancelText: "取消");

    internal FormDialog CreateStartupUpdateOffer(Version current, DesktopUpdate release, bool installed, out CheckBox skipCheck)
    {
        var dialog = BuildUpdateOffer(current, release, installed, cancelText: "稍后提醒");
        skipCheck = dialog.Check($"不再提示 v{release.Version}（有更新版本时会再次提醒）");
        return dialog;
    }

    private void TriggerStartupUpdateCheck()
    {
        if (!closing && !startMinimized && !startupUpdateChecked)
            _ = CheckForUpdatesOnStartupAsync();
    }

    private FormDialog BuildUpdateOffer(Version current, DesktopUpdate release, bool installed, string cancelText)
    {
        var flavor = release.Flavor == UpdateFlavor.Light ? "轻量版" : "完整版";
        var summary = $"当前版本 v{current}，最新稳定版 v{release.Version}（{flavor}）。";
        if (release.Installer is null)
            return new FormDialog(this, "发现新版本",
                summary + "\n未能核实对应安装包，将不会自动下载安装。", "打开官方发布页", cancelText);
        var effect = installed ? "更新此电脑上的 SSMCP，保留配置和登录。" :
            "安装到当前用户，不覆盖现有便携文件。";
        return new FormDialog(this, $"更新至 v{release.Version}",
            $"{summary}\n{effect}\n校验安装包后打开 Windows 安装窗口。",
            installed ? "立即更新" : "下载安装新版", cancelText);
    }

    private async Task CheckForUpdatesOnStartupAsync()
    {
        if (closing || startMinimized || updateInProgress || startupUpdateChecked) return;
        if (string.Equals(Environment.GetEnvironmentVariable("SSMCP_DISABLE_AUTO_UPDATE_CHECK"), "1", StringComparison.Ordinal))
            return;
        startupUpdateChecked = true;

        var promptState = UpdatePromptStore.Load();
        var now = DateTimeOffset.UtcNow;
        if (!UpdatePromptPolicy.ShouldAutoCheck(promptState.LastCheckedUtc, now))
            return;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(updateDuringWindow.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            var current = DesktopVersion();
            var installed = InstalledFlavor();
            var updater = new ReleaseUpdates(UpdateHttp);
            var release = await updater.CheckAsync(current, installed ?? UpdateFlavor.Full, timeout.Token);
            UpdatePromptStore.Save(promptState with { LastCheckedUtc = DateTimeOffset.UtcNow });

            if (closing || release is null || !UpdatePromptPolicy.ShouldPrompt(current, release.Version, UpdatePromptPolicy.ParseDismissed(promptState.SkippedVersion)))
                return;
            if (!IsLoaded || WindowState == WindowState.Minimized || updateInProgress)
                return;

            if (RuntimeInformation.ProcessArchitecture != Architecture.X64)
                release = release with { Installer = null };

            var dialog = CreateStartupUpdateOffer(current, release, installed is not null, out var skipCheck);
            var accepted = dialog.ShowDialog() == true;
            if (closing) return;

            if (!accepted)
            {
                if (skipCheck.IsChecked == true)
                {
                    UpdatePromptStore.Save(promptState with
                    {
                        SkippedVersion = release.Version.ToString(3),
                        LastCheckedUtc = DateTimeOffset.UtcNow,
                    });
                }
                return;
            }

            if (release.Installer is null)
            {
                Open(release.Page.AbsoluteUri);
                Notify($"已打开 v{release.Version} 发布页，请手动下载校验；当前仍为 v{current}。");
                return;
            }

            await DownloadAndInstallAsync(current, release, updater);
        }
        catch (Exception error) when (error is OperationCanceledException or HttpRequestException or IOException
            or JsonException or InvalidDataException or InvalidOperationException or Win32Exception
            or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // Startup update checks stay silent on network or metadata errors.
        }
    }

    private async void CheckForUpdates(object sender, RoutedEventArgs e)
    {
        if (closing || updateInProgress) return;
        updateInProgress = true;
        UpdatesButton.IsEnabled = false;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(updateDuringWindow.Token);
        var token = timeout.Token;
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            var current = DesktopVersion();
            var installed = InstalledFlavor();
            Notify($"正在检查更新（当前 v{current} · {((installed ?? UpdateFlavor.Full) == UpdateFlavor.Light ? "轻量版" : "完整版")}）…");
            var updater = new ReleaseUpdates(UpdateHttp);
            var release = await updater.CheckAsync(current, installed ?? UpdateFlavor.Full, token);
            timeout.CancelAfter(Timeout.InfiniteTimeSpan);
            var prev = UpdatePromptStore.Load();
            UpdatePromptStore.Save(prev with { LastCheckedUtc = DateTimeOffset.UtcNow });
            if (closing) return;
            if (release is null)
            {
                Notify($"已是最新稳定版（v{current}），无需更新。");
                return;
            }
            if (RuntimeInformation.ProcessArchitecture != Architecture.X64)
                release = release with { Installer = null };
            if (CreateUpdateOffer(current, release, installed is not null).ShowDialog() != true || closing)
            {
                if (!closing) Notify($"已跳过安装 v{release.Version}，当前仍为 v{current}。");
                return;
            }
            if (release.Installer is null)
            {
                Open(release.Page.AbsoluteUri);
                Notify($"已打开 v{release.Version} 发布页，请手动下载校验；当前仍为 v{current}。");
                return;
            }

            await InstallVerifiedAssetAsync(current, release, release.Installer, updater, timeout);
        }
        catch (OperationCanceledException)
        {
            if (!closing) Notify("检查或下载更新超时，请稍后重试或手动前往发布页。", true);
        }
        catch (Exception error) when (error is InvalidDataException or InvalidOperationException)
        {
            if (!closing) Notify(error.Message, true);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException or Win32Exception
            or UnauthorizedAccessException or System.Security.SecurityException)
        {
            if (!closing) Notify("无法检查或安装更新，请检查网络后重试。", true);
        }
        finally
        {
            updateInProgress = false;
            if (!closing) UpdatesButton.IsEnabled = true;
        }
    }

    private async Task DownloadAndInstallAsync(Version current, DesktopUpdate release, ReleaseUpdates updater)
    {
        if (closing || updateInProgress || release.Installer is null) return;
        updateInProgress = true;
        UpdatesButton.IsEnabled = false;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(updateDuringWindow.Token);
        try
        {
            await InstallVerifiedAssetAsync(current, release, release.Installer, updater, timeout);
        }
        catch (OperationCanceledException)
        {
            if (!closing) Notify("下载更新超时，请稍后重试或手动前往发布页。", true);
        }
        catch (Exception error) when (error is InvalidDataException or InvalidOperationException)
        {
            if (!closing) Notify(error.Message, true);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException or Win32Exception
            or UnauthorizedAccessException or System.Security.SecurityException)
        {
            if (!closing) Notify("无法下载或安装更新，请检查网络后重试。", true);
        }
        finally
        {
            updateInProgress = false;
            if (!closing) UpdatesButton.IsEnabled = true;
        }
    }

    private async Task InstallVerifiedAssetAsync(Version current, DesktopUpdate release, ReleaseAsset asset,
        ReleaseUpdates updater, CancellationTokenSource timeout)
    {
        string? directory = null;
        string? file = null;
        try
        {
            var token = timeout.Token;
            timeout.CancelAfter(TimeSpan.FromMinutes(4));
            var sizeMiB = asset.Size / (1024.0 * 1024.0);
            Notify($"正在下载 v{release.Version}（{sizeMiB:F1} MiB）并核验 SHA-256…");
            directory = Directory.CreateTempSubdirectory("ssmcp-win-update-").FullName;
            file = Path.Combine(directory, "ssmcp-update.msi");
            await using (var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
                await updater.DownloadAsync(asset, stream, token);
            token.ThrowIfCancellationRequested();
            if (closing) return;
            StopBackgroundServiceInternal();
            var command = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "msiexec.exe"))
            {
                UseShellExecute = false,
            };
            command.ArgumentList.Add("/i");
            command.ArgumentList.Add(file);
            using var installer = Process.Start(command) ?? throw new InvalidOperationException("无法打开 Windows 安装程序。");
            Notify($"v{release.Version} SHA-256 校验通过，已拉起 Windows 安装向导。");
            await installer.WaitForExitAsync();
            if (!closing)
                Notify(installer.ExitCode switch
                {
                    0 => $"已更新至 v{release.Version}，请重启 SSMCP 生效。",
                    1641 or 3010 => $"已更新至 v{release.Version}，建议重启 Windows 完成生效。",
                    1602 => $"已取消安装，当前仍为 v{current}。",
                    _ => $"安装程序异常退出（msiexec 错误码 {installer.ExitCode}），可稍后重试或前往发布页下载。",
                }, installer.ExitCode is not (0 or 1641 or 3010 or 1602));
        }
        finally
        {
            try
            {
                if (file is not null) File.Delete(file);
                if (directory is not null) Directory.Delete(directory);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }
}

using Microsoft.Win32;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;

namespace Ssmcp.Windows;

public partial class MainWindow
{
    private static readonly HttpClient UpdateHttp = ReleaseUpdates.CreateHttp();
    private readonly CancellationTokenSource updateDuringWindow = new();
    private bool updateInProgress;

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
    {
        var flavor = release.Flavor == UpdateFlavor.Light ? "轻量版" : "完整版";
        var summary = $"当前版本 v{current}，最新稳定版 v{release.Version}（{flavor}）。";
        if (release.Installer is null)
            return new FormDialog(this, "发现新版本",
                summary + "\n未能核实对应安装包，将不会自动下载安装。", "打开官方发布页");
        var effect = installed ? "更新此电脑上的 SSMCP，保留配置和登录。" :
            "安装到当前用户，不覆盖现有便携文件。";
        return new FormDialog(this, $"更新至 v{release.Version}",
            $"{summary}\n{effect}\n校验安装包后打开 Windows 安装窗口。",
            installed ? "立即更新" : "下载安装新版");
    }

    private async void CheckForUpdates(object sender, RoutedEventArgs e)
    {
        if (closing || updateInProgress) return;
        updateInProgress = true;
        UpdatesButton.IsEnabled = false;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(updateDuringWindow.Token);
        var token = timeout.Token;
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        string? directory = null;
        string? file = null;
        try
        {
            var current = DesktopVersion();
            var installed = InstalledFlavor();
            Notify($"正在检查更新（当前 v{current} · {((installed ?? UpdateFlavor.Full) == UpdateFlavor.Light ? "轻量版" : "完整版")}）…");
            var updater = new ReleaseUpdates(UpdateHttp);
            var release = await updater.CheckAsync(current, installed ?? UpdateFlavor.Full, token);
            timeout.CancelAfter(Timeout.InfiniteTimeSpan);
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

            timeout.CancelAfter(TimeSpan.FromMinutes(4));
            var sizeMiB = release.Installer.Size / (1024.0 * 1024.0);
            Notify($"正在下载 v{release.Version}（{sizeMiB:F1} MiB）并核验 SHA-256…");
            directory = Directory.CreateTempSubdirectory("ssmcp-win-update-").FullName;
            file = Path.Combine(directory, "ssmcp-update.msi");
            await using (var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
                await updater.DownloadAsync(release.Installer, stream, token);
            token.ThrowIfCancellationRequested();
            if (closing) return;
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
            try
            {
                if (file is not null) File.Delete(file);
                if (directory is not null) Directory.Delete(directory);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            updateInProgress = false;
            if (!closing) UpdatesButton.IsEnabled = true;
        }
    }
}

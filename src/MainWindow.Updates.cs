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
        return new Version(version.Major, version.Minor, version.Build);
    }

    private static bool CurrentUserMsi()
    {
        var path = Environment.ProcessPath;
        if (path is null)
            return false;
        var installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SSMCP Desktop", "SSMCP.exe");
        if (!string.Equals(path, installed, StringComparison.OrdinalIgnoreCase))
            return false;
        // Stable per-user component marker for SSMCP.exe from scripts/msi.py.
        return Registry.GetValue(@"HKEY_CURRENT_USER\Software\LIghtJUNction\SSMCP Desktop\Installer",
            "file_ac105c3eebc25fde9b6ba8eae1eb9798", null) is 1;
    }

    internal FormDialog CreateUpdateOffer(Version current, DesktopUpdate release, bool installed)
    {
        var details = $"当前版本 v{current}，最新稳定版 v{release.Version}。";
        if (release.Installer is null)
            return new FormDialog(this, "发现新版本",
                details + "\n未能核实官方安装包，将不会自动下载安装。", "打开官方发布页");
        var install = installed ? "将更新当前用户的 SSMCP 安装。" :
            "正在使用便携版，会为当前用户安装新版应用，不覆盖便携文件。";
        return new FormDialog(this, $"更新至 v{release.Version}",
            $"{details}\n{install}\n下载后会核对 GitHub 发布的 SHA-256，再打开 Windows 安装界面。",
            installed ? "立即更新" : "下载安装新版");
    }

    private async void CheckForUpdates(object sender, RoutedEventArgs e)
    {
        if (closing || updateInProgress)
            return;
        updateInProgress = true;
        UpdatesButton.IsEnabled = false;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(updateDuringWindow.Token);
        var token = timeout.Token;
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        string? temporary = null;
        string? path = null;
        try
        {
            var current = DesktopVersion();
            Notify($"当前版本 v{current}，正在检查更新…");
            var updater = new ReleaseUpdates(UpdateHttp);
            var release = await updater.CheckAsync(current, token);
            timeout.CancelAfter(Timeout.InfiniteTimeSpan);
            if (closing)
                return;
            if (release is null)
            {
                Notify($"当前版本 v{current}，无需更新。");
                return;
            }
            if (RuntimeInformation.ProcessArchitecture != Architecture.X64)
                release = release with { Installer = null };
            bool installed = CurrentUserMsi();
            var offer = CreateUpdateOffer(current, release, installed);
            if (offer.ShowDialog() != true || closing)
            {
                if (!closing) Notify($"最新版本 v{release.Version}，尚未安装。");
                return;
            }
            if (release.Installer is null)
            {
                Open(release.Page.AbsoluteUri);
                Notify($"已经打开官方发布页。当前版本 v{current}。");
                return;
            }

            timeout.CancelAfter(TimeSpan.FromMinutes(4));
            Notify($"正在下载 v{release.Version} 并校验安装包…");
            temporary = Directory.CreateTempSubdirectory("ssmcp-win-update-").FullName;
            path = Path.Combine(temporary, "ssmcp-update.msi");
            await using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
                await updater.DownloadAsync(release.Installer, file, token);
            token.ThrowIfCancellationRequested();
            if (closing) return;

            var installer = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "msiexec.exe"))
            {
                UseShellExecute = false,
            };
            installer.ArgumentList.Add("/i");
            installer.ArgumentList.Add(path);
            using var process = Process.Start(installer) ?? throw new InvalidOperationException("无法打开 Windows 安装程序。");
            Notify($"v{release.Version} 安装包已通过校验，请在 Windows 安装窗口继续。");
            await process.WaitForExitAsync();
            if (!closing)
            {
                Notify(process.ExitCode switch
                {
                    0 => "安装已完成，重新打开 SSMCP 使用新版。",
                    1641 or 3010 => "安装已完成，Windows 提示需要重启。",
                    1602 => "已取消安装，仍使用当前版本。",
                    _ => $"Windows 安装未完成（错误码 {process.ExitCode}）。",
                }, process.ExitCode is not (0 or 1641 or 3010 or 1602));
            }
        }
        catch (OperationCanceledException)
        {
            if (!closing) Notify("连接或下载超时，可以稍后重试。", true);
        }
        catch (Exception error) when (error is InvalidDataException or InvalidOperationException)
        {
            if (!closing) Notify(error.Message, true);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException or Win32Exception or
            UnauthorizedAccessException or System.Security.SecurityException)
        {
            if (!closing) Notify("无法检查或安装更新，请检查网络后重试。", true);
        }
        finally
        {
            try
            {
                if (path is not null) File.Delete(path);
                if (temporary is not null) Directory.Delete(temporary);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            updateInProgress = false;
            if (!closing) UpdatesButton.IsEnabled = true;
        }
    }
}

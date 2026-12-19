using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace Ssmcp.Windows;

internal sealed record CliResult(int ExitCode, string Output, string Errors)
{
    public void RequireSuccess()
    {
        if (ExitCode != 0)
        {
            var detail = string.IsNullOrWhiteSpace(Errors) ? Output : Errors;
            detail = detail.Trim();
            throw new InvalidOperationException(detail.Length == 0
                ? $"CLI 退出码 {ExitCode}"
                : detail[..Math.Min(detail.Length, 1600)]);
        }
    }

    public JsonElement Json()
    {
        using var document = JsonDocument.Parse(Output);
        return document.RootElement.Clone();
    }
}

internal sealed class Cli
{
    private const string EventPrefix = "ssmcp-event-v1 ";
    private readonly HashSet<Process> running = [];

    public Process Start(IEnumerable<string> args, string? config = null)
    {
        var executable = Path.Combine(AppContext.BaseDirectory, "cli", "ssmcp.exe");
        if (!File.Exists(executable))
            throw new InvalidOperationException("找不到内置 cli\\ssmcp.exe。请使用完整的应用目录。");

        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            StandardInputEncoding = new UTF8Encoding(false),
        };
        start.Environment["SSMCP_DESKTOP_EVENTS"] = "1";
        if (config is not null)
        {
            start.ArgumentList.Add("-F");
            start.ArgumentList.Add(config);
        }
        foreach (var arg in args)
            start.ArgumentList.Add(arg);

        var process = Process.Start(start) ?? throw new InvalidOperationException("无法启动 ssmcp。");
        running.Add(process);
        return process;
    }

    public async Task<CliResult> RunAsync(string[] args, string? config = null, string? input = null)
        => await ReadAsync(Start(args, config), input);

    public async Task<CliResult> ReadAsync(Process process, string? input,
        Action<string>? log = null, Action<JsonElement>? onEvent = null, bool captureOutput = true)
    {
        try
        {
            var stdout = ReadLinesAsync(process.StandardOutput, log, null, captureOutput ? 16 * 1024 * 1024 : 4096);
            var stderr = ReadLinesAsync(process.StandardError, log, onEvent, 16384, true);
            var writeInput = WriteInputAsync(process, input);
            await Task.WhenAll(stdout, stderr, writeInput, process.WaitForExitAsync());
            return new(process.ExitCode, await stdout, await stderr);
        }
        finally
        {
            running.Remove(process);
            process.Dispose();
        }
    }

    private static async Task WriteInputAsync(Process process, string? input)
    {
        try
        {
            if (input is not null)
                await process.StandardInput.WriteAsync(input);
            await process.StandardInput.DisposeAsync();
        }
        catch (IOException)
        {
            // The CLI can reject arguments and close stdin before it reads a request.
        }
    }

    internal static async Task<string> ReadLinesAsync(StreamReader reader, Action<string>? log,
        Action<JsonElement>? onEvent, int limit, bool events = false)
    {
        var capture = new StringBuilder();
        while (await reader.ReadLineAsync() is { } line)
        {
            if (events && line.StartsWith(EventPrefix, StringComparison.Ordinal))
            {
                if (onEvent is not null)
                {
                    try
                    {
                        using var message = JsonDocument.Parse(line[EventPrefix.Length..]);
                        if (message.RootElement.ValueKind == JsonValueKind.Object)
                            onEvent(message.RootElement);
                    }
                    catch (JsonException) { log?.Invoke("忽略无法读取的 CLI 事件。"); }
                }
                continue;
            }
            var remaining = limit - capture.Length;
            if (remaining > 0)
            {
                capture.Append(line.AsSpan(0, Math.Min(remaining, line.Length)));
                if (capture.Length < limit)
                    capture.Append('\n');
            }
            log?.Invoke(line);
        }
        return capture.ToString();
    }

    public static void Stop(Process? process)
    {
        if (process is null)
            return;
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) when (process.HasExited) { }
    }

    public void StopAll()
    {
        foreach (var process in running.ToArray())
            Stop(process);
    }
}

internal static class JsonFields
{
    public static string? Text(this JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

    public static IEnumerable<JsonElement> Rows(this JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray() : [];
}

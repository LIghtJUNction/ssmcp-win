using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;

/// <summary>All fixture HTTP stays on a random loopback port; no real identities or credentials.</summary>
internal sealed class LocalOauthFixture : IDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource stop = new();
    private readonly Task service;
    private int browserRequests, deviceRequests;
    public int BrowserRequests => Volatile.Read(ref browserRequests);
    public int DeviceRequests => Volatile.Read(ref deviceRequests);
    public string Endpoint { get; }

    public LocalOauthFixture()
    {
        listener.Start();
        Endpoint = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
        service = Task.Run(Serve);
    }

    private async Task Serve()
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                using var client = await listener.AcceptTcpClientAsync(stop.Token);
                using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                var request = await reader.ReadLineAsync(stop.Token);
                while (await reader.ReadLineAsync(stop.Token) is { Length: > 0 }) { }
                bool browser = request == "GET /browser HTTP/1.1";
                bool device = request == "GET /device HTTP/1.1";
                bool valid = browser || device;
                if (browser) Interlocked.Increment(ref browserRequests);
                if (device) Interlocked.Increment(ref deviceRequests);
                var prompt = browser
                    ? """{"type":"browser_authorization","url":"https://relay.example/authorize","expires_in":120}"""
                    : """{"type":"device_code","relay":"https://relay.example","code":"FIXTURE-CODE","url":"https://relay.example/device","expires_in":120}""";
                var body = valid ? prompt : "{}";
                var status = valid ? "200 OK" : "404 Not Found";
                var response = Encoding.UTF8.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}");
                await stream.WriteAsync(response, stop.Token);
            }
        }
        catch (Exception error) when (stop.IsCancellationRequested && error is OperationCanceledException or SocketException or IOException)
        {
        }
    }

    public void Dispose()
    {
        stop.Cancel();
        listener.Stop();
        try { service.GetAwaiter().GetResult(); }
        finally { stop.Dispose(); }
    }
}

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
    private int requests;
    public int Requests => Volatile.Read(ref requests);
    public string Endpoint { get; }

    public LocalOauthFixture()
    {
        listener.Start();
        Endpoint = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/device";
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
                bool valid = request == "GET /device HTTP/1.1";
                if (valid) Interlocked.Increment(ref requests);
                const string prompt = """{"type":"device_code","relay":"https://relay.example","code":"FIXTURE-CODE","url":"https://relay.example/device","expires_in":120}""";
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

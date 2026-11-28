using System.Diagnostics;
using System.Net.Sockets;

namespace AlfaVovremya.Integration.Tests;

// Optional native counterpart to the per-test container, with a private directory and loopback ports.
internal sealed class LocalSeaweed(string binary) : IAsyncDisposable
{
    private readonly DirectoryInfo _data = Directory.CreateTempSubdirectory("alfa-test-weed-");
    private readonly int _port = PickPortBlock();

    private static int PickPortBlock()
    {
        // Seaweed also opens a gRPC port 10000 above each HTTP port.
        for (var attempt = 0; attempt < 32; attempt++)
        {
            var start = Random.Shared.Next(12000, 19000);
            var listeners = new List<TcpListener>();
            try
            {
                foreach (var offset in new[] { 0, 1, 2, 3, 10000, 10001, 10002, 10003 })
                {
                    var listener = new TcpListener(System.Net.IPAddress.Loopback, start + offset);
                    listeners.Add(listener);
                    listener.Start();
                }
                return start;
            }
            catch (SocketException) { }
            finally { foreach (var listener in listeners) listener.Stop(); }
        }
        throw new InvalidOperationException("Нет свободных портов для тестового SeaweedFS");
    }
    private Process? _process;
    public string Url => $"http://127.0.0.1:{_port + 3}";

    public static LocalSeaweed? FromEnvironment() =>
        Environment.GetEnvironmentVariable("ALFA_TEST_WEED_BINARY") is { Length: > 0 } binary ? new(binary) : null;

    public async Task StartAsync(string config, CancellationToken ct)
    {
        var policy = Path.Combine(_data.FullName, "s3.json");
        await File.WriteAllTextAsync(policy, config, ct);
        var start = new ProcessStartInfo(binary)
        {
            WorkingDirectory = _data.FullName,
            ArgumentList = { $"-logdir={_data.FullName}", "server", "-ip=127.0.0.1", "-ip.bind=127.0.0.1",
                $"-dir={_data.FullName}", "-s3", $"-s3.config={policy}", "-filer.encryptVolumeData",
                "-volume.max=32", "-master.volumeSizeLimitMB=64", $"-master.port={_port}",
                $"-volume.port={_port + 1}", $"-filer.port={_port + 2}", $"-s3.port={_port + 3}" },
            Environment = { ["GOMAXPROCS"] = "2" }
        };
        _process = Process.Start(start) ?? throw new InvalidOperationException("SeaweedFS не запустился");
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            while (!_process.HasExited)
            {
                using var probe = new TcpClient();
                try
                {
                    await probe.ConnectAsync("127.0.0.1", _port + 3, timeout.Token);
                    return;
                }
                catch (SocketException)
                {
                    await Task.Delay(200, timeout.Token);
                }
            }
            throw new InvalidOperationException($"SeaweedFS завершился с кодом {_process.ExitCode}");
        }
        catch
        {
            await StopAsync();
            throw;
        }
    }

    public async Task StopAsync()
    {
        if (_process is not { HasExited: false }) return;
        _process.Kill(entireProcessTree: true);
        await _process.WaitForExitAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _process?.Dispose();
        _data.Delete(recursive: true);
    }
}

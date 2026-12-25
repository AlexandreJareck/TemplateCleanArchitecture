using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;
using Template.Application.Interfaces;
using Template.Application.Interfaces.Files;
using Template.Infrastructure.Files;

namespace Template.Integration.Tests.Files;

/// <summary>
/// The <c>clamd</c> protocol against a loopback server (FIL-006): only a clean answer lets a file through. Real ClamAV is
/// covered by the opt-in ClamAv suite.
/// </summary>
public sealed class ClamAvProtocolTests
{
    private static readonly DateTime Now = new(2026, 12, 25, 12, 0, 0, DateTimeKind.Utc);
    private readonly InMemoryFileStorage storage = new();

    [Theory]
    [InlineData("stream: OK\0", MalwareScanVerdict.Clean)]
    [InlineData("stream: Win.Test.EICAR_HDB-1 FOUND\0", MalwareScanVerdict.Infected)]
    public async Task T_FIL_006_h_TheWholeFileIsSent_AndTheVerdictIsRead(string reply, MalwareScanVerdict verdict)
    {
        using var server = new FakeClamd(reply);
        var content = Enumerable.Range(0, 200_000).Select(index => (byte)index).ToArray();

        (await Scanner(server.Port).ScanAsync(await StoreAsync(content), "text/csv", CancellationToken.None)).ShouldBe(verdict);

        server.Command.ShouldBe("zINSTREAM\0");
        server.Received.ToArray().ShouldBe(content);
    }

    [Theory]
    [InlineData("INSTREAM size limit exceeded. ERROR\0")]
    [InlineData("stream: OK and more\0")]
    [InlineData("")]
    public async Task T_FIL_006_i_AnyOtherAnswer_IsAFailure(string reply)
    {
        using var server = new FakeClamd(reply);
        var file = await StoreAsync("synthetic"u8.ToArray());

        await Should.ThrowAsync<MalwareScannerUnavailableException>(() => Scanner(server.Port).ScanAsync(file, "text/csv", CancellationToken.None));
    }

    [Fact]
    public async Task T_FIL_006_j_AnAbsentOrSilentScanner_IsUnavailable_WithinTheTimeout_AndCancellationIsKept()
    {
        var file = await StoreAsync("synthetic"u8.ToArray());
        using var silent = new FakeClamd(reply: null);

        await Should.ThrowAsync<MalwareScannerUnavailableException>(() => Scanner(silent.Port, 300).ScanAsync(file, "text/csv", CancellationToken.None));
        (await Scanner(silent.Port, 300).GetStateAsync(CancellationToken.None)).ShouldBe(MalwareScannerState.Unreachable);
        using var cancelled = new CancellationTokenSource(100);
        await Should.ThrowAsync<OperationCanceledException>(() => Scanner(silent.Port).ScanAsync(file, "text/csv", cancelled.Token));

        silent.Dispose();
        await Should.ThrowAsync<MalwareScannerUnavailableException>(() => Scanner(silent.Port).ScanAsync(file, "text/csv", CancellationToken.None));
        await Should.ThrowAsync<FileStorageUnavailableException>(() => Scanner(silent.Port).ScanAsync(Guid.NewGuid(), "text/csv", CancellationToken.None));
    }

    [Theory]
    [InlineData("ClamAV 1.4.7/27849/Thu Dec 24 09:24:44 2026\0", MalwareScannerState.Ready)]
    [InlineData("ClamAV 1.4.7/27800/Sat Dec  5 09:24:44 2026\0", MalwareScannerState.OutdatedSignatures)]
    [InlineData("ClamAV 1.4.7\0", MalwareScannerState.OutdatedSignatures)]
    public async Task T_FIL_006_k_TheStateFollowsTheDateOfTheSignatures(string reply, MalwareScannerState state)
    {
        using var server = new FakeClamd(reply);

        (await Scanner(server.Port).GetStateAsync(CancellationToken.None)).ShouldBe(state);

        server.Command.ShouldBe("zVERSION\0");
    }

    [Fact]
    public void T_FIL_006_l_Registration_SelectsTheScanner_AndValidatesOptions()
    {
        Resolve(("Enabled", "false")).GetRequiredService<IMalwareScanner>().ShouldBeOfType<NoOpMalwareScanner>();
        var enabled = Resolve(("Enabled", "true"), ("Host", "antivirus"));
        enabled.GetRequiredService<IMalwareScanner>().ShouldBeOfType<ClamAvMalwareScanner>();
        enabled.GetRequiredService<IMalwareScannerProbe>().ShouldBeSameAs(enabled.GetRequiredService<IMalwareScanner>());
        foreach (var (key, value) in new[] { ("Host", ""), ("Port", "0"), ("Timeout", "00:06:00"), ("MaxSignatureAge", "00:00:00") })
            Should.Throw<OptionsValidationException>(() => Resolve(("Enabled", "true"), ("Host", "antivirus"), (key, value))
                .GetRequiredService<IOptions<MalwareScanSettings>>().Value, key);
    }

    private static ServiceProvider Resolve(params (string Key, string Value)[] values)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection().Build();
        foreach (var (key, value) in values)
            configuration[$"MalwareScanSettings:{key}"] = value;
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IClock>(new Clock());
        services.AddFilesInfrastructure(configuration, useInMemoryStorage: true);
        return services.BuildServiceProvider();
    }

    private ClamAvMalwareScanner Scanner(int port, int timeoutMilliseconds = 10_000) => new(
        storage, new Clock(),
        Options.Create(new MalwareScanSettings { Enabled = true, Host = "127.0.0.1", Port = port, Timeout = TimeSpan.FromMilliseconds(timeoutMilliseconds) }),
        NullLogger<ClamAvMalwareScanner>.Instance);

    private async Task<Guid> StoreAsync(byte[] content)
    {
        var id = Guid.NewGuid();
        await storage.WriteAsync(id, new MemoryStream(content), "text/csv", content.Length, CancellationToken.None);
        return id;
    }

    private sealed class Clock : IClock
    {
        public DateTime UtcNow => Now;
    }

    /// <summary>Answers every connection with one reply, or never when it is <c>null</c>.</summary>
    private sealed class FakeClamd : IDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly string? reply;

        public FakeClamd(string? reply)
        {
            this.reply = reply;
            listener.Start();
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            _ = AcceptAsync();
        }

        public int Port { get; }

        public string Command { get; private set; } = string.Empty;

        public MemoryStream Received { get; } = new();

        public void Dispose() => listener.Dispose();

        private async Task AcceptAsync()
        {
            try
            {
                while (true)
                {
                    using var client = await listener.AcceptTcpClientAsync();
                    await using var stream = client.GetStream();
                    var command = new StringBuilder();
                    var one = new byte[1];
                    do
                    {
                        await stream.ReadExactlyAsync(one);
                        command.Append((char)one[0]);
                    }
                    while (one[0] != 0);
                    Command = command.ToString();
                    if (Command.Contains("INSTREAM"))
                        await ReadChunksAsync(stream);
                    if (reply is null)
                        await stream.ReadExactlyAsync(one); // until the client gives up
                    else
                        await stream.WriteAsync(Encoding.ASCII.GetBytes(reply));
                }
            }
            catch (Exception exception) when (exception is SocketException or IOException or ObjectDisposedException or InvalidOperationException)
            {
                // The test ended or dropped the connection.
            }
        }

        private async Task ReadChunksAsync(Stream stream)
        {
            var size = new byte[sizeof(int)];
            while (true)
            {
                await stream.ReadExactlyAsync(size);
                var chunk = new byte[BinaryPrimitives.ReadInt32BigEndian(size)];
                if (chunk.Length == 0)
                    return;
                await stream.ReadExactlyAsync(chunk);
                Received.Write(chunk);
            }
        }
    }
}

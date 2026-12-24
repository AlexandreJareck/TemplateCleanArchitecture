using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Template.Integration.Tests.Email;

/// <summary>
/// Loopback SMTP server that records the received messages. <see cref="Replies"/> replaces the answer of a command
/// (<c>EHLO</c>, <c>RCPT</c>, <c>DATA</c>, <c>.</c>, <c>QUIT</c>...); an empty answer drops the connection.
/// </summary>
public sealed class FakeSmtpServer : IAsyncDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource stop = new();
    private readonly Task loop;

    public FakeSmtpServer()
    {
        listener.Start();
        loop = AcceptAsync();
    }

    public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;
    public ConcurrentQueue<string> Messages { get; } = new();
    public ConcurrentQueue<string> Commands { get; } = new();
    public Dictionary<string, string> Replies { get; } = new(StringComparer.OrdinalIgnoreCase);
    public TimeSpan GreetingDelay { get; set; }

    public async ValueTask DisposeAsync()
    {
        await stop.CancelAsync();
        listener.Stop();
        await loop;
        stop.Dispose();
    }

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
            {
                using var client = await listener.AcceptTcpClientAsync(stop.Token);
                try
                {
                    await ServeAsync(client);
                }
                catch (IOException)
                {
                    // The client gave up.
                }
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException or SocketException)
        {
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        await using var stream = client.GetStream();
        using var reader = new StreamReader(stream, Encoding.UTF8);
        await using var writer = new StreamWriter(stream, new UTF8Encoding(false)) { NewLine = "\r\n", AutoFlush = true };
        await Task.Delay(GreetingDelay, stop.Token);
        await writer.WriteLineAsync("220 loopback test server");
        while (await reader.ReadLineAsync(stop.Token) is { } line)
        {
            Commands.Enqueue(line);
            var verb = line.Split(' ')[0];
            if (!await AnswerAsync(verb, verb.ToUpperInvariant() switch
                {
                    "EHLO" => "250 loopback",
                    "DATA" => "354 go ahead",
                    "QUIT" => "221 bye",
                    _ => "250 ok"
                }))
                return;
            if (verb == "QUIT")
                return;
            if (verb != "DATA" || Replies.ContainsKey("DATA"))
                continue;
            var message = new StringBuilder();
            while (await reader.ReadLineAsync(stop.Token) is { } content && content != ".")
                message.Append(content).Append('\n');
            Messages.Enqueue(message.ToString());
            if (!await AnswerAsync(".", "250 queued"))
                return;
        }

        async Task<bool> AnswerAsync(string verb, string normal)
        {
            var reply = Replies.GetValueOrDefault(verb, normal);
            if (reply.Length > 0)
                await writer.WriteLineAsync(reply);
            return reply.Length > 0;
        }
    }
}

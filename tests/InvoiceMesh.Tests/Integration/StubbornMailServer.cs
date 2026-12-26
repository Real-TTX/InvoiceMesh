using System.Net;
using System.Net.Sockets;
using System.Text;

namespace InvoiceMesh.Tests.Integration;

/// <summary>
/// A mail server that takes any sign-in and answers a mail that is put into a folder the way a test wants: with "OK", with a refusal, or by hanging up. The real ones the tests use never refuse a
/// single mail.
/// </summary>
internal sealed class StubbornMailServer : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);

    private readonly CancellationTokenSource _stop = new();

    private readonly Task _serving;

    /// <summary>The answer to a mail, given its text: null hangs up, "" takes it and hangs up.</summary>
    public Func<string, string?> Answer { get; set; } = _ => "OK";

    /// <summary>The unread mails of the inbox.</summary>
    public List<string> Inbox { get; } = [];

    /// <summary>The mails that were taken: they lie in every other folder.</summary>
    public List<string> Taken { get; } = [];

    /// <summary>How many were offered, taken or not.</summary>
    public int Offered { get; private set; }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public StubbornMailServer()
    {
        _listener.Start();
        _serving = ServeAsync();
    }

    private async Task ServeAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                using var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                await TalkAsync(client.GetStream());
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException)
            {
                // the next one
            }
        }
    }

    private async Task TalkAsync(NetworkStream stream)
    {
        Task SayAsync(string line) => stream.WriteAsync(Encoding.UTF8.GetBytes(line + "\r\n"), _stop.Token).AsTask();
        var folder = Taken;
        await SayAsync("* OK [CAPABILITY IMAP4rev1] ready");
        while (await LineAsync(stream) is { } line)
        {
            var parts = line.Split(' ');
            var (tag, command) = (parts[0], parts[1].ToUpperInvariant());
            if (command == "UID")
            {
                command = parts[2].ToUpperInvariant();
            }

            switch (command)
            {
                case "CAPABILITY":
                    await SayAsync("* CAPABILITY IMAP4rev1");
                    break;
                case "LIST":
                    var name = parts[^1].Trim('"');
                    await SayAsync($"* LIST () \"/\" \"{(name == "%" ? "INBOX" : name)}\"");
                    break;
                case "SELECT":
                    folder = parts[2].Trim('"') == "INBOX" ? Inbox : Taken;
                    await SayAsync($"* {folder.Count} EXISTS\r\n* 0 RECENT\r\n* FLAGS (\\Seen)\r\n* OK [UIDVALIDITY 1] ok\r\n* OK [UIDNEXT {folder.Count + 1}] ok");
                    break;
                case "SEARCH":
                    await SayAsync($"* SEARCH {string.Join(' ', Enumerable.Range(1, folder.Count))}".TrimEnd());
                    break;
                case "FETCH" when line.Contains("BODY", StringComparison.OrdinalIgnoreCase):
                    var one = int.Parse(parts[3], System.Globalization.CultureInfo.InvariantCulture);
                    await SayAsync($"* {one} FETCH (UID {one} BODY[] {{{Encoding.UTF8.GetByteCount(folder[one - 1])}}}\r\n{folder[one - 1]})");
                    break;
                case "FETCH":
                    for (var i = 0; i < folder.Count; i++)
                    {
                        var known = MimeKit.MimeMessage.Load(new MemoryStream(Encoding.UTF8.GetBytes(folder[i])));
                        var subject = known.Subject is { } about && about.All(char.IsAscii) ? $"\"{about}\"" : "NIL";
                        await SayAsync($"* {i + 1} FETCH (UID {i + 1} ENVELOPE (NIL {subject} NIL NIL NIL NIL NIL NIL NIL \"<{known.MessageId}>\"))");
                    }

                    // Somebody else flags two other mails at the same time, and a server may say so whoever is listening.
                    await SayAsync("* 90 FETCH (FLAGS (\\Seen \\Flagged))\r\n* 91 FETCH (UID 91 FLAGS (\\Seen))");
                    break;
                case "APPEND":
                    var size = int.Parse(line[(line.LastIndexOf('{') + 1)..^1], System.Globalization.CultureInfo.InvariantCulture);
                    await SayAsync("+ go on");
                    var mail = new byte[size + 2];
                    await stream.ReadExactlyAsync(mail, _stop.Token);
                    var text = Encoding.UTF8.GetString(mail);
                    Offered++;
                    if (Answer(text) is not { } answer)
                    {
                        return;
                    }

                    if (answer is "OK" or "")
                    {
                        Taken.Add(text);
                    }

                    if (answer.Length == 0)
                    {
                        return;
                    }

                    await SayAsync($"{tag} {answer}");
                    continue;
            }

            await SayAsync(command == "SELECT" ? $"{tag} OK [READ-WRITE] done" : $"{tag} OK done");
            if (command == "LOGOUT")
            {
                return;
            }
        }
    }

    private async Task<string?> LineAsync(NetworkStream stream)
    {
        var line = new List<byte>();
        var one = new byte[1];
        while (await stream.ReadAsync(one, _stop.Token) == 1)
        {
            if (one[0] == '\n')
            {
                return Encoding.UTF8.GetString([.. line]).TrimEnd('\r');
            }

            line.Add(one[0]);
        }

        return null;
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
        await _serving;
        _stop.Dispose();
    }
}

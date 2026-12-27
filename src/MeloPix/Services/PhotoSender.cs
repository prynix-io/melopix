using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace MeloPix.Services;

/// <summary>A file on its way to the phone, under the name the phone's page gives it.</summary>
public sealed record OutgoingPhoto(string Name, PhotoContent Content, DateTimeOffset Taken);

/// <summary>A network the phone may be on together with this PC.</summary>
public sealed record PhoneNetwork(string Name, IPAddress Address);

/// <summary>
/// A small web page for the phone. Nothing but its share sheet can put files into the Library without an app on the phone.
/// Only someone with the secret in the address gets an answer, only the listed files are given out, and nothing is taken in.
/// </summary>
public sealed class PhotoSender : IDisposable
{
    public const int UsualPort = 8766;
    private const int LongestRequest = 16_000;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

    private enum State { Left, Saved, Skipped }

    private readonly IReadOnlyList<OutgoingPhoto> _photos;
    private readonly X509Certificate2 _certificate;
    private readonly Action<string> _log;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly State[] _states;
    private readonly string _secret = RandomNumberGenerator.GetHexString(20, lowercase: true);

    /// <summary>The phone asked for the page. Raised on another thread, like the others.</summary>
    public event Action? Opened;
    public event Action<IReadOnlyList<int>>? Saved;
    /// <summary>Files the phone does not take, or that are gone from the PC.</summary>
    public event Action<IReadOnlyList<int>>? Skipped;

    /// <summary>Listens on every address, because the PC can move from the cable to Wi-Fi while it sends.</summary>
    public PhotoSender(IReadOnlyList<OutgoingPhoto> photos, X509Certificate2 certificate, Action<string> log, IPAddress? listen = null, int port = UsualPort)
    {
        (_photos, _certificate, _log, _states) = (photos, certificate, log, new State[photos.Count]);
        try { _listener = Listen(listen ?? IPAddress.Any, port); }
        // Another program has it, or a second copy of this one is sending.
        catch (SocketException) when (port != 0) { _listener = Listen(listen ?? IPAddress.Any, 0); }
        _ = AcceptAsync();
    }

    private static TcpListener Listen(IPAddress address, int port)
    {
        var listener = new TcpListener(address, port);
        listener.Start();
        return listener;
    }

    public string Address(IPAddress pc) => $"https://{pc}:{((IPEndPoint)_listener.LocalEndpoint).Port}/{_secret}/";

    /// <summary>The networks with a way out, which leaves out the inner ones of virtual machines. The cable to the phone comes first.</summary>
    public static IReadOnlyList<PhoneNetwork> Networks()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback
                    && n.GetIPProperties().GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)))
                .Select(n => (Network: n, IsCable: n.Description.Contains("Apple Mobile Device", StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(n => n.IsCable).ThenByDescending(n => n.Network.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
                .SelectMany(n => n.Network.GetIPProperties().UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                    .Select(a => new PhoneNetwork(n.IsCable ? "USB cable (Personal Hotspot)" : n.Network.Name, a.Address)))
                .ToList();
        }
        catch (NetworkInformationException) { return []; }
    }

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
            {
                TcpClient client = await _listener.AcceptTcpClientAsync(_stop.Token);
                _ = Task.Run(() => ServeAsync(client));
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException or InvalidOperationException) { /* Stopped. */ }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using (client)
            try
            {
                using var patience = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                patience.CancelAfter(Patience);
                await using var stream = new SslStream(client.GetStream());
                await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = _certificate }, patience.Token);
                if (await RequestAsync(stream, patience.Token) is { } path) await AnswerAsync(stream, path, _stop.Token);
            }
            // The phone breaks off when its page is closed, and before the user has accepted the certificate.
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or AuthenticationException or ObjectDisposedException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                if (!_stop.IsCancellationRequested) _log($"photo page: {ex.GetType().Name}: {ex.Message}");
            }
    }

    /// <summary>The path that was asked for, or null when this is not a request for one.</summary>
    private static async Task<string?> RequestAsync(Stream stream, CancellationToken stop)
    {
        var request = new StringBuilder();
        var buffer = new byte[4096];
        while (true)
        {
            int read = await stream.ReadAsync(buffer, stop);
            if (read == 0 || request.Length > LongestRequest) return null;
            request.Append(Encoding.ASCII.GetString(buffer, 0, read));
            string text = request.ToString();
            if (text.Contains("\r\n\r\n")) return text.Split("\r\n")[0].Split(' ') is ["GET", var path, _] ? path : null;
        }
    }

    private async Task AnswerAsync(Stream stream, string path, CancellationToken stop)
    {
        string start = $"/{_secret}/";
        string what = path.StartsWith(start, StringComparison.Ordinal) ? path[start.Length..] : "?";
        if (what == "")
        {
            await using Stream page = typeof(PhotoSender).Assembly.GetManifestResourceStream("PhonePage.html")!;
            await HeadAsync(stream, "200 OK", "text/html; charset=utf-8", page.Length, stop);
            await page.CopyToAsync(stream, stop);
            Opened?.Invoke();
        }
        else if (what == "list")
        {
            byte[] list;
            lock (_states)
                list = JsonSerializer.SerializeToUtf8Bytes(new
                {
                    total = _photos.Count, saved = _states.Count(s => s == State.Saved), skipped = _states.Count(s => s == State.Skipped),
                    left = _photos.Select((p, id) => new { id, name = p.Name, size = p.Content.Length, type = PhotoKinds.Type(p.Name), taken = p.Taken.ToUnixTimeMilliseconds() })
                        .Where(p => _states[p.id] == State.Left),
                });
            await HeadAsync(stream, "200 OK", "application/json", list.Length, stop);
            await stream.WriteAsync(list, stop);
        }
        else if (what.StartsWith("file/", StringComparison.Ordinal) && int.TryParse(what[5..], out int id) && id >= 0 && id < _photos.Count)
        {
            FileStream file;
            try { file = _photos[id].Content.Open(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log($"photo {id} can't be read: {ex.Message}");
                await HeadAsync(stream, "404 Not Found", "text/plain", 0, stop);
                return;
            }
            await using (file)
            {
                await HeadAsync(stream, "200 OK", PhotoKinds.Type(_photos[id].Name), _photos[id].Content.Length, stop);
                await _photos[id].Content.WriteAsync(file, stream, stop);
            }
        }
        else if (what.StartsWith("saved?", StringComparison.Ordinal)) await MarkAsync(what[6..], State.Saved, Saved);
        else if (what.StartsWith("skipped?", StringComparison.Ordinal)) await MarkAsync(what[8..], State.Skipped, Skipped);
        else await HeadAsync(stream, "404 Not Found", "text/plain", 0, stop);

        async Task MarkAsync(string ids, State state, Action<IReadOnlyList<int>>? tell)
        {
            var marked = new List<int>();
            lock (_states)
                foreach (string part in ids.Split(','))
                    // The page asks again when it got no answer; that must not count twice.
                    if (int.TryParse(part, out int i) && i >= 0 && i < _states.Length && _states[i] == State.Left)
                    {
                        _states[i] = state;
                        marked.Add(i);
                    }
            await HeadAsync(stream, "200 OK", "text/plain", 0, stop);
            if (marked.Count > 0) tell?.Invoke(marked);
        }
    }

    private static async Task HeadAsync(Stream stream, string status, string type, long length, CancellationToken stop) =>
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: {type}\r\nContent-Length: {length}\r\n"
            + "Cache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nX-Content-Type-Options: nosniff\r\nConnection: close\r\n\r\n"), stop);

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
    }
}

/// <summary>The kinds of files the Photos app takes.</summary>
public static class PhotoKinds
{
    private static readonly Dictionary<string, string> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".heic"] = "image/heic", [".heif"] = "image/heif", [".png"] = "image/png", [".gif"] = "image/gif",
        [".webp"] = "image/webp", [".tif"] = "image/tiff", [".tiff"] = "image/tiff", [".dng"] = "image/x-adobe-dng",
        [".mov"] = "video/quicktime", [".mp4"] = "video/mp4", [".m4v"] = "video/x-m4v",
    };

    public static bool Fits(string path) => Types.ContainsKey(Path.GetExtension(path));
    public static string Type(string name) => Types.GetValueOrDefault(Path.GetExtension(name), "application/octet-stream");
}

/// <summary>
/// Safari lets a page save files only over https. No authority vouches for a PC at home, so this one vouches for itself and
/// Safari warns. It is kept, so that the phone meets the same one each time.
/// </summary>
public static class PhotoCertificate
{
    public static X509Certificate2 Get(string? path, Action<string> log)
    {
        if (path is not null && File.Exists(path))
            try
            {
                X509Certificate2 kept = X509CertificateLoader.LoadPkcs12FromFile(path, null);
                if (kept.NotAfter > DateTime.Now.AddDays(7) && kept.HasPrivateKey) return kept;
                kept.Dispose();
            }
            catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException) { log($"the certificate can't be read: {ex.Message}"); }

        using RSA key = RSA.Create(2048);
        var request = new CertificateRequest("CN=MeloPix on this PC", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        // It can only stand for a server, never vouch for other certificates.
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("iphone-transfer.local");
        request.CertificateExtensions.Add(names.Build());
        using X509Certificate2 made = request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddYears(1));
        byte[] bytes = made.Export(X509ContentType.Pfx);
        if (path is not null)
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, bytes);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log($"the certificate can't be kept: {ex.Message}"); }
        // Windows can only use the key once it went through this format.
        return X509CertificateLoader.LoadPkcs12(bytes, null);
    }
}

using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Xml.Linq;

namespace Sim;

// Only HTTP/1.1 origin-form requests with a known content length are used by the drivers.
internal abstract class RobotHttp : Protocol
{
    protected sealed record Request(string Method, string Target, Dictionary<string, string> Headers, string Body)
    {
        public string Path => Uri.UnescapeDataString(Target.Split('?')[0]);
        public string Header(string name) => Headers.GetValueOrDefault(name, "");
        public static IEnumerable<KeyValuePair<string, string>> Parse(string text)
        {
            foreach (var item in text.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = item.Split('=', 2);
                if (parts.Length == 2) yield return new(WebUtility.UrlDecode(parts[0]), WebUtility.UrlDecode(parts[1]));
            }
        }
    }

    protected static async ValueTask Reply(Stream stream, int code, XElement? xml, CancellationToken ct,
        string extra = "", string contentType = "application/xml")
    {
        string reason = code switch
        {
            200 => "OK",
            201 => "Created",
            204 => "No Content",
            400 => "Bad Request",
            401 => "Unauthorized",
            403 => "Forbidden",
            404 => "Not Found",
            _ => "Error"
        };
        byte[] payload = xml == null ? [] : Encoding.UTF8.GetBytes(xml.ToString(SaveOptions.DisableFormatting));
        string prefix = $"HTTP/1.1 {code} {reason}\r\n{extra}Content-Type: {contentType}; charset=utf-8\r\nContent-Length: {payload.Length}\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(prefix), ct);
        if (payload.Length > 0) await stream.WriteAsync(payload, ct);
        await stream.FlushAsync(ct);
    }

    protected abstract Task<bool> Respond(Device d, Stream stream, Request request, CancellationToken ct);

    internal static X509Certificate2 Certificate(Device d)
    {
        string pfx = RobotProtocols.Option(d, "pfx");
        if (pfx.Length > 0)
            return new X509Certificate2(pfx, RobotProtocols.Option(d, "password"), X509KeyStorageFlags.UserKeySet);

        using RSA key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        names.AddIpAddress(IPAddress.Loopback);
        if (IPAddress.TryParse(d.Host, out var address) && !address.Equals(IPAddress.Loopback)) names.AddIpAddress(address);
        request.CertificateExtensions.Add(names.Build());
        d.Log("已使用临时自签名证书。需验证 TLS 的客户端请配置 pfx=文件路径;password=证书密码");
        // Windows Schannel needs a temporary key container, an ephemeral RSA handle cannot be used as a server credential.
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
        string password = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        return new X509Certificate2(cert.Export(X509ContentType.Pfx, password), password, X509KeyStorageFlags.UserKeySet);
    }

    public override async Task ServeAsync(Device d, Stream stream, CancellationToken ct)
    {
        bool tls = d.Index == 41 || d.Index == 52 && RobotProtocols.IsOn(RobotProtocols.Option(d, "tls"));
        using var cert = tls ? Certificate(d) : null;
        using var ssl = tls ? new SslStream(stream, true) : null;
        if (ssl != null)
        {
            await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = cert }, ct);
            stream = ssl;
        }
        using var http = new BufferedStream(stream);
        while (true)
        {
            string head = await RobotProtocols.ReadUntil(http, "\r\n\r\n", ct, 32768);
            string[] lines = head.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
            string[] start = lines[0].Split(' ');
            Dictionary<string, string> headers = new(StringComparer.OrdinalIgnoreCase);
            foreach (var line in lines.Skip(1))
            {
                int i = line.IndexOf(':');
                if (i > 0) headers[line[..i]] = line[(i + 1)..].Trim();
            }
            int size = int.Parse(headers.GetValueOrDefault("Content-Length", "0"), CultureInfo.InvariantCulture);
            if (start.Length != 3 || size is < 0 or > 1048576 || headers.ContainsKey("Transfer-Encoding"))
            {
                await Reply(http, 400, null, ct);
                return;
            }
            var request = new Request(start[0], start[1], headers, Encoding.UTF8.GetString(await Wire.ReadAsync(http, size, ct)));
            if (!await Respond(d, http, request, ct) || request.Header("Connection").Equals("close", StringComparison.OrdinalIgnoreCase))
                return;
        }
    }
}

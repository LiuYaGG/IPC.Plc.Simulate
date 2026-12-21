using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Sim;

internal sealed class AbbRobot(bool v2) : RobotHttp
{
    private readonly string nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
    private readonly string cookie = "ABBCX=" + Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
    private int group;
    private readonly ConcurrentDictionary<string, string[]> subscriptions = new();
    private static readonly XNamespace X = "http://www.w3.org/1999/xhtml";

    public override void Seed(Device d)
    {
        d.Add("STATE", "String", "motoron");
        d.Add("MODE", "String", "AUTO");
        d.Add("EXECUTION", "String", "running");
        d.Add("IO/Local/DRV_1/diReady", "Bool", "true");
        d.Add("RAPID/T_ROB1/MainModule/count", "Int32", "42");
        d.Add("RAPID/T_ROB1/MainModule/value", "Double", "12.5");
        d.Add("RAPID/T_ROB1/MainModule/name", "String", "WELD_A");
        d.Add("ELOG/0/LATEST/Code", "Int32", "10010");
        d.Add("ELOG/0/LATEST/Title", "String", "Motors on");
    }

    private bool Auth(Device d, Request request)
    {
        if (request.Header("Cookie").Split(';', StringSplitOptions.TrimEntries).Contains(cookie)) return true;
        string auth = request.Header("Authorization");
        string user = RobotProtocols.Option(d, "user", "Default User");
        string pass = RobotProtocols.Option(d, "pass", "robotics");
        if (v2) return auth == "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(user + ":" + pass));
        if (!auth.StartsWith("Digest ", StringComparison.OrdinalIgnoreCase)) return false;
        var args = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in Regex.Matches(auth[7..], @"(\w+)=(?:""([^""]*)""|([^, ]+))"))
            args[m.Groups[1].Value] = m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value;
        string Key(string key) => args.GetValueOrDefault(key, "");
        if (Key("username") != user || Key("nonce") != nonce || Key("uri") != request.Target || Key("qop") != "auth")
            return false;
        static string Md5(string s) => Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();
        string a = Md5($"{user}:IPC-RWS:{pass}"), b = Md5(request.Method + ":" + request.Target);
        return Key("response") == Md5($"{a}:{nonce}:{Key("nc")}:{Key("cnonce")}:auth:{b}");
    }

    private static (string Key, string Field) Resource(string path)
    {
        path = Uri.UnescapeDataString(path.Split(';')[0]);
        return path switch
        {
            "/rw/panel/ctrlstate" or "/rw/panel/ctrl-state" => ("STATE", "ctrlstate"),
            "/rw/panel/opmode" => ("MODE", "opmode"),
            "/rw/rapid/execution" => ("EXECUTION", "ctrlexecstate"),
            _ when path.StartsWith("/rw/iosystem/signals/", StringComparison.Ordinal) => ("IO/" + path["/rw/iosystem/signals/".Length..], "lvalue"),
            _ when path.StartsWith("/rw/rapid/symbol/data/", StringComparison.Ordinal) => (path["/rw/rapid/symbol/data/".Length..], "value"),
            _ when path.StartsWith("/rw/rapid/symbol/", StringComparison.Ordinal) && path.EndsWith("/data", StringComparison.Ordinal) =>
                (path["/rw/rapid/symbol/".Length..^5], "value"),
            _ => ("", "")
        };
    }

    private static XElement Page(object content) => new(X + "html", new XElement(X + "body", new XElement(X + "ul", content)));
    private static XElement Span(string name, string text) => new(X + "span", new XAttribute("class", name), text);
    private static XElement? Value(Device d, string path)
    {
        var (key, field) = Resource(path);
        if (d.Find(key) is not { } point) return null;
        string value = point.Value;
        if (point.Type == "Bool" && field == "lvalue") value = RobotProtocols.IsOn(value) ? "1" : "0";
        if (point.Type == "String" && field == "value") value = "\"" + value + "\"";
        return new XElement(X + "li", new XElement(X + "a", new XAttribute("rel", "self"), new XAttribute("href", path)), Span(field, value));
    }

    private static XElement Event(Device d, Request request)
    {
        var path = request.Path.Split('/');
        string key = "ELOG/" + path[3] + "/";
        if (request.Target.EndsWith("?resource=count", StringComparison.Ordinal)) return Span("numevts", d.Get(key + "COUNT", "1"));
        string seq = path.Length > 4 ? path[4] : d.Get(key + "LATEST/Sequence", "1");
        string Get(string field, string fallback = "") => d.Get(key + seq + "/" + field, d.Get(key + "LATEST/" + field, fallback));
        return new XElement(X + "li", new XAttribute("class", "elog-message-li"), new XAttribute("title", "/rw/elog/" + path[3] + "/" + seq),
            Span("code", Get("Code", "0")), Span("msgtype", Get("Type", "1")), Span("tstamp", Get("Time", DateTime.UtcNow.ToString("O"))),
            Span("srcname", Get("Source", "Robot")), Span("title", Get("Title")), Span("desc", Get("Description")),
            Span("conseqs", Get("Consequences")), Span("causes", Get("Causes")), Span("actions", Get("Actions")));
    }

    protected override async Task<bool> Respond(Device d, Stream stream, Request req, CancellationToken ct)
    {
        if (!Auth(d, req))
        {
            var challenge = v2 ? "Basic realm=\"IPC-RWS\"" : $"Digest realm=\"IPC-RWS\", nonce=\"{nonce}\", algorithm=MD5, qop=\"auth\"";
            await Reply(stream, 401, null, ct, "WWW-Authenticate: " + challenge + "\r\n");
            return true;
        }
        string path = req.Path;
        string headers = "Set-Cookie: " + cookie + "; Path=/; HttpOnly\r\n";
        int code = 200;
        XElement? xml = null;
        if (req.Method == "POST" && path == "/subscription")
        {
            string[] resources = Request.Parse(req.Body).Where(kv => int.TryParse(kv.Key, out _)).Select(kv => kv.Value).ToArray();
            if (resources.Length is 0 or > 1000 || subscriptions.Count >= 256) code = 400;
            else
            {
                string id = Interlocked.Increment(ref group).ToString(CultureInfo.InvariantCulture);
                subscriptions[id] = resources;
                code = 201;
                headers += $"Location: /poll/{id}\r\n";
                lock (d.Sync) xml = Page(resources.Select(p => Value(d, p)));
            }
        }
        else if (req.Method == "DELETE" && path.StartsWith("/subscription/", StringComparison.Ordinal))
        {
            subscriptions.TryRemove(path[14..], out _);
            code = 204;
        }
        else if (path.StartsWith("/poll/", StringComparison.Ordinal) && subscriptions.TryGetValue(path[6..], out var paths))
        {
            string protocol = v2 ? "rws_subscription" : "robapi2_subscription";
            string key = req.Header("Sec-WebSocket-Key");
            string accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
            string handshake = $"HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: {accept}\r\nSec-WebSocket-Protocol: {protocol}\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(handshake), ct);
            await stream.FlushAsync(ct);
            using var ws = WebSocket.CreateFromStream(stream, true, protocol, Timeout.InfiniteTimeSpan);
            try
            {
                while (subscriptions.ContainsKey(path[6..]))
                {
                    byte[] body;
                    lock (d.Sync) body = Encoding.UTF8.GetBytes(Page(paths.Select(p => Value(d, p))).ToString(SaveOptions.DisableFormatting));
                    await ws.SendAsync(body, WebSocketMessageType.Text, true, ct);
                    await stream.FlushAsync(ct);
                    await Task.Delay(Math.Max(1, d.Interval), ct);
                }
            }
            finally { subscriptions.TryRemove(path[6..], out _); }
            return false;
        }
        else if (req.Method == "GET")
        {
            lock (d.Sync)
            {
                var item = path.StartsWith("/rw/elog/", StringComparison.Ordinal) ? Event(d, req) : Value(d, path);
                if (item != null) xml = Page(item);
                else code = 404;
            }
        }
        else if (req.Method == "POST" && Resource(path) is (var address, "value") && address.StartsWith("RAPID/", StringComparison.Ordinal))
        {
            string? value = Request.Parse(req.Body).FirstOrDefault(kv => kv.Key == "value").Value;
            if (value == null) code = 400;
            else
            {
                lock (d.Sync)
                {
                    if (d.Find(address) is not { } point) code = 404;
                    else
                    {
                        try
                        {
                            string text = value.Trim('"');
                            _ = Codec.Encode(point.Type, text);
                            d.Set(address, text);
                            code = 204;
                        }
                        catch (Exception ex) when (ex is FormatException or OverflowException) { code = 400; }
                    }
                }
            }
        }
        else code = 403;
        await Reply(stream, code, xml, ct, headers, v2 ? "application/xhtml+xml;v=2.0" : "application/xhtml+xml");
        return true;
    }
}

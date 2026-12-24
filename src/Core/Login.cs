using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Web;

namespace Terrakube;

public sealed class Session(string token, DateTimeOffset expires)
{
    public string Token { get; } = token;
    public DateTimeOffset Expires { get; } = expires;
}

public static class Login
{
    static string Url64(byte[] data) => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    public static string Challenge(string verifier) => Url64(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    public static async Task<Session> Start(string address, Action<string> launch, CancellationToken cancellation, HttpMessageHandler? handler = null)
    {
        var endpoint = Api.Endpoint(address);
        var origin = new Uri(endpoint).GetLeftPart(UriPartial.Authority);
        using var api = new Api(endpoint, handler: handler);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(TimeSpan.FromMinutes(10));
        var ct = limit.Token;
        const string discovery = "/.well-known/terraform.json";
        JsonNode result;
        try { result = await api.Send(origin + discovery, null, ct); }
        catch (Problem p) when (p.Code == 404 && origin != endpoint) { result = await api.Send(endpoint + discovery, null, ct); }
        var login = result["login.v1"];
        if (login?["client"]?.ToString() != "terraform-cli" || login["authz"]?.ToString() != endpoint + "/oauth/authorize" ||
            login["token"]?.ToString() != endpoint + "/oauth/token" ||
            login["grant_types"]?.AsArray().Any(x => x?.ToString() == "authz_code") != true ||
            login["ports"] is not JsonArray { Count: 2 } ports)
            throw new Problem("Enable the Terrakube CLI login broker and verify the HTTPS API base.");
        using var listener = Listen(ports[0]!.GetValue<int>(), ports[1]!.GetValue<int>());
        var host = listener.LocalEndpoint.ToString()!;
        var redirect = "http://" + host + "/login";
        var state = Url64(RandomNumberGenerator.GetBytes(32));
        var verifier = Url64(RandomNumberGenerator.GetBytes(48));
        launch(endpoint + "/oauth/authorize?response_type=code&client_id=terraform-cli&redirect_uri=" +
            Uri.EscapeDataString(redirect) + "&state=" + state + "&code_challenge=" + Challenge(verifier) + "&code_challenge_method=S256");
        var code = await Accept(listener, host, state, ct);
        listener.Stop();
        var issued = DateTimeOffset.UtcNow;
        var grant = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = "terraform-cli",
            ["redirect_uri"] = redirect,
            ["code"] = code,
            ["code_verifier"] = verifier
        });
        var response = await api.Send(endpoint + "/oauth/token", grant, ct);
        if (!string.Equals(response["token_type"]?.ToString(), "bearer", StringComparison.OrdinalIgnoreCase) ||
           response["access_token"]?.GetValue<string>() is not { Length: > 0 } token ||
           response.Int("expires_in") is not int life || life is <= 0 or > 31536000)
            throw new Problem("Invalid login response. No credential saved.");
        return new(token, issued.AddSeconds(life));
    }

    static TcpListener Listen(int min, int max)
    {
        for (int port = Math.Max(10000, min); port <= Math.Min(max, 10010); port++)
        {
            var server = new TcpListener(IPAddress.Loopback, port);
            try { server.ExclusiveAddressUse = true; server.Start(); return server; }
            catch (SocketException) { server.Dispose(); }
        }
        throw new Problem("No supported sign-in port available (10000–10010).");
    }

    static async Task<string> Accept(TcpListener server, string host, string state, CancellationToken ct)
    {
        var buffer = new byte[16384];
        while (true)
        {
            using var client = await server.AcceptTcpClientAsync(ct);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            try
            {
                var stream = client.GetStream();
                int length = 0;
                while (length < buffer.Length)
                {
                    int n = await stream.ReadAsync(buffer.AsMemory(length), timeout.Token);
                    if (n == 0) break;
                    length += n;
                    if (buffer.AsSpan(0, length).IndexOf("\r\n\r\n"u8) >= 0) break;
                }
                var lines = Encoding.ASCII.GetString(buffer, 0, length).Split("\r\n");
                var request = lines[0].Split(' ');
                var hosts = lines.Skip(1).TakeWhile(l => l.Length > 0).Where(l => l.StartsWith("Host:", StringComparison.OrdinalIgnoreCase)).ToList();
                if (request.Length != 3 || request[0] != "GET" || !request[1].StartsWith("/login?", StringComparison.Ordinal) ||
                   hosts.Count != 1 || hosts[0][5..].Trim() != host || !lines.Contains("")) continue;
                var query = HttpUtility.ParseQueryString(request[1][7..]);
                if (query["state"] != state) continue;
                await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nConnection: close\r\n\r\nReturn to Terrakube Watch to check sign-in. You can close this tab."u8.ToArray(), timeout.Token);
                if (query["error"] != null || string.IsNullOrEmpty(query["code"])) throw new Problem("Sign-in cancelled.");
                return query["code"]!;
            }
            catch (IOException) { }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        }
    }
}

using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text.Json;

namespace Lapsus.Core.Models;

public enum ServerEndpointError
{
    None,
    Empty,
    Invalid,
    // Plain http to a host that may be out on the internet: everything typed would cross it unencrypted.
    NeedsHttps
}

public sealed record ServerTarget(Uri Root, string Model, string ApiKey);

public static class ServerEndpoint
{
    // The ".../v1" root from what a user types: "ai-box:8000", "http://10.0.0.5:8000/v1/", "https://ai.corp.com".
    public static ServerEndpointError TryParse(string? text, out Uri? root)
    {
        root = null;
        text = text?.Trim();
        if (string.IsNullOrEmpty(text))
            return ServerEndpointError.Empty;

        if (!text.Contains("://", StringComparison.Ordinal))
            text = "http://" + text;

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https")
            || uri.Query.Length > 0 || uri.Fragment.Length > 0 || uri.UserInfo.Length > 0)
            return ServerEndpointError.Invalid;

        if (uri.Scheme == "http" && !IsLocalNetwork(uri))
            return ServerEndpointError.NeedsHttps;

        var path = uri.AbsolutePath.TrimEnd('/');
        if (path.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
            path = path[..^3];

        root = new UriBuilder(uri.Scheme, uri.Host, uri.Port, path + "/v1").Uri;
        return ServerEndpointError.None;
    }

    // Loopback, a private or Tailscale address, or a name only the local network resolves.
    private static bool IsLocalNetwork(Uri uri)
    {
        if (uri.IsLoopback)
            return true;

        if (IPAddress.TryParse(uri.Host.Trim('[', ']'), out var ip))
        {
            if (ip.AddressFamily == AddressFamily.InterNetworkV6)
                return ip.IsIPv6LinkLocal || ip.IsIPv6UniqueLocal;

            var b = ip.GetAddressBytes();
            return b[0] == 10
                   || (b[0] == 172 && b[1] is >= 16 and <= 31)
                   || (b[0] == 192 && b[1] == 168)
                   || (b[0] == 169 && b[1] == 254)
                   || (b[0] == 100 && b[1] is >= 64 and <= 127);
        }

        var host = uri.Host;
        return !host.Contains('.')
               || host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
               || host.EndsWith(".lan", StringComparison.OrdinalIgnoreCase)
               || host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase)
               || host.EndsWith(".home.arpa", StringComparison.OrdinalIgnoreCase);
    }
}

public enum ServerProblem
{
    Unreachable,
    Timeout,
    Certificate,
    Unauthorized,
    NotFound,
    ModelMissing,
    Rejected,
    ServerError,
    BadAnswer
}

public sealed class ServerException(ServerProblem problem, string? detail = null, Exception? inner = null)
    : Exception(detail is null ? problem.ToString() : $"{problem}: {detail}", inner)
{
    public ServerProblem Problem { get; } = problem;

    public string? Detail { get; } = detail;
}

public static class ServerErrors
{
    private const int MaxDetail = 200;

    // From an answer that is not 2xx. vLLM, Speaches and FastAPI put the reason in error.message, error or detail.
    public static ServerException FromResponse(HttpStatusCode status, string body)
    {
        var detail = Reason(body);
        var code = (int)status;
        var aboutModel = detail is not null && detail.Contains("model", StringComparison.OrdinalIgnoreCase)
                         && (detail.Contains("not exist", StringComparison.OrdinalIgnoreCase)
                             || detail.Contains("not found", StringComparison.OrdinalIgnoreCase)
                             || detail.Contains("unknown", StringComparison.OrdinalIgnoreCase)
                             || detail.Contains("required", StringComparison.OrdinalIgnoreCase));
        var problem = code switch
        {
            401 or 403 => ServerProblem.Unauthorized,
            _ when aboutModel && code is 400 or 404 or 422 => ServerProblem.ModelMissing,
            404 or 405 => ServerProblem.NotFound,
            408 or 504 => ServerProblem.Timeout,
            >= 500 => ServerProblem.ServerError,
            _ => ServerProblem.Rejected
        };
        return new ServerException(problem, detail ?? $"HTTP {code}");
    }

    // From what HttpClient or the JSON reader threw. Call it only once the caller's own cancel is ruled out:
    // a cancel left over is HttpClient's timeout.
    public static ServerException FromException(Exception e)
    {
        switch (e)
        {
            case ServerException server:
                return server;
            case OperationCanceledException or TimeoutException:
                return new ServerException(ServerProblem.Timeout, inner: e);
            case JsonException or InvalidOperationException or KeyNotFoundException or FormatException:
                return new ServerException(ServerProblem.BadAnswer, inner: e);
            case HttpRequestException http:
                if (http.HttpRequestError == HttpRequestError.SecureConnectionError
                    || http.InnerException is AuthenticationException)
                    return new ServerException(ServerProblem.Certificate, http.InnerException?.Message, e);
                if (http.HttpRequestError is HttpRequestError.InvalidResponse or HttpRequestError.ResponseEnded
                    or HttpRequestError.HttpProtocolError)
                    return new ServerException(ServerProblem.BadAnswer, http.Message, e);
                return new ServerException(ServerProblem.Unreachable,
                    (http.InnerException as SocketException)?.SocketErrorCode.ToString() ?? http.Message, e);
            default:
                return new ServerException(ServerProblem.Unreachable, e.Message, e);
        }
    }

    private static string? Reason(string body)
    {
        body = body.Trim();
        if (body.Length == 0)
            return null;

        try
        {
            using var json = JsonDocument.Parse(body);
            var root = json.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
                foreach (var name in (string[])["error", "detail", "message"])
                    if (root.TryGetProperty(name, out var value))
                        return Cut(value.ValueKind switch
                        {
                            JsonValueKind.String => value.GetString(),
                            JsonValueKind.Object when value.TryGetProperty("message", out var m) => m.ToString(),
                            _ => value.ToString()
                        });
        }
        catch (JsonException)
        {
        }

        // An HTML error page from a proxy says nothing useful.
        return body.StartsWith('<') ? null : Cut(body);
    }

    private static string? Cut(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null
        : text.Length > MaxDetail ? text[..MaxDetail].TrimEnd() + "…" : text.Trim();
}

public static class ServerHttp
{
    // A timer may fire a little before the timeout is fully measured as gone.
    private static readonly TimeSpan TimerSlack = TimeSpan.FromMilliseconds(50);

    // Pooled connections spare a TCP/TLS handshake per word; renewed every few minutes so a moved server is found.
    // The connect timeout must stay well under the whole one (see SendAsync).
    public static HttpClient Create(TimeSpan timeout, TimeSpan connectTimeout) =>
        new(new SocketsHttpHandler
        {
            ConnectTimeout = connectTimeout,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            PooledConnectionIdleTimeout = TimeSpan.FromMinutes(1),
            AutomaticDecompression = DecompressionMethods.All,
        })
        {
            Timeout = timeout
        };

    // Sends with the server's key and returns the body of a 2xx answer. Anything else (an error answer, no
    // connection, HttpClient's own timeout) comes out as ServerException; the caller's own cancel stays a cancel.
    public static async Task<string> SendAsync(
        HttpClient http, HttpRequestMessage request, ServerTarget server, CancellationToken cancellationToken = default)
    {
        if (server.ApiKey.Length > 0)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", server.ApiKey);
        var started = Stopwatch.GetTimestamp();
        try
        {
            using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return response.IsSuccessStatusCode ? body : throw ServerErrors.FromResponse(response.StatusCode, body);
        }
        // The connect timeout cancels the same way the whole request's does, only sooner. Windows retries a refused
        // port for two seconds, past the connect timeout: a server that is down must read as unreachable, not slow.
        catch (OperationCanceledException e) when (!cancellationToken.IsCancellationRequested
                                                   && Stopwatch.GetElapsedTime(started) < http.Timeout - TimerSlack)
        {
            throw new ServerException(ServerProblem.Unreachable, "no connection", e);
        }
        catch (Exception e) when (e is not ServerException && !cancellationToken.IsCancellationRequested)
        {
            throw ServerErrors.FromException(e);
        }
    }

    public static T Read<T>(string body, Func<JsonElement, T> read)
    {
        try
        {
            using var json = JsonDocument.Parse(body);
            return read(json.RootElement);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException
                                       or FormatException or IndexOutOfRangeException)
        {
            throw new ServerException(ServerProblem.BadAnswer, inner: e);
        }
    }
}

using Lapsus.Core.Models;
using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;

namespace Lapsus.Core.Tests.Models;

public class ServerEndpointTests
{
    [Theory]
    [InlineData("ai-box:8000", "http://ai-box:8000/v1")]
    [InlineData("http://10.0.0.5:8000/v1/", "http://10.0.0.5:8000/v1")]
    [InlineData("http://192.168.1.20", "http://192.168.1.20/v1")]
    [InlineData("http://100.101.1.2:9000", "http://100.101.1.2:9000/v1")]
    [InlineData("http://localhost:11434/", "http://localhost:11434/v1")]
    [InlineData("http://[::1]:8000", "http://[::1]:8000/v1")]
    [InlineData("http://gpu.lan:8000", "http://gpu.lan:8000/v1")]
    [InlineData("https://ai.example.com", "https://ai.example.com/v1")]
    [InlineData("https://ai.example.com/llm/v1", "https://ai.example.com/llm/v1")]
    [InlineData("  https://ai.example.com/llm/  ", "https://ai.example.com/llm/v1")]
    public void Accepts_and_points_at_v1(string text, string expected)
    {
        Assert.Equal(ServerEndpointError.None, ServerEndpoint.TryParse(text, out var root));
        Assert.Equal(expected, root!.ToString().TrimEnd('/'));
    }

    [Theory]
    [InlineData("", ServerEndpointError.Empty)]
    [InlineData("   ", ServerEndpointError.Empty)]
    [InlineData(null, ServerEndpointError.Empty)]
    [InlineData("ftp://ai-box", ServerEndpointError.Invalid)]
    [InlineData("http://ai-box:8000/v1?x=1", ServerEndpointError.Invalid)]
    [InlineData("http://user:pass@ai-box", ServerEndpointError.Invalid)]
    [InlineData("http://ai.example.com", ServerEndpointError.NeedsHttps)]
    [InlineData("http://8.8.8.8:8000", ServerEndpointError.NeedsHttps)]
    [InlineData("http://172.32.0.1", ServerEndpointError.NeedsHttps)]
    public void Rejects(string? text, ServerEndpointError expected)
    {
        Assert.Equal(expected, ServerEndpoint.TryParse(text, out var root));
        Assert.Null(root);
    }

    [Theory]
    [InlineData(401, "", ServerProblem.Unauthorized, "HTTP 401")]
    [InlineData(403, "{\"detail\":\"Forbidden\"}", ServerProblem.Unauthorized, "Forbidden")]
    [InlineData(404, "{\"error\":{\"message\":\"The model `qwen` does not exist.\"}}", ServerProblem.ModelMissing, "The model `qwen` does not exist.")]
    [InlineData(400, "{\"detail\":\"Model 'x' not found\"}", ServerProblem.ModelMissing, "Model 'x' not found")]
    [InlineData(404, "{\"detail\":\"Not Found\"}", ServerProblem.NotFound, "Not Found")]
    [InlineData(405, "Method Not Allowed", ServerProblem.NotFound, "Method Not Allowed")]
    [InlineData(400, "{\"message\":\"echo is not supported\"}", ServerProblem.Rejected, "echo is not supported")]
    [InlineData(500, "<html><body>Bad gateway</body></html>", ServerProblem.ServerError, "HTTP 500")]
    [InlineData(504, "", ServerProblem.Timeout, "HTTP 504")]
    public void An_error_answer_is_explained(int status, string body, ServerProblem problem, string detail)
    {
        var error = ServerErrors.FromResponse((HttpStatusCode)status, body);

        Assert.Equal(problem, error.Problem);
        Assert.Equal(detail, error.Detail);
    }

    [Fact]
    public void A_long_reason_is_cut()
    {
        var error = ServerErrors.FromResponse(HttpStatusCode.BadRequest, new string('x', 1000));

        Assert.True(error.Detail!.Length <= 201);
    }

    [Fact]
    public void What_the_client_throws_is_explained()
    {
        Assert.Equal(ServerProblem.Timeout, ServerErrors.FromException(new TaskCanceledException()).Problem);
        Assert.Equal(ServerProblem.BadAnswer, ServerErrors.FromException(new System.Text.Json.JsonException()).Problem);
        Assert.Equal(ServerProblem.Certificate, ServerErrors.FromException(
            new HttpRequestException("ssl", new AuthenticationException("untrusted root"))).Problem);
        Assert.Equal(ServerProblem.Unreachable, ServerErrors.FromException(
            new HttpRequestException(HttpRequestError.ConnectionError, "refused",
                new SocketException((int)SocketError.ConnectionRefused))).Problem);
    }

    private static async Task<ServerException> SendToAsync(int port, TimeSpan timeout)
    {
        var server = new ServerTarget(new Uri($"http://127.0.0.1:{port}/v1"), "", "key");
        using var http = ServerHttp.Create(timeout, connectTimeout: TimeSpan.FromSeconds(2));
        using var request = new HttpRequestMessage(HttpMethod.Get, server.Root + "/models");
        return await Assert.ThrowsAsync<ServerException>(() => ServerHttp.SendAsync(http, request, server));
    }

    private static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    [Fact]
    public async Task Nothing_listening_is_unreachable()
    {
        var error = await SendToAsync(FreePort(), TimeSpan.FromSeconds(5));

        Assert.Equal(ServerProblem.Unreachable, error.Problem);
    }

    [Fact]
    public async Task A_server_that_never_answers_is_a_timeout()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var accepting = listener.AcceptTcpClientAsync();
            var error = await SendToAsync(((IPEndPoint)listener.LocalEndpoint).Port, TimeSpan.FromMilliseconds(300));

            Assert.Equal(ServerProblem.Timeout, error.Problem);
            (await accepting).Dispose();
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task A_real_401_is_a_refused_key()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var answering = Task.Run(async () =>
            {
                using var client = await listener.AcceptTcpClientAsync();
                var stream = client.GetStream();
                var buffer = new byte[4096];
                var request = "";
                while (!request.Contains("\r\n\r\n"))
                    request += Encoding.ASCII.GetString(buffer, 0, await stream.ReadAsync(buffer));
                var body = "{\"error\":{\"message\":\"Unauthorized\"}}";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(
                    "HTTP/1.1 401 Unauthorized\r\nContent-Type: application/json\r\n" +
                    $"Content-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}"));
                return request;
            });

            var error = await SendToAsync(((IPEndPoint)listener.LocalEndpoint).Port, TimeSpan.FromSeconds(5));

            Assert.Equal(ServerProblem.Unauthorized, error.Problem);
            Assert.Equal("Unauthorized", error.Detail);
            Assert.Contains("Authorization: Bearer key", await answering);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public void A_body_of_another_shape_is_a_bad_answer()
    {
        Assert.Equal(ServerProblem.BadAnswer,
            Assert.Throws<ServerException>(() => ServerHttp.Read("[1,2]", root => root.GetProperty("text").GetString())).Problem);
        Assert.Equal(ServerProblem.BadAnswer,
            Assert.Throws<ServerException>(() => ServerHttp.Read("<html>", root => root.ToString())).Problem);
    }
}

using Lapsus.Core.Models;
using Lapsus.Neural;
using System.Net;
using System.Text.Json;

namespace Lapsus.Tests;

// Blocking, not awaited, like RemoteSpeechRecognizerTests: the Avalonia tests after it need the test thread.
public sealed class RemoteLlmTests
{
    private sealed class FakeServer(HttpStatusCode status, string body, bool cannotConnect = false) : HttpMessageHandler
    {
        public string Sent = "";
        public int Calls;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Sent = await request.Content!.ReadAsStringAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (cannotConnect)
                throw new TaskCanceledException();
            return new HttpResponseMessage(status) { Content = new StringContent(body) };
        }
    }

    private static readonly ServerTarget Target = new(new Uri("http://ai-box:8000/v1"), "qwen", "secret");

    // vLLM's echo answer: the prompt's tokens (the first has no log-probability), then the one it generated.
    private static string Choice(int index, string[] tokens, double?[] logprobs)
    {
        var offsets = new List<int>();
        var at = 0;
        foreach (var token in tokens)
        {
            offsets.Add(at);
            at += token.EnumerateRunes().Count();
        }

        return JsonSerializer.Serialize(new
        {
            index,
            logprobs = new { tokens, token_logprobs = logprobs, text_offset = offsets }
        });
    }

    [Fact]
    public void Sums_the_prompts_tokens_but_not_the_generated_one()
    {
        var body = $$"""
            {"choices":[
              {{Choice(0, ["\n", "При", "віт", "\n", "Ok"], [null, -1.0, -0.5, -0.25, -9.0])}},
              {{Choice(1, ["\n", "😀", "Gh", "bdtn", "\n", "Ok"], [null, -2.0, -3.0, -4.0, -0.5, -9.0])}}
            ]}
            """;
        var server = new FakeServer(HttpStatusCode.OK, body);
        var llm = new RemoteLlm(() => Target, http: new HttpClient(server));

        var scores = llm.ScoreAsync("\n", ["Привіт", "😀Ghbdtn"], ends: true).GetAwaiter().GetResult();

        Assert.Equal([-1.75, -9.5], scores!);
        using var sent = JsonDocument.Parse(server.Sent);
        Assert.True(sent.RootElement.GetProperty("echo").GetBoolean());
        Assert.Equal("qwen", sent.RootElement.GetProperty("model").GetString());
        Assert.Equal("\nПривіт\n", sent.RootElement.GetProperty("prompt")[0].GetString());
    }

    [Fact]
    public void A_bos_token_echoed_as_text_moves_nothing()
    {
        // Llama: vLLM echoes "<|begin_of_text|>" first (no log-probability), and every offset after it is 17 on.
        var server = new FakeServer(HttpStatusCode.OK, $$"""
            {"choices":[{{Choice(0, ["<|begin_of_text|>", "\n", "hi", "!"], [null, -0.5, -1.0, -9.0])}}]}
            """);
        var llm = new RemoteLlm(() => Target, http: new HttpClient(server));

        Assert.Equal([-1.5], llm.ScoreAsync("\n", ["hi"], ends: false).GetAwaiter().GetResult()!);
    }

    [Fact]
    public void A_model_that_stopped_at_once_keeps_its_last_prompt_token()
    {
        var server = new FakeServer(HttpStatusCode.OK,
            $$"""{"choices":[{{Choice(0, ["\n", "hi"], [null, -1.0])}}]}""");
        var llm = new RemoteLlm(() => Target, http: new HttpClient(server));

        Assert.Equal([-1.0], llm.ScoreAsync("\n", ["hi"], ends: false).GetAwaiter().GetResult()!);
    }

    [Fact]
    public void Without_ends_no_line_break_is_added()
    {
        var server = new FakeServer(HttpStatusCode.OK,
            $$"""{"choices":[{{Choice(0, ["\n", "hi", "!"], [null, -1.0, -2.0])}}]}""");
        var llm = new RemoteLlm(() => Target, http: new HttpClient(server));

        var scores = llm.ScoreAsync("\n", ["hi"], ends: false).GetAwaiter().GetResult();

        Assert.Equal([-1.0], scores!);
        using var sent = JsonDocument.Parse(server.Sent);
        Assert.Equal("\nhi", sent.RootElement.GetProperty("prompt")[0].GetString());
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, "", false)]
    [InlineData(HttpStatusCode.OK, "not json", false)]
    [InlineData(HttpStatusCode.OK, """{"choices":[]}""", false)]
    [InlineData(HttpStatusCode.OK, "{}", true)]
    public void A_server_that_cannot_answer_leaves_it_to_the_dictionary(HttpStatusCode status, string body, bool cannotConnect)
    {
        var llm = new RemoteLlm(() => Target, http: new HttpClient(new FakeServer(status, body, cannotConnect)));

        Assert.Null(llm.ScoreAsync("\n", ["hi"], ends: true).GetAwaiter().GetResult());
    }

    [Fact]
    public void The_callers_own_cancel_still_cancels()
    {
        var llm = new RemoteLlm(() => Target, http: new HttpClient(new FakeServer(HttpStatusCode.OK, "{}")));

        Assert.ThrowsAny<OperationCanceledException>(() =>
            llm.ScoreAsync("\n", ["hi"], ends: true, new CancellationToken(true)).GetAwaiter().GetResult());
    }

    [Fact]
    public void Without_a_server_it_is_not_loaded()
    {
        var llm = new RemoteLlm(() => null);

        Assert.False(llm.IsLoaded);
        Assert.Null(llm.ScoreAsync("\n", ["hi"], ends: true).GetAwaiter().GetResult());
    }

    [Fact]
    public void A_failing_server_is_left_alone_for_a_while()
    {
        var now = 0L;
        var reports = new List<ServerException?>();
        var server = new FakeServer(HttpStatusCode.ServiceUnavailable, "{\"detail\":\"loading\"}");
        var llm = new RemoteLlm(() => Target, reports.Add, new HttpClient(server), () => now);

        Assert.Null(llm.ScoreAsync("\n", ["hi"], ends: false).GetAwaiter().GetResult());
        Assert.False(llm.IsLoaded);
        Assert.Null(llm.ScoreAsync("\n", ["hi"], ends: false).GetAwaiter().GetResult());
        Assert.Equal(1, server.Calls);
        Assert.Equal(ServerProblem.ServerError, Assert.Single(reports)!.Problem);

        now += (long)RemoteLlm.RetryAfter.TotalMilliseconds;
        Assert.True(llm.IsLoaded);
    }

    [Fact]
    public void A_changed_key_is_tried_at_once()
    {
        var current = Target;
        var server = new FakeServer(HttpStatusCode.Unauthorized, "");
        var llm = new RemoteLlm(() => current, http: new HttpClient(server));

        llm.ScoreAsync("\n", ["hi"], ends: false).GetAwaiter().GetResult();
        Assert.False(llm.IsLoaded);

        current = Target with { ApiKey = "the-right-one" };
        Assert.True(llm.IsLoaded);
        llm.ScoreAsync("\n", ["hi"], ends: false).GetAwaiter().GetResult();
        Assert.Equal(2, server.Calls);
    }

    [Fact]
    public void Recovery_is_reported_once()
    {
        var reports = new List<ServerException?>();
        var answer = new FakeServer(HttpStatusCode.OK,
            $$"""{"choices":[{{Choice(0, ["\n", "hi", "!"], [null, -1.0, -2.0])}}]}""");
        var now = 0L;
        var failing = true;
        var llm = new RemoteLlm(() => Target, reports.Add,
            new HttpClient(new SwitchingServer(() => failing, answer)), () => now);

        llm.ScoreAsync("\n", ["hi"], ends: false).GetAwaiter().GetResult();
        failing = false;
        now += (long)RemoteLlm.RetryAfter.TotalMilliseconds;
        llm.ScoreAsync("\n", ["hi"], ends: false).GetAwaiter().GetResult();
        llm.ScoreAsync("\n", ["hi"], ends: false).GetAwaiter().GetResult();

        Assert.Equal(2, reports.Count);
        Assert.NotNull(reports[0]);
        Assert.Null(reports[1]);
    }

    private sealed class SwitchingServer(Func<bool> failing, HttpMessageHandler healthy) : DelegatingHandler(healthy)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            failing()
                ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway))
                : base.SendAsync(request, token);
    }

    [Fact]
    public void The_probe_names_a_server_that_cannot_score()
    {
        var error = RemoteLlm.ProbeAsync(Target, new HttpClient(new FakeServer(HttpStatusCode.BadRequest,
            "{\"error\":{\"message\":\"echo is not supported\"}}"))).GetAwaiter().GetResult();

        Assert.Equal(ServerProblem.Rejected, error!.Problem);
        Assert.Equal("echo is not supported", error.Detail);
    }
}

using Lapsus.Core.Correction;
using Lapsus.Core.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Lapsus.Neural;

public sealed class RemoteLlm(Func<ServerTarget?> target, Action<ServerException?>? health = null, HttpClient? http = null)
    : ILocalLlm
{
    private static readonly HttpClient SharedHttp =
        ServerHttp.Create(TimeSpan.FromSeconds(2), connectTimeout: TimeSpan.FromSeconds(1));

    private static readonly HttpClient ProbeHttp =
        ServerHttp.Create(TimeSpan.FromSeconds(20), connectTimeout: TimeSpan.FromSeconds(5));

    internal static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(30);

    public const string Path = "/completions";

    private readonly HttpClient _http = http ?? SharedHttp;
    private readonly Func<long> _now = () => Environment.TickCount64;

    private sealed record Failure(ServerTarget Target, long Until, ServerProblem Problem);

    private Failure? _failure;

    internal RemoteLlm(Func<ServerTarget?> target, Action<ServerException?>? health, HttpClient? http, Func<long> now)
        : this(target, health, http)
    {
        _now = now;
    }

    public bool IsLoaded => target() is { } server && !BackingOff(server);

    public void Unload()
    {
    }

    private bool BackingOff(ServerTarget server) =>
        _failure is { } failure && failure.Target == server && _now() < failure.Until;

    // shortcut: "ends" scores a trailing line break, not the model's end token; switch if rankings drift.
    public async Task<IReadOnlyList<double>?> ScoreAsync(
        string context, IReadOnlyList<string> texts, bool ends, CancellationToken cancellationToken = default)
    {
        if (texts.Count == 0)
            return [];
        if (target() is not { } server || BackingOff(server))
            return null;

        var prompts = texts.Select(t => context + t + (ends ? "\n" : "")).ToArray();
        var body = new JsonObject
        {
            ["prompt"] = new JsonArray(prompts.Select(p => (JsonNode)p).ToArray()),
            ["max_tokens"] = 1,
            ["temperature"] = 0,
            ["echo"] = true,
            ["logprobs"] = 0,
        };
        if (server.Model.Length > 0)
            body["model"] = server.Model;

        using var request = new HttpRequestMessage(HttpMethod.Post, server.Root + Path)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };

        double[] scores;
        try
        {
            var answer = await ServerHttp.SendAsync(_http, request, server, cancellationToken).ConfigureAwait(false);
            scores = ServerHttp.Read(answer, root => Parse(root, prompts))
                     ?? throw new ServerException(ServerProblem.BadAnswer, "no log-probabilities in the answer");
        }
        catch (ServerException error)
        {
            var before = Interlocked.Exchange(ref _failure,
                new Failure(server, _now() + (long)RetryAfter.TotalMilliseconds, error.Problem));
            if (before is null || before.Problem != error.Problem || before.Target != server)
                health?.Invoke(error);
            return null;
        }

        if (Interlocked.Exchange(ref _failure, null) is not null)
            health?.Invoke(null);
        return scores;
    }

    public static async Task<ServerException?> ProbeAsync(ServerTarget server, HttpClient? http = null)
    {
        ServerException? failure = null;
        var llm = new RemoteLlm(() => server, e => failure = e, http ?? ProbeHttp);
        var scores = await llm.ScoreAsync("\n", ["Hello, world."], ends: true).ConfigureAwait(false);
        return scores is null ? failure ?? new ServerException(ServerProblem.BadAnswer) : null;
    }

    // Summed by position, not text offset: vLLM echoes a Llama BOS as text, which shifts every offset.
    internal static double[]? Parse(JsonElement root, IReadOnlyList<string> prompts)
    {
        var choices = root.GetProperty("choices");
        if (choices.GetArrayLength() != prompts.Count)
            return null;

        var scores = new double[prompts.Count];
        var seen = new bool[prompts.Count];
        foreach (var choice in choices.EnumerateArray())
        {
            var index = choice.TryGetProperty("index", out var i) ? i.GetInt32() : 0;
            if (index < 0 || index >= prompts.Count || seen[index]
                || !choice.TryGetProperty("logprobs", out var logprobs) || logprobs.ValueKind != JsonValueKind.Object)
                return null;

            var values = logprobs.GetProperty("token_logprobs");
            var offsets = logprobs.GetProperty("text_offset");
            var count = values.GetArrayLength();
            if (count > 0 && offsets.GetArrayLength() == count
                && offsets[count - 1].GetInt32() >= prompts[index].EnumerateRunes().Count())
                count--;

            var total = 0.0;
            var counted = 0;
            for (var t = 0; t < count; t++)
                if (values[t].ValueKind == JsonValueKind.Number)
                {
                    total += values[t].GetDouble();
                    counted++;
                }

            if (counted == 0)
                return null;
            scores[index] = total;
            seen[index] = true;
        }

        return scores;
    }

    public void Dispose()
    {
    }
}

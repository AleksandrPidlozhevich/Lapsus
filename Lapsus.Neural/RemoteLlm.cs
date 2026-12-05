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

// vLLM's /v1/completions with echo and logprobs gives the log-probability of every prompt token, which is all
// ScoreAsync needs. Target is read on every call, so an edited address or key needs no brain rebuild.
// Health hears each switch between working (null) and failing, on a worker thread.
public sealed class RemoteLlm(Func<ServerTarget?> target, Action<ServerException?>? health = null, HttpClient? http = null)
    : ILocalLlm
{
    // Correction runs after every word and its budget is 2 s; a server that cannot answer within that hands
    // over to the dictionary rather than holding the correction up.
    private static readonly HttpClient SharedHttp =
        ServerHttp.Create(TimeSpan.FromSeconds(2), connectTimeout: TimeSpan.FromSeconds(1));

    // "Check connection" waits longer than a word does: the server may still be loading the model.
    private static readonly HttpClient ProbeHttp =
        ServerHttp.Create(TimeSpan.FromSeconds(20), connectTimeout: TimeSpan.FromSeconds(5));

    // After a failure the dictionary answers alone for this long: a dead server is not asked again on every word.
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

    // False while backing off, so NeuralPhraseRewriter goes straight to the dictionary.
    public bool IsLoaded => target() is { } server && !BackingOff(server);

    public void Unload()
    {
    }

    private bool BackingOff(ServerTarget server) =>
        _failure is { } failure && failure.Target == server && _now() < failure.Until;

    // shortcut: "ends" scores a line break after the text instead of the model's end token, whose name the API
    // does not give; switch to the real token if rankings drift from the local model's.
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
        // Without a name vLLM takes the one model it serves.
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
        // The caller's own cancel (its time budget) is not the server's fault and propagates past this.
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

    // For "Check connection": one short text scored, so a server that lists models but cannot score (no echo or
    // logprobs: llama.cpp, TGI) is found while setting up, not as silent dictionary-only correction later.
    public static async Task<ServerException?> ProbeAsync(ServerTarget server, HttpClient? http = null)
    {
        ServerException? failure = null;
        var llm = new RemoteLlm(() => server, e => failure = e, http ?? ProbeHttp);
        var scores = await llm.ScoreAsync("\n", ["Hello, world."], ends: true).ConfigureAwait(false);
        return scores is null ? failure ?? new ServerException(ServerProblem.BadAnswer) : null;
    }

    // The context's tokens count too: they add the same to every text, so the winner does not change. Summed by
    // position, not text offset: vLLM echoes Llama's "<|begin_of_text|>" as text, which moves every offset.
    // The last token is the one generated past the prompt.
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
            // A model that stopped at once may have had its end token left out; then the last token starts inside
            // the prompt (offsets count code points, as Python does) and is the prompt's own.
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

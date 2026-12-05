using Lapsus.Core.Models;
using Lapsus.Localization;
using Lapsus.ViewModels;

namespace Lapsus.Tests;

public sealed class ServerMessagesTests
{
    private static readonly ServerTarget Server = new(new Uri("http://ai-box:8000/v1"), "qwen", "");

    public static TheoryData<ServerProblem> Problems() => [.. Enum.GetValues<ServerProblem>()];

    [Theory]
    [MemberData(nameof(Problems))]
    public void Every_problem_names_the_server_in_words(ServerProblem problem)
    {
        Localizer.Instance.SetLanguage("en");

        var text = ServerMessages.Describe(new ServerException(problem, "the server's words"), Server, "/completions");

        Assert.Contains("ai-box:8000", text);
        Assert.DoesNotContain("Server_", text);
        Assert.DoesNotContain("{", text);
    }

    [Fact]
    public void A_missing_endpoint_is_named_in_full()
    {
        Localizer.Instance.SetLanguage("en");

        var text = ServerMessages.Describe(new ServerException(ServerProblem.NotFound), Server, "/audio/transcriptions");

        Assert.Contains("http://ai-box:8000/v1/audio/transcriptions", text);
    }
}

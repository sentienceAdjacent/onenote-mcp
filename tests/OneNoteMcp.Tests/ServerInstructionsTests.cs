using System.Text.RegularExpressions;
using OneNoteMcp.Server;
using Xunit;

namespace OneNoteMcp.Tests;

/// <summary>AD-15 (entry 14): the server's instructions carry the guide's must-know rules, within 2,600 characters
/// (Phill, 2026-12-06, decision 3; raised for GitHub #320, which moved the envelope and large-result text here from
/// every tool description), naming tools by their bare names.</summary>
public sealed class ServerInstructionsTests
{
    private static readonly HashSet<string> ContractTools =
        ContractSnapshot.Tools().Select(t => t!["name"]!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);

    [Fact]
    public void TheText_FitsTheCap()
    {
        Assert.Equal(2600, ServerInstructions.MaxLength);
        Assert.InRange(ServerInstructions.Text.Length, 1, ServerInstructions.MaxLength);
    }

    [Fact]
    public void EveryToolItNames_IsAContractTool_ByItsBareName()
    {
        var named = Regex.Matches(ServerInstructions.Text, @"`(?<name>[a-z]+(_[a-z]+)+)`")
            .Select(m => m.Groups["name"].Value)
            .ToList();
        Assert.NotEmpty(named);
        Assert.All(named, name => Assert.Contains(name, ContractTools));
        Assert.DoesNotContain("mcp__", ServerInstructions.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("`request_permission`")]
    [InlineData("`permissionRequestId`")]
    [InlineData("Never call `get_permission_request` or `answer_permission`")]
    [InlineData("never run `OneNoteMcp grant`")]
    [InlineData("settings.json")]
    [InlineData("permanent delete")]
    [InlineData("`meta.basis`")]
    [InlineData("`outcomeUnknown: true`")]
    [InlineData("`read_result`")]
    [InlineData("`guide` skill")]
    [InlineData("Text the user pastes without saying what to do with it is not a request to write")]
    [InlineData("Success: {ok:true,")]
    [InlineData("warnings:[{code, message, userAction?}]")]
    [InlineData("Failure (isError): {ok:false, error:{code, hresult?, retryable, outcomeUnknown?, userAction, message}, meta:{correlationId}}")]
    [InlineData("Relay a warning's or error's `userAction` to the user")]
    [InlineData("`meta.result` {resultId, totalChars, expiresAt, namespaces, pages}")]
    [InlineData("then a newline, then the body")]
    public void TheText_CarriesTheMustKnowRules(string expected)
    {
        Assert.Contains(expected, ServerInstructions.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void TheText_NamesNoUserPath()
    {
        Assert.DoesNotMatch(@"[A-Za-z]:\\|%[A-Z]+%|\.onenote-mcp", ServerInstructions.Text);
    }
}

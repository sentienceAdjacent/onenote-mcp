using OneNoteMcp.Core.Access;
using OneNoteMcp.Core.Settings;
using Xunit;

namespace OneNoteMcp.Tests;

/// <summary>
/// Entry 12 (AD-6 Form route, AD-10): a grant's optional <c>prompt</c> member. <c>form</c> is read, written and kept;
/// anything else makes the file invalid; <c>schemaVersion</c> stays 1.
/// </summary>
public sealed class SettingsPromptTests : IDisposable
{
    private readonly TempDirectory temp = new();
    private readonly FakeClock clock = new();

    public void Dispose() => temp.Dispose();

    private SettingsStore Store => new(temp.Combine("settings.json"), temp.Combine("journal"));

    [Fact]
    public void PromptForm_IsRead_OnWriteAndReadGrants()
    {
        File.WriteAllText(Store.Path, """
            {"schemaVersion": 1,
             "notebooks": {"C:\\nb\\A": {"name": "A", "idAtGrant": "{A}", "write": true, "permanentDelete": false, "grantedAt": "2026-12-06T00:00:00.000Z", "grantedVia": "elicitation", "prompt": "form"}},
             "protectedSections": {"C:\\nb\\A\\V.one": {"name": "V", "notebookKey": "C:\\nb\\A", "idAtGrant": "{V}", "grantedAt": "2026-12-06T00:00:00.000Z", "grantedVia": "elicitation", "prompt": "form"}}}
            """);

        var snapshot = Store.Read();

        Assert.Equal(SettingsStatus.Ok, snapshot.Status);
        Assert.Equal(GrantedVia.FormPrompt, Assert.Single(snapshot.Notebooks.Values).Prompt);
        Assert.Equal(GrantedVia.FormPrompt, Assert.Single(snapshot.ProtectedSections.Values).Prompt);
    }

    [Theory]
    [InlineData("\"dialog\"")]
    [InlineData("\"Form\"")]
    [InlineData("1")]
    [InlineData("true")]
    public void AnyOtherPrompt_MakesTheFileInvalid_NamingTheField(string value)
    {
        File.WriteAllText(Store.Path, "{\"schemaVersion\": 1, \"notebooks\": {\"C:\\\\nb\": {\"name\": \"A\", \"idAtGrant\": \"{A}\", \"write\": true, \"permanentDelete\": false, \"grantedAt\": \"2026-12-06T00:00:00.000Z\", \"grantedVia\": \"elicitation\", \"prompt\": " + value + "}}}");

        var snapshot = Store.Read();

        Assert.Equal(SettingsStatus.Invalid, snapshot.Status);
        Assert.Contains("prompt", snapshot.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void AbsentOrNullPrompt_IsNone()
    {
        File.WriteAllText(Store.Path, """{"schemaVersion": 1, "notebooks": {"C:\\nb": {"name": "A", "idAtGrant": "{A}", "write": true, "permanentDelete": false, "grantedAt": "2026-12-06T00:00:00.000Z", "grantedVia": "cli", "prompt": null}}}""");

        Assert.Null(Assert.Single(Store.Read().Notebooks.Values).Prompt);
    }

    [Fact]
    public void TheWriter_WritesPromptOnlyWhenSet_AndSchemaVersionStaysOne()
    {
        var writer = new SettingsWriter(Store, clock);
        writer.SaveWriteGrant(new NotebookGrant(@"C:\nb\A", "A", "{A}", true, false, clock.GetUtcNow(), GrantedVia.Elicitation, GrantedVia.FormPrompt));
        writer.SaveWriteGrant(new NotebookGrant(@"C:\nb\B", "B", "{B}", true, false, clock.GetUtcNow(), GrantedVia.Elicitation));
        writer.SaveReadGrant(ProtectedSectionGrant.Create(@"C:\nb\A\V.one", "V", "{V}", @"C:\nb\A", clock.GetUtcNow(), GrantedVia.Elicitation, null, GrantedVia.FormPrompt));

        var snapshot = Store.Read();
        Assert.Equal(SettingsStatus.Ok, snapshot.Status);
        Assert.Equal(GrantedVia.FormPrompt, snapshot.Notebooks[@"C:\nb\A"].Prompt);
        Assert.Null(snapshot.Notebooks[@"C:\nb\B"].Prompt);
        Assert.Equal(GrantedVia.FormPrompt, Assert.Single(snapshot.ProtectedSections.Values).Prompt);
        var text = File.ReadAllText(Store.Path);
        Assert.Contains("\"schemaVersion\": 1", text, StringComparison.Ordinal);
        Assert.Equal(2, text.Split("\"prompt\"").Length - 1);

        // A later permanent-delete grant keeps the member as it was.
        writer.SavePermanentDeleteGrant(@"C:\nb\A");
        Assert.Equal(GrantedVia.FormPrompt, Store.Read().Notebooks[@"C:\nb\A"].Prompt);
    }
}

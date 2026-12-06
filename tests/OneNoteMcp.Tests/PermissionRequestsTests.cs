using System.Text.Json;
using OneNoteMcp.Core;
using OneNoteMcp.Core.Access;
using OneNoteMcp.Core.Results;
using OneNoteMcp.Core.Settings;
using OneNoteMcp.Core.UseCases;
using Xunit;
using V = OneNoteMcp.Tests.VaultGateway;

namespace OneNoteMcp.Tests;

/// <summary>
/// AD-6's approval lifecycle for the in-chat form (entry 12), with fake connections: an asker and an answerer, two
/// <see cref="PermissionRequests"/> with different process identities and roles, sharing one temporary settings folder,
/// a fake clock and a scripted notebook (<see cref="VaultGateway"/>, "Notebook A"). One test per row of the plan's I/O
/// matrix, at least.
/// </summary>
public sealed class PermissionRequestsTests : IDisposable
{
    private static readonly ProcessIdentity AskerId = new(1111, new DateTime(2026, 12, 6, 8, 0, 0, DateTimeKind.Utc));
    private static readonly ProcessIdentity AnswererId = new(2222, new DateTime(2026, 12, 6, 8, 0, 1, DateTimeKind.Utc));

    private readonly TempDirectory temp = new();
    private readonly FakeClock clock = new();
    private readonly V gateway = new();
    private readonly SettingsStore settings;
    private readonly SettingsWriter writer;
    private readonly ApprovalsStore store;
    private readonly PermissionRequests asker;
    private readonly PermissionRequests answerer;

    public PermissionRequestsTests()
    {
        File.WriteAllText(temp.Combine("settings.json"), """{"schemaVersion": 1}""");
        settings = new SettingsStore(temp.Combine("settings.json"), temp.Combine("journal"));
        writer = new SettingsWriter(settings, clock);
        store = ApprovalsStore.For(writer, clock);
        asker = Process(AskerId, ConnectionRole.Asker);
        answerer = Process(AnswererId, ConnectionRole.Answerer);
    }

    public void Dispose() => temp.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string NotebookKey => GrantKeys.NotebookKey(V.NotebookPath);

    private static string VaultKey => GrantKeys.SectionKey(V.VaultPath);

    private PermissionRequests Process(ProcessIdentity identity, ConnectionRole role)
    {
        var connection = new FormConnection();
        connection.Decide(role);
        return new PermissionRequests(store, identity, clock, gateway, writer, connection);
    }

    // --- Writes --------------------------------------------------------------------------------------------------------

    /// <summary>Step 1 of an asker's write to the open section: the grant check, then the form's prompt, as AD-7 runs them.</summary>
    private async Task<OneNoteException?> AskerWriteAsync()
    {
        var access = new WriteAccess(gateway, settings.Read);
        try
        {
            await access.CheckAsync(V.OpenSectionId, () => new OneNoteException(ErrorCode.InvalidArgument, "x"), Ct);
            return null;
        }
        catch (WriteGrantMissing missing)
        {
            try
            {
                await new WriteGrantDialog(gateway, writer, clock).AskAsync(new FormGrantPrompt(asker, "create_page"), missing, Ct);
                return null;
            }
            catch (OneNoteException ex)
            {
                return ex;
            }
        }
    }

    [Fact]
    public async Task AskerWrite_NoGrant_IsWriteNotGranted_Retryable_WithARequestId_AndAUserActionToShowTheForm()
    {
        var error = await AskerWriteAsync();

        Assert.NotNull(error);
        Assert.Equal(ErrorCode.WriteNotGranted, error.Code);
        Assert.True(error.Retryable);
        Assert.Matches("^[0-9a-f]{16}$", error.PermissionRequestId);
        Assert.Contains($"Call request_permission with permissionRequestId \"{error.PermissionRequestId}\"", error.UserAction, StringComparison.Ordinal);
        Assert.Contains("retry this same call", error.UserAction, StringComparison.Ordinal);
        Assert.DoesNotContain("If no permission form appeared", error.UserAction, StringComparison.Ordinal);
        // AD-9: the model's error carries the notebook's ID only, never its name or path.
        Assert.Contains(V.NotebookId, error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Notebook A", error.Message + error.UserAction, StringComparison.Ordinal);
        Assert.DoesNotContain(V.NotebookPath, error.Message + error.UserAction, StringComparison.Ordinal);
        var made = Assert.Single(store.Read());
        Assert.Equal((PermissionKinds.Write, "create_page", NotebookKey, AskerId.Pid), (made.Kind, made.Tool, made.Key, made.AskerPid));
        Assert.Empty(settings.Read().Notebooks);
    }

    [Fact]
    public async Task RetryBeforeTheAnswer_ReturnsTheSameRequest_AndMakesNoSecond()
    {
        var first = await AskerWriteAsync();
        clock.Advance(TimeSpan.FromMinutes(9));
        var second = await AskerWriteAsync();

        Assert.Equal(first!.PermissionRequestId, second!.PermissionRequestId);
        Assert.Single(store.Read());
    }

    [Fact]
    public async Task FormNeverFetched_ThirtySecondsAfterRequestPermission_TheRetryAddsTheCliRoute_AndKeepsTheId()
    {
        var id = (await AskerWriteAsync())!.PermissionRequestId!;
        Assert.Equal("pending", asker.Render(id, ConnectionRole.Asker).Status);

        clock.Advance(TimeSpan.FromSeconds(29));
        Assert.DoesNotContain("If no permission form appeared", (await AskerWriteAsync())!.UserAction, StringComparison.Ordinal);

        clock.Advance(TimeSpan.FromSeconds(1));
        var late = await AskerWriteAsync();
        Assert.Equal(id, late!.PermissionRequestId);
        Assert.Contains("If no permission form appeared in the chat, ask the user to run", late.UserAction, StringComparison.Ordinal);
        Assert.Contains("--write", late.UserAction, StringComparison.Ordinal);

        // The request stays answerable: a late form still works.
        await answerer.AnswerAsync(id, allow: true, lifetime: null, Ct);
        Assert.Null(await AskerWriteAsync());
    }

    [Fact]
    public async Task RequestPermissionNeverCalled_NoHint_EvenAfterThirtySeconds()
    {
        await AskerWriteAsync();
        clock.Advance(TimeSpan.FromMinutes(2));

        Assert.DoesNotContain("If no permission form appeared", (await AskerWriteAsync())!.UserAction, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FetchedForm_NeverGetsTheHint()
    {
        var id = (await AskerWriteAsync())!.PermissionRequestId!;
        asker.Render(id, ConnectionRole.Asker);
        answerer.Get(id);
        clock.Advance(TimeSpan.FromMinutes(1));

        Assert.DoesNotContain("If no permission form appeared", (await AskerWriteAsync())!.UserAction, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AllowWrite_SavesTheGrantWithPromptForm_TheRetryPassesTheGrantCheck_AndListGrantsShowsIt()
    {
        var id = (await AskerWriteAsync())!.PermissionRequestId!;

        var words = answerer.Get(id);
        Assert.Equal(("write", "pending", "create_page", "Notebook A", V.NotebookPath), (words.Kind, words.Status, words.Tool, words.NotebookName, words.NotebookPath));
        Assert.StartsWith(@"Claude wants to write to a OneNote notebook stored at C:\notebooks\A", words.Message, StringComparison.Ordinal);
        Assert.Contains("Deny to keep Claude from writing to it.", words.Message, StringComparison.Ordinal);

        var answered = await answerer.AnswerAsync(id, allow: true, lifetime: null, Ct);

        Assert.Equal("allowed", answered.Status);
        var grant = Assert.Single(settings.Read().Notebooks.Values);
        Assert.Equal(new NotebookGrant(NotebookKey, "Notebook A", V.NotebookId, true, false, clock.GetUtcNow(), GrantedVia.Elicitation, GrantedVia.FormPrompt), grant);
        Assert.Null(await AskerWriteAsync());

        var listed = Assert.Single((await new ListGrantsUseCase(gateway, settings.Read, clock).ExecuteAsync(new ToolCallContext("l"), Ct)).Meta.Grants!);
        Assert.Equal((ListGrantsUseCase.WriteNotebookKind, GrantedVia.Elicitation, "form"), (listed.Kind, listed.GrantedVia, listed.Prompt));
        Assert.Contains("\"prompt\": \"form\"", File.ReadAllText(settings.Path), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AllowWrite_NotebookNoLongerOpenAtTheKey_IsRefused_AndTheRequestStaysPending()
    {
        var id = (await AskerWriteAsync())!.PermissionRequestId!;
        // Answered from another OneNote view: no notebook at that path now.
        var other = new PermissionRequests(store, AnswererId, clock, new FakeGateway { HierarchyXml = """<?xml version="1.0"?><one:Notebooks xmlns:one="http://schemas.microsoft.com/office/onenote/2013/onenote" />""" }, writer, Answerer());

        var error = await Assert.ThrowsAsync<OneNoteException>(() => other.AnswerAsync(id, allow: true, lifetime: null, Ct));

        Assert.Equal(ErrorCode.ObjectNotFound, error.Code);
        Assert.Contains("isn't open in OneNote at the same place", error.Message, StringComparison.Ordinal);
        Assert.Equal("pending", answerer.Get(id).Status);
        Assert.Empty(settings.Read().Notebooks);
    }

    [Fact]
    public async Task AllowWrite_ComFailure_IsRefused_AndTheRequestStaysPending()
    {
        var id = (await AskerWriteAsync())!.PermissionRequestId!;
        gateway.HierarchyError = new OneNoteException(ErrorCode.OneNoteNotRunning, "OneNote is not running.");

        var error = await Assert.ThrowsAsync<OneNoteException>(() => answerer.AnswerAsync(id, allow: true, lifetime: null, Ct));

        Assert.Equal(ErrorCode.OneNoteNotRunning, error.Code);
        gateway.HierarchyError = null;
        Assert.Equal("pending", answerer.Get(id).Status);
    }

    [Fact]
    public async Task AllowWrite_SettingsInvalid_IsRefused_AndTheRequestStaysPending()
    {
        var id = (await AskerWriteAsync())!.PermissionRequestId!;
        File.WriteAllText(settings.Path, """{"schemaVersion": 1, "journal": {"retentionDays": 0}}""");

        var error = await Assert.ThrowsAsync<OneNoteException>(() => answerer.AnswerAsync(id, allow: true, lifetime: null, Ct));

        Assert.Equal(ErrorCode.SettingsInvalid, error.Code);
        Assert.Equal("pending", answerer.Get(id).Status);
    }

    [Fact]
    public async Task DenyWrite_TheRetryIsWriteNotGranted_Retryable_WithNoRequest_ThenTheNextRetryAsksAgain()
    {
        var id = (await AskerWriteAsync())!.PermissionRequestId!;
        Assert.Equal("denied", (await answerer.AnswerAsync(id, allow: false, lifetime: null, Ct)).Status);

        var denied = await AskerWriteAsync();
        Assert.Equal(ErrorCode.WriteNotGranted, denied!.Code);
        Assert.True(denied.Retryable);
        Assert.Null(denied.PermissionRequestId);
        Assert.Contains("denied it in the permission form", denied.Message, StringComparison.Ordinal);

        var again = await AskerWriteAsync();
        Assert.NotNull(again!.PermissionRequestId);
        Assert.NotEqual(id, again.PermissionRequestId);
        Assert.Empty(settings.Read().Notebooks);
    }

    [Fact]
    public async Task SecondAllow_IsAlreadyAnswered()
    {
        var id = (await AskerWriteAsync())!.PermissionRequestId!;
        await answerer.AnswerAsync(id, allow: true, lifetime: null, Ct);

        var error = await Assert.ThrowsAsync<OneNoteException>(() => answerer.AnswerAsync(id, allow: true, lifetime: null, Ct));
        Assert.Contains("already answered", error.Message, StringComparison.Ordinal);
        Assert.Equal("allowed", answerer.Get(id).Status);
    }

    [Fact]
    public async Task AnAnswerAfterTenMinutes_IsRefused_AndTheRetryMakesANewRequest()
    {
        var id = (await AskerWriteAsync())!.PermissionRequestId!;
        clock.Advance(TimeSpan.FromMinutes(10));

        var error = await Assert.ThrowsAsync<OneNoteException>(() => answerer.AnswerAsync(id, allow: true, lifetime: null, Ct));
        Assert.Equal(ErrorCode.ObjectNotFound, error.Code);
        Assert.Empty(settings.Read().Notebooks);
        Assert.NotEqual(id, (await AskerWriteAsync())!.PermissionRequestId);
    }

    [Fact]
    public void TheTwentyFirstPendingRequest_DropsTheOldest()
    {
        var ids = new List<string>();
        for (var i = 0; i < 21; i++)
        {
            ids.Add(asker.AskWrite(new WriteGrantQuestion("{N}", "N", "C:\\n", $@"C:\n{i}"), "create_page").PermissionRequestId!);
            clock.Advance(TimeSpan.FromSeconds(1));
        }

        var kept = store.Read().Select(r => r.Id).ToList();
        Assert.Equal(20, kept.Count);
        Assert.DoesNotContain(ids[0], kept);
        Assert.Equal(ids[1..], kept);
    }

    [Fact]
    public async Task TheAskingProcess_CantFetchOrAnswerItsOwnRequest()
    {
        var id = (await AskerWriteAsync())!.PermissionRequestId!;
        var sameProcessAnswerer = Process(AskerId, ConnectionRole.Answerer);

        Assert.Contains("made by this connection", Assert.Throws<OneNoteException>(() => sameProcessAnswerer.Get(id)).Message, StringComparison.Ordinal);
        var error = await Assert.ThrowsAsync<OneNoteException>(() => sameProcessAnswerer.AnswerAsync(id, allow: true, lifetime: null, Ct));
        Assert.Equal(ErrorCode.InvalidArgument, error.Code);
        Assert.Empty(settings.Read().Notebooks);
        Assert.Equal("pending", answerer.Get(id).Status);
    }

    [Fact]
    public async Task RequestPermission_OnTheAsker_OnlyItsOwn_AndNeverNames()
    {
        var id = (await AskerWriteAsync())!.PermissionRequestId!;
        var otherAsker = Process(new ProcessIdentity(3333, AskerId.StartUtc), ConnectionRole.Asker);

        Assert.Equal(ErrorCode.ObjectNotFound, Assert.Throws<OneNoteException>(() => otherAsker.Render(id, ConnectionRole.Asker)).Code);
        Assert.Equal(ErrorCode.ObjectNotFound, Assert.Throws<OneNoteException>(() => asker.Render("0000000000000000", ConnectionRole.Asker)).Code);

        var view = asker.Render(id, ConnectionRole.Asker);
        Assert.Equal(new PermissionRequestView(id, "write", "pending", SettingsWriter.Format(clock.GetUtcNow() + ApprovalsStore.RequestLife)), view);

        // The answerer's connection lists it too, where the host looks the form's UI tool up (spike #253).
        Assert.Equal("pending", otherAsker.Render(id, ConnectionRole.Answerer).Status);
    }

    [Fact]
    public async Task AReusedProcessId_WithAnotherStartTime_IsNotTheAsker()
    {
        var id = (await AskerWriteAsync())!.PermissionRequestId!;
        var reused = Process(new ProcessIdentity(AskerId.Pid, AskerId.StartUtc.AddSeconds(5)), ConnectionRole.Answerer);

        Assert.Equal("pending", reused.Get(id).Status);
    }

    // --- Reads ---------------------------------------------------------------------------------------------------------

    private string AskRead() =>
        asker.AskRead(new GrantQuestion(V.VaultId, "Vault", "Notebook A", [], 5, VaultKey, V.NotebookPath), "get_page_content").PermissionRequestId!;

    [Fact]
    public async Task AllowRead_Once_OpensAWindowForTheAskerOnly_FromTheAnswer_AndSavesNothing()
    {
        var id = AskRead();
        var words = answerer.Get(id);
        Assert.Equal(["once", "hours:1", "hours:8", "hours:24", "hours:168", "untilRevoked"], words.Lifetimes!.Select(l => l.Value));
        Assert.Equal("This section, for 5 minutes", words.Lifetimes![0].Title);
        Assert.Contains("Its name is \"Vault\"", words.Message, StringComparison.Ordinal);
        clock.Advance(TimeSpan.FromMinutes(2));

        var answered = await answerer.AnswerAsync(id, allow: true, lifetime: "once", Ct);

        Assert.Equal(("allowed", "once"), (answered.Status, answered.Lifetime));
        Assert.Empty(settings.Read().ProtectedSections);
        var window = Assert.Single(asker.OwnOnceWindows(clock.GetUtcNow()));
        Assert.Equal((VaultKey, GrantedVia.FormPrompt, clock.GetUtcNow() + TimeSpan.FromMinutes(5)), (window.Key, window.Prompt, window.ExpiresAt!.Value));
        Assert.Empty(answerer.OwnOnceWindows(clock.GetUtcNow()));
        Assert.Single(answerer.AllOnceWindows(clock.GetUtcNow()));

        // For access: the asker's read check holds it; another server process's doesn't.
        var askerAccess = new ReadAccess(gateway, settings.Read, writer, clock, form: asker);
        var otherAccess = new ReadAccess(gateway, settings.Read, writer, clock, form: Process(new ProcessIdentity(4444, AskerId.StartUtc), ConnectionRole.Asker));
        Assert.True(askerAccess.HoldsReadGrantGivenBy(VaultKey, clock.GetUtcNow()));
        Assert.False(otherAccess.HoldsReadGrantGivenBy(VaultKey, clock.GetUtcNow()));
        // The landing refusals and list_grants see every process's form window.
        Assert.True(otherAccess.HoldsReadGrantAtLocation(VaultKey));
        Assert.Equal(GrantedVia.FormPrompt, Assert.Single(otherAccess.OnceGrants()).Prompt);

        clock.Advance(TimeSpan.FromMinutes(5));
        Assert.False(askerAccess.HoldsReadGrantGivenBy(VaultKey, clock.GetUtcNow()));
        Assert.Empty(askerAccess.OnceGrants());
    }

    [Fact]
    public async Task AllowRead_Once_LastsTheMinutesTheFormOffered_FromTheAnswer()
    {
        // The form showed "This section, for 5 minutes" (the asker's readGrants.onceMinutes when it asked); a later change of
        // the setting doesn't change what the user agreed to.
        var id = AskRead();
        File.WriteAllText(settings.Path, """{"schemaVersion": 1, "readGrants": {"onceMinutes": 2}}""");
        clock.Advance(TimeSpan.FromMinutes(1));

        await answerer.AnswerAsync(id, allow: true, lifetime: "once", Ct);

        Assert.Equal(clock.GetUtcNow() + TimeSpan.FromMinutes(5), Assert.Single(asker.OwnOnceWindows(clock.GetUtcNow())).ExpiresAt);
    }

    [Fact]
    public async Task AllowRead_Once_WithSettingsInvalid_IsRefused_AndStaysPending()
    {
        var id = AskRead();
        File.WriteAllText(settings.Path, """{"schemaVersion": 1, "journal": {"retentionDays": 0}}""");

        Assert.Equal(ErrorCode.SettingsInvalid, (await Assert.ThrowsAsync<OneNoteException>(() => answerer.AnswerAsync(id, allow: true, lifetime: "once", Ct))).Code);
        Assert.Equal("pending", answerer.Get(id).Status);
        Assert.Empty(asker.OwnOnceWindows(clock.GetUtcNow()));
    }

    [Fact]
    public async Task ALateDeny_StillReachesTheNextRetry()
    {
        var id = (await AskerWriteAsync())!.PermissionRequestId!;
        clock.Advance(TimeSpan.FromMinutes(9));
        await answerer.AnswerAsync(id, allow: false, lifetime: null, Ct);
        clock.Advance(TimeSpan.FromMinutes(5));

        var retry = await AskerWriteAsync();

        Assert.Null(retry!.PermissionRequestId);
        Assert.Contains("denied it in the permission form", retry.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("hours:8", 8)]
    [InlineData("untilRevoked", null)]
    public async Task AllowRead_ForHoursOrUntilRevoked_IsSavedWithPromptForm(string lifetime, int? hours)
    {
        var id = AskRead();

        await answerer.AnswerAsync(id, allow: true, lifetime, Ct);

        var grant = Assert.Single(settings.Read().ProtectedSections.Values);
        Assert.Equal((VaultKey, "Vault", V.VaultId, GrantedVia.Elicitation, GrantedVia.FormPrompt), (grant.Key, grant.Name, grant.IdAtGrant, grant.GrantedVia, grant.Prompt));
        Assert.Equal(hours is { } h ? clock.GetUtcNow().AddHours(h) : null, grant.ExpiresAt);
        Assert.Empty(asker.OwnOnceWindows(clock.GetUtcNow()));
        var listed = Assert.Single((await new ListGrantsUseCase(gateway, settings.Read, clock).ExecuteAsync(new ToolCallContext("l"), Ct)).Meta.Grants!);
        Assert.Equal("form", listed.Prompt);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("hours:12")]
    [InlineData("forever")]
    public async Task AllowRead_WithoutAnOfferedLifetime_IsInvalidArgument_AndStaysPending(string? lifetime)
    {
        var id = AskRead();

        Assert.Equal(ErrorCode.InvalidArgument, (await Assert.ThrowsAsync<OneNoteException>(() => answerer.AnswerAsync(id, allow: true, lifetime, Ct))).Code);
        Assert.Equal("pending", answerer.Get(id).Status);
    }

    [Fact]
    public async Task AllowRead_SectionNoLongerOpenAtTheKey_IsRefused()
    {
        var id = AskRead();
        gateway.MoveVault(@"C:\vaults\Moved.one");

        var error = await Assert.ThrowsAsync<OneNoteException>(() => answerer.AnswerAsync(id, allow: true, lifetime: "untilRevoked", Ct));

        Assert.Contains("section isn't open in OneNote at the same place", error.Message, StringComparison.Ordinal);
        Assert.Empty(settings.Read().ProtectedSections);
    }

    [Fact]
    public async Task DenyRead_TheRetryIsDeclinedInTheForm_ThenTheNextMakesANewRequest()
    {
        var id = AskRead();
        await answerer.AnswerAsync(id, allow: false, lifetime: null, Ct);

        var retry = asker.AskRead(new GrantQuestion(V.VaultId, "Vault", "Notebook A", [], 5, VaultKey, V.NotebookPath), "get_page_content");
        Assert.Equal((GrantPromptStatus.Declined, true, null), (retry.Status, retry.InForm, retry.PermissionRequestId));
        Assert.NotEqual(id, AskRead());
    }

    [Fact]
    public void AForgedWindow_BoundToAnotherOrADeadProcess_IsIgnoredForAccess()
    {
        var now = clock.GetUtcNow();
        File.WriteAllText(store.Path, JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            requests = new[]
            {
                new { id = "f0f0f0f0f0f0f0f0", kind = "read", tool = "get_page_content", askerPid = 999_999, askerStartUtc = AskerId.StartUtc, key = VaultKey, madeAt = now, answer = "allow", answeredAt = now, lifetime = "once", windowEndsAt = now.AddMinutes(5) },
            },
        }));

        Assert.Empty(asker.OwnOnceWindows(now));
        Assert.False(new ReadAccess(gateway, settings.Read, writer, clock, form: asker).HoldsReadGrantGivenBy(VaultKey, now));
    }

    [Fact]
    public async Task NotAnAsker_ReadsNoApprovalsForAccess()
    {
        var id = AskRead();
        var none = Process(AskerId, ConnectionRole.None);
        await answerer.AnswerAsync(id, allow: true, lifetime: "once", Ct);

        Assert.Single(asker.OwnOnceWindows(clock.GetUtcNow()));
        Assert.Empty(none.OwnOnceWindows(clock.GetUtcNow()));
    }

    // --- The store -----------------------------------------------------------------------------------------------------

    [Fact]
    public void TheStore_SitsBesideTheSettingsFile_HoldsNoContent_AndDropsExpiredEntriesOnEveryWrite()
    {
        Assert.Equal(temp.Combine("approvals.json"), store.Path);
        AskRead();
        var text = File.ReadAllText(store.Path);
        Assert.Contains("\"schemaVersion\": 1", text, StringComparison.Ordinal);
        Assert.DoesNotContain(V.Secret, text, StringComparison.Ordinal);

        clock.Advance(TimeSpan.FromMinutes(10));
        asker.AskWrite(new WriteGrantQuestion("{N}", "N", "C:\\n", @"C:\n"), "create_page");
        Assert.Equal(PermissionKinds.Write, Assert.Single(JsonDocument.Parse(File.ReadAllText(store.Path)).RootElement.GetProperty("requests").EnumerateArray()).GetProperty("kind").GetString());
        Assert.Empty(Directory.GetFiles(temp.Path, ".approvals.*.tmp"));
    }

    [Fact]
    public void AnUnreadableStore_CountsAsEmpty_AndTheNextWriteReplacesIt()
    {
        File.WriteAllText(store.Path, "{ not json");

        Assert.Empty(store.Read());
        AskRead();
        Assert.Single(store.Read());
    }

    [Fact]
    public void ANewerStoreVersion_CountsAsEmptyForReads_AndIsNeverOverwritten()
    {
        const string newer = """{"schemaVersion": 2, "requests": []}""";
        File.WriteAllText(store.Path, newer);

        Assert.Empty(store.Read());
        var error = Assert.Throws<OneNoteException>(AskRead);
        Assert.Equal(ErrorCode.SettingsInvalid, error.Code);
        Assert.Equal(newer, File.ReadAllText(store.Path));
    }

    [Fact]
    public void AStoreThatCantBeOpened_IsNeverReplacedByAnEmptyOne()
    {
        AskRead();
        var before = File.ReadAllText(store.Path);
        using (new FileStream(store.Path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Equal(ErrorCode.SettingsInvalid, Assert.Throws<OneNoteException>(() => asker.AskWrite(new WriteGrantQuestion("{N}", "N", "C:\\n", @"C:\n"), "create_page")).Code);
        }

        Assert.Equal(before, File.ReadAllText(store.Path));
    }

    private static FormConnection Answerer()
    {
        var connection = new FormConnection();
        connection.Decide(ConnectionRole.Answerer);
        return connection;
    }
}

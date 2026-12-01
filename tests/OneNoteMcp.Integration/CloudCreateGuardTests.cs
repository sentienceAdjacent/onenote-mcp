using System.Net.NetworkInformation;
using System.Xml.Linq;
using OneNoteMcp.Com.Interop;
using OneNoteMcp.Integration.WriteProbes;
using Xunit;

namespace OneNoteMcp.Integration;

/// <summary>Backlog 26: the stamped-URL guard and the probe's pure parts. These run without OneNote.</summary>
public sealed class CloudCreateGuardTests
{
    private const string Ns = "http://schemas.microsoft.com/office/onenote/2013/onenote";
    private const string Stamp = "1130-120000";

    // A made-up account ID; the real one never lands in the repo.
    private const string Base = "https://d.docs.live.net/0123456789ABCDEF/Documents";
    private const string A = Base + "/probe26 A 1130-120000/";
    private const string D = Base + "/probe26 D 1130-120000/";
    private const string E = Base + "/probe26 E 1130-120000/";
    private const string H = Base + "/probe26 H 1130-120000/";
    private const string NoSlash = Base + "/probe26 A 1130-120000";
    private const string OtherCase = Base + "/PROBE26 A 1130-120000/";

    private static string Notebooks(params (string Id, string Path)[] extra) => NotebooksAt(Base + "/MCP Test Cloud/", extra);

    private static string NotebooksAt(string? cloud, params (string Id, string Path)[] extra) => $$"""
        <one:Notebooks xmlns:one="{{Ns}}">
          <one:Notebook name="MCP Test" ID="{T}" path="C:\Users\me\AppData\Local\OneNoteMcp-Test\MCP Test" />
          <one:Notebook name="Personal" ID="{P}" path="{{Base}}/Personal/" />
          {{(cloud is null ? string.Empty : $"<one:Notebook name=\"MCP Test Cloud\" ID=\"{{C}}\" path=\"{cloud}\" />")}}
          {{string.Concat(extra.Select(e => $"<one:Notebook name=\"x\" ID=\"{e.Id}\" path=\"{e.Path}\" />"))}}
        </one:Notebooks>
        """;

    private static void AssertRefused(Action check)
    {
        var ex = Assert.Throws<InvalidOperationException>(check);
        Assert.StartsWith("Refusing", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("https", ex.Message, StringComparison.OrdinalIgnoreCase); // never a URL or account ID
    }

    // --- Open and create ----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(A, CreateFileType.cftNotebook)]
    [InlineData(A, CreateFileType.cftNone)]
    [InlineData(D, CreateFileType.cftNotebook)]
    [InlineData(E, CreateFileType.cftNone)]
    [InlineData(H, CreateFileType.cftNone)] // step h
    [InlineData(NoSlash, CreateFileType.cftNone)] // step F
    [InlineData(OtherCase, CreateFileType.cftNone)] // step F
    internal void Open_AllowsOnlyTheRunsUrls(string url, CreateFileType type) =>
        TestNotebookGuard.CheckCloudProbeOpen(url, type, Notebooks(), Stamp);

    [Theory]
    [InlineData(D, CreateFileType.cftNone)] // D is cftNotebook's
    [InlineData(E, CreateFileType.cftNotebook)] // E is cftNone's
    [InlineData(H, CreateFileType.cftNotebook)] // H must never exist
    [InlineData(H, CreateFileType.cftSection)]
    [InlineData(Base + "/probe26 H 1130-120000", CreateFileType.cftNone)] // no variant of H
    [InlineData(Base + "/PROBE26 H 1130-120000/", CreateFileType.cftNone)]
    [InlineData(Base + "/probe26 H 1130-120001/", CreateFileType.cftNone)]
    [InlineData(NoSlash, CreateFileType.cftNotebook)] // a variant never creates
    [InlineData(OtherCase, CreateFileType.cftNotebook)]
    [InlineData(A, CreateFileType.cftFolder)]
    [InlineData(A, CreateFileType.cftSection)]
    [InlineData(Base + "/MCP Test Cloud/", CreateFileType.cftNone)]
    [InlineData(Base + "/MCP Test Cloud/", CreateFileType.cftNotebook)]
    [InlineData(Base + "/Personal/", CreateFileType.cftNone)]
    [InlineData(Base + "/", CreateFileType.cftNone)]
    [InlineData(Base + "/probe26 B 1130-120000/", CreateFileType.cftNone)] // no such letter
    [InlineData(Base + "/probe26 a 1130-120000/", CreateFileType.cftNone)]
    [InlineData(Base + "/probe26 A 1130-120001/", CreateFileType.cftNone)] // another stamp
    [InlineData(Base + "/probe26 A 1130-120000 2/", CreateFileType.cftNone)]
    [InlineData(Base + "/probe26 A 1130-120000//", CreateFileType.cftNone)]
    [InlineData(Base + "/probe26 A 1130-120000/x/", CreateFileType.cftNone)] // deeper
    [InlineData(Base + "/Sub/probe26 A 1130-120000/", CreateFileType.cftNone)]
    [InlineData(Base + "/../Documents/probe26 A 1130-120000/", CreateFileType.cftNone)]
    [InlineData(Base + "/probe26%20A%201130-120000/", CreateFileType.cftNone)] // encoded
    [InlineData(A + "?x=1", CreateFileType.cftNone)]
    [InlineData(A + " ", CreateFileType.cftNone)]
    [InlineData(A + "\n", CreateFileType.cftNone)]
    [InlineData("https://d.docs.live.net/FEDCBA9876543210/Documents/probe26 A 1130-120000/", CreateFileType.cftNone)] // another account
    [InlineData("https://d.docs.live.net/0123456789ABCDEF/Other/probe26 A 1130-120000/", CreateFileType.cftNone)] // another parent
    [InlineData("http://d.docs.live.net/0123456789ABCDEF/Documents/probe26 A 1130-120000/", CreateFileType.cftNone)]
    [InlineData("https://contoso.sharepoint.com/Documents/probe26 A 1130-120000/", CreateFileType.cftNotebook)]
    [InlineData(@"C:\Users\me\probe26 A 1130-120000", CreateFileType.cftNotebook)]
    [InlineData("probe26 A 1130-120000", CreateFileType.cftNotebook)]
    [InlineData("", CreateFileType.cftNotebook)]
    internal void Open_RefusesAnythingElse(string url, CreateFileType type) =>
        AssertRefused(() => TestNotebookGuard.CheckCloudProbeOpen(url, type, Notebooks(), Stamp));

    [Theory]
    [InlineData("")]
    [InlineData("1130")]
    [InlineData("1130-120000 ")]
    [InlineData("../1130-120000")]
    public void Open_NeedsARunStamp(string stamp) =>
        AssertRefused(() => TestNotebookGuard.CheckCloudProbeOpen($"{Base}/probe26 A {stamp}/", CreateFileType.cftNone, Notebooks(), stamp));

    [Theory]
    [InlineData(null)] // not open
    [InlineData("https://d.docs.live.net/0123456789ABCDEF/MCP Test Cloud/")] // no parent folder
    [InlineData("https://d.docs.live.net/0123456789ABCDEF/Documents/Deep/MCP Test Cloud/")] // deeper
    [InlineData("https://d.docs.live.net/0123456789ABCDEF/My%20Docs/MCP Test Cloud/")] // encoded
    [InlineData("https://contoso.sharepoint.com/Documents/MCP Test Cloud/")]
    public void Open_NeedsMcpTestCloudOpenInOneParentFolder(string? cloud) =>
        AssertRefused(() => TestNotebookGuard.CheckCloudProbeOpen(A, CreateFileType.cftNotebook, NotebooksAt(cloud), Stamp));

    [Fact]
    public void Base_IsMcpTestCloudsParentAsItsPathSpellsIt()
    {
        Assert.Equal(Base, TestNotebookGuard.CloudProbeBase(Notebooks()));
        Assert.Equal(A, TestNotebookGuard.CloudProbeUrl(Base, 'A', Stamp));
        Assert.Equal((NoSlash, OtherCase), TestNotebookGuard.CloudProbeVariants(Base, Stamp));
    }

    // --- Close and sync -----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(A)]
    [InlineData(D)]
    [InlineData(E)]
    [InlineData(NoSlash)]
    [InlineData(OtherCase)]
    [InlineData("https://d.docs.live.net/0123456789abcdef/Documents/probe26 A 1130-120000/")] // the account ID's case only
    public void Close_AllowsTheRunsNotebooks(string path) =>
        TestNotebookGuard.CheckCloudProbeNotebook("CloseNotebook", "{N}", Notebooks(("{N}", path)), Stamp);

    [Theory]
    [InlineData("{T}")] // MCP Test
    [InlineData("{C}")] // MCP Test Cloud
    [InlineData("{P}")] // any other notebook
    [InlineData("{NOPE}")] // not open, or a section's ID
    [InlineData("{n}")] // IDs compare exactly
    [InlineData("")]
    public void Close_RefusesOtherNotebooks(string id) =>
        AssertRefused(() => TestNotebookGuard.CheckCloudProbeNotebook("CloseNotebook", id, Notebooks(("{N}", A)), Stamp));

    [Theory]
    [InlineData(Base + "/probe26 A 1130-120001/")] // another run
    [InlineData(Base + "/probe26 A 1130-120000 1/")] // a copy
    [InlineData(Base + "/probe26 B 1130-120000/")]
    [InlineData(Base + "/PROBE26 D 1130-120000/")] // only A has an upper-case form
    [InlineData(Base + "/Probe26 A 1130-120000/")]
    [InlineData(Base + "/documents/probe26 A 1130-120000/")]
    [InlineData("https://d.docs.live.net/0123456789ABCDEF/documents/probe26 A 1130-120000/")] // the parent's case counts
    [InlineData("https://d.docs.live.net/FEDCBA9876543210/Documents/probe26 A 1130-120000/")]
    [InlineData(Base + "/probe26 A 1130-120000/Sub/")]
    [InlineData("")]
    public void Close_RefusesLookAlikePaths(string path) =>
        AssertRefused(() => TestNotebookGuard.CheckCloudProbeNotebook("CloseNotebook", "{N}", Notebooks(("{N}", path)), Stamp));

    [Fact]
    public void Close_NeedsMcpTestCloudOpen_OneMatch_AndAStamp()
    {
        AssertRefused(() => TestNotebookGuard.CheckCloudProbeNotebook("CloseNotebook", "{N}", NotebooksAt(null, ("{N}", A)), Stamp));
        AssertRefused(() => TestNotebookGuard.CheckCloudProbeNotebook("CloseNotebook", "{N}", Notebooks(("{N}", A), ("{N}", D)), Stamp));
        AssertRefused(() => TestNotebookGuard.CheckCloudProbeNotebook("CloseNotebook", "{N}", Notebooks(("{N}", A)), string.Empty));
    }

    // --- Section and page ---------------------------------------------------------------------------------------------

    [Fact]
    public void SectionCreate_OnlyInA()
    {
        TestNotebookGuard.CheckCloudProbeNotebook("OpenHierarchy(cftSection)", "{N}", Notebooks(("{N}", A)), Stamp, only: 'A');
        AssertRefused(() => TestNotebookGuard.CheckCloudProbeNotebook("OpenHierarchy(cftSection)", "{N}", Notebooks(("{N}", D)), Stamp, only: 'A'));
        AssertRefused(() => TestNotebookGuard.CheckCloudProbeNotebook("OpenHierarchy(cftSection)", "{N}", Notebooks(("{N}", H)), Stamp, only: 'A'));
        AssertRefused(() => TestNotebookGuard.CheckCloudProbeNotebook("OpenHierarchy(cftSection)", "{C}", Notebooks(("{N}", A)), Stamp, only: 'A'));
    }

    private const string Tree = $$"""
        <one:Notebook xmlns:one="{{Ns}}" name="x" ID="{N}" path="{{A}}">
          <one:Section name="probe26 content" ID="{S}"><one:Page ID="{PG}" name="probe26 page" /><one:Page ID="{GONE}" isInRecycleBin="true" /></one:Section>
          <one:Section name="private" ID="{X}"><one:Page ID="{XP}" name="secret" /></one:Section>
          <one:SectionGroup name="g" ID="{G}"><one:Section name="probe26 content" ID="{NS}" /></one:SectionGroup>
          <one:SectionGroup name="OneNote_RecycleBin" ID="{RB}" isRecycleBin="true"><one:Section name="probe26 content" ID="{RS}" isInRecycleBin="true" /></one:SectionGroup>
        </one:Notebook>
        """;

    [Theory]
    [InlineData("{S}")]
    [InlineData("{PG}")]
    public void Content_AllowsTheOneSectionAndItsPages(string id) => TestNotebookGuard.CheckCloudProbeContent("CreateNewPage", id, Tree);

    [Theory]
    [InlineData("{N}")]
    [InlineData("{X}")]
    [InlineData("{XP}")]
    [InlineData("{NS}")]
    [InlineData("{RS}")]
    [InlineData("{GONE}")]
    [InlineData("")]
    public void Content_RefusesAnythingElse(string id) => AssertRefused(() => TestNotebookGuard.CheckCloudProbeContent("CreateNewPage", id, Tree));

    [Fact]
    public void OpenCall_SendsTheCheckedUrlAndTypeWithNoParent()
    {
        var app = RecordingApplication.Create();
        TestNotebook.CloudProbeOpenCall(app, new CloudProbeOpen(A, CreateFileType.cftNotebook));

        var call = Assert.Single(((RecordingApplication)(object)app).Calls);
        Assert.Equal("OpenHierarchy", call.Method);
        Assert.Equal(A, call.Args[0]);
        Assert.Equal(string.Empty, call.Args[1]);
        Assert.Equal(CreateFileType.cftNotebook, call.Args[3]);
    }

    // --- Whose notebook -----------------------------------------------------------------------------------------------

    private static CloudOpenVerdict Judge(string? id, string after, string? readById = null, char letter = 'A') =>
        CloudCreate.Judge(id, readById is null ? null : XElement.Parse(readById), XElement.Parse(after), new HashSet<string> { "{T}", "{P}", "{C}" }, letter, Base, Stamp);

    [Fact]
    public void Judge_OursOnlyAtTheSentLettersPath()
    {
        Assert.Equal(CloudOpenVerdict.Ours, Judge("{N}", Notebooks(("{N}", A))));
        Assert.Equal(CloudOpenVerdict.Ours, Judge("{N}", Notebooks(), Tree)); // not listed yet, read by ID
        Assert.Equal(CloudOpenVerdict.None, Judge(null, Notebooks()));
        Assert.Equal(CloudOpenVerdict.Unexpected, Judge("{N}", Notebooks(("{N}", D)))); // another letter's
        Assert.Equal(CloudOpenVerdict.Unexpected, Judge("{P}", Notebooks())); // an open notebook that isn't ours
        Assert.Equal(CloudOpenVerdict.Unexpected, Judge("{C}", Notebooks()));
        Assert.Equal(CloudOpenVerdict.Unexpected, Judge("{N}", Notebooks())); // can't be shown to be ours
    }

    [Fact]
    public void Judge_AStrangerThatAppearsIsUnexpected_WhateverWasReturned()
    {
        Assert.Equal(CloudOpenVerdict.Unexpected, Judge("{N}", Notebooks(("{N}", A), ("{Z}", Base + "/Other/"))));
        Assert.Equal(CloudOpenVerdict.Unexpected, Judge(null, Notebooks(("{Z}", Base + "/Other/"))));
    }

    [Fact]
    public void Children_NamesOnlyOurOwn()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(CloudCreate.Children(XElement.Parse(Tree)));

        Assert.Contains("probe26 content", json, StringComparison.Ordinal);
        Assert.Contains("probe26 page", json, StringComparison.Ordinal);
        Assert.Contains("\"count\":3", json, StringComparison.Ordinal);
        Assert.DoesNotContain("private", json, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", json, StringComparison.Ordinal);
    }

    [Fact]
    public void State_HoldsNoNameOrPath()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(CloudCreate.State(XElement.Parse(Tree)));

        Assert.DoesNotContain("private", json, StringComparison.Ordinal);
        Assert.DoesNotContain("https://d.docs", json, StringComparison.Ordinal);
    }

    // --- The network --------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(NetworkInterfaceType.Wireless80211, OperationalStatus.Up, true, "Wi-Fi", "Some Wireless Adapter", true)]
    [InlineData(NetworkInterfaceType.Ethernet, OperationalStatus.Up, true, "Ethernet", "Some Controller", true)]
    [InlineData(NetworkInterfaceType.Ethernet, OperationalStatus.Up, false, "Ethernet", "Some Controller", false)] // no gateway
    [InlineData(NetworkInterfaceType.Ethernet, OperationalStatus.Down, true, "Ethernet", "Some Controller", false)]
    [InlineData(NetworkInterfaceType.Loopback, OperationalStatus.Up, true, "x", "y", false)]
    [InlineData(NetworkInterfaceType.Tunnel, OperationalStatus.Up, true, "x", "y", false)]
    [InlineData(NetworkInterfaceType.Ethernet, OperationalStatus.Up, true, "vEthernet (Default Switch)", "Hyper-V Virtual Ethernet Adapter", false)]
    [InlineData(NetworkInterfaceType.Ethernet, OperationalStatus.Up, true, "Ethernet 5", "VMware adapter", false)]
    public void Network_RealInterfacesOnly(NetworkInterfaceType type, OperationalStatus status, bool gateway, string name, string description, bool expected) =>
        Assert.Equal(expected, NetworkState.IsRealUp(type, status, gateway, name, description));

    [Fact]
    public void Network_IsOffOnlyWhenBothTestsSaySo()
    {
        Assert.True(new NetworkState(0, false).Off);
        Assert.False(new NetworkState(0, true).Off);
        Assert.False(new NetworkState(1, false).Off);
        Assert.False(new NetworkState(1, true).Off);
    }

    [Fact]
    public void OnlineStreak_NeedsTenSecondsInARow()
    {
        var streak = new OnlineStreak(10_000);
        Assert.False(streak.Observe(true, 0));
        Assert.False(streak.Observe(true, 9_999));
        Assert.False(streak.Observe(false, 10_000)); // a miss starts again
        Assert.False(streak.Observe(true, 11_000));
        Assert.False(streak.Observe(true, 20_999));
        Assert.True(streak.Observe(true, 21_000));
    }

    // --- The run ------------------------------------------------------------------------------------------------------

    private static CloudCreateRun Plan(string? steps, string? stamp = null, bool exists = true) => CloudCreateRun.Plan(steps, stamp, Stamp, _ => exists);

    [Fact]
    public void Plan_NewRunsAndReruns()
    {
        Assert.Equal(CloudCreateRun.AllSteps, Plan(null).Steps);
        Assert.False(Plan(CloudCreateRun.A).Reused);
        Assert.Equal(Stamp, Plan(CloudCreateRun.D + ", " + CloudCreateRun.E).Stamp); // D and E need no earlier run
        Assert.Equal("1129-010203", Plan(CloudCreateRun.C, "1129-010203").Stamp);
        Assert.True(Plan(CloudCreateRun.C, "1129-010203").Reused);
        Assert.Equal([CloudCreateRun.A, CloudCreateRun.B], Plan(CloudCreateRun.A + "," + CloudCreateRun.B).Steps);
    }

    [Fact]
    public void Plan_HOfflineOnlyWhenNamed()
    {
        Assert.DoesNotContain(CloudCreateRun.H, Plan(null).Steps);
        Assert.Equal([CloudCreateRun.H], Plan(CloudCreateRun.H, "1129-010203").Steps);
        Assert.Throws<InvalidOperationException>(() => Plan(CloudCreateRun.H)); // needs a run
    }

    [Theory]
    [InlineData("a", null, true)] // unknown step
    [InlineData(",", null, true)]
    [InlineData(CloudCreateRun.B, null, true)] // continues a run it doesn't name
    [InlineData(CloudCreateRun.C, null, true)]
    [InlineData(CloudCreateRun.F, null, true)]
    [InlineData(CloudCreateRun.G, null, true)]
    [InlineData(null, "1129-010203", true)] // includes a
    [InlineData(CloudCreateRun.A, "1129-010203", true)]
    [InlineData(CloudCreateRun.C, "1129-010203", false)] // no such run
    [InlineData(CloudCreateRun.C, "..\\x", true)]
    public void Plan_Refuses(string? steps, string? stamp, bool exists) =>
        Assert.Throws<InvalidOperationException>(() => Plan(steps, stamp, exists));
}

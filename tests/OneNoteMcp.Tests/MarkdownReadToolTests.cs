using System.Text;
using System.Text.Json;
using OneNoteMcp.Core.Access;
using OneNoteMcp.Core.UseCases;
using OneNoteMcp.Server.Tools;
using OneNoteMcp.Xml;
using Xunit;
using static OneNoteMcp.Tests.Envelope;
using V = OneNoteMcp.Tests.VaultGateway;

namespace OneNoteMcp.Tests;

/// <summary>
/// <c>get_page_content</c> with <c>format: "markdown"</c> (#296, spine AD-4 "A Markdown read", AD-9, AD-20 Markdown
/// bodies) through the real runner, store and tools: the plan's I/O matrix.
/// </summary>
public sealed class MarkdownReadToolTests
{
    [Fact]
    public async Task Markdown_TravelsInTheMarkdownField_BasisWithoutHashes()
    {
        using var h = new LargeResultHarness(inlineMaxChars: 380_000);
        h.Gateway.Basic = MarkdownPageTests.Fixture;
        var expected = PageBasis.From(h.Gateway.Basic);

        var root = Ok(await h.Page(format: PageFormatArgument.Markdown));

        Assert.Null(XmlOf(root));
        Assert.Equal(MarkdownPage.Render(h.Gateway.Basic).Text, MarkdownOf(root));
        Assert.Equal(string.Concat(MarkdownPageTests.ExpectedLines.Select(l => l + "\n")), MarkdownOf(root));
        var basis = Basis(root);
        Assert.Equal(expected.PageHash, basis.GetProperty("pageHash").GetString());
        Assert.Equal(expected.LastModifiedTime, basis.GetProperty("lastModifiedTime").GetString());
        Assert.False(basis.TryGetProperty("elementHashes", out _));
        Assert.Equal(0, root.GetProperty("warnings").GetArrayLength());
    }

    [Fact]
    public async Task IncludeHashes_AddsTheFullBasisHashes()
    {
        using var h = new LargeResultHarness(inlineMaxChars: 380_000);
        h.Gateway.Basic = MarkdownPageTests.Fixture;
        var expected = PageBasis.From(h.Gateway.Basic);

        var hashes = Basis(Ok(await h.Page(format: PageFormatArgument.Markdown, includeHashes: true))).GetProperty("elementHashes");

        Assert.Equal(expected.ElementHashes.Count, hashes.EnumerateObject().Count());
        Assert.All(expected.ElementHashes, kv => Assert.Equal(kv.Value, hashes.GetProperty(kv.Key).GetString()));
    }

    [Fact]
    public async Task Xml_IsUnchanged_WhateverIncludeHashesIs()
    {
        using var h = new LargeResultHarness(inlineMaxChars: 380_000);
        h.Gateway.Basic = MarkdownPageTests.Fixture;

        var plain = Ok(await h.Page());
        var withHashes = Ok(await h.Page(format: PageFormatArgument.Xml, includeHashes: true));

        Assert.Equal(h.Gateway.Basic, XmlOf(plain));
        Assert.Equal(h.Gateway.Basic, XmlOf(withHashes));
        Assert.False(plain.TryGetProperty("markdown", out _));
        Assert.Equal(PageBasis.From(h.Gateway.Basic).ElementHashes.Count, Basis(withHashes).GetProperty("elementHashes").EnumerateObject().Count());
    }

    [Theory]
    [InlineData(true, false, "includeBinary")]
    [InlineData(false, true, "compact")]
    [InlineData(true, true, "includeBinary or compact")]
    public async Task MarkdownWithBinaryOrCompact_IsInvalidArgument_BeforeAnyRead(bool includeBinary, bool compact, string named)
    {
        using var h = new LargeResultHarness();
        h.Gateway.Basic = "not XML: a read would fail with another code";

        var error = Error(await h.Page(includeBinary, compact, PageFormatArgument.Markdown));

        Assert.Equal("InvalidArgument", error.GetProperty("code").GetString());
        Assert.EndsWith("combined with " + named + ".", error.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Equal(GetPageContentUseCase.MarkdownMixUserAction, error.GetProperty("userAction").GetString());
    }

    [Fact]
    public async Task Oversized_IsPartedByLine_PartsAreExactSubstrings_HashesOnlyWhenAsked()
    {
        using var h = new LargeResultHarness();
        h.Gateway.Basic = BigXml.Page(outlines: 8, oes: 40);
        var page = MarkdownPage.Render(h.Gateway.Basic);
        Assert.True(page.Text.Length > h.Settings.InlineMaxChars, "the Markdown must be over the threshold");
        var basis = PageBasis.From(h.Gateway.Basic);
        var lineHashes = page.Tree.Root.Children.ToDictionary(n => n.Ref, n => n.HashIds);

        foreach (var asked in new[] { false, true })
        {
            var root = Ok(await h.Page(format: PageFormatArgument.Markdown, includeHashes: asked));
            var id = ResultId(root);
            Assert.Null(MarkdownOf(root));
            Assert.Equal(page.Text.Length, root.GetProperty("meta").GetProperty("result").GetProperty("totalChars").GetInt32());
            Assert.Empty(root.GetProperty("meta").GetProperty("result").GetProperty("namespaces").EnumerateObject());
            Assert.Equal(basis.PageHash, Basis(root).GetProperty("pageHash").GetString());
            Assert.False(Basis(root).TryGetProperty("elementHashes", out _));

            // The index lists line ranges; reading every entry in order gives back the whole body.
            var body = new StringBuilder();
            foreach (var entry in Entries(root))
            {
                JsonElement part;
                IReadOnlyList<string> refs;
                if (entry.TryGetProperty("run", out var run))
                {
                    string[] pair = [run[0].GetString()!, run[1].GetString()!];
                    part = Ok(await h.Read(id, run: pair));
                    var first = int.Parse(pair[0][1..], System.Globalization.CultureInfo.InvariantCulture);
                    var last = int.Parse(pair[1][1..], System.Globalization.CultureInfo.InvariantCulture);
                    refs = [.. Enumerable.Range(first, last - first + 1).Select(i => "/" + i.ToString(System.Globalization.CultureInfo.InvariantCulture))];
                }
                else
                {
                    var single = entry.GetProperty("ref").GetString()!;
                    part = Ok(await h.Read(id, single));
                    refs = [single];
                }

                Assert.StartsWith("/", refs[0], StringComparison.Ordinal);
                Assert.False(entry.TryGetProperty("element", out _));
                var text = MarkdownOf(part)!;
                Assert.Null(XmlOf(part));
                body.Append(text);
                Assert.Equal(string.Concat(refs.Select(r => Line(page, r))), text);

                var partBasis = Basis(part);
                Assert.Equal(basis.PageHash, partBasis.GetProperty("pageHash").GetString());
                if (!asked)
                {
                    Assert.False(partBasis.TryGetProperty("elementHashes", out _));
                    continue;
                }

                var expected = refs.SelectMany(r => lineHashes[r]).Distinct().ToList();
                var hashes = partBasis.GetProperty("elementHashes");
                Assert.Equal(expected.Count, hashes.EnumerateObject().Count());
                Assert.All(expected, oe => Assert.Equal(basis.ElementHashes[oe], hashes.GetProperty(oe).GetString()));
            }

            Assert.Equal(page.Text, body.ToString());

            // One line by its ref, and its expand basis.
            var line = Ok(await h.Read(id, "/5"));
            Assert.Equal(Line(page, "/5"), MarkdownOf(line));
            var expandHashes = Basis(Ok(await h.Read(id, expand: "/5")));
            Assert.Equal(asked, expandHashes.TryGetProperty("elementHashes", out _));
        }

        h.AssertNoBlockOverTheThreshold();
    }

    [Fact]
    public async Task ProtectedPage_NoGrant_IsReadNotGranted_NoBody_AndThePageIsNeverRead()
    {
        using var h = new VaultHarness();

        var error = Grants.NotGranted(await h.PageContent(V.VaultPageId, format: PageFormat.Markdown), V.VaultId);

        Assert.False(error.TryGetProperty("markdown", out _));
        Assert.Empty(h.Gateway.ContentCalls);
    }

    [Fact]
    public async Task ProtectedPage_WithAGrant_IsRead()
    {
        using var h = new VaultHarness();

        var root = Grants.Ok(await h.PageContent(V.VaultPageId, new FakePrompt(FakePrompt.Accept(V.VaultName, ReadGrantLifetime.Once)), format: PageFormat.Markdown));

        Assert.False(string.IsNullOrEmpty(MarkdownOf(root)));
        Assert.Null(XmlOf(root));
    }

    private static string Line(MarkdownPage page, string reference)
    {
        var node = page.Tree.Find(reference)!;
        return page.Text[node.Start..node.End];
    }

    private static JsonElement Basis(JsonElement root) => root.GetProperty("meta").GetProperty("basis");
}

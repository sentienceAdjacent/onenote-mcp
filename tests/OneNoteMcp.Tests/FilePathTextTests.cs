using OneNoteMcp.Core;
using OneNoteMcp.Core.Writes;
using Xunit;

namespace OneNoteMcp.Tests;

/// <summary>
/// #337 (Phill, 2026-12-10): a path that starts with '~' or holds an environment variable is refused before anything else,
/// in every tool that takes a file path; URL escapes and 8.3 short names are not variables.
/// </summary>
public sealed class FilePathTextTests
{
    [Theory]
    [InlineData(@"~\Downloads\Seed.pdf")]
    [InlineData("~/Downloads/Seed.pdf")]
    [InlineData("~")]
    [InlineData(@"%USERPROFILE%\Downloads\x.pdf")]
    [InlineData(@"C:\%TEMP%\x.pdf")]
    [InlineData(@"%ProgramFiles(x86)%\x.one")]
    [InlineData(@"%_my_var%\x.pdf")]
    [InlineData(@"$env:USERPROFILE\x.pdf")]
    [InlineData(@"C:\$ENV:TEMP\x.pdf")]
    [InlineData("$HOME/x.pdf")]
    [InlineData(@"$home\x.pdf")]
    [InlineData("${HOME}/x.pdf")]
    [InlineData("$HOME")]
    [InlineData(@"${env:USERPROFILE}\Downloads\x.pdf")]
    public void ShellShorthand_IsRecognised(string path) => Assert.True(FilePathText.UsesShellShorthand(path));

    [Theory]
    [InlineData(@"C:\Users\Me\Downloads\caf%C3%A9.pdf")]
    [InlineData(@"C:\Exports\my%20file.pdf")]
    [InlineData(@"C:\Exports\%AB%CD%.pdf")]
    [InlineData(@"C:\Users\ABCDEF~1\Downloads\x.pdf")]
    [InlineData(@"C:\PROGRA~1\x.pdf")]
    [InlineData(@"C:\a~b\x.pdf")]
    [InlineData(@"C:\50% off\x.pdf")]
    [InlineData(@"C:\100% and 50%\x.pdf")]
    [InlineData(@"C:\$Recycle.Bin\x.pdf")]
    [InlineData(@"C:\Exports\$HOME\x.pdf")]
    [InlineData(@"C:\Exports\$HOMEWORK.pdf")]
    [InlineData("")]
    [InlineData(null)]
    public void OrdinaryPaths_AreNot(string? path) => Assert.False(FilePathText.UsesShellShorthand(path));

    [Fact]
    public void TheRefusal_IsInvalidArgument_NotRetryable_AndSuggestsTheKnownFolders()
    {
        var before = FilePathText.KnownFolders;
        FilePathText.KnownFolders = () => (@"D:\Made up\Downloads", @"D:\Made up\Desktop", null);
        try
        {
            var error = Assert.Throws<OneNoteException>(() => FilePathText.Refuse(@"~\Downloads\Seed.pdf", "path", "nothing was exported"));

            Assert.Equal(ErrorCode.InvalidArgument, error.Code);
            Assert.False(error.Retryable);
            Assert.Contains("The argument path", error.Message, StringComparison.Ordinal);
            Assert.Contains("Ask the user which folder they meant", error.UserAction, StringComparison.Ordinal);
            Assert.Contains(@"their Downloads folder is D:\Made up\Downloads", error.UserAction, StringComparison.Ordinal);
            Assert.Contains(@"their Desktop is D:\Made up\Desktop", error.UserAction, StringComparison.Ordinal);
            Assert.DoesNotContain("Documents", error.UserAction, StringComparison.Ordinal);
        }
        finally
        {
            FilePathText.KnownFolders = before;
        }
    }
}

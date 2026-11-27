using WorkTrace.Capture.Windows.Networking;

namespace WorkTrace.Capture.Windows.Tests.Networking;

public class UncPathTests
{
    [Theory]
    [InlineData(@"\\fs01.acme.local\projects", @"\\fs01.acme.local\projects", "fs01.acme.local")]
    [InlineData(@"\\fs01.acme.local\projects\2024\offer.xlsx", @"\\fs01.acme.local\projects", "fs01.acme.local")]
    [InlineData(@"\\?\UNC\globex-nas\backup\x", @"\\globex-nas\backup", "globex-nas")]
    [InlineData(@"\\dav.acme.example@SSL\DavWWWRoot\docs", @"\\dav.acme.example@SSL\DavWWWRoot", "dav.acme.example")]
    [InlineData("//10.20.30.40/share", @"\\10.20.30.40\share", "10.20.30.40")]
    public void Reduces_to_share_root(string path, string expectedRoot, string expectedHost)
    {
        Assert.True(UncPath.TryGetShareRoot(path, out var root, out var host));
        Assert.Equal(expectedRoot, root);
        Assert.Equal(expectedHost, host);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(@"C:\work\acme")]
    [InlineData(@"\\server")]
    [InlineData(@"\\server\")]
    [InlineData(@"\\?\C:\work")]
    [InlineData(@"\\.\pipe\x")]
    public void Rejects_non_unc(string? path)
    {
        Assert.False(UncPath.TryGetShareRoot(path, out _, out _));
    }

    [Fact]
    public void Ipc_share_is_recognised()
    {
        Assert.True(UncPath.IsIpcShare("IPC$"));
        Assert.True(UncPath.IsIpcShare("ipc$"));
        Assert.False(UncPath.IsIpcShare("projects"));
    }
}

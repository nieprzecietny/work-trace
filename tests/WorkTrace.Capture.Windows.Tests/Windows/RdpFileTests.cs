using System.Text;
using WorkTrace.Capture.Windows.TopLevel;

namespace WorkTrace.Capture.Windows.Tests.TopLevel;

public class RdpFileTests
{
    [Fact]
    public void Reads_host_and_user_and_ignores_secrets()
    {
        var info = RdpFile.Parse(
        [
            "screen mode id:i:2",
            "full address:s:ts01.acme.example:3390",
            "username:s:ACME\\jdoe",
            "password 51:b:01000000D08C9DDF0115",
        ]);

        Assert.Equal("ts01.acme.example", info.Host);
        Assert.Equal("ACME\\jdoe", info.User);
    }

    [Fact]
    public void Falls_back_to_alternate_full_address()
    {
        var info = RdpFile.Parse(["full address:s:", "alternate full address:s:10.20.30.40"]);

        Assert.Equal("10.20.30.40", info.Host);
        Assert.Null(info.User);
    }

    [Fact]
    public void Empty_file_has_nothing()
    {
        var info = RdpFile.Parse([]);

        Assert.Null(info.Host);
        Assert.Null(info.User);
    }

    [Theory]
    [InlineData("globex-ts", "globex-ts")]
    [InlineData("globex-ts:3389", "globex-ts")]
    [InlineData("[2001:db8::10]:3389", "2001:db8::10")]
    [InlineData("[2001:db8::10]", "2001:db8::10")]
    [InlineData("2001:db8::10", "2001:db8::10")]
    [InlineData("  ", null)]
    public void Host_strips_port(string address, string? expected)
    {
        Assert.Equal(expected, RdpFile.HostOf(address));
    }

    [Fact]
    public void Reads_utf16_file_written_by_mstsc()
    {
        var directory = Directory.CreateTempSubdirectory("wt-rdp-");
        try
        {
            var path = Path.Combine(directory.FullName, "acme.rdp");
            File.WriteAllText(path, "full address:s:rdp.acme.example\r\nusername:s:jdoe\r\n", Encoding.Unicode);

            var info = RdpFile.TryRead(path);

            Assert.NotNull(info);
            Assert.Equal("rdp.acme.example", info.Value.Host);
            Assert.Equal("jdoe", info.Value.User);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("relative.rdp")]
    [InlineData(@"C:\does-not-exist\wt-missing.rdp")]
    [InlineData(@"C:\acme-does-not-exist\notes.txt")]
    public void Unusable_paths_return_null(string path)
    {
        Assert.Null(RdpFile.TryRead(path));
    }
}

using System.Text;
using WorkTrace.Capture.Windows.Processes;

namespace WorkTrace.Capture.Windows.Tests.Processes;

public class PuttySessionNameTests
{
    private static readonly Encoding Cp1250 = CodePagesEncodingProvider.Instance.GetEncoding(1250)!;

    [Theory]
    [InlineData("acme-prod", "acme-prod")]
    [InlineData("Acme Prod", "Acme%20Prod")]
    [InlineData("Default Settings", "Default%20Settings")]
    [InlineData(".hidden", "%2Ehidden")]
    [InlineData("db.acme.example", "db.acme.example")]
    [InlineData(@"a\b*c?d%e", "a%5Cb%2Ac%3Fd%25e")]
    public void Encode_matches_putty(string name, string expected)
    {
        Assert.Equal(expected, PuttySessionName.Encode(name, Encoding.ASCII));
    }

    [Theory]
    [InlineData("Acme%20Prod", "Acme Prod")]
    [InlineData("%2Ehidden", ".hidden")]
    [InlineData("a%5Cb%2Ac%3Fd%25e", @"a\b*c?d%e")]
    [InlineData("broken%2", "broken%2")]
    [InlineData("broken%zz", "broken%zz")]
    public void Decode_reverses_encode(string key, string expected)
    {
        Assert.Equal(expected, PuttySessionName.Decode(key, Encoding.ASCII));
    }

    [Fact]
    public void Non_ascii_uses_the_given_code_page()
    {
        Assert.Equal("%B3%F3d%9F", PuttySessionName.Encode("łódź", Cp1250));
        Assert.Equal("łódź", PuttySessionName.Decode("%B3%F3d%9F", Cp1250));
        Assert.Equal("łódź", PuttySessionName.Decode(PuttySessionName.Encode("łódź", Encoding.UTF8), Encoding.UTF8));
    }

    [Theory]
    [InlineData("ssh.acme.example", "jdoe", "ssh.acme.example", "jdoe")]
    [InlineData("root@db.globex.example", "", "db.globex.example", "root")]
    [InlineData("root@db.globex.example", "admin", "db.globex.example", "admin")]
    [InlineData("", "", null, null)]
    [InlineData(null, null, null, null)]
    public void Host_and_user_from_registry_values(string? hostName, string? userName, string? host, string? user)
    {
        var session = PuttySessionName.FromValues(hostName, userName);

        Assert.Equal(host, session.Host);
        Assert.Equal(user, session.User);
    }
}

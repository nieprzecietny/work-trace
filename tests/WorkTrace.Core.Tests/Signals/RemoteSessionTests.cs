using WorkTrace.Core.Model;
using WorkTrace.Core.Privacy;
using WorkTrace.Core.Signals;
using static WorkTrace.Core.Tests.Signals.NormalizerKit;

namespace WorkTrace.Core.Tests.Signals;

public sealed class TerminalTabTests
{
    [Theory]
    [InlineData("jan@srv-acme-web01: ~/deploy", "jan", "srv-acme-web01", "~/deploy", "jan@srv-acme-web01")]
    [InlineData("root@db02.globex.example:/var/lib/pgsql", "root", "db02.globex.example", "/var/lib/pgsql", "root@db02.globex.example")]
    [InlineData("[deploy@build-01 ~]$", "deploy", "build-01", "~", "deploy@build-01")]
    [InlineData("ops@bastion: ~", "ops", "bastion", "~", "ops@bastion")]
    [InlineData("ssh admin@srv-initech-01", "admin", "srv-initech-01", null, "admin@srv-initech-01")]
    [InlineData("Zaznacz jan@srv-acme-web01: ~", "jan", "srv-acme-web01", "~", "jan@srv-acme-web01")]
    [InlineData("Administrator: jan@srv-acme-web01: /etc", "jan", "srv-acme-web01", "/etc", "jan@srv-acme-web01")]
    public void Remote_shell_title(string title, string user, string host, string? path, string key)
    {
        var signal = Normalize(Raw(SignalSource.TerminalTab, "windowsterminal", title));

        Assert.Equal(user, signal.Attr(AttrKeys.User));
        Assert.Equal(host, signal.Attr(AttrKeys.Host));
        Assert.Equal(path, signal.Attr(AttrKeys.Path));
        Assert.Equal(key, signal.Identity.Key);
        Assert.Equal(PrivacyClass.Business, signal.Privacy);
    }

    [Theory]
    [InlineData("PS C:\\Src\\Acme.Portal>", @"C:\Src\Acme.Portal")]
    [InlineData("C:\\Src\\Globex\\", @"C:\Src\Globex")]
    [InlineData("pwsh in C:\\Work\\Initech", @"C:\Work\Initech")]
    [InlineData("Administrator: PS D:\\Clients\\Acme> ", @"D:\Clients\Acme")]
    public void Local_shell_working_directory(string title, string path)
    {
        var signal = Normalize(Raw(SignalSource.TerminalTab, "windowsterminal", title));

        Assert.Equal(path, signal.Attr(AttrKeys.Path));
        Assert.Equal(path.ToLowerInvariant(), signal.Identity.Key);
        Assert.Null(signal.Attr(AttrKeys.Host));
    }

    [Theory]
    [InlineData("Administrator: C:\\WINDOWS\\system32\\cmd.exe", "administrator: c:\\windows\\system32\\cmd.exe")]
    [InlineData("Wiersz polecenia", "wiersz polecenia")]
    [InlineData("Administrator: Wiersz polecenia", "administrator: wiersz polecenia")]
    [InlineData("Windows PowerShell", "windows powershell")]
    [InlineData("Ubuntu-22.04", "ubuntu-22.04")]
    public void Generic_shell_title_keys_on_title(string title, string key)
    {
        var signal = Normalize(Raw(SignalSource.TerminalTab, "windowsterminal", title));

        Assert.Equal(key, signal.Identity.Key);
        Assert.Null(signal.Attr(AttrKeys.Path));
    }

    [Fact]
    public void Collector_profile_is_kept_as_session()
    {
        var signal = Normalize(Raw(SignalSource.TerminalTab, "windowsterminal", "Windows PowerShell", (AttrKeys.Session, "Acme Prod")));

        Assert.Equal("Acme Prod", signal.Attr(AttrKeys.Session));
    }

    [Fact]
    public void Empty_terminal_title_is_dropped()
    {
        Assert.Null(TryNormalize(Raw(SignalSource.TerminalTab, "windowsterminal", " ")));
    }
}

public sealed class RdpTests
{
    [Theory]
    [InlineData("srv-acme-db01 - Remote Desktop Connection", "srv-acme-db01")]
    [InlineData("srv-acme-db01 - Podłączanie pulpitu zdalnego", "srv-acme-db01")]
    [InlineData("srv-acme-db01 - Połączenie pulpitu zdalnego", "srv-acme-db01")]
    [InlineData("SRV-GLOBEX-TS01.globex.example - Remote Desktop Connection", "SRV-GLOBEX-TS01.globex.example")]
    [InlineData("ts01.initech.example - Pulpit zdalny", "ts01.initech.example")]
    public void Host_from_title(string title, string host)
    {
        var signal = Normalize(Raw(SignalSource.Rdp, "mstsc", title));

        Assert.Equal(host, signal.Attr(AttrKeys.Host));
        Assert.Equal(host.ToLowerInvariant(), signal.Identity.Key);
        Assert.Equal(host, signal.DisplayName);
        Assert.Equal("mstsc", signal.Identity.Process);
        Assert.Equal(PrivacyClass.Business, signal.Privacy);
    }

    [Fact]
    public void Ip_host_sets_ip()
    {
        var signal = Normalize(Raw(SignalSource.Rdp, "mstsc", "10.20.0.15 - Podłączanie pulpitu zdalnego"));

        Assert.Equal("10.20.0.15", signal.Attr(AttrKeys.Host));
        Assert.Equal("10.20.0.15", signal.Attr(AttrKeys.Ip));
    }

    [Fact]
    public void Rdp_file_title_gives_host_and_session()
    {
        var signal = Normalize(Raw(SignalSource.Rdp, "mstsc", "Acme Prod - srv-acme-app02 - Remote Desktop Connection"));

        Assert.Equal("srv-acme-app02", signal.Attr(AttrKeys.Host));
        Assert.Equal("Acme Prod", signal.Attr(AttrKeys.Session));
        Assert.Equal("srv-acme-app02", signal.Identity.Key);
    }

    [Theory]
    [InlineData("mstsc.exe /v:srv-globex-ts01:3390 /f", "srv-globex-ts01:3390", "3390")]
    [InlineData("mstsc /v:srv-globex-ts01:3389", "srv-globex-ts01", null)]
    [InlineData("\"C:\\Windows\\system32\\mstsc.exe\" /admin /v:10.20.0.15", "10.20.0.15", null)]
    [InlineData("mstsc /v:[fd00::15]:3391", "fd00::15:3391", "3391")]
    public void Host_from_command_line(string commandLine, string key, string? port)
    {
        var signal = Normalize(Raw(SignalSource.Rdp, "mstsc", "Remote Desktop Connection", (AttrKeys.CommandLine, commandLine)));

        Assert.Equal(key, signal.Identity.Key);
        Assert.Equal(port, signal.Attr(AttrKeys.Port));
        Assert.Null(signal.Attr(AttrKeys.CommandLine));
        Assert.DoesNotContain(signal.Attributes.Values, value => value.Contains("mstsc", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Rdp_file_command_line_without_host_keys_on_file()
    {
        var raw = Raw(SignalSource.Rdp, "mstsc", "Remote Desktop Connection",
            (AttrKeys.CommandLine, "\"C:\\Windows\\system32\\mstsc.exe\" \"C:\\Users\\dev\\Desktop\\Acme Prod.rdp\""));

        var signal = Normalize(raw);

        Assert.Equal("rdp:acme prod", signal.Identity.Key);
        Assert.Equal("Acme Prod", signal.Attr(AttrKeys.Session));
        AssertNoTrace(signal, @"C:\Users");
    }

    [Fact]
    public void Collector_host_wins_over_title()
    {
        var raw = Raw(SignalSource.Rdp, "mstsc", "srv-b - Remote Desktop Connection", (AttrKeys.Host, "srv-a.acme.example"));

        Assert.Equal("srv-a.acme.example", Normalize(raw).Identity.Key);
    }

    [Fact]
    public void Command_line_host_wins_over_title()
    {
        var raw = Raw(SignalSource.Rdp, "mstsc", "srv-b - Remote Desktop Connection", (AttrKeys.CommandLine, "mstsc /v:srv-a"));

        Assert.Equal("srv-a", Normalize(raw).Identity.Key);
    }

    [Theory]
    [InlineData("Remote Desktop Connection")]
    [InlineData("Podłączanie pulpitu zdalnego")]
    [InlineData("")]
    public void Rdp_without_target_is_dropped(string title)
    {
        Assert.Null(TryNormalize(Raw(SignalSource.Rdp, "mstsc", title)));
    }
}

public sealed class SshTests
{
    [Theory]
    [InlineData("putty", "srv-acme-web01 - PuTTY", "srv-acme-web01")]
    [InlineData("putty", "srv-acme-web01 - PuTTY (inactive)", "srv-acme-web01")]
    [InlineData("kitty", "10.20.0.7 - KiTTY", "10.20.0.7")]
    [InlineData("putty", "jan@srv-acme-web01: ~", "jan@srv-acme-web01")]
    [InlineData("putty", "root@db02.globex.example:/var/log", "root@db02.globex.example")]
    [InlineData("putty", "Acme Prod - PuTTY", "session:acme prod")]
    [InlineData("kitty", "Initech DB - KiTTY (inactive)", "session:initech db")]
    public void Key_from_title(string process, string title, string key)
    {
        var signal = Normalize(Raw(SignalSource.Ssh, process, title));

        Assert.Equal(key, signal.Identity.Key);
        Assert.Equal(PrivacyClass.Business, signal.Privacy);
    }

    [Theory]
    [InlineData("PuTTY Configuration")]
    [InlineData("PuTTY Security Alert")]
    [InlineData("vim notes.txt")]
    [InlineData("")]
    public void No_target_is_dropped(string title)
    {
        Assert.Null(TryNormalize(Raw(SignalSource.Ssh, "putty", title)));
    }

    [Theory]
    [InlineData("putty", "putty.exe -ssh jan@srv-globex-01 -P 2222 -pw ***", "jan@srv-globex-01:2222")]
    [InlineData("plink", "plink -batch -l deploy -P 22 build-01 uptime", "deploy@build-01")]
    [InlineData("kitty", "kitty.exe @Initech", "session:initech")]
    [InlineData("putty", "\"C:\\Program Files\\PuTTY\\putty.exe\" -load \"Acme Prod\"", "session:acme prod")]
    [InlineData("ssh", "ssh -i C:\\keys\\id_ed25519 -p 2200 admin@10.20.0.7", "admin@10.20.0.7:2200")]
    [InlineData("ssh", "ssh.exe -o User=ops -o Port=2022 bastion.acme.example", "ops@bastion.acme.example:2022")]
    [InlineData("ssh", "C:\\Windows\\System32\\OpenSSH\\ssh.exe -J jump.acme.example -l root db01 \"systemctl status\"", "root@db01")]
    public void Key_from_command_line(string process, string commandLine, string key)
    {
        var signal = Normalize(Raw(SignalSource.Ssh, process, "", (AttrKeys.CommandLine, SecretRedactor.RedactCommandLine(commandLine))));

        Assert.Equal(key, signal.Identity.Key);
        Assert.Null(signal.Attr(AttrKeys.CommandLine));
        AssertNoTrace(signal, "-load");
        AssertNoTrace(signal, "***");
    }

    [Fact]
    public void Ssh_process_without_window_uses_ip_attribute()
    {
        var signal = Normalize(Raw(SignalSource.Ssh, "ssh", "", (AttrKeys.CommandLine, "ssh -p 2200 admin@10.20.0.7")) with { WindowHandle = 0 });

        Assert.Equal("10.20.0.7", signal.Attr(AttrKeys.Ip));
        Assert.Equal("2200", signal.Attr(AttrKeys.Port));
        Assert.Equal("admin", signal.Attr(AttrKeys.User));
    }

    [Fact]
    public void Saved_session_key_does_not_flip_with_the_title()
    {
        var commandLine = (AttrKeys.CommandLine, "putty.exe -load \"Acme Prod\"");
        var withPrompt = Normalize(Raw(SignalSource.Ssh, "putty", "jan@srv-acme-web01: ~", commandLine));
        var withEditor = Normalize(Raw(SignalSource.Ssh, "putty", "vim notes.txt", commandLine));

        Assert.Equal("session:acme prod", withPrompt.Identity.Key);
        Assert.Equal(withPrompt.Identity, withEditor.Identity);
        Assert.Equal("srv-acme-web01", withPrompt.Attr(AttrKeys.Host));
        Assert.Equal("jan", withPrompt.Attr(AttrKeys.User));
        Assert.Equal("Acme Prod", withPrompt.Attr(AttrKeys.Session));
    }

    [Fact]
    public void Command_line_host_key_does_not_flip_with_the_title()
    {
        var commandLine = (AttrKeys.CommandLine, "putty.exe srv-acme-web01");
        var withPrompt = Normalize(Raw(SignalSource.Ssh, "putty", "jan@srv-acme-web01: ~", commandLine));
        var withEditor = Normalize(Raw(SignalSource.Ssh, "putty", "top", commandLine));

        Assert.Equal("srv-acme-web01", withPrompt.Identity.Key);
        Assert.Equal(withPrompt.Identity, withEditor.Identity);
        Assert.Equal("jan", withPrompt.Attr(AttrKeys.User));
    }
}

public sealed class CommandLineParserTests
{
    [Theory]
    [InlineData("mstsc /v:srv-acme-db01", "srv-acme-db01", null, null)]
    [InlineData("mstsc.exe /v:srv-acme-db01:3390 /f", "srv-acme-db01", 3390, null)]
    [InlineData("MSTSC -V:srv-acme-db01", "srv-acme-db01", null, null)]
    [InlineData("mstsc /v:\"ts01.globex.example\"", "ts01.globex.example", null, null)]
    [InlineData("mstsc /v:[fd00::15]:3391", "fd00::15", 3391, null)]
    [InlineData("mstsc /v:10.20.0.15:99999", null, null, null)]
    [InlineData("mstsc /edit \"C:\\Users\\dev\\Acme.rdp\"", null, null, "C:\\Users\\dev\\Acme.rdp")]
    [InlineData("C:\\Windows\\System32\\mstsc.exe C:\\rdp\\globex.RDP /v:srv01", "srv01", null, "C:\\rdp\\globex.RDP")]
    [InlineData("mstsc", null, null, null)]
    [InlineData("", null, null, null)]
    public void Mstsc(string commandLine, string? host, int? port, string? rdpFile)
    {
        var target = CommandLineParser.ParseMstsc(commandLine);

        Assert.Equal(host, target.Host);
        Assert.Equal(port, target.Port);
        Assert.Equal(rdpFile, target.RdpFile);
    }

    [Theory]
    [InlineData("\"C:\\Program Files\\PuTTY\\putty.exe\" -load \"Acme DB\"", null, null, null, "Acme DB")]
    [InlineData("putty.exe -ssh -l jan -P 2222 srv-acme-db01", "jan", "srv-acme-db01", 2222, null)]
    [InlineData("putty jan@srv-acme-db01", "jan", "srv-acme-db01", null, null)]
    [InlineData("plink.exe -i C:\\keys\\k.ppk deploy@build-01 \"uptime\"", "deploy", "build-01", null, null)]
    [InlineData("plink -batch -ssh -pw *** ops@10.20.0.9 ls -la /tmp", "ops", "10.20.0.9", null, null)]
    [InlineData("putty -L 5432:localhost:5432 -D 1080 srv-globex", null, "srv-globex", null, null)]
    [InlineData("kitty.exe -title \"Acme\" -load Initech", null, null, null, "Initech")]
    [InlineData("kitty_portable.exe @Initech", null, null, null, "Initech")]
    [InlineData("putty -load \"Acme DB\" -l root", "root", null, null, "Acme DB")]
    [InlineData("putty.exe", null, null, null, null)]
    [InlineData("putty -serial COM3 -sercfg 115200", null, "COM3", null, null)]
    public void Putty_family(string commandLine, string? user, string? host, int? port, string? session)
    {
        var target = CommandLineParser.ParsePuttyFamily(commandLine);

        Assert.Equal(user, target.User);
        Assert.Equal(host, target.Host);
        Assert.Equal(port, target.Port);
        Assert.Equal(session, target.Session);
    }

    [Theory]
    [InlineData("ssh admin@srv-acme-01", "admin", "srv-acme-01", null)]
    [InlineData("ssh.exe -p 2222 admin@srv-acme-01", "admin", "srv-acme-01", 2222)]
    [InlineData("ssh -vAp2222 git@code.globex.example", "git", "code.globex.example", 2222)]
    [InlineData("ssh -l root -i C:\\keys\\id_rsa db01", "root", "db01", null)]
    [InlineData("ssh -lroot db01", "root", "db01", null)]
    [InlineData("ssh -J jump.acme.example -L 8080:localhost:80 srv01 uptime", null, "srv01", null)]
    [InlineData("ssh -o User=ops -o Port=2022 bastion.acme.example", "ops", "bastion.acme.example", 2022)]
    [InlineData("ssh -oPort=2023 bastion", null, "bastion", 2023)]
    [InlineData("ssh ssh://ops@srv-acme-web01:2223", "ops", "srv-acme-web01", 2223)]
    [InlineData("ssh -F C:\\cfg\\config -- srv01 ls", null, "srv01", null)]
    [InlineData("ssh -t ops@srv01 sudo -u postgres psql", "ops", "srv01", null)]
    [InlineData("\"C:\\Windows\\System32\\OpenSSH\\ssh.exe\" -T git@code.acme.example", "git", "code.acme.example", null)]
    [InlineData("ssh -V", null, null, null)]
    [InlineData("ssh", null, null, null)]
    public void Ssh(string commandLine, string? user, string? host, int? port)
    {
        var target = CommandLineParser.ParseSsh(commandLine);

        Assert.Equal(user, target.User);
        Assert.Equal(host, target.Host);
        Assert.Equal(port, target.Port);
    }

    [Theory]
    [InlineData("a b  c", new[] { "a", "b", "c" })]
    [InlineData("\"C:\\Program Files\\x.exe\" -load \"Acme DB\"", new[] { "C:\\Program Files\\x.exe", "-load", "Acme DB" })]
    [InlineData("a \"b \\\"c\\\" d\" e", new[] { "a", "b \"c\" d", "e" })]
    [InlineData("a \\\\\"b c\"", new[] { "a", "\\b c" })]
    [InlineData("x \"\"", new[] { "x", "" })]
    public void Split_arguments(string commandLine, string[] expected)
    {
        Assert.Equal(expected, CommandLineParser.SplitArguments(commandLine));
    }

    [Fact]
    public void Parsers_never_throw_on_garbage()
    {
        string[] inputs = ["\"", "\\\\\\", "-", "--", "/v:", "-load", "-l", "@", "user@", "@host", "ssh -p", new string('"', 1000)];
        foreach (var input in inputs)
        {
            _ = CommandLineParser.ParseMstsc(input);
            _ = CommandLineParser.ParsePuttyFamily(input);
            _ = CommandLineParser.ParseSsh(input);
        }
    }
}

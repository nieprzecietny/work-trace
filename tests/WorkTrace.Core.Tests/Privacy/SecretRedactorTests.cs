using WorkTrace.Core.Privacy;

namespace WorkTrace.Core.Tests.Privacy;

public sealed class SecretRedactorTests
{
    // Every secret below contains "S3cr" or "hunter2" so the leak check can find it.
    public static TheoryData<string, string> Cases() => new()
    {
        // PuTTY family.
        { "putty.exe -ssh jan@srv-acme-01 -pw S3cr3t!", "putty.exe -ssh jan@srv-acme-01 -pw ***" },
        { "plink -pw \"my S3cr pass\" deploy@build-01 uptime", "plink -pw *** deploy@build-01 uptime" },
        { "plink -pw 'my S3cr pass' deploy@build-01", "plink -pw *** deploy@build-01" },
        { "pscp -pw=S3cr file.txt jan@srv:/tmp", "pscp -pw=*** file.txt jan@srv:/tmp" },
        { "putty -pwfile C:\\keys\\S3cr.txt jan@srv", "putty -pwfile *** jan@srv" },
        { "kitty.exe -load Acme -pass S3cr", "kitty.exe -load Acme -pass ***" },
        { "putty -PW S3cr host", "putty -PW *** host" },
        // sshpass.
        { "sshpass -p hunter2 ssh deploy@build-01", "sshpass -p *** ssh deploy@build-01" },
        { "sshpass -phunter2 ssh deploy@build-01", "sshpass -p*** ssh deploy@build-01" },
        { "sshpass -v -p 'hunter2 x' scp a b", "sshpass -v -p *** scp a b" },
        // Long switches.
        { "tool --password=hunter2 --user jan", "tool --password=*** --user jan" },
        { "tool --password hunter2 --user jan", "tool --password *** --user jan" },
        { "tool --db-password='hunter2 x' run", "tool --db-password=*** run" },
        { "tool --api-key=S3crKEY --verbose", "tool --api-key=*** --verbose" },
        { "tool --client-secret S3cr", "tool --client-secret ***" },
        { "tool --auth-token=S3cr", "tool --auth-token=***" },
        { "Connect-Acme -Server srv -Password \"S3cr\"", "Connect-Acme -Server srv -Password ***" },
        { "Connect-Acme -Password:S3cr", "Connect-Acme -Password:***" },
        { "java -Djavax.net.ssl.keyStorePassword=S3cr -jar app.jar", "java -Djavax.net.ssl.keyStorePassword=*** -jar app.jar" },
        { "openssl pkcs12 -in a.pfx -passin pass:S3cr", "openssl pkcs12 -in a.pfx -passin ***" },
        { "app.exe \"--password=hunter2 x\" next", "app.exe \"--password=***\" next" },
        // Windows switches.
        { "cmdkey /add:srv01 /user:jan /pass:S3cr", "cmdkey /add:srv01 /user:jan /pass:***" },
        { "tool.exe /password:\"S3cr x\" /quiet", "tool.exe /password:*** /quiet" },
        { "tool.exe /p:S3cr", "tool.exe /p:***" },
        { "schtasks /create /tn Backup /ru acme\\svc /rp S3cr /sc daily", "schtasks /create /tn Backup /ru acme\\svc /rp *** /sc daily" },
        // Program-specific short switches.
        { "psexec \\\\srv01 -u admin -p S3cr cmd", "psexec \\\\srv01 -u admin -p *** cmd" },
        { "sqlcmd -S srv-acme-db01 -U sa -P S3cr -Q \"select 1\"", "sqlcmd -S srv-acme-db01 -U sa -P *** -Q \"select 1\"" },
        { "sqlcmd -S srv -U sa -PS3cr", "sqlcmd -S srv -U sa -P***" },
        { "mysql -u root -pS3cr acme", "mysql -u root -p*** acme" },
        { "mysqldump.exe -h db -u root \"-pS3cr\" acme", "mysqldump.exe -h db -u root \"-p***\" acme" },
        { "7z x archive.7z -pS3cr -oC:\\out", "7z x archive.7z -p*** -oC:\\out" },
        { "unzip -P S3cr archive.zip", "unzip -P *** archive.zip" },
        // net.exe positional passwords.
        { "net use Z: \\\\fs01\\projects S3cr /user:acme\\jan", "net use Z: \\\\fs01\\projects *** /user:acme\\jan" },
        { "net use \\\\fs01\\projects /user:acme\\jan S3cr /persistent:no", "net use \\\\fs01\\projects /user:acme\\jan *** /persistent:no" },
        { "net user jan S3cr /add", "net user jan *** /add" },
        { "powershell -c \"$p = ConvertTo-SecureString 'S3cr' -AsPlainText -Force\"", "powershell -c \"$p = ConvertTo-SecureString *** -AsPlainText -Force\"" },
        // key=value, connection strings, environment, JSON.
        { "app.exe \"Server=db01;User ID=sa;Password=S3cr;Database=acme\"", "app.exe \"Server=db01;User ID=sa;Password=***;Database=acme\"" },
        { "app.exe Server=db01;Pwd=S3cr;", "app.exe Server=db01;Pwd=***;" },
        { "cmd /c set PGPASSWORD=S3cr&& psql -h db", "cmd /c set PGPASSWORD=***&& psql -h db" },
        { "env AWS_SECRET_ACCESS_KEY=S3cr aws s3 ls", "env AWS_SECRET_ACCESS_KEY=*** aws s3 ls" },
        { "azcopy copy \"https://acme.blob.example/c?sv=2022&sig=S3crABC%2B\" .", "azcopy copy \"https://acme.blob.example/c?sv=2022&sig=***\" ." },
        { "app --config {\"password\":\"S3cr\"}", "app --config {\"password\":***}" },
        // URL credentials.
        { "git clone https://jan:hunter2@git.acme.example/repo.git", "git clone https://jan:***@git.acme.example/repo.git" },
        { "git clone https://jan:p@ss-hunter2@git.acme.example/repo.git", "git clone https://jan:***@git.acme.example/repo.git" },
        { "winscp.exe sftp://jan:S3cr@srv-acme-01/", "winscp.exe sftp://jan:***@srv-acme-01/" },
        { "app jdbc:mysql://root:S3cr@db01:3306/acme", "app jdbc:mysql://root:***@db01:3306/acme" },
        { "git clone https://S3crTOKEN1234567890abcd@github.example/acme/x.git", "git clone https://***@github.example/acme/x.git" },
        // Headers and token shapes.
        { "curl -u jan:S3cr https://api.acme.example", "curl -u jan:*** https://api.acme.example" },
        { "curl -H \"Authorization: Bearer S3cr.abc.def\" https://api.acme.example", "curl -H \"Authorization: Bearer ***\" https://api.acme.example" },
        { "curl -H \"X-Api-Key: S3cr\" https://api.acme.example", "curl -H \"X-Api-Key: ***\" https://api.acme.example" },
        { "tool AKIAS3CRABCDEFGHIJKL", "tool ***" },
        { "tool ghp_S3cr0123456789abcdefghijklmnopqrstuv", "tool ***" },
        // Repeated occurrences.
        { "a -pw S3cr1 b -pw S3cr2 c --password=S3cr3", "a -pw *** b -pw *** c --password=***" },
        // Unterminated quote: everything after it goes.
        { "plink -pw \"S3cr never closed", "plink -pw ***" },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Secrets_are_masked(string input, string expected)
    {
        var redacted = SecretRedactor.RedactCommandLine(input);

        Assert.Equal(expected, redacted);
        Assert.DoesNotContain("S3cr", redacted, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("hunter2", redacted, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Redaction_is_idempotent(string input, string expected)
    {
        Assert.Equal(expected, SecretRedactor.RedactCommandLine(SecretRedactor.RedactCommandLine(input)));
    }

    [Theory]
    [InlineData("mstsc.exe /v:srv-acme-db01:3390 /f")]
    [InlineData("ssh -p 2222 -i C:\\keys\\id_ed25519 admin@srv-acme-01")]
    [InlineData("putty.exe -ssh -P 22 -l jan -load \"Acme Prod\" srv-acme-01")]
    [InlineData("plink -batch deploy@build-01 uptime")]
    [InlineData("docker login --password-stdin -u jan registry.acme.example")]
    [InlineData("notepad.exe C:\\Docs\\password-policy.txt")]
    [InlineData("mysql -u root -p acme")]
    [InlineData("mysql -P 3306 -h db01 -u root")]
    [InlineData("ssh -o PasswordAuthentication=no srv01")]
    [InlineData("\"C:\\Program Files\\Microsoft Office\\root\\Office16\\EXCEL.EXE\" \"C:\\Clients\\Acme\\Budget.xlsx\"")]
    [InlineData("git clone ssh://git@code.acme.example/acme/billing.git")]
    [InlineData("https://acme.example:8443/path?page=2")]
    [InlineData("code.exe --folder-uri vscode-remote://ssh-remote+srv01/home/jan")]
    [InlineData("C:\\Windows\\system32\\cmd.exe /c dir")]
    public void Nothing_to_redact_is_unchanged(string input)
    {
        Assert.Equal(input, SecretRedactor.RedactCommandLine(input));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Null_or_empty_gives_empty(string? input)
    {
        Assert.Equal("", SecretRedactor.RedactCommandLine(input));
    }

    [Fact]
    public void Huge_input_finishes_and_does_not_leak()
    {
        var input = string.Concat(Enumerable.Repeat("-pw S3cr ", 5000)) + new string('a', 50_000);

        var redacted = SecretRedactor.RedactCommandLine(input);

        Assert.DoesNotContain("S3cr", redacted, StringComparison.Ordinal);
    }
}

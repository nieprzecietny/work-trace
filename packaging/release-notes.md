## Download

| File | What it is |
|---|---|
| `WorkTrace-Setup-{{VERSION}}-x64.exe` | Installer. Installs for the current user, no administrator rights needed; upgrades a previous version in place. |
| `WorkTrace-{{VERSION}}-win-x64-portable.zip` | The ready application. Unpack anywhere and run `WorkTrace.App.exe`. |
| `SHA256SUMS.txt` | Checksums of the two files above. |

Requires Windows 10 (version 2004) or Windows 11, 64-bit. The .NET runtime is included.

The files are not code-signed yet, so Windows SmartScreen asks before the first start: choose "More info",
then "Run anyway". Your data stays in `%LOCALAPPDATA%\WorkTrace` and is kept across upgrades and uninstalling.

Using WorkTrace to bill commercial work? See
[COMMERCIAL.md](https://github.com/nieprzecietny/work-trace/blob/main/COMMERCIAL.md).

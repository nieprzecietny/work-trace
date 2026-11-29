; Classic per-user installer for WorkTrace (Inno Setup). Built by packaging/build-installer.ps1, which publishes the app
; and passes the defines below; compiling this file alone uses the defaults.

#ifndef AppVersion
  #define AppVersion "0.1.0"
#endif
#ifndef Arch
  #define Arch "x64"
#endif
#ifndef SourceDir
  #define SourceDir AddBackslash(SourcePath) + "..\..\.artifacts\publish\win-" + Arch
#endif
#ifndef OutputDir
  #define OutputDir AddBackslash(SourcePath) + "..\..\.artifacts\installer"
#endif
#define RepoRoot AddBackslash(SourcePath) + "..\.."

[Setup]
; Never change AppId: upgrades find and replace the previous installation by it.
AppId={{A71EE7C5-405C-4ACE-8578-EE705857C695}
AppName=WorkTrace
AppVersion={#AppVersion}
AppVerName=WorkTrace {#AppVersion}
AppPublisher=WorkTrace
AppPublisherURL=https://github.com/nieprzecietny/work-trace
VersionInfoVersion={#AppVersion}.0
; Per user, no elevation: the tray app must run unelevated (an elevated process gets no document paths from Office).
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\WorkTrace
DisableProgramGroupPage=yes
DefaultGroupName=WorkTrace
UninstallDisplayName=WorkTrace
UninstallDisplayIcon={app}\WorkTrace.App.exe
SetupIconFile={#RepoRoot}\src\WorkTrace.App\app.ico
#if FileExists(RepoRoot + "\LICENSE")
LicenseFile={#RepoRoot}\LICENSE
#endif
OutputDir={#OutputDir}
OutputBaseFilename=WorkTrace-Setup-{#AppVersion}-{#Arch}
#if Arch == "arm64"
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#else
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#endif
MinVersion=10.0.19041
; Every run writes "Setup Log <date> #<n>.txt" into %TEMP%, so an installation that went wrong can be diagnosed
; afterwards. The log holds file names of the program only.
SetupLogging=yes
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
; A running WorkTrace holds this mutex (src/WorkTrace.App/Hosting/SingleInstance.cs, RunningMutexName); setup and
; uninstall ask to close it first. The Restart Manager additionally detects locked files.
AppMutex=WorkTrace.App.Running
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "pl"; MessagesFile: "compiler:Languages\Polish.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
pl.DataKept=Dane programu WorkTrace zostały zachowane w folderze:%n%1%n%nUsuń ten folder ręcznie, jeśli nie są już potrzebne.
en.DataKept=Your WorkTrace data has been kept in:%n%1%n%nDelete that folder yourself if you no longer need it.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\WorkTrace"; Filename: "{app}\WorkTrace.App.exe"
Name: "{autodesktop}\WorkTrace"; Filename: "{app}\WorkTrace.App.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\WorkTrace.App.exe"; Description: "{cm:LaunchProgram,WorkTrace}"; Flags: nowait postinstall skipifsilent

[Code]
const
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  RunValue = 'WorkTrace'; { RegistryAutostart.ValueName in src/WorkTrace.App/Services/Autostart.cs }

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Command: String;
begin
  if CurUninstallStep = usUninstall then
  begin
    { Remove the autostart value the app writes, but only when it points at this installation. }
    if RegQueryStringValue(HKCU, RunKey, RunValue, Command) and
       (Pos(Lowercase(ExpandConstant('{app}\')), Lowercase(Command)) > 0) then
      RegDeleteValue(HKCU, RunKey, RunValue);
  end;

  { The database stays: %LOCALAPPDATA%\WorkTrace (src/WorkTrace.App/Runtime/DataPaths.cs). }
  if (CurUninstallStep = usPostUninstall) and not UninstallSilent then
    MsgBox(FmtMessage(CustomMessage('DataKept'), [ExpandConstant('{localappdata}\WorkTrace')]), mbInformation, MB_OK);
end;

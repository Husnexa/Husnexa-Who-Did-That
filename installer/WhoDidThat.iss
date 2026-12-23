; Who Did That installer (Inno Setup 6). Build it with:  .\scripts\build.ps1 -Installer
; AppName, AppGuid and Source are only given from outside to try an update beside the real app.
#ifndef AppName
  #define AppName "Who Did That"
#endif
#ifndef AppGuid
  #define AppGuid "B41E7A90-52C8-4D3B-8E16-9F7A03D5C264"
#endif
#ifndef Source
  #define Source "..\publish\small\WhoDidThat.exe"
#endif
#define Maker   "M. Husnan"
#ifndef AppVersion
  #define AppVersion "1.5.0"
#endif

[Setup]
; Keep this GUID forever: a newer installer finds the older install by it.
AppId={{{#AppGuid}}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#Maker}
AppPublisherURL=https://github.com/Husnexa
AppCopyright=Copyright (C) 2026 {#Maker}
DefaultDirName={autopf}\{#AppName}
DisableProgramGroupPage=yes
; For the current user, without an administrator prompt; "all users" can be chosen.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
OutputDir=..\dist
OutputBaseFilename=WhoDidThat-Setup-{#AppVersion}
SetupIconFile=..\src\WhoDidThat\Assets\icon.ico
UninstallDisplayIcon={app}\WhoDidThat.exe
LicenseFile=..\LICENSE
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
VersionInfoVersion={#AppVersion}
VersionInfoCompany={#Maker}
VersionInfoDescription={#AppName} Setup

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; Flags: unchecked
Name: "startup"; Description: "&Start with Windows, so that it is there when something happens"

[Files]
Source: "{#Source}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\WhoDidThat.exe"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\WhoDidThat.exe"; Tasks: desktopicon

[Registry]
; The same entry that the app's own "Start with Windows" switch writes and removes.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "{#AppName}"; ValueData: """{app}\WhoDidThat.exe"" --quiet"; Tasks: startup
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "{#AppName}"; Flags: dontcreatekey uninsdeletevalue

[UninstallRun]
Filename: "{app}\WhoDidThat.exe"; Parameters: "--exit"; RunOnceId: "EndApp"

[UninstallDelete]
; The app keeps nothing but its options.
Type: files; Name: "{localappdata}\{#AppName}\options.json"
Type: dirifempty; Name: "{localappdata}\{#AppName}"

[Run]
Filename: "{app}\WhoDidThat.exe"; Description: "Start {#AppName}"; Flags: nowait postinstall skipifsilent
; An update that was started from inside the app opens the app again.
Filename: "{app}\WhoDidThat.exe"; Parameters: "{code:HowToStart}"; Flags: nowait runasoriginaluser; Check: Relaunch

[Code]
{ The app needs the .NET Desktop Runtime. When this PC has none, it is fetched from Microsoft, about 60 MB, and
  installed by Microsoft's own setup, which Windows asks about. TestDownload is only for trying that out. }
#ifdef TestDownload
  #define RuntimeUrl "https://builds.dotnet.microsoft.com/dotnet/release-metadata/releases-index.json"
#else
  #define RuntimeUrl "https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-x64.exe"
#endif

var
  Download: TDownloadWizardPage;

function Relaunch: Boolean;
begin
  Result := ExpandConstant('{param:RELAUNCH|0}') <> '0';
end;

{ The window comes back when it was open before the update. }
function HowToStart(Param: String): String;
begin
  Result := '--quiet';
  if ExpandConstant('{param:RELAUNCH|0}') = 'open' then Result := '';
end;

function HasRuntime: Boolean;
var
  Found: TFindRec;
  Folder: String;
begin
  Result := False;
#ifndef TestDownload
  Folder := ExpandConstant('{commonpf64}\dotnet\');
  if IsArm64 then Folder := Folder + 'x64\';
  if FindFirst(Folder + 'shared\Microsoft.WindowsDesktop.App\*', Found) then
  try
    repeat
      if StrToIntDef(Copy(Found.Name, 1, Pos('.', Found.Name) - 1), 0) >= 8 then Result := True;
    until Result or not FindNext(Found);
  finally
    FindClose(Found);
  end;
#endif
end;

procedure InitializeWizard;
begin
  Download := CreateDownloadPage('Getting .NET from Microsoft', 'Who Did That needs the .NET Desktop Runtime, which this PC does not have yet.', nil);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
begin
  Result := '';
  { An older version that still runs beside the clock is asked to end. }
  if FileExists(ExpandConstant('{app}\WhoDidThat.exe')) then
    Exec(ExpandConstant('{app}\WhoDidThat.exe'), '--exit', '', SW_HIDE, ewWaitUntilTerminated, Code);
  if HasRuntime then Exit;
  Download.Clear;
  Download.Add('{#RuntimeUrl}', 'dotnet-runtime.exe', '');
  Download.Show;
  try
    try
      Download.Download;
#ifdef TestDownload
      Log('Test: download worked');
#else
      if not ShellExec('', ExpandConstant('{tmp}\dotnet-runtime.exe'), '/install /passive /norestart', '', SW_SHOW, ewWaitUntilTerminated, Code) then
        Log('The .NET setup did not start: ' + SysErrorMessage(Code));
      if Code = 3010 then NeedsRestart := True;
#endif
    except
      Log('The .NET download failed: ' + GetExceptionMessage);
    end;
  finally
    Download.Hide;
  end;
  if HasRuntime then NeedsRestart := False
  else Result := 'The .NET Desktop Runtime could not be installed. Get it from https://dotnet.microsoft.com/download/dotnet/10.0 and start this setup again, or use the portable version of Who Did That, which needs no .NET.';
end;

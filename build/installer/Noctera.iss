; Noctera installer (Inno Setup 6). Built by CI:
;   iscc /DAppVersion=0.1.N /DSourceDir=..\..\publish build\installer\Noctera.iss
; Asks Windows for administrator rights once, here, and installs to Program Files. It then registers a task that
; opens Noctera with administrator rights, so Noctera itself never has to ask (see Platform\Elevation.cs).

#ifndef AppVersion
  #define AppVersion "0.1.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\..\publish"
#endif

[Setup]
AppId={{6F1C2A57-3B0E-4E36-9C7A-5D2B8E41A9C3}
AppName=Afina
AppVersion={#AppVersion}
AppVerName=Afina {#AppVersion}
AppPublisher=Noctera
AppPublisherURL=https://noctera.net/
AppUpdatesURL=https://noctera.net/
VersionInfoVersion={#AppVersion}
PrivilegesRequired=admin
; Shortcuts and the start-with-Windows entry are for the account installing it, which is who uses Noctera.
UsedUserAreasWarning=no
DefaultDirName={autopf}\Noctera
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=yes
DefaultGroupName=Afina
UninstallDisplayIcon={app}\Noctera.exe
UninstallDisplayName=Afina
OutputDir=..\..\installer-out
OutputBaseFilename=Noctera-Setup-{#AppVersion}
SetupIconFile=..\..\src\Noctera.App\Assets\Noctera.ico
WizardStyle=modern
WizardImageFile=wizard-164.bmp,wizard-410.bmp
WizardSmallImageFile=small-55.bmp,small-138.bmp
Compression=lzma2/max
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
; Closes a running Noctera before replacing it (it puts back any work mode as it closes).
CloseApplications=force
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Messages]
WelcomeLabel2=This will install Noctera {#AppVersion}.%n%nWindows asks once, now, for permission. After that Noctera never asks again, and changes nothing on your PC until you ask.

[Tasks]
Name: "desktopicon"; Description: "Add a desktop shortcut"; Flags: unchecked
Name: "startup"; Description: "Start Noctera with Windows, in the tray (keeps work modes ready)"

[Files]
Source: "{#SourceDir}\Noctera.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\OFL-*.txt"; DestDir: "{app}"; Flags: ignoreversion skipifsourcedoesntexist
; Intel PresentMon, for frame-rate measurement in Game reports (runs only once that's turned on).
Source: "{#SourceDir}\PresentMon.exe"; DestDir: "{app}"; Flags: ignoreversion skipifsourcedoesntexist
Source: "{#SourceDir}\PresentMon-LICENSE.txt"; DestDir: "{app}"; Flags: ignoreversion skipifsourcedoesntexist

[Icons]
Name: "{userprograms}\Afina"; Filename: "{app}\Noctera.exe"
Name: "{userdesktop}\Afina"; Filename: "{app}\Noctera.exe"; Tasks: desktopicon

[InstallDelete]
; Shortcuts from before the app was named Afina: first "Noctera", then "Afina by Noctera".
Type: files; Name: "{userprograms}\Noctera.lnk"
Type: files; Name: "{userdesktop}\Noctera.lnk"
Type: files; Name: "{userprograms}\Afina by Noctera.lnk"
Type: files; Name: "{userdesktop}\Afina by Noctera.lnk"

[Registry]
; The same entry the Settings page turns on and off. Removed on uninstall.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "Noctera"; \
  ValueData: """{app}\Noctera.exe"" --background"; Tasks: startup; Flags: uninsdeletevalue

[Run]
; The task that opens Noctera with administrator rights, without asking each time.
Filename: "{app}\Noctera.exe"; Parameters: "--register-elevation"; Flags: runhidden waituntilterminated
; Interactive install: offer to open it. Quiet update from inside Noctera: open it again on its own.
Filename: "{app}\Noctera.exe"; Description: "Open Noctera"; Flags: nowait postinstall skipifsilent
Filename: "{app}\Noctera.exe"; Parameters: "{code:ReopenArgs}"; Flags: nowait; Check: WizardSilent

[UninstallRun]
Filename: "{app}\Noctera.exe"; Parameters: "--unregister-elevation"; Flags: runhidden waituntilterminated; RunOnceId: "NocteraTask"

[Code]
// An automatic update started while Noctera was in the tray reopens it there ("/REOPEN=background").
function ReopenArgs(Param: String): String;
begin
  if ExpandConstant('{param:REOPEN|}') = 'background' then Result := '--background' else Result := '';
end;

// Asks a running Noctera to close the proper way ("Noctera.exe --quit"): it ends any work mode,
// puts everything back, and exits. Used before installing over it and before uninstalling.
procedure QuitRunningNoctera(Exe: String);
var
  Code: Integer;
begin
  if FileExists(Exe) then
    Exec(Exe, '--quit', '', SW_HIDE, ewWaitUntilTerminated, Code);
end;

// Before Noctera ran with administrator rights it was installed for one account, under AppData\Local\Programs.
// That copy is closed and removed quietly (its uninstaller keeps the user's data), so only the new one is left.
procedure RemoveOldPerUserCopy();
var
  Dir: String;
  Code: Integer;
begin
  Dir := ExpandConstant('{localappdata}\Programs\Noctera');
  if not FileExists(Dir + '\unins000.exe') then exit;
  QuitRunningNoctera(Dir + '\Noctera.exe');
  Exec(Dir + '\unins000.exe', '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART', '', SW_HIDE, ewWaitUntilTerminated, Code);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  QuitRunningNoctera(ExpandConstant('{app}\Noctera.exe'));
  RemoveOldPerUserCopy();
  Result := '';
end;

function InitializeUninstall(): Boolean;
begin
  QuitRunningNoctera(ExpandConstant('{app}\Noctera.exe'));
  Result := True;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  // The start-with-Windows entry may have been turned on later, from Settings.
  if CurUninstallStep = usPostUninstall then
    RegDeleteValue(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Run', 'Noctera');
end;

// The user's restore points, Proof readings and settings (AppData\Local\Noctera) are kept on uninstall.

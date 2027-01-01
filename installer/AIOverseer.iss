; AIOverseer — Windows 11 Installer Script (Inno Setup 6)
; Compile with: iscc installer\AIOverseer.iss
; Optional Authenticode Signing:
;   iscc /S"signtool=signtool.exe sign /tr http://timestamp.digicert.com /td sha256 /fd sha256 /a $f" installer\AIOverseer.iss

#define MyAppName "AIOverseer"
#define MyAppVersion "1.2.1"
#define MyAppPublisher "schadowere"
#define MyAppURL "https://github.com/schadowere/AIOverseer"
#define MyAppExeName "AIOverseer.exe"

[Setup]
AppId={{8F9C3E6B-4C7A-4D25-9B4E-A18F2C0D94E1}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}/issues
AppUpdatesURL={#MyAppURL}/releases
DefaultDirName={localappdata}\Programs\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\dist
OutputBaseFilename=AIOverseer-Setup-{#MyAppVersion}
SetupIconFile=..\assets\AIOverseer.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
LicenseFile=..\LICENSE
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
AppMutex=Local\AIOverseer_SingleInstance_Mutex_v1
CloseApplications=force
RestartApplications=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "german"; MessagesFile: "compiler:Languages\German.isl"

[CustomMessages]
english.AutostartTask=Start AIOverseer automatically with Windows (minimized to taskbar)
german.AutostartTask=AIOverseer automatisch mit Windows starten (minimiert in Taskleiste)
english.AutostartGroup=Startup:
german.AutostartGroup=Autostart:
english.DesktopIconTask=Create a desktop shortcut
german.DesktopIconTask=Desktop-Verknüpfung erstellen
english.ShortcutsGroup=Shortcuts:
german.ShortcutsGroup=Verknüpfungen:
english.UninstallShortcut=Uninstall {#MyAppName}
german.UninstallShortcut={#MyAppName} deinstallieren
english.LaunchNow=Launch {#MyAppName} now
german.LaunchNow={#MyAppName} jetzt starten

[Tasks]
Name: "autostart"; Description: "{cm:AutostartTask}"; GroupDescription: "{cm:AutostartGroup}"; Flags: unchecked
Name: "desktopicon"; Description: "{cm:DesktopIconTask}"; GroupDescription: "{cm:ShortcutsGroup}"; Flags: unchecked

[Files]
Source: "..\dist\AIOverseer.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\legal\PRIVACY.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\legal\THIRD_PARTY_NOTICES.txt"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\{cm:UninstallShortcut}"; Filename: "{uninstallexe}"
Name: "{userdesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "AIOverseer"; ValueData: """{app}\{#MyAppExeName}"" --autostart"; Flags: uninsdeletevalue; Tasks: autostart

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchNow}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
Type: files; Name: "{app}\AIOverseer.prev.exe"

[Code]
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
  begin
    { Always clean Autostart keys even if enabled inside Settings after install }
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'AIOverseer');
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'AgentMute');
  end;
end;

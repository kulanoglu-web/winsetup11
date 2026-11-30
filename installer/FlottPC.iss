; Inno Setup 6 – baut FlottPC-Setup.exe
; Vorher: build.ps1 ausführen (legt die Dateien in ..\publish ab)

#define AppName "FlottPC"
#define AppVersion "0.2.0"
#define AppPublisher "FlottPC"
#define AppExe "FlottPC.exe"

[Setup]
AppId={{6F1C2B7A-4E7D-4C55-9F7B-2C8E5A1D3F90}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#AppPublisher}
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
OutputDir=..\dist
OutputBaseFilename=FlottPC-Setup-{#AppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
UninstallDisplayIcon={app}\{#AppExe}
CloseApplications=yes

[Languages]
Name: "de"; MessagesFile: "compiler:Languages\German.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "..\publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
; shellexec, weil die App Administratorrechte anfordert
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent shellexec

[UninstallDelete]
Type: filesandordirs; Name: "{localappdata}\FlottPC"

[Registry]
; Zustand der von FlottPC auf „Manuell“ gestellten Dienste beim Deinstallieren entfernen
Root: HKLM; Subkey: "SOFTWARE\FlottPC"; Flags: uninsdeletekey dontcreatekey

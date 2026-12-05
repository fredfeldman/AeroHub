#define MyAppName "AeroHub"
#define MyAppVersion "0.3.0"
#define MyAppPublisher "AeroHub"
#define MyAppExeName "AeroHub.Api.exe"

[Setup]
AppId={{A6E2B7F1-6A16-4E07-9D31-6C4F8A6B0F44}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={localappdata}\Programs\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
OutputDir=..\release\installer\setup
OutputBaseFilename=AeroHub-Setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
; The app is a self-contained win-x64 build: refuse 32-bit Windows instead of installing
; something that can't start. (x64compatible also covers Arm64 Windows, which runs x64 apps.)
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
UninstallDisplayIcon={app}\{#MyAppExeName}

[InstallDelete]
; The console's asset file names carry a content hash, so each upgrade would otherwise leave the
; previous version's files behind. Data lives in %LOCALAPPDATA%\AeroHub, not here.
Type: filesandordirs; Name: "{app}\wwwroot"

[Files]
Source: "..\release\installer\publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\AeroHub"; Filename: "{app}\{#MyAppExeName}"; Parameters: "--urls http://localhost:5157"; WorkingDir: "{app}"
Name: "{autodesktop}\AeroHub"; Filename: "{app}\{#MyAppExeName}"; Parameters: "--urls http://localhost:5157"; WorkingDir: "{app}"; Tasks: desktopicon

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Additional shortcuts:"

[Run]
Filename: "{app}\{#MyAppExeName}"; Parameters: "--urls http://localhost:5157"; WorkingDir: "{app}"; Description: "Launch AeroHub"; Flags: nowait postinstall skipifsilent
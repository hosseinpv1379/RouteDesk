#define AppName "RouteDesk"
#define AppVersion "0.3.0"
[Setup]
AppId={{FF063920-2688-4B71-9573-19F4F4ECD243}
AppName={#AppName}
AppVersion={#AppVersion}
DefaultDirName={localappdata}\Programs\RouteDesk
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x86compatible or arm64
OutputDir=..\product
OutputBaseFilename=RouteDesk-Setup
Compression=lzma2
WizardStyle=modern
UninstallDisplayIcon={app}\RouteDesk.exe
#ifdef UseSigning
SignTool=RouteDeskSign
SignedUninstaller=yes
#endif

[Files]
Source: "..\product\RouteDesk-win-x64.exe"; DestDir: "{app}"; DestName: "RouteDesk.exe"; Check: IsX64
Source: "..\product\RouteDesk-win-arm64.exe"; DestDir: "{app}"; DestName: "RouteDesk.exe"; Check: IsArm64
Source: "..\product\RouteDesk-win-x86.exe"; DestDir: "{app}"; DestName: "RouteDesk.exe"; Check: not IsWin64

[Icons]
Name: "{autoprograms}\RouteDesk"; Filename: "{app}\RouteDesk.exe"

[Run]
Filename: "{app}\RouteDesk.exe"; Description: "Open RouteDesk"; Flags: nowait postinstall skipifsilent

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "RouteDesk"; Flags: dontcreatekey uninsdeletevalue

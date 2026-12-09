#define AppName "RouteDesk"
#ifndef PayloadDir
  #define PayloadDir "..\product"
#endif
#ifndef AppVersion
  #define AppVersion GetVersionNumbersString(PayloadDir + "\RouteDesk-win-x64.exe")
#endif
[Setup]
AppId={{FF063920-2688-4B71-9573-19F4F4ECD243}
AppName={#AppName}
AppVersion={#AppVersion}
DefaultDirName={autopf}\RouteDesk
DisableDirPage=no
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x86compatible or arm64
OutputDir=..\product
#ifdef OfflinePayloadDir
OutputBaseFilename=RouteDesk-Offline-Setup
LicenseFile={#OfflinePayloadDir}\Offline-Licenses.txt
#else
OutputBaseFilename=RouteDesk-Setup
#endif
Compression=lzma2
WizardStyle=modern
SetupIconFile=..\App\Assets\RouteDesk.ico
UninstallDisplayIcon={app}\RouteDesk.exe
#ifdef UseSigning
SignTool=RouteDeskSign
SignedUninstaller=yes
#endif

[Files]
#ifdef OfflinePayloadDir
Source: "{#PayloadDir}\RouteDesk-win-*.exe"; Flags: dontcopy
Source: "{#OfflinePayloadDir}\WireSock-*.exe"; Flags: dontcopy
Source: "{#OfflinePayloadDir}\DesktopRuntime-*.exe"; Flags: dontcopy
Source: "WireSock-EULA.txt"; DestDir: "{app}\ThirdPartyNotices"
Source: "DotNet-Library-License.txt"; DestDir: "{app}\ThirdPartyNotices"
#endif
Source: "{#PayloadDir}\RouteDesk-win-x64.exe"; DestDir: "{app}"; DestName: "RouteDesk.exe"; Flags: ignoreversion; Check: IsX64OS
Source: "{#PayloadDir}\RouteDesk-win-arm64.exe"; DestDir: "{app}"; DestName: "RouteDesk.exe"; Flags: ignoreversion; Check: IsArm64
Source: "{#PayloadDir}\RouteDesk-win-x86.exe"; DestDir: "{app}"; DestName: "RouteDesk.exe"; Flags: ignoreversion; Check: IsX86OS
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"
Source: "..\ThirdPartyNotices\*.txt"; DestDir: "{app}\ThirdPartyNotices"

[Icons]
Name: "{autoprograms}\RouteDesk"; Filename: "{app}\RouteDesk.exe"

[Run]
Filename: "{app}\RouteDesk.exe"; Description: "Open RouteDesk"; Flags: nowait postinstall skipifsilent

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "RouteDesk"; Flags: dontcreatekey uninsdeletevalue; Check: not IsAdminInstallMode

[Code]
#ifdef OfflinePayloadDir
#include "OfflinePrerequisites.iss"
#endif

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := (PageID = wpSelectDir) and (ExpandConstant('{param:RouteDeskUpdate|0}') = '1');
#ifdef OfflinePayloadDir
  if PageID = wpLicense then
    Result := InitialProbe = 0;
#endif
end;

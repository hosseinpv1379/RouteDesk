#define AppName "vipnetworkvpn"
#ifndef PayloadDir
  #define PayloadDir "..\product"
#endif
#ifndef AppVersion
  #define AppVersion GetVersionNumbersString(PayloadDir + "\RouteDesk-Installed-x64.exe")
#endif
#ifndef TargetArchitecture
  #define TargetArchitecture ""
#endif
[Setup]
AppId={{FF063920-2688-4B71-9573-19F4F4ECD243}
AppName={#AppName}
AppVersion={#AppVersion}
DefaultDirName={autopf}\{#AppName}
DisableDirPage=no
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
OutputDir=..\product
#ifdef OfflinePayloadDir
  #if TargetArchitecture == "x64"
ArchitecturesAllowed=x64os
  #elif TargetArchitecture == "arm64"
ArchitecturesAllowed=arm64
  #elif TargetArchitecture == "x86"
ArchitecturesAllowed=x86os
  #else
    #error Invalid offline installer architecture
  #endif
OutputBaseFilename=RouteDesk-{#TargetArchitecture}
LicenseFile={#OfflinePayloadDir}\Offline-Licenses.txt
#else
ArchitecturesAllowed=x86compatible or arm64
OutputBaseFilename=RouteDesk-Setup
LicenseFile=DotNet-Library-License.txt
#endif
Compression=lzma2
WizardStyle=modern
SetupIconFile=..\App\Assets\vipnetworkvpn.ico
UninstallDisplayIcon={app}\{code:InstalledExe}
#ifdef UseSigning
SignTool=RouteDeskSign
SignedUninstaller=yes
#endif

[Files]
#ifdef OfflinePayloadDir
Source: "{#PayloadDir}\RouteDesk-Prerequisites-{#TargetArchitecture}.exe"; Flags: dontcopy
Source: "{#OfflinePayloadDir}\WireSock-{#TargetArchitecture}.exe"; Flags: dontcopy
Source: "{#OfflinePayloadDir}\DesktopRuntime-{#TargetArchitecture}.exe"; Flags: dontcopy
Source: "{#PayloadDir}\RouteDesk-Installed-{#TargetArchitecture}.exe"; DestDir: "{app}"; DestName: "{code:InstalledExe}"; Flags: ignoreversion
Source: "WireSock-EULA.txt"; DestDir: "{app}\ThirdPartyNotices"
  #if TargetArchitecture == "x64"
Source: "{#OfflinePayloadDir}\xray-x64\*"; DestDir: "{app}\xray"; Flags: ignoreversion
  #endif
#else
Source: "{#PayloadDir}\RouteDesk-Prerequisites-x64.exe"; Flags: dontcopy
Source: "{#PayloadDir}\RouteDesk-Prerequisites-arm64.exe"; Flags: dontcopy
Source: "{#PayloadDir}\RouteDesk-Prerequisites-x86.exe"; Flags: dontcopy
Source: "{#PayloadDir}\RouteDesk-Installed-x64.exe"; DestDir: "{app}"; DestName: "{code:InstalledExe}"; Flags: ignoreversion; Check: IsX64OS
Source: "{#PayloadDir}\RouteDesk-Installed-arm64.exe"; DestDir: "{app}"; DestName: "{code:InstalledExe}"; Flags: ignoreversion; Check: IsArm64
Source: "{#PayloadDir}\RouteDesk-Installed-x86.exe"; DestDir: "{app}"; DestName: "{code:InstalledExe}"; Flags: ignoreversion; Check: IsX86OS
#endif
Source: "DotNet-Library-License.txt"; DestDir: "{app}\ThirdPartyNotices"
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"
Source: "..\ThirdPartyNotices\*.txt"; DestDir: "{app}\ThirdPartyNotices"

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{code:InstalledExe}"

[Run]
Filename: "{app}\{code:InstalledExe}"; Description: "Open {#AppName}"; Flags: nowait postinstall skipifsilent

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "RouteDesk"; Flags: dontcreatekey uninsdeletevalue; Check: not IsAdminInstallMode

[Code]
#include "OfflinePrerequisites.iss"

// Keep existing startup entries and pinned shortcuts valid on in-place upgrades.
function InstalledExe(Param: String): String;
begin
  if FileExists(ExpandConstant('{app}\RouteDesk.exe')) then
    Result := 'RouteDesk.exe'
  else
    Result := 'vipnetworkvpn.exe';
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := (PageID = wpSelectDir) and (ExpandConstant('{param:RouteDeskUpdate|0}') = '1');
  if PageID = wpLicense then
    Result := InitialProbe = 0;
end;

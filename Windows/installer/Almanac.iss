; Per-user installer: no administrator rights needed.
#define AppVersion "0.1.0"
[Setup]
AppId={{6E0B1D7C-2B0F-4C7A-9F43-5A6C1E8D4B21}
AppName=Almanac
AppVersion={#AppVersion}
AppPublisher=AtlasOmnia
AppPublisherURL=https://github.com/AtlasOmnia/almanac
DefaultDirName={localappdata}\Programs\Almanac
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
LicenseFile=..\LICENSE
OutputDir=..\out
OutputBaseFilename=Almanac-{#AppVersion}-windows-x64-setup
UninstallDisplayIcon={app}\Almanac.App.exe
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
[Files]
Source: "..\publish\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
[Icons]
Name: "{autoprograms}\Almanac"; Filename: "{app}\Almanac.App.exe"
[Run]
Filename: "{app}\Almanac.App.exe"; Description: "Open Almanac"; Flags: nowait postinstall skipifsilent
[UninstallRun]
; Removes alerts still scheduled with Windows. Calendar data in %LOCALAPPDATA%\Almanac is kept.
Filename: "{app}\Almanac.App.exe"; Parameters: "--clear-alerts"; RunOnceId: "ClearAlerts"; Flags: waituntilterminated

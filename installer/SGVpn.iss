#ifndef PayloadDir
  #define PayloadDir SourcePath + "..\build"
#endif
#define AppVersion GetVersionNumbersString(PayloadDir + "\SGVpn.exe")

[Setup]
AppId={{CCB5B8E5-F9D4-419A-A2C8-AB09B2E47146}
AppName=SG VPN
AppVersion={#AppVersion}
VersionInfoVersion={#AppVersion}
DefaultDirName={autopf}\SG VPN Public
DefaultGroupName=SG VPN Public
DisableProgramGroupPage=yes
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=commandline
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0.17763
UninstallDisplayIcon={app}\SGVpn.exe
AppMutex=Local\SG VPN Public
CloseApplications=no
RestartApplications=no
WizardStyle=modern
Compression=lzma2
SolidCompression=yes
OutputBaseFilename=SGVpn-Setup-x64
OutputDir=..
InfoAfterFile=FirstRun.txt

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[Files]
Source: "{#PayloadDir}\SGVpn.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PayloadDir}\engine\SGVpnTun.exe"; DestDir: "{app}\engine"; Flags: ignoreversion
Source: "{#PayloadDir}\engine\SGVpnAwg.exe"; DestDir: "{app}\engine"; Flags: ignoreversion
Source: "{#PayloadDir}\engine\LICENSE"; DestDir: "{app}\engine"; Flags: ignoreversion
Source: "{#PayloadDir}\engine\Mihomo-LICENSE"; DestDir: "{app}\engine"; Flags: ignoreversion
Source: "ThirdParty.txt"; DestDir: "{app}\engine"; Flags: ignoreversion
Source: "FirstRun.txt"; DestDir: "{app}"; DestName: "Начало работы.txt"; Flags: ignoreversion

[Tasks]
Name: "desktopicon"; Description: "Добавить ярлык на рабочий стол"; Flags: unchecked

[Icons]
Name: "{group}\SG VPN"; Filename: "{app}\SGVpn.exe"; WorkingDir: "{app}"
Name: "{autodesktop}\SG VPN"; Filename: "{app}\SGVpn.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\SGVpn.exe"; Description: "Запустить SG VPN"; WorkingDir: "{app}"; Flags: nowait postinstall runasoriginaluser skipifsilent
Filename: "https://docs.amnezia.org/documentation/instructions/first-connect-amnezia-premium/"; Description: "Открыть инструкцию установки Amnezia Premium"; Flags: shellexec postinstall unchecked skipifsilent; Check: NeedsAmnezia

[Code]
function NeedsAmnezia: Boolean;
begin
  Result := not FileExists(ExpandConstant('{commonpf64}\AmneziaVPN\AmneziaVPN.exe')) or
    not FileExists(ExpandConstant('{commonpf64}\AmneziaVPN\AmneziaVPN-service.exe'));
end;

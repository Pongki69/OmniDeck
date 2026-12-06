#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif

[Setup]
AppId={{8CFE07C1-69EE-463A-A29C-1C270433B1E4}
AppName=OmniDeck
AppVersion={#AppVersion}
AppPublisher=Pongki69
AppPublisherURL=https://github.com/Pongki69/OmniDeck
; Install per-user so OmniDeck's signed in-app updater can replace its own files without admin rights.
DefaultDirName={localappdata}\Programs\OmniDeck
DefaultGroupName=OmniDeck
UninstallDisplayIcon={app}\OmniDeck.exe
OutputDir=..\
OutputBaseFilename=OmniDeck-Setup
SetupIconFile=..\HostServer\Assets\omnideck.ico
ArchitecturesAllowed=x64
ArchitecturesInstallIn64BitMode=x64
MinVersion=10.0
PrivilegesRequired=lowest
CloseApplications=yes
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
VersionInfoVersion={#AppVersion}
VersionInfoProductName=OmniDeck
VersionInfoCompany=Pongki69
Uninstallable=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "vigembus"; Description: "Install ViGEmBus (retired third-party kernel driver; required for virtual Xbox controller input)"; GroupDescription: "Controller support:"; Flags: checkedonce; Check: not IsViGEmInstalled
Name: "gamefps"; Description: "Allow game FPS and frame-time readings (adds your Windows account to the built-in ""Performance Log Users"" group, which PresentMon needs; asks for administrator approval; takes effect after you next sign in)"; GroupDescription: "Performance readings:"; Flags: checkedonce
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Shortcuts:"; Flags: unchecked
Name: "securedesktop"; Description: "Install the Secure Desktop Helper (a Windows service that lets your phone show and answer UAC prompts and the lock screen; asks for administrator approval; Windows' UAC settings stay unchanged)"; GroupDescription: "Security prompts:"; Flags: unchecked

[Files]
Source: "..\dist\OmniDeck\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "THIRD_PARTY_NOTICES.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\.tools\installers\ViGEmBus_1.22.0_x64_x86_arm64.exe"; DestDir: "{tmp}"; Flags: deleteafterinstall; Check: not IsViGEmInstalled
; Microsoft's Edge WebView2 bootstrapper, for game trailers. Windows 11 already has the runtime; this only runs where it's missing.
Source: "..\.tools\installers\MicrosoftEdgeWebview2Setup.exe"; DestDir: "{tmp}"; Flags: deleteafterinstall; Check: not IsWebView2Installed

[Icons]
Name: "{group}\OmniDeck"; Filename: "{app}\OmniDeck.exe"
Name: "{autodesktop}\OmniDeck"; Filename: "{app}\OmniDeck.exe"; Tasks: desktopicon

[Run]
Filename: "{tmp}\MicrosoftEdgeWebview2Setup.exe"; Parameters: "/silent /install"; StatusMsg: "Installing Microsoft Edge WebView2 (for game trailers)..."; Flags: waituntilterminated; Check: not IsWebView2Installed
Filename: "{tmp}\ViGEmBus_1.22.0_x64_x86_arm64.exe"; Description: "Install ViGEmBus virtual controller driver (retired third-party kernel driver)"; Tasks: vigembus; Flags: postinstall waituntilterminated skipifsilent runasoriginaluser
Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoProfile -Command ""Get-NetFirewallRule -DisplayName 'OmniDeck Game Stream (UDP 9050)' -ErrorAction SilentlyContinue | Remove-NetFirewallRule; New-NetFirewallRule -DisplayName 'OmniDeck Game Stream (UDP 9050)' -Direction Inbound -Protocol UDP -LocalPort 9050 -Action Allow -Profile Private -RemoteAddress LocalSubnet"""; Verb: "runas"; Flags: shellexec waituntilterminated
; S-1-5-32-559 is Performance Log Users on every Windows language. "Already a member" is not an error worth showing.
Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoProfile -Command ""try {{ Add-LocalGroupMember -SID 'S-1-5-32-559' -Member '{username}' -ErrorAction Stop }} catch {{ }}"""; StatusMsg: "Allowing game FPS readings..."; Tasks: gamefps; Verb: "runas"; Flags: shellexec waituntilterminated runhidden
Filename: "{app}\OmniDeck.exe"; Parameters: "--install-secure-desktop-helper"; StatusMsg: "Installing the Secure Desktop Helper..."; Tasks: securedesktop; Verb: "runas"; Flags: shellexec waituntilterminated
Filename: "{app}\OmniDeck.exe"; Description: "Launch OmniDeck"; Flags: postinstall nowait skipifsilent runasoriginaluser

[Registry]
; "Start OmniDeck when I sign in" is turned on from the app's Settings; remove it with the app.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueName: "OmniDeck"; Flags: uninsdeletevalue dontcreatekey

[UninstallRun]
Filename: "{app}\OmniDeck.exe"; Parameters: "--remove-secure-desktop-helper"; Verb: "runas"; Flags: shellexec waituntilterminated; RunOnceId: "RemoveSecureDesktopHelper"; Check: IsSecureDesktopHelperInstalled
Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoProfile -Command ""Get-NetFirewallRule -DisplayName 'OmniDeck Game Stream (UDP 9050)' -ErrorAction SilentlyContinue | Remove-NetFirewallRule"""; Verb: "runas"; Flags: shellexec waituntilterminated; RunOnceId: "RemoveFirewallRule"

[Code]
function IsSecureDesktopHelperInstalled(): Boolean;
begin
  Result := RegKeyExists(HKLM, 'SYSTEM\CurrentControlSet\Services\OmniDeckSecureDesktop');
end;

function IsWebView2Installed(): Boolean;
var
  Version: String;
begin
  // Machine-wide or per-user Evergreen runtime (Microsoft's documented detection keys).
  Result := (RegQueryStringValue(HKLM, 'SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', Version) and (Version <> '') and (Version <> '0.0.0.0'))
    or (RegQueryStringValue(HKCU, 'Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', Version) and (Version <> '') and (Version <> '0.0.0.0'));
end;

function IsViGEmInstalled(): Boolean;
begin
  Result := RegKeyExists(HKLM, 'SYSTEM\CurrentControlSet\Services\ViGEmBus');
end;

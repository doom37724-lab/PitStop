; PitStop installer (Inno Setup 6). Build with: tools\build-installer.ps1
; Installs just for the current user by default (no admin prompt); friends can pick "everyone" instead.

#define AppName "PitStop"
#define AppVersion "0.3.1"
#define Src "..\publish\PitStop"

[Setup]
AppId={{6E0C1B7A-5D2F-4C1E-9B5A-0F7C2D8E4A31}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=PitStop
AppComments=Quick pit stop for your PC. Looks first, changes nothing until you pick it, and every change can be undone except removing apps and Windows leftovers.
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir=..\dist
OutputBaseFilename=PitStop-Setup-{#AppVersion}
SetupIconFile=..\src\PitStop.App\pitstop.ico
UninstallDisplayIcon={app}\PitStop.exe
UninstallDisplayName={#AppName}
WizardStyle=modern dark
WizardImageFile=wizard.bmp
WizardSmallImageFile=wizard-small.bmp
WizardImageBackColor=#0D0F13
Compression=lzma2/ultra64
SolidCompression=yes
; ask to close a running PitStop before installing or uninstalling
AppMutex=Local\PitStop.SingleInstance
CloseApplications=yes

[Tasks]
; not ticked for you: adding itself to startup is the owner's choice (it can also be switched on later in Settings)
Name: "startup"; Description: "Start PitStop with Windows (it waits quietly by the clock and warns you when an app hogs your PC)"; Flags: unchecked
Name: "desktopicon"; Description: "Put a PitStop icon on the desktop"; Flags: unchecked

[Files]
Source: "{#Src}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "*.pdb"

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\PitStop.exe"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\PitStop.exe"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "PitStop"; ValueData: """{app}\PitStop.exe"" --clock"; Tasks: startup; Flags: uninsdeletevalue
; always tidy PitStop's own startup entry on uninstall, even if it was switched on later from Settings
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueName: "PitStop"; Flags: uninsdeletevalue dontcreatekey
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run"; ValueName: "PitStop"; Flags: uninsdeletevalue dontcreatekey

[Run]
Filename: "{app}\PitStop.exe"; Description: "Open PitStop now"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; settings, undo history and the screen's cache
Type: filesandordirs; Name: "{localappdata}\PitStop"

[Code]
function WebView2Installed(): Boolean;
var v: String;
begin
  Result :=
    (RegQueryStringValue(HKLM, 'SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', v) and (v <> '') and (v <> '0.0.0.0')) or
    (RegQueryStringValue(HKCU, 'Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', v) and (v <> '') and (v <> '0.0.0.0'));
end;

function InitializeSetup(): Boolean;
begin
  Result := True;
  if not WebView2Installed() then
    // SuppressibleMsgBox: a silent install (/SILENT /SUPPRESSMSGBOXES) carries on instead of waiting for a click
    Result := SuppressibleMsgBox('PitStop needs Microsoft Edge WebView2, a free part of Windows that seems to be missing on this PC.' + #13#10#13#10 +
      'You can install PitStop now and add WebView2 afterwards from:' + #13#10 + 'https://go.microsoft.com/fwlink/p/?LinkId=2124703' + #13#10#13#10 +
      'Continue installing?', mbConfirmation, MB_YESNO, IDYES) = IDYES;
end;

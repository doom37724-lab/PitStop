; PitStop installer (Inno Setup 6). Build with: tools\build-installer.ps1
; Installs just for the current user by default (no admin prompt); friends can pick "everyone" instead.

; These can be swapped with ISCC /D by tests\installer\run.ps1, so its throwaway copy never meets the real PitStop.
#ifndef AppName
  #define AppName "PitStop"
#endif
#ifndef AppVersion
  #define AppVersion "0.3.2"
#endif
#ifndef AppIdValue
  #define AppIdValue "{{6E0C1B7A-5D2F-4C1E-9B5A-0F7C2D8E4A31}"
#endif
#ifndef MutexName
  #define MutexName "Local\PitStop.SingleInstance"
#endif
#ifndef Src
  #define Src "..\publish\PitStop"
#endif
; where PitStop keeps its settings, undo history and the screen's cache
#ifndef DataDir
  #define DataDir "{localappdata}\PitStop"
#endif
#ifndef MenuDir
  #define MenuDir "{autoprograms}"
#endif

[Setup]
AppId={#AppIdValue}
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
AppMutex={#MutexName}
CloseApplications=yes

[Tasks]
; not ticked for you: adding itself to startup is the owner's choice (it can also be switched on later in Settings)
Name: "startup"; Description: "Start PitStop with Windows (it waits quietly by the clock and warns you when an app hogs your PC)"; Flags: unchecked
Name: "desktopicon"; Description: "Put a PitStop icon on the desktop"; Flags: unchecked

[Files]
Source: "{#Src}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "*.pdb"

[Icons]
Name: "{#MenuDir}\{#AppName}"; Filename: "{app}\PitStop.exe"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\PitStop.exe"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "{#AppName}"; ValueData: """{app}\PitStop.exe"" --clock"; Tasks: startup; Flags: uninsdeletevalue
; always tidy PitStop's own startup entry on uninstall, even if it was switched on later from Settings
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueName: "{#AppName}"; Flags: uninsdeletevalue dontcreatekey
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run"; ValueName: "{#AppName}"; Flags: uninsdeletevalue dontcreatekey

[Run]
Filename: "{app}\PitStop.exe"; Description: "Open PitStop now"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; only the screen's cache: settings and undo history are the owner's choice (see [Code])
Type: filesandordirs; Name: "{#DataDir}\WebView2"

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

// ---- Keeping the undo history and settings ----
// Versions up to 0.3.1 told the uninstaller to delete the whole data folder. An upgrade ADDS to the old
// uninstall list, so that order is still there on upgraded PCs. (Starting a new list isn't safe either:
// files that only the old version had would be left behind.) So the uninstaller moves the history
// and settings to a folder next door while it works, and puts them back afterwards.
var
  KeepData: Boolean;
  Aside: String;

function DataDir(): String;
begin
  Result := ExpandConstant('{#DataDir}');
end;

// Moves everything except the screen's cache. False if something couldn't be moved.
function MoveItems(const FromDir, ToDir: String): Boolean;
var
  f: TFindRec;
  names: TStringList;
  i: Integer;
begin
  Result := True;
  names := TStringList.Create;
  try
    if FindFirst(FromDir + '\*', f) then
    try
      repeat
        if (f.Name <> '.') and (f.Name <> '..') and (CompareText(f.Name, 'WebView2') <> 0) then names.Add(f.Name);
      until not FindNext(f);
    finally
      FindClose(f);
    end;
    if names.Count = 0 then exit;
    if not ForceDirectories(ToDir) then begin Result := False; exit; end;
    for i := 0 to names.Count - 1 do
      if not RenameFile(FromDir + '\' + names[i], ToDir + '\' + names[i]) then begin
        Log('Could not move ' + names[i] + ' to ' + ToDir);
        Result := False;
      end;
  finally
    names.Free;
  end;
end;

// Folders left next door by an uninstall that was cut off halfway (a power cut, say).
// Put back what isn't there, or delete it all when the owner chose not to keep anything.
procedure LeftAside(const PutBack: Boolean);
var
  f: TFindRec;
  found: TStringList;
  i: Integer;
begin
  found := TStringList.Create;
  try
    if FindFirst(DataDir() + '.kept-*', f) then
    try
      repeat
        if (f.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0 then found.Add(ExtractFilePath(DataDir()) + f.Name);
      until not FindNext(f);
    finally
      FindClose(f);
    end;
    found.Sort(); // the names end in a date: newest first, so an older history never wins
    for i := found.Count - 1 downto 0 do
      if PutBack then begin
        MoveItems(found[i], DataDir());
        RemoveDir(found[i]); // only goes when it's empty
      end else
        DelTree(found[i], True, True, True);
  finally
    found.Free;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssInstall then LeftAside(True);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then begin
    // a silent uninstall always keeps; otherwise Yes (keep) is the button that's already picked
    KeepData := UninstallSilent() or (MsgBox('Keep your undo history and settings?' + #13#10#13#10 +
      'Yes: if you install PitStop again, you can still undo your earlier changes.' + #13#10 +
      'No: they are deleted for good.', mbConfirmation, MB_YESNO) = IDYES);
    if KeepData then begin
      Aside := DataDir() + '.kept-' + GetDateTimeString('yyyymmddhhnnss', #0, #0);
      if not MoveItems(DataDir(), Aside) then begin
        MoveItems(Aside, DataDir());
        RemoveDir(Aside);
        SuppressibleMsgBox('PitStop was not uninstalled, because its undo history is in use and could not be kept safe.' + #13#10#13#10 +
          'Close PitStop, wait a few seconds and try again.', mbError, MB_OK, IDOK);
        Abort();
      end;
    end;
  end;
  if CurUninstallStep = usPostUninstall then begin
    if KeepData then begin
      MoveItems(Aside, DataDir());
      RemoveDir(Aside);
      RemoveDir(DataDir()); // only goes when there was nothing to keep
    end else begin
      DelTree(DataDir(), True, True, True);
      LeftAside(False);
    end;
  end;
end;

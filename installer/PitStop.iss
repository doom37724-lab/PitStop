; PitStop installer (Inno Setup 6). Build with: tools\build-installer.ps1
; Asks every time: for everyone (recommended: Program Files, where normal programs can't change PitStop's files) or just for
; me (no admin rights needed). Silent installs must say which: /ALLUSERS or /CURRENTUSER.

; These can be swapped with ISCC /D by tests\installer\run.ps1, so its throwaway copy never meets the real PitStop.
#ifndef AppName
  #define AppName "PitStop"
#endif
#ifndef AppVersion
  #define AppVersion "0.6.0"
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
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=dialog
; ask again on an update, so a "just for me" PitStop can be moved to the safer place
UsePreviousPrivileges=no
; ticks from last time would switch "start with Windows" back on after the owner switched it off; leaving a box empty removes nothing
UsePreviousTasks=no
; HKCU and {localappdata} are only used for the account that runs Setup; see ssPostInstall for the other case
UsedUserAreasWarning=no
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

[Messages]
PrivilegesRequiredOverrideTitle=Install PitStop
PrivilegesRequiredOverrideInstruction=Who is PitStop for?
PrivilegesRequiredOverrideText1=For everyone is safer: Windows then stops other programs from changing PitStop's files. It asks for admin rights now and at every update.%n%nAlready have PitStop just for you? It moves over, with your undo history and settings.%n%nNo admin password? Choose "Just for me".
PrivilegesRequiredOverrideAllUsersRecommended=For &everyone on this PC (recommended)
PrivilegesRequiredOverrideCurrentUser=Just for &me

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
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "{#AppName}"; ValueData: """{app}\PitStop.exe"" --clock"; Tasks: startup; Check: not IsAdminInstallMode; Flags: uninsdeletevalue
; always tidy PitStop's own startup entry on uninstall, even if it was switched on later from Settings
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueName: "{#AppName}"; Flags: uninsdeletevalue dontcreatekey
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run"; ValueName: "{#AppName}"; Flags: uninsdeletevalue dontcreatekey

[Run]
Filename: "{app}\PitStop.exe"; Description: "Open PitStop now"; Flags: nowait postinstall skipifsilent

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
  if not IsAdminInstallMode() and RegKeyExists(HKLM64, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\' + ExpandConstant('{#AppIdValue}') + '_is1') then begin
    SuppressibleMsgBox('PitStop is already installed for everyone on this PC.' + #13#10#13#10 +
      'To update it, run this again and choose "For everyone on this PC".', mbInformation, MB_OK, IDOK);
    Result := False;
    exit;
  end;
  if not WebView2Installed() then
    // SuppressibleMsgBox: a silent install (/SILENT /SUPPRESSMSGBOXES) carries on instead of waiting for a click
    Result := SuppressibleMsgBox('PitStop needs Microsoft Edge WebView2, a free part of Windows that seems to be missing on this PC.' + #13#10#13#10 +
      'You can install PitStop now and add WebView2 afterwards from:' + #13#10 + 'https://go.microsoft.com/fwlink/p/?LinkId=2124703' + #13#10#13#10 +
      'Continue installing?', mbConfirmation, MB_YESNO, IDYES) = IDYES;
end;

// Installing for everyone goes to Program Files: in another folder, normal programs could change PitStop's files.
// The folder page only shows when an earlier "everyone" install (or /DIR=) chose another place.
function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := (PageID = wpSelectDir) and IsAdminInstallMode() and (Pos(Lowercase(ExpandConstant('{commonpf}\')), Lowercase(WizardDirValue())) = 1);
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

// A folder that really leads somewhere else. The uninstaller can have admin rights and this folder is the owner's, so
// following a link from there could move or delete something that isn't PitStop's.
function IsLink(const Dir: String): Boolean;
var
  f: TFindRec;
begin
  Result := False;
  if FindFirst(Dir, f) then begin
    Result := (f.Attributes and $400) <> 0; // FILE_ATTRIBUTE_REPARSE_POINT
    FindClose(f);
  end;
end;

// Moves everything except the screen's cache. False if something couldn't be moved.
function MoveItems(const FromDir, ToDir: String): Boolean;
var
  f: TFindRec;
  names: TStringList;
  i: Integer;
begin
  Result := True;
  if IsLink(FromDir) or IsLink(ToDir) then exit;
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
        if ((f.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0) and ((f.Attributes and $400) = 0) then found.Add(ExtractFilePath(DataDir()) + f.Name);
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
var
  code: Integer;
  params, why: String;
begin
  // For everyone: Setup has admin rights and may even run as another account, so it stays out of the owner's own folders.
  // PitStop does that part itself, as the owner: it removes an old "just for me" copy and sets "start with Windows".
  if (CurStep = ssInstall) and not IsAdminInstallMode() then LeftAside(True);
  if (CurStep = ssPostInstall) and IsAdminInstallMode() then begin
    params := '--after-install';
    if WizardIsTaskSelected('startup') then params := params + ' --startup';
    if not ExecAsOriginalUser(ExpandConstant('{app}\PitStop.exe'), params, '', SW_SHOWNORMAL, ewWaitUntilTerminated, code) or (code <> 0) then begin
      if code = 2 then
        why := 'PitStop is not in Program Files, so your old copy was left alone.'
      else
        why := 'To finish: quit PitStop from its icon by the clock if it is open, then run this installer again by double-clicking it (not with "Run as administrator").';
      SuppressibleMsgBox('PitStop is installed, but your old "just for me" copy could not be removed yet.' + #13#10#13#10 +
        why + #13#10#13#10 + 'Nothing is lost. Please do not uninstall the old copy yourself: older versions delete your undo history.', mbInformation, MB_OK, IDOK);
    end;
  end;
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
  if (CurUninstallStep = usPostUninstall) and not IsLink(DataDir()) then begin
    DelTree(DataDir() + '\WebView2', True, True, True); // the screen's cache always goes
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

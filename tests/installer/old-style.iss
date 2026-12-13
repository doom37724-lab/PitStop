; Stands in for PitStop 0.3.1 and earlier: its uninstaller deletes the whole data folder.
; Only built by run.ps1, which passes every name and folder, so it can never meet the real PitStop.
[Setup]
AppId={#AppIdValue}
AppName={#AppName}
AppVersion=0.3.1
DefaultDirName={autopf}\{#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
AppMutex={#MutexName}

[Files]
Source: "{#Src}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[UninstallDelete]
; DropOldLine builds a "just take the line out" upgrade, to show that this alone does not save the history
#ifndef DropOldLine
Type: filesandordirs; Name: "{#DataDir}"
#endif

; like the real one, it takes its "start with Windows" entry along (only in the move test, with a made-up key)
#ifdef RunKey
[Registry]
Root: HKCU; Subkey: "{#RunKey}"; ValueName: "{#AppName}"; Flags: uninsdeletevalue dontcreatekey
#endif

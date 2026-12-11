; A harmless made-up app for PitStop's click-through test: installs a text file for the current user only.
[Setup]
AppId={{3C1F7A52-9B0E-4D6A-8E21-7F5B0C9D1A44}
AppName=PitStop Test App
AppVersion=1.0
AppPublisher=PitStop developer test
DefaultDirName={autopf}\PitStopTestApp
PrivilegesRequired=lowest
DisableProgramGroupPage=yes
OutputDir=bin
OutputBaseFilename=PitStopTestApp-Setup
Uninstallable=yes
CreateUninstallRegKey=yes

[Files]
Source: "readme.txt"; DestDir: "{app}"

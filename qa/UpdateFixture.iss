; Isolated handshake test. Does not register anything or launch Tide Desktop.
#define DockMutex "Local\TideDock.UpdateFixture.2026"
[Setup]
AppId=TideDesktop.LocalUpdateFixture
AppName=Tide Desktop Update Fixture
AppVersion=12.34.56
VersionInfoVersion=12.34.56.0
VersionInfoProductVersion=12.34.56.0
AppMutex={#DockMutex}
CreateUninstallRegKey=no
Uninstallable=no
PrivilegesRequired=lowest
DefaultDirName={tmp}\TideDock-test-only
OutputBaseFilename=TideDesktop-Setup-12.34.56-win-x64
UsePreviousAppDir=no
DisableProgramGroupPage=yes
DisableReadyPage=yes
CloseApplications=no
RestartApplications=no
[Files]
Source: "..\VERSION"; DestDir: "{app}\app"; DestName: "version-check.txt"; Flags: ignoreversion
[Code]
#include "..\InstallerHandoff.iss"

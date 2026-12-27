#define VersionFile FileOpen("VERSION")
#define ProductVersion Trim(FileRead(VersionFile))
#expr FileClose(VersionFile)
#define DockMutex "Local\TideDock.2026"
#if !FileExists("app\TideLayout.dll")
  #error Build the desktop layout helper before packaging.
#endif
#define Cache GetEnv("USERPROFILE") + "\.nuget\packages\"
#if !FileExists("app\Island\AI-Island.exe") || !FileExists("app\Island\AI-Island.dll") || !FileExists("app\Island\System.Management.dll") || !FileExists("app\TideDock.Panels.dll") || !FileExists("app\Settings\TideDock.Settings.exe") || !FileExists("app\Settings\TideDock.Settings.pri") || !FileExists("app\Settings\App.xbf") || !FileExists("app\TideGuard.exe") || !FileExists("app\TideGlass.dll") || !FileExists("app\TideDock.exe") || !FileExists("app\coreclr.dll")
  #error Build native modules and publish the self-contained x64 application first.
#endif
[Setup]
SetupIconFile=src\TideDock.ico
AppId={{3D902489-2325-4657-BFE8-99BEA160C09D}
AppName=Tide Desktop 潮汐桌面
AppVersion={#ProductVersion}
VersionInfoVersion={#ProductVersion}.0
VersionInfoProductVersion={#ProductVersion}.0
AppPublisher=TideDock contributors
AppPublisherURL=https://github.com/oppenheimerscott22-cyber/TideDock
DefaultDirName={localappdata}\Programs\TideDock
DefaultGroupName=TideDock
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.22000
DisableProgramGroupPage=yes
DisableDirPage=no
WizardStyle=modern
Compression=lzma2/normal
SolidCompression=yes
OutputDir=release
OutputBaseFilename=TideDesktop-Setup-{#ProductVersion}-win-x64
UninstallDisplayIcon={app}\app\TideDock.exe
CloseApplications=no
RestartApplications=no
AppMutex={#DockMutex}
UninstallDisplayName=Tide Desktop 潮汐桌面 {#ProductVersion}
[Tasks]
Name: desktopicon; Description: "创建桌面快捷方式 / Desktop shortcut"
Name: startup; Description: "登录时启动 / Start at sign-in"
[Files]
Source: "app\TideDock.ico"; DestDir: "{app}\app"; Flags: ignoreversion
Source: "app\TideDock.png"; DestDir: "{app}\app"; Flags: ignoreversion
Source: "app\*.exe"; DestDir: "{app}\app"; Flags: ignoreversion
Source: "app\*.dll"; DestDir: "{app}\app"; Excludes: "\Settings\*,\Island\*"; Flags: ignoreversion recursesubdirs
Source: "app\Island\*"; DestDir: "{app}\app\Island"; Excludes: "*.pdb,*.log,config.json,*.jsonl,tools\*,*.xlsx,*.ttf"; Flags: ignoreversion recursesubdirs
Source: "{#Cache}system.management\9.0.0\LICENSE.TXT"; DestDir: "{app}\Notices"; DestName: "Management-LICENSE.txt"
Source: "{#Cache}system.management\9.0.0\THIRD-PARTY-NOTICES.TXT"; DestDir: "{app}\Notices"; DestName: "Management-NOTICES.txt"
Source: "ExcelDataReader-LICENSE.txt"; DestDir: "{app}\Notices"
Source: "app\Settings\*"; DestDir: "{app}\app\Settings"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs
Source: "{#Cache}microsoft.windowsappsdk\1.8.260209005\license.txt"; DestDir: "{app}\Notices"; DestName: "AppSDK-LICENSE.txt"
Source: "{#Cache}microsoft.windowsappsdk\1.8.260209005\NOTICE.txt"; DestDir: "{app}\Notices"; DestName: "AppSDK-NOTICE.txt"
Source: "{#Cache}microsoft.windowsappsdk.winui\1.8.260204000\NOTICE.txt"; DestDir: "{app}\Notices"; DestName: "WinUI-NOTICE.txt"
Source: "app\TideDock.runtimeconfig.json"; DestDir: "{app}\app"; Flags: ignoreversion
Source: "app\TideDock.deps.json"; DestDir: "{app}\app"; Flags: ignoreversion
Source: "LICENSE"; DestDir: "{app}"
Source: "README.md"; DestDir: "{app}"
Source: "{#Cache}microsoft.netcore.app.runtime.win-x64\10.0.11\LICENSE.TXT"; DestDir: "{app}\Notices"; DestName: "NET-LICENSE.txt"
Source: "{#Cache}microsoft.netcore.app.runtime.win-x64\10.0.11\THIRD-PARTY-NOTICES.TXT"; DestDir: "{app}\Notices"
Source: "{#Cache}microsoft.windowsdesktop.app.runtime.win-x64\10.0.11\LICENSE"; DestDir: "{app}\Notices"; DestName: "Desktop-LICENSE.txt"
[Icons]
Name: "{group}\潮汐桌面"; Filename: "{app}\app\TideDock.exe"; Parameters: "--settings"; IconFilename: "{app}\app\TideDock.ico"; WorkingDir: "{app}\app"
Name: "{group}\退出潮汐桌面并恢复任务栏"; Filename: "{app}\app\TideDock.exe"; Parameters: "--quit"
Name: "{autodesktop}\潮汐桌面"; Filename: "{app}\app\TideDock.exe"; Parameters: "--settings"; IconFilename: "{app}\app\TideDock.ico"; WorkingDir: "{app}\app"; Tasks: desktopicon; Check: not InAppUpdate
[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: TideDock; ValueData: """{app}\app\TideDock.exe"""; Tasks: startup; Check: not InAppUpdate
[Run]
Filename: "{app}\app\TideDock.exe"; WorkingDir: "{app}\app"; Flags: nowait; Check: InAppUpdate
Filename: "{app}\app\TideDock.exe"; Parameters: "--settings"; Description: "启动潮汐桌面 / Start TideDock"; Flags: postinstall nowait skipifsilent
[Code]
#include "InstallerHandoff.iss"
procedure RemoveOwnRun();
var value: String;
begin
  if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run','TideDock',value)
    and (CompareText(value,ExpandConstant('"{app}\app\TideDock.exe"')) = 0) then
    RegDeleteValue(HKCU,'Software\Microsoft\Windows\CurrentVersion\Run','TideDock');
end;
procedure RetireOldShortcut(path: string);
var shell, link: Variant;
begin
  if not FileExists(path) then exit;
  try
    shell := CreateOleObject('WScript.Shell');
    link := shell.CreateShortcut(path);
    if CompareText(link.TargetPath, ExpandConstant('{app}\app\TideDock.exe')) = 0 then
      DeleteFile(path);
  except
    Log('Old shortcut not managed by installer');
  end;
end;
procedure CurStepChanged(step: TSetupStep);
begin
  if step=ssPostInstall then begin
    if not InAppUpdate() and not WizardIsTaskSelected('startup') then RemoveOwnRun();
    if WizardIsTaskSelected('desktopicon') then RetireOldShortcut(ExpandConstant('{autodesktop}\潮汐坞.lnk'));
    RetireOldShortcut(ExpandConstant('{group}\潮汐坞.lnk'));
    RetireOldShortcut(ExpandConstant('{group}\退出潮汐坞并恢复任务栏.lnk'));
  end;
end;
procedure CurUninstallStepChanged(step: TUninstallStep);
begin
  if step=usUninstall then RemoveOwnRun();
end;

#define ProductVersion "2.7.0"
#define Cache GetEnv("USERPROFILE") + "\.nuget\packages\"
#if !FileExists("app\TideDock.Panels.dll") || !FileExists("app\Settings\TideDock.Settings.exe") || !FileExists("app\Settings\TideDock.Settings.pri") || !FileExists("app\Settings\App.xbf") || !FileExists("app\TideGuard.exe") || !FileExists("app\TideGlass.dll") || !FileExists("app\TideDock.exe") || !FileExists("app\coreclr.dll")
  #error Build native modules and publish the self-contained x64 application first.
#endif
[Setup]
SetupIconFile=src\TideDock.ico
AppId={{3D902489-2325-4657-BFE8-99BEA160C09D}
AppName=TideDock 潮汐坞
AppVersion={#ProductVersion}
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
OutputBaseFilename=TideDock-Setup-{#ProductVersion}-win-x64
UninstallDisplayIcon={app}\app\TideDock.exe
CloseApplications=no
RestartApplications=no
AppMutex=Local\TideDock.2026
UninstallDisplayName=TideDock 潮汐坞 {#ProductVersion}
[Tasks]
Name: desktopicon; Description: "创建桌面快捷方式 / Desktop shortcut"
Name: startup; Description: "登录时启动 / Start at sign-in"
[Files]
Source: "app\TideDock.ico"; DestDir: "{app}\app"; Flags: ignoreversion
Source: "app\TideDock.png"; DestDir: "{app}\app"; Flags: ignoreversion
Source: "app\*.exe"; DestDir: "{app}\app"; Flags: ignoreversion
Source: "app\*.dll"; DestDir: "{app}\app"; Excludes: "\Settings\*"; Flags: ignoreversion recursesubdirs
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
Name: "{group}\潮汐坞"; Filename: "{app}\app\TideDock.exe"; Parameters: "--settings"; IconFilename: "{app}\app\TideDock.ico"; WorkingDir: "{app}\app"
Name: "{group}\退出潮汐坞并恢复任务栏"; Filename: "{app}\app\TideDock.exe"; Parameters: "--quit"
Name: "{autodesktop}\潮汐坞"; Filename: "{app}\app\TideDock.exe"; Parameters: "--settings"; IconFilename: "{app}\app\TideDock.ico"; WorkingDir: "{app}\app"; Tasks: desktopicon
[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: TideDock; ValueData: """{app}\app\TideDock.exe"""; Tasks: startup
[Run]
Filename: "{app}\app\TideDock.exe"; Parameters: "--settings"; Description: "启动潮汐坞 / Start TideDock"; Flags: postinstall nowait skipifsilent
[Code]
procedure RemoveOwnRun();
var value: String;
begin
  if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run','TideDock',value)
    and (CompareText(value,ExpandConstant('"{app}\app\TideDock.exe"')) = 0) then
    RegDeleteValue(HKCU,'Software\Microsoft\Windows\CurrentVersion\Run','TideDock');
end;
procedure CurStepChanged(step: TSetupStep);
begin
  if (step=ssPostInstall) and not WizardIsTaskSelected('startup') then RemoveOwnRun();
end;
procedure CurUninstallStepChanged(step: TUninstallStep);
begin
  if step=usUninstall then RemoveOwnRun();
end;

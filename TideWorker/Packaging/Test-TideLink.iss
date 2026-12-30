; Compile-only fixture. No desktop files or live configuration are used.
[Setup]
AppName=Tide Link payload check
AppVersion=1.0.0
AppId=TideLink_Payload_CompileOnly
DefaultDirName={localappdata}\TideLink_Payload_CompileOnly
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
Compression=none
OutputBaseFilename=payload-check
MergeDuplicateFiles=yes
CloseApplications=no
RestartApplications=no
[Code]
function InitializeSetup(): Boolean;
begin
  Result := False;
end;
#ifdef TideLinkPackaging
  #include AddBackslash(TideLinkPackaging) + "TideLink.iss"
#else
  #include "TideLink.iss"
#endif

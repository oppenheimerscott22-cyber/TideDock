{ Include once, at the very end of TideDock.iss. Stage with Stage-TideLink.ps1. }
{ No Run, registry, scheduled task, tunnel, pairing or automatic-restore state. }
#ifndef TideLinkStage
  #error Missing /DTideLinkStage=...; stage a clean TideWake build first.
#endif
#if !FileExists(AddBackslash(TideLinkStage) + "TideLink.Files.iss")
  #error Missing TideLink.Files.iss; do not use a live app directory.
#endif
#if LowerCase(GetSHA256OfFile(AddBackslash(TideLinkStage) + "payload\cloudflared.exe")) != "6957105acaf646bd45a85f651057bde93738a7124dc41d6324f8abfe530a7264"
  #error Wrong TideWake connector.
#endif

[Files]
#include AddBackslash(TideLinkStage) + "TideLink.Files.iss"

[Icons]
Name: "{group}\潮汐互联 · 连接反重力"; Filename: "{app}\TideLink\AgySetup\TideConnect.exe"; WorkingDir: "{app}\TideLink\AgySetup"; Check: TideLinkCanInstall

[Code]
var
  TideLinkDecision: Integer;

function TLAttributes(Name: String): LongWord;
  external 'GetFileAttributesW@kernel32.dll stdcall';
function TLCanOpen(Name: String; Access, Share, Security, Disposition, Flags, Template: LongWord): THandle;
  external 'CreateFileW@kernel32.dll stdcall';
function TLClose(Handle: THandle): Boolean;
  external 'CloseHandle@kernel32.dll stdcall';

function TLRedirected(Name: String): Boolean;
var A: LongWord;
begin
  A := TLAttributes(Name);
  Result := (A <> $FFFFFFFF) and ((A and $400) <> 0);
end;

function TLIdle(Name: String): Boolean;
var H: THandle;
begin
  Result := False;
  if TLRedirected(Name) or DirExists(Name) then exit;
  Result := True;
  if not FileExists(Name) then exit;
  { OPEN_EXISTING only. Do not truncate, change permissions or stop processes. }
  H := TLCanOpen(Name, $40000000, 0, 0, 3, 0, 0);
  Result := (H <> THandle(-1));
  if Result then TLClose(H);
end;

function TideLinkEligible(): Boolean;
var
  Root, Dir, Marker, Connector, Launcher: String;
  Owner: AnsiString;
  F: TFindRec;
begin
  Result := False;
  Root := ExpandConstant('{localappdata}\TideWake');
  Dir := Root + '\app';
  Connector := Root + '\cloudflared.exe';
  Launcher := Root + '\Start-TideWake.ps1';
  Marker := Dir + '\TideLink.integrated';
  if TLRedirected(Root) or TLRedirected(Dir) or TLRedirected(Marker) or
     TLRedirected(Connector) or TLRedirected(Launcher) or
     FileExists(Root) or FileExists(Dir) then exit;
  if not FileExists(Marker) then begin
    { Do not adopt an independently installed service, its credentials or startup defaults. }
    Result := not DirExists(Dir) and not FileExists(Connector) and
      not FileExists(Launcher) and not DirExists(Connector) and not DirExists(Launcher) and
      not FileExists(Root + '\restore.enabled') and not FileExists(Root + '\origin.txt') and
      not FileExists(Root + '\phone.session') and not FileExists(Root + '\named.bin');
    exit;
  end;
  if not LoadStringFromFile(Marker, Owner) or (Owner <> 'TideDock-TideWake-v1') then exit;
  if not TLIdle(Connector) or not TLIdle(Launcher) or not TLIdle(Dir + '\TideWake.exe') or
     not TLIdle(Dir + '\TideWindow.exe') then exit;
  if FindFirst(Dir + '\*', F) then begin
    try
      repeat
        if (F.Attributes and $400) <> 0 then exit;
      until not FindNext(F);
    finally
      FindClose(F);
    end;
  end;
  Result := True;
end;

function TideLinkCanInstall(): Boolean;
begin
  { Inno asks this per file. Compute the decision once, before writing the marker. }
  if TideLinkDecision = 0 then begin
    if TideLinkEligible() then TideLinkDecision := 1
    else begin
      TideLinkDecision := -1;
      Log('Tide Link: preserved a standalone, busy or redirected installation. No link files replaced.');
    end;
  end;
  Result := TideLinkDecision = 1;
end;

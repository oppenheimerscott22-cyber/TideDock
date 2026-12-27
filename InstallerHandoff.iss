function OpenUpdateEvent(Access: LongWord; Inherit: Boolean; Name: String): THandle;
  external 'OpenEventW@kernel32.dll stdcall';
function SignalUpdate(Event: THandle): Boolean;
  external 'SetEvent@kernel32.dll stdcall';
function ReleaseEvent(Event: THandle): Boolean;
  external 'CloseHandle@kernel32.dll stdcall';

function InAppUpdate(): Boolean;
begin
  Result := ExpandConstant('{param:TIDEUPDATE|}') <> '';
end;

// Do not close the desktop until the verified installer has actually started.
// The existing AppMutex also remains in effect for manual installs/uninstalls.
function InitializeSetup(): Boolean;
var
  Token: String;
  Handle: THandle;
  I: Integer;
begin
  Result := True;
  if not InAppUpdate() then exit;
  Result := False;
  Token := ExpandConstant('{param:TIDEUPDATE|}');
  if (Length(Token) <> 32) or not WizardSilent() then exit;
  for I := 1 to Length(Token) do
    if Pos(Token[I], '0123456789abcdef') = 0 then exit;
  Handle := OpenUpdateEvent(2, False, 'Local\TideDock.Update.' + Token);
  if Handle = 0 then exit;
  try
    if not SignalUpdate(Handle) then exit;
  finally
    ReleaseEvent(Handle);
  end;
  for I := 1 to 200 do begin
    if not CheckForMutexes('{#DockMutex}') then begin
      Result := True;
      exit;
    end;
    Sleep(100);
  end;
end;

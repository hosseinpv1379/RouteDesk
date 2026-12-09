var
  SetupArchitecture: String;
  SetupHelper: String;
  InitialProbe: Integer;

function RunSetupHelper(Operation: String): Integer;
var
  ExitCode: Integer;
begin
  if not Exec(SetupHelper, '--offline-setup ' + Operation + ' ' + SetupArchitecture,
    ExpandConstant('{tmp}'), SW_HIDE, ewWaitUntilTerminated, ExitCode) then
    RaiseException('Could not start the RouteDesk prerequisite check. ' + SysErrorMessage(ExitCode));
  Log('Offline prerequisites (' + Operation + ', ' + SetupArchitecture + '): ' + IntToStr(ExitCode));
  Result := ExitCode;
end;

function InitializeSetup: Boolean;
var
  HelperName: String;
begin
  Result := False;
  try
    if IsArm64 then SetupArchitecture := 'arm64'
    else if IsX64OS then SetupArchitecture := 'x64'
    else SetupArchitecture := 'x86';

    HelperName := 'RouteDesk-win-' + SetupArchitecture + '.exe';
    ExtractTemporaryFile(HelperName);
    SetupHelper := ExpandConstant('{tmp}\') + HelperName;
    InitialProbe := RunSetupHelper('probe');
    if (InitialProbe <> 0) and (InitialProbe <> 10) and (InitialProbe <> 11) then
      RaiseException('Could not determine whether WireSock Secure Connect is already installed.');
    Result := True;
  except
    SuppressibleMsgBox('Offline Setup could not prepare its prerequisite check.' + #13#10 +
      GetExceptionMessage, mbCriticalError, MB_OK, IDOK);
  end;
end;

procedure InitializeWizard;
begin
  WizardForm.LicenseLabel1.Caption := 'To install the missing connection prerequisites, ' +
    'review and accept the included WireSock and Microsoft license terms.';
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Status: Integer;
begin
  Result := '';
  try
    Status := RunSetupHelper('probe');
    if Status = 0 then begin
      Log('Using the compatible WireSock Secure Connect installation.');
      Exit;
    end;
    if (Status <> 10) and (Status <> 11) then begin
      Result := 'Could not verify the installed WireSock Secure Connect version.';
      Exit;
    end;

    if WizardSilent then begin
      if ExpandConstant('{param:AcceptPrerequisiteLicenses|0}') <> '1' then begin
        Result := 'WireSock is required. Review the included licenses in interactive Setup, ' +
          'or pass /AcceptPrerequisiteLicenses=1 after accepting the licenses.';
        Exit;
      end;
    end else if (InitialProbe = 0) or not WizardForm.LicenseAcceptedRadio.Checked then begin
      Result := 'WireSock installation was not approved. Run Setup again to review the license.';
      Exit;
    end;

    WizardForm.PreparingLabel.Caption := 'Installing the offline connection prerequisites. ' +
      'Windows may prompt for administrator permission.';
    WizardForm.PreparingLabel.Update;
    ExtractTemporaryFile('WireSock-' + SetupArchitecture + '.exe');
    ExtractTemporaryFile('DesktopRuntime-' + SetupArchitecture + '.exe');
    Status := RunSetupHelper('install');
    case Status of
      0: Log('Compatible WireSock Secure Connect CLI verified.');
      12: Result := 'A bundled prerequisite is corrupt or does not match this version or architecture.';
      13: Result := 'Windows could not verify a prerequisite Authenticode signature offline.';
      14: Result := 'Administrator permission for the prerequisite installer was declined or unavailable.';
      15: Result := 'Prerequisite installation was cancelled.';
      16: begin
        NeedsRestart := True;
        Result := 'A prerequisite requires a restart. Restart Windows, then run this Setup again.';
      end;
      17: Result := '.NET Desktop Runtime 10 installation did not complete successfully. WireSock was not started.';
      18: Result := 'The WireSock Secure Connect installer failed.';
      19: Result := 'Setup could not find a compatible WireSock Secure Connect CLI after installation.';
    else
      Result := 'Offline prerequisite installation could not complete.';
    end;
  except
    Result := 'Offline Setup could not read or start a bundled file.' + #13#10 + GetExceptionMessage;
  end;
end;

var
  SetupArchitecture: String;
  SetupHelper: String;
  InitialProbe: Integer;
  ProbeOperation: String;

function RunSetupHelper(Operation: String): Integer;
var
  ExitCode: Integer;
begin
  if not Exec(SetupHelper, Operation + ' ' + SetupArchitecture,
    ExpandConstant('{tmp}'), SW_HIDE, ewWaitUntilTerminated, ExitCode) then
    RaiseException('Could not start the vipnetworkvpn prerequisite check. ' + SysErrorMessage(ExitCode));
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

    HelperName := 'RouteDesk-Prerequisites-' + SetupArchitecture + '.exe';
    ExtractTemporaryFile(HelperName);
    SetupHelper := ExpandConstant('{tmp}\') + HelperName;
#ifdef OfflinePayloadDir
    ProbeOperation := 'probe';
#else
    ProbeOperation := 'probe-runtime';
#endif
    InitialProbe := RunSetupHelper(ProbeOperation);
    if (InitialProbe <> 0) and (InitialProbe <> 10) and (InitialProbe <> 11) then
      RaiseException('Could not determine which prerequisites are already installed.');
    Result := True;
  except
    SuppressibleMsgBox('Setup could not prepare its prerequisite check.' + #13#10 +
      GetExceptionMessage, mbCriticalError, MB_OK, IDOK);
  end;
end;

procedure InitializeWizard;
begin
#ifdef OfflinePayloadDir
  WizardForm.LicenseLabel1.Caption := 'To install the missing connection prerequisites, ' +
    'review and accept the included WireSock and Microsoft license terms.';
#else
  WizardForm.LicenseLabel1.Caption := 'To install .NET Desktop Runtime, review and accept the Microsoft license terms.';
#endif
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Status: Integer;
#ifndef OfflinePayloadDir
  RuntimeUrl, RuntimeHash: String;
#endif
begin
  Result := '';
  try
    Status := RunSetupHelper(ProbeOperation);
    if Status = 0 then begin
#ifdef OfflinePayloadDir
      Log('Using the compatible WireSock Secure Connect installation.');
#else
      Log('Using the installed .NET Desktop Runtime.');
#endif
      Exit;
    end;
    if (Status <> 10) and (Status <> 11) then begin
      Result := 'Could not verify the installed prerequisites.';
      Exit;
    end;

#ifdef OfflinePayloadDir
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
    if Status = 11 then ExtractTemporaryFile('DesktopRuntime-' + SetupArchitecture + '.exe');
    Status := RunSetupHelper('install');
#else
    if not WizardSilent and ((InitialProbe = 0) or not WizardForm.LicenseAcceptedRadio.Checked) then begin
      Result := '.NET Desktop Runtime installation was not approved. Run Setup again to review the license.';
      Exit;
    end;
    if SetupArchitecture = 'arm64' then begin
      RuntimeUrl := '{#RuntimeUrl_arm64}';
      RuntimeHash := '{#RuntimeHash_arm64}';
    end else if SetupArchitecture = 'x64' then begin
      RuntimeUrl := '{#RuntimeUrl_x64}';
      RuntimeHash := '{#RuntimeHash_x64}';
    end else begin
      RuntimeUrl := '{#RuntimeUrl_x86}';
      RuntimeHash := '{#RuntimeHash_x86}';
    end;
    WizardForm.PreparingLabel.Caption := 'Downloading the Microsoft .NET Desktop Runtime. ' +
      'Windows may prompt for administrator permission.';
    WizardForm.PreparingLabel.Update;
    DownloadTemporaryFile(RuntimeUrl, 'DesktopRuntime-' + SetupArchitecture + '.exe', RuntimeHash, nil);
    Status := RunSetupHelper('install-runtime');
#endif
    case Status of
      0: Log('Compatible prerequisites verified.');
      12: Result := 'A bundled prerequisite is corrupt or does not match this version or architecture.';
      13: Result := 'Windows could not verify a prerequisite Authenticode signature.';
      14: Result := 'Administrator permission for the prerequisite installer was declined or unavailable.';
      15: Result := 'Prerequisite installation was cancelled.';
      16: begin
        NeedsRestart := True;
        Result := 'A prerequisite requires a restart. Restart Windows, then run this Setup again.';
      end;
      17: Result := '.NET Desktop Runtime 10 installation did not complete successfully.';
      18: Result := 'The WireSock Secure Connect installer failed.';
      19: Result := 'Setup could not find a compatible WireSock Secure Connect CLI after installation.';
    else
      Result := 'Prerequisite installation could not complete.';
    end;
  except
#ifdef OfflinePayloadDir
    Result := 'Offline Setup could not read or start a bundled file.' + #13#10 + GetExceptionMessage;
#else
    Result := 'Setup could not download or install .NET Desktop Runtime. Use the offline installer ' +
      'on a computer without internet.' + #13#10 + GetExceptionMessage;
#endif
  end;
end;

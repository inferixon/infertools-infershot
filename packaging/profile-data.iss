const
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{{#AppGuid}}_is1';
  ConfigName = 'config.json';
  ConfigLockName = 'config.json.lock';
  StampsDir = 'stamps';
  InstanceMutex = 'Local\InferShot.Wpf';
  LineBreak = #13#10;

var
  DataChoice: TInputOptionWizardPage;
  IsUpgrade: Boolean;
  RemoveData: Boolean;
  TasksInitialized: Boolean;

function ProfileDir: String;
begin
  Result := ExpandConstant('{localappdata}\Infershot');
end;

function IsRegularPath(const Path: String; Directory: Boolean): Boolean;
var
  Entry: TFindRec;
begin
  Result := False;
  if FindFirst(Path, Entry) then
  try
    Result := (Entry.Attributes and FILE_ATTRIBUTE_REPARSE_POINT = 0) and
      ((Entry.Attributes and FILE_ATTRIBUTE_DIRECTORY <> 0) = Directory);
  finally
    FindClose(Entry);
  end;
end;

function IsStamp(const Name: String): Boolean;
var
  I: Integer;
begin
  Result := False;
  if (Length(Name) <> 68) or (Copy(Name, 65, 4) <> '.png') then Exit;
  for I := 1 to 64 do
    if Pos(Name[I], '0123456789abcdef') = 0 then Exit;
  Result := True;
end;

function HasConfigLock(const Root: String): Boolean;
var
  Path: String;
  Size: Int64;
begin
  Path := AddBackslash(Root) + ConfigLockName;
  Result := IsRegularPath(Root, True) and IsRegularPath(Path, False) and
    FileSize64(Path, Size) and (Size = 0);
end;

function LegacyStartupLink(const ExpectedExe: String; var Arguments: String): String;
var
  StartupDir, Path, Target: String;
  Script, Link, Shell, Folder, Item: Variant;
begin
  Result := '';
  Arguments := '';
  StartupDir := ExpandConstant('{userstartup}');
  Path := AddBackslash(StartupDir) + 'InferShot.lnk';
  if not IsRegularPath(StartupDir, True) or not IsRegularPath(Path, False) then Exit;
  try
    Script := CreateOleObject('WScript.Shell');
    Link := Script.CreateShortcut(Path);
    Target := Link.TargetPath;
    if CompareText(ExtractFileName(Target), 'Infershot.exe') <> 0 then Exit;
    if ExpectedExe <> '' then
    begin
      { Uninstall owns the link to this installation, even if the EXE is missing. }
      if CompareText(Target, ExpectedExe) <> 0 then Exit;
    end
    else
    begin
      if not IsRegularPath(Target, False) then Exit;
      Shell := CreateOleObject('Shell.Application');
      Folder := Shell.NameSpace(ExtractFileDir(Target));
      Item := Folder.ParseName(ExtractFileName(Target));
      if Item.ExtendedProperty('System.Software.ProductName') <> 'InferShot' then Exit;
    end;
    Arguments := Link.Arguments;
    Result := Path;
  except
    Log('Could not read the previous InferShot Startup shortcut.');
  end;
end;

procedure RemoveLegacyStartupLink(const ExpectedExe: String);
var
  Path, Arguments: String;
begin
  Path := LegacyStartupLink(ExpectedExe, Arguments);
  if (Path <> '') and not DeleteFile(Path) then
    SuppressibleMsgBox('Could not remove the previous InferShot Startup shortcut.', mbError, MB_OK, IDOK);
end;

function HasStartupRunValue: Boolean;
var
  Command: String;
begin
  Result := RegQueryStringValue(HKCU, '{#StartupKey}', '{#StartupName}', Command) and (Command <> '');
end;

function StartupCommand(Param: String): String;
var
  Arguments, Previous: String;
begin
  Result := '"' + ExpandConstant('{app}\Infershot.exe') + '"';
  if RegQueryStringValue(HKCU, '{#StartupKey}', '{#StartupName}', Previous) and (Previous <> '') then
  begin
    if CompareText(Copy(Previous, 1, Length(Result) + 1), Result + ' ') = 0 then Result := Previous;
    Exit;
  end;
  if (LegacyStartupLink('', Arguments) <> '') and (Arguments <> '') then
    Result := Result + ' ' + Arguments;
end;

function IsManagedFile(const Root, Relative: String): Boolean;
var
  Path, Parent, Name: String;
begin
  Result := False;
  if not IsRegularPath(Root, True) then Exit;
  Path := AddBackslash(Root) + Relative;
  if Relative = ConfigName then
  begin
    Result := IsRegularPath(Path, False);
    Exit;
  end;
  Parent := AddBackslash(Root) + StampsDir;
  Name := ExtractFileName(Path);
  if IsRegularPath(Parent, True) and IsRegularPath(Path, False) and IsStamp(Name) then
  try
    Result := CompareText(GetSHA256OfFile(Path), Copy(Name, 1, 64)) = 0;
  except
    Log('Could not verify stamp: ' + Path);
  end;
end;

function ManagedFiles(const Root: String): TArrayOfString;
var
  Entry: TFindRec;
  StampRoot, Relative: String;
  Count: Integer;
begin
  SetArrayLength(Result, 0);
  if not IsRegularPath(Root, True) then Exit;
  StampRoot := AddBackslash(Root) + StampsDir;
  if IsRegularPath(StampRoot, True) and FindFirst(StampRoot + '\*.png', Entry) then
  try
    repeat
      Relative := StampsDir + '\' + Entry.Name;
      if IsStamp(Entry.Name) and (Entry.SizeHigh = 0) and (Entry.SizeLow <= 4194304) and
        IsManagedFile(Root, Relative) then
      begin
        Count := GetArrayLength(Result);
        SetArrayLength(Result, Count + 1);
        Result[Count] := Relative;
      end;
    until not FindNext(Entry);
  finally
    FindClose(Entry);
  end;
  { Move or remove the config last so it stays active until its stamps are handled. }
  if IsManagedFile(Root, ConfigName) then
  begin
    Count := GetArrayLength(Result);
    SetArrayLength(Result, Count + 1);
    Result[Count] := ConfigName;
  end;
end;

function HasManagedData: Boolean;
var
  Files: TArrayOfString;
begin
  Files := ManagedFiles(ProfileDir);
  Result := GetArrayLength(Files) > 0;
end;

procedure InitializeWizard;
var
  InstallPath: String;
begin
  IsUpgrade := RegQueryStringValue(HKCU, UninstallKey, 'InstallLocation', InstallPath) and
    FileExists(AddBackslash(InstallPath) + 'Infershot.exe');
  DataChoice := CreateInputOptionPage(wpSelectTasks, 'Previous InferShot data',
    'Choose which settings and stamps to use.',
    'Screenshots, sheets, and files in recovery stay where they are.', True, False);
  DataChoice.Add('Use previous settings and stamps');
  DataChoice.Add('Start fresh and back up previous settings and stamps');
  DataChoice.SelectedValueIndex := 0;
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := (PageID = DataChoice.ID) and (WizardSilent or IsUpgrade or not HasManagedData);
end;

function IsExistingInstall: Boolean;
begin
  Result := IsUpgrade;
end;

procedure RegisterPreviousData(PreviousDataKey: Integer);
begin
  if WizardIsTaskSelected('startmenu') then
    SetPreviousData(PreviousDataKey, 'StartMenuShortcut', 'yes')
  else
    SetPreviousData(PreviousDataKey, 'StartMenuShortcut', 'no');
  if WizardIsTaskSelected('desktopicon') then
    SetPreviousData(PreviousDataKey, 'DesktopShortcut', 'yes')
  else
    SetPreviousData(PreviousDataKey, 'DesktopShortcut', 'no');
end;

procedure InitializeTasks;
var
  I: Integer;
  Arg, Arguments, Tasks: String;
  KeepStartMenu, KeepDesktopIcon: Boolean;
begin
  if TasksInitialized then Exit;
  TasksInitialized := True;
  for I := 1 to ParamCount do
  begin
    Arg := Uppercase(ParamStr(I));
    if (Pos('/TASKS=', Arg) = 1) or (Pos('/MERGETASKS=', Arg) = 1) then Exit;
  end;
  if FileExists(ExpandConstant('{app}\Infershot.exe')) then
  begin
    KeepStartMenu := FileExists(ExpandConstant('{userprograms}\{#AppName}\InferShot.lnk'));
    KeepDesktopIcon := FileExists(ExpandConstant('{userdesktop}\InferShot.lnk'));
  end
  else
  begin
    KeepStartMenu := GetPreviousData('StartMenuShortcut', 'yes') = 'yes';
    KeepDesktopIcon := GetPreviousData('DesktopShortcut', 'no') = 'yes';
  end;
  if KeepStartMenu then Tasks := 'startmenu'
  else Tasks := '!startmenu';
  if KeepDesktopIcon then Tasks := Tasks + ',desktopicon'
  else Tasks := Tasks + ',!desktopicon';
  if HasStartupRunValue or (LegacyStartupLink('', Arguments) <> '') then
    Tasks := Tasks + ',startup'
  else
    Tasks := Tasks + ',!startup';
  WizardSelectTasks(Tasks);
end;

procedure CurPageChanged(PageID: Integer);
begin
  if PageID = wpSelectTasks then InitializeTasks;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  InitializeTasks;
  Result := '';
  if not WizardSilent and not IsUpgrade and (DataChoice.SelectedValueIndex = 1) and
    CheckForMutexes(InstanceMutex) then
    Result := 'Close InferShot before starting with fresh settings.';
end;

function BackUpProfile(const Root: String; var Backup: String): Boolean;
var
  Files: TArrayOfString;
  Base, Source, Destination: String;
  I, Moved: Integer;
begin
  Result := False;
  Files := ManagedFiles(Root);
  if GetArrayLength(Files) = 0 then
  begin
    Result := True;
    Exit;
  end;

  Base := Root + '-backup-' + GetDateTimeString('yyyymmdd-hhnnss', '-', ':');
  Backup := Base;
  I := 1;
  while FileExists(Backup) or DirExists(Backup) do
  begin
    Backup := Base + '-' + IntToStr(I);
    I := I + 1;
  end;
  if not CreateDir(Backup) then Exit;

  Moved := 0;
  while Moved < GetArrayLength(Files) do
  begin
    Source := AddBackslash(Root) + Files[Moved];
    Destination := AddBackslash(Backup) + Files[Moved];
    if not ForceDirectories(ExtractFileDir(Destination)) or
      not IsManagedFile(Root, Files[Moved]) or not RenameFile(Source, Destination) then Break;
    Moved := Moved + 1;
  end;
  Result := Moved = GetArrayLength(Files);
  if Result then Exit;

  for I := Moved - 1 downto 0 do
    if not RenameFile(AddBackslash(Backup) + Files[I], AddBackslash(Root) + Files[I]) then
      Log('Could not restore ' + Files[I] + ' from ' + Backup);
end;

procedure CurStepChanged(Step: TSetupStep);
var
  Backup: String;
begin
  if Step = ssDone then
  begin
    if RegValueExists(HKCU, UninstallKey, 'UninstallString') then
      if not RegWriteStringValue(HKCU, UninstallKey, 'UninstallString',
        '"' + ExpandConstant('{uninstallexe}') + '" {#InteractiveUninstall}') then
        Log('Could not register the InferShot uninstall confirmation command.');
    if not WizardIsTaskSelected('startup') or HasStartupRunValue then RemoveLegacyStartupLink('');
    Exit;
  end;
  if (Step <> ssPostInstall) or WizardSilent or IsUpgrade or (DataChoice.SelectedValueIndex <> 1) then Exit;
  if BackUpProfile(ProfileDir, Backup) then
  begin
    if Backup <> '' then
    begin
      Log('Previous settings and stamps backed up to ' + Backup);
      MsgBox('Previous settings and stamps were backed up to:' + LineBreak + Backup, mbInformation, MB_OK);
    end;
  end
  else
    MsgBox('Setup could not finish backing up your settings and stamps. Any files already moved are in:' +
      LineBreak + Backup, mbError, MB_OK);
end;

function ShowUninstallConfirmation(const ConfirmRemoval: Boolean): Boolean;
var
  Form: TSetupForm;
  Info: TNewStaticText;
  KeepData: TNewCheckBox;
  RemoveButton, CancelButton: TNewButton;
begin
  Form := CreateCustomForm(376, 152, True, True);
  try
    if ConfirmRemoval then Form.Caption := 'Uninstall {#AppName}'
    else Form.Caption := '{#AppName} profile';
    Form.BorderStyle := bsDialog;
    Form.Position := poScreenCenter;

    Info := TNewStaticText.Create(Form);
    Info.Parent := Form;
    Info.AutoSize := False;
    Info.WordWrap := True;
    if ConfirmRemoval then Info.Caption := 'Remove InferShot from this computer?'
    else Info.Caption := 'Choose what to keep after uninstalling.';
    Info.SetBounds(ScaleX(16), ScaleY(16), Form.ClientWidth - ScaleX(32), ScaleY(24));

    KeepData := TNewCheckBox.Create(Form);
    KeepData.Parent := Form;
    KeepData.Caption := 'Keep my settings and custom stamps';
    KeepData.Checked := True;
    KeepData.Enabled := HasManagedData or HasConfigLock(ProfileDir);
    KeepData.SetBounds(ScaleX(16), ScaleY(47), Form.ClientWidth - ScaleX(32), ScaleY(22));

    Info := TNewStaticText.Create(Form);
    Info.Parent := Form;
    Info.AutoSize := False;
    Info.WordWrap := True;
    Info.Caption := 'Screenshots, sheets, and recovery files stay on this computer.';
    Info.SetBounds(ScaleX(16), ScaleY(77), Form.ClientWidth - ScaleX(32), ScaleY(33));

    RemoveButton := TNewButton.Create(Form);
    RemoveButton.Parent := Form;
    if ConfirmRemoval then RemoveButton.Caption := 'Uninstall'
    else RemoveButton.Caption := 'Continue';
    RemoveButton.ModalResult := mrOK;
    RemoveButton.SetBounds(Form.ClientWidth - ScaleX(194), Form.ClientHeight - ScaleY(42), ScaleX(84), ScaleY(26));

    CancelButton := TNewButton.Create(Form);
    CancelButton.Parent := Form;
    CancelButton.Caption := 'Cancel';
    CancelButton.Cancel := True;
    CancelButton.Default := True;
    CancelButton.ModalResult := mrCancel;
    CancelButton.SetBounds(Form.ClientWidth - ScaleX(100), Form.ClientHeight - ScaleY(42), ScaleX(84), ScaleY(26));
    Form.ActiveControl := CancelButton;

    Result := Form.ShowModal = mrOK;
    RemoveData := Result and KeepData.Enabled and not KeepData.Checked;
  finally
    Form.Free;
  end;
end;

function ConfirmInteractiveUninstall: Boolean;
var
  I: Integer;
begin
  Result := True;
  { The registered commands use /SILENT for the built-in prompt and opt in to our form. }
  if not UninstallSilent then Exit;
  for I := 1 to ParamCount do
    if CompareText(ParamStr(I), '/INFERCONFIRM') = 0 then
    begin
      Result := ShowUninstallConfirmation(True);
      Exit;
    end;
end;

function StopInstalledApp: Boolean;
var
  Executable: String;
  Status: Integer;
begin
  Result := False;
  Executable := ExpandConstant('{app}\Infershot.exe');
  { An idle installation can be removed even if its executable or runtime is damaged. }
  if CheckForMutexes(InstanceMutex) then
  begin
    if FileExists(Executable) then
      if not Exec(Executable, '--close-installed', '', SW_HIDE, ewWaitUntilTerminated, Status) or
        (Status <> 0) then Log('InferShot shutdown helper failed.');
    if CheckForMutexes(InstanceMutex) then
    begin
      SuppressibleMsgBox('InferShot is still running. Exit it from the tray and run the uninstall again.',
        mbError, MB_OK, IDOK);
      Exit;
    end;
  end;

  Result := True;
end;

function InitializeUninstall: Boolean;
begin
  RemoveData := False;
  Result := ConfirmInteractiveUninstall;
  if Result and UninstallSilent then Result := StopInstalledApp;
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
var
  Root: String;
  Files: TArrayOfString;
  I: Integer;
  Failed: Boolean;
begin
  { A direct launch shows Inno's native removal confirmation before this step. }
  if (Step = usAppMutexCheck) and not UninstallSilent then
  begin
    if HasManagedData or HasConfigLock(ProfileDir) then
      if not ShowUninstallConfirmation(False) then Abort;
    if not StopInstalledApp then Abort;
  end;
  if Step = usUninstall then RemoveLegacyStartupLink(ExpandConstant('{app}\Infershot.exe'));
  if (Step <> usPostUninstall) or not RemoveData then Exit;
  if CheckForMutexes(InstanceMutex) then
  begin
    MsgBox('InferShot is still running. Its settings and stamps were kept.', mbInformation, MB_OK);
    Exit;
  end;
  Root := ProfileDir;
  Files := ManagedFiles(Root);
  Failed := False;
  for I := 0 to GetArrayLength(Files) - 1 do
    if not IsManagedFile(Root, Files[I]) or not DeleteFile(AddBackslash(Root) + Files[I]) then
    begin
      Failed := True;
      Log('Could not remove InferShot data: ' + Files[I]);
    end;
  if HasConfigLock(Root) and not DeleteFile(AddBackslash(Root) + ConfigLockName) then
  begin
    Failed := True;
    Log('Could not remove InferShot settings lock.');
  end;
  if Failed then MsgBox('Some InferShot settings or stamps could not be removed.', mbError, MB_OK)
  else
  begin
    { Remove empty app directories only. Captures, sheets and recovery block removal. }
    if IsRegularPath(AddBackslash(Root) + StampsDir, True) then RemoveDir(AddBackslash(Root) + StampsDir);
    if IsRegularPath(Root, True) then RemoveDir(Root);
  end;
end;

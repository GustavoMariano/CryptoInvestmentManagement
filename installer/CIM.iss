#ifndef FixtureRoot
  #define InstallId "{{6712D77F-93A2-4C54-9AA1-705411C5E46E}"
  #define DefaultDirectory "{localappdata}\Programs\CIM"
#else
  #define InstallId "{{0939D759-5773-4078-A886-BE29D0A20D12}"
  #define DefaultDirectory FixtureRoot + "\Programs\CIM"
#endif
#define ExeName "CryptoInvestmentManagement.Desktop.exe"

[Setup]
AppId={#InstallId}
AppName={#ProductName}
AppVerName=CIM {#ReleaseVersion}
AppVersion={#ReleaseVersion}
AppPublisher={#Publisher}
DefaultDirName={#DefaultDirectory}
DefaultGroupName=CIM
DisableProgramGroupPage=yes
DisableDirPage=auto
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
WizardStyle=modern
SetupIconFile=..\CryptoInvestmentManagement.Desktop\Assets\Branding\CIM.ico
UninstallDisplayName={#ProductName} (CIM)
UninstallDisplayIcon={code:PayloadDirectory}\{#ExeName}
VersionInfoVersion={#FileVersion}
VersionInfoProductName={#ProductName}
VersionInfoProductTextVersion={#ReleaseVersion}
VersionInfoDescription={#ProductName} Setup
VersionInfoCompany={#Publisher}
OutputDir={#OutputPath}
OutputBaseFilename=CIM-{#ReleaseVersion}-Windows-x64-Setup
Compression=lzma2
SolidCompression=yes
CloseApplications=no
RestartApplications=no
AppMutex=Global\CIM.Application.6712D77F
SetupMutex=Global\CIM.Setup.6712D77F

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "ptbr"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#PublishPath}\*"; DestDir: "{code:PayloadDirectory}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
#ifndef FixtureRoot
Name: "{autoprograms}\CIM"; Filename: "{code:PayloadDirectory}\{#ExeName}"; WorkingDir: "{code:PayloadDirectory}"; AppUserModelID: "CIM.CryptoInvestmentManagement"
Name: "{autodesktop}\CIM"; Filename: "{code:PayloadDirectory}\{#ExeName}"; WorkingDir: "{code:PayloadDirectory}"; Tasks: desktopicon; AppUserModelID: "CIM.CryptoInvestmentManagement"
#else
Name: "{#FixtureRoot}\Shortcuts\Start\CIM"; Filename: "{code:PayloadDirectory}\{#ExeName}"; Parameters: "--validation-root ""{#FixtureRoot}\Profile\CryptoInvestmentManagement"""; WorkingDir: "{code:PayloadDirectory}"
Name: "{#FixtureRoot}\Shortcuts\Desktop\CIM"; Filename: "{code:PayloadDirectory}\{#ExeName}"; Parameters: "--validation-root ""{#FixtureRoot}\Profile\CryptoInvestmentManagement"""; WorkingDir: "{code:PayloadDirectory}"; Tasks: desktopicon
#endif

[Run]
#ifndef FixtureRoot
Filename: "{code:PayloadDirectory}\{#ExeName}"; Description: "{cm:LaunchProgram,CIM}"; Flags: nowait postinstall skipifsilent unchecked
#else
Filename: "{#FixtureRoot}\Shortcuts\Start\CIM.lnk"; Description: "{cm:LaunchProgram,CIM}"; Flags: shellexec nowait postinstall skipifsilent unchecked
#endif

[CustomMessages]
en.UninstallChoice=Remove CIM
ptbr.UninstallChoice=Desinstalar o CIM
en.UninstallChoiceInfo=The standard uninstall removes the program and its shortcuts and keeps all local data.
ptbr.UninstallChoiceInfo=A desinstalação padrão remove o programa e seus atalhos e preserva todos os dados locais.
en.UninstallComplete=Complete uninstall — Remove all local application data
ptbr.UninstallComplete=Desinstalação completa — Remover todos os dados locais do aplicativo
en.UninstallWarning=This deletes the SQLite database, portfolio, positions, goals, history, internal backups, settings, preferences, quote cache, logs and related local files. They will be unavailable after reinstalling unless you keep an independent backup.
ptbr.UninstallWarning=Esta opção exclui o banco SQLite, a carteira, as posições, as metas, o histórico, os backups internos, as configurações, as preferências, o cache de cotações, os logs e os arquivos locais auxiliares. Esses dados ficarão indisponíveis após a reinstalação sem um backup independente.
en.UninstallConfirm=Permanently delete the local data listed above? Confirm only if you have saved any backup you wish to keep outside the CIM data folder.
ptbr.UninstallConfirm=Excluir permanentemente os dados locais listados acima? Confirme apenas se você salvou fora da pasta de dados do CIM os backups que deseja manter.
en.UninstallConfirmTitle=Confirm complete uninstall
ptbr.UninstallConfirmTitle=Confirmar a desinstalação completa
en.UninstallKeep=Keep data and cancel
ptbr.UninstallKeep=Manter dados e cancelar
en.UninstallDelete=Delete local data
ptbr.UninstallDelete=Excluir dados locais
en.UninstallDeleteError=Complete uninstall stopped because some local data could not be removed safely. Some files may already have been removed. Check for files in use, redirected folders or access restrictions and try again.
ptbr.UninstallDeleteError=A desinstalação completa foi interrompida porque parte dos dados locais não pôde ser removida com segurança. Alguns arquivos podem já ter sido excluídos. Verifique arquivos em uso, pastas redirecionadas ou restrições de acesso e tente novamente.
en.MaintenanceBusy=Close all CIM windows and wait for any other setup operation to finish before continuing. You may cancel and try again.
ptbr.MaintenanceBusy=Feche todas as janelas do CIM e aguarde o término de outra instalação ou desinstalação antes de continuar. Você pode cancelar e tentar novamente.
en.InvalidDirectory=Choose an empty local directory separate from the CIM data folder, or reuse the existing CIM installation directory.
ptbr.InvalidDirectory=Escolha uma pasta local vazia separada da pasta de dados do CIM ou reutilize o diretório da instalação existente.

[Code]
#include "SafePaths.iss"

var
  MaintenanceHandle: Cardinal;
  PayloadName: String;
  UninstallWarning: TNewStaticText;
  CompleteUninstall: TNewCheckBox;

function CreateMutexHandle(Attributes: Cardinal; Owner: Integer; Name: String): Cardinal;
  external 'CreateMutexW@kernel32.dll stdcall';
function GetCurrentProcessId: Cardinal;
  external 'GetCurrentProcessId@kernel32.dll stdcall';

function EnterMaintenance: Boolean;
var
  LastError: LongInt;
begin
  Result := False;
  MaintenanceHandle := CreateMutexHandle(0, 0, 'Global\CIM.Maintenance.6712D77F');
  LastError := DLLGetLastError;
  if MaintenanceHandle = 0 then exit;
  Result := LastError <> 183;
  if Result then Result := not CheckForMutexes('Global\CIM.Application.6712D77F');
  if not Result then begin
    CloseNativeHandle(MaintenanceHandle);
    MaintenanceHandle := 0;
  end;
end;

procedure LeaveMaintenance;
begin
  if MaintenanceHandle <> 0 then CloseNativeHandle(MaintenanceHandle);
  MaintenanceHandle := 0;
end;

function DataParent: String;
begin
#ifndef FixtureRoot
  Result := ExpandConstant('{localappdata}');
#else
  Result := '{#FixtureRoot}\Profile';
#endif
end;

function IsValidInstallDirectory(Path: String): Boolean;
var
  Storage, Prior, Existing: String;
begin
  Result := False;
  Log('Validating the selected program directory.');
  Path := RemoveBackslashUnlessRoot(ExpandFileName(Path));
  Storage := AddBackslash(DataParent) + 'CryptoInvestmentManagement';
  if not IsDrivePath(Path) or IsSameOrBelow(Path, Storage) or IsSameOrBelow(Storage, Path) then exit;
  Existing := Path;
  while (Existing <> '') and not DirExists(Existing) and not FileExists(Existing) do begin
    if ExtractFileDir(Existing) = Existing then exit;
    Existing := ExtractFileDir(Existing);
  end;
  if not IsRegularDirectory(Existing) then exit;
  if DirExists(Path) then begin
    Prior := GetPreviousData('ProgramDirectory', '');
    if (CompareText(Prior, Path) <> 0) and not FolderIsEmpty(Path) then exit;
  end;
  Result := True;
end;

function NextButtonClick(Page: Integer): Boolean;
begin
  Result := True;
  if Page = wpSelectDir then Result := IsValidInstallDirectory(WizardDirValue);
  if not Result then MsgBox(CustomMessage('InvalidDirectory'), mbError, MB_OK);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if not IsValidInstallDirectory(WizardDirValue) then Result := CustomMessage('InvalidDirectory')
  else if not EnterMaintenance then Result := CustomMessage('MaintenanceBusy')
  else PayloadName := 'app-' + GetDateTimeString('yyyymmddhhnnss', #0, #0) + '-' + IntToStr(Integer(GetCurrentProcessId));
end;

function PayloadDirectory(Param: String): String;
begin
  Result := AddBackslash(ExpandConstant('{app}')) + PayloadName;
end;

procedure RegisterPreviousData(Key: Integer);
begin
  SetPreviousData(Key, 'ProgramDirectory', WizardDirValue);
end;

procedure CurStepChanged(Step: TSetupStep);
begin
  if Step = ssPostInstall then LeaveMaintenance;
end;

procedure DeinitializeSetup;
begin
  LeaveMaintenance;
end;

procedure UpdateWarning(Sender: TObject);
begin
  UninstallWarning.Visible := CompleteUninstall.Checked;
end;

function AskToUninstall(var Purge: Boolean): Boolean;
var
  Form: TSetupForm;
  Intro: TNewStaticText;
  ContinueButton, CancelButton: TNewButton;
begin
  Purge := False;
  Form := CreateCustomForm(520, 224, True, True);
  try
    Form.Caption := CustomMessage('UninstallChoice');
    Form.Position := poScreenCenter;
    Intro := TNewStaticText.Create(Form);
    Intro.Parent := Form;
    Intro.SetBounds(ScaleX(16), ScaleY(14), ScaleX(488), ScaleY(36));
    Intro.AutoSize := False;
    Intro.WordWrap := True;
    Intro.Caption := CustomMessage('UninstallChoiceInfo');
    CompleteUninstall := TNewCheckBox.Create(Form);
    CompleteUninstall.Parent := Form;
    CompleteUninstall.SetBounds(ScaleX(16), ScaleY(58), ScaleX(488), ScaleY(26));
    CompleteUninstall.Caption := CustomMessage('UninstallComplete');
    CompleteUninstall.Checked := False;
    CompleteUninstall.OnClick := @UpdateWarning;
    UninstallWarning := TNewStaticText.Create(Form);
    UninstallWarning.Parent := Form;
    UninstallWarning.SetBounds(ScaleX(16), ScaleY(94), ScaleX(488), ScaleY(80));
    UninstallWarning.AutoSize := False;
    UninstallWarning.WordWrap := True;
    UninstallWarning.Caption := CustomMessage('UninstallWarning');
    UninstallWarning.Font.Style := [fsBold];
    UninstallWarning.Visible := False;
    ContinueButton := TNewButton.Create(Form);
    ContinueButton.Parent := Form;
    ContinueButton.SetBounds(ScaleX(300), ScaleY(182), ScaleX(96), ScaleY(28));
    ContinueButton.Caption := SetupMessage(msgButtonOK);
    ContinueButton.ModalResult := mrOk;
    CancelButton := TNewButton.Create(Form);
    CancelButton.Parent := Form;
    CancelButton.SetBounds(ScaleX(408), ScaleY(182), ScaleX(96), ScaleY(28));
    CancelButton.Caption := SetupMessage(msgButtonCancel);
    CancelButton.ModalResult := mrCancel;
    CancelButton.Cancel := True;
    CancelButton.Default := True;
    Result := Form.ShowModal = mrOk;
    Purge := Result and CompleteUninstall.Checked;
  finally
    Form.Free;
  end;
  if Purge then
    // A task dialog defaults to its first choice. Keep the destructive action second.
    Result := TaskDialogMsgBox(CustomMessage('UninstallConfirmTitle'), CustomMessage('UninstallConfirm'),
      mbInformation, MB_YESNO, [CustomMessage('UninstallKeep'), CustomMessage('UninstallDelete')], 0) = IDNO;
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
var
  Purge: Boolean;
#ifdef FixtureRoot
  Index: Integer;
  TempRoot, Fixture: String;
#endif
begin
  if Step <> usUninstall then exit;
  if not EnterMaintenance then RaiseException(CustomMessage('MaintenanceBusy'));
  Purge := False;
  if UninstallSilent then begin
#ifdef FixtureRoot
    TempRoot := RemoveBackslashUnlessRoot(ExpandFileName(GetEnv('TEMP')));
    Fixture := ExpandFileName('{#FixtureRoot}');
    if (CompareText(Fixture, TempRoot) <> 0) and IsSameOrBelow(Fixture, TempRoot) then
      for Index := 1 to ParamCount do
        if CompareText(ParamStr(Index), '/FIXTUREPURGE') = 0 then Purge := True;
#endif
  end else if not AskToUninstall(Purge) then Abort;
  if Purge and not RemoveManagedData(DataParent) then
    RaiseException(CustomMessage('UninstallDeleteError'));
end;

procedure DeinitializeUninstall;
begin
  LeaveMaintenance;
end;

; TIA NSVCI installer. Compile with ISCC (see README.md):
;   ISCC.exe /DAppVersion=0.9.0 /DStageDir=..\build\stage /DOutputDir=..\build\out installer\TiaNsvci.iss
; AppId below identifies the app for upgrades and uninstall. KEEP IT FOREVER.

#ifndef AppVersion
  #error Pass /DAppVersion=x.y.z
#endif
#ifndef StageDir
  #define StageDir "..\build\stage"
#endif
#ifndef OutputDir
  #define OutputDir "..\build\out"
#endif

; Pinned Git for Windows release (official GitHub asset, 64-bit). SHA-256 from the
; GitHub release API "digest" field of this asset. Update both together.
#define GitUrl "https://github.com/git-for-windows/git/releases/download/v2.56.1.windows.2/Git-2.56.1.2-64-bit.exe"
#define GitSha256 "4666c08263a3d9e2b2631cc27a4b4b4fac67ce9815470b8fe10219dc09bd8b1f"
#define OpennessGroup "Siemens TIA Openness"

[Setup]
AppId={{01B5B53E-622B-4CD2-A122-777D91628689}
AppName=TIA NSVCI
AppVersion={#AppVersion}
AppPublisher=Fainty29
DefaultDirName={autopf}\TIA NSVCI
DefaultGroupName=TIA NSVCI
PrivilegesRequired=admin
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir={#OutputDir}
OutputBaseFilename=TiaNsvci-Setup-{#AppVersion}
SetupIconFile=..\TiaNsvci\TiaNsvci.ico
UninstallDisplayIcon={app}\TiaNsvci.exe
Compression=lzma2
SolidCompression=yes
ShowLanguageDialog=auto
WizardStyle=modern
ChangesEnvironment=yes
DisableProgramGroupPage=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "german"; MessagesFile: "compiler:Languages\German.isl"

[CustomMessages]
english.NetFxMissing=TIA NSVCI needs .NET Framework 4.8 or newer, which was not found on this PC.%n%nPlease install it from:%n%1%n%nThen run this setup again.
german.NetFxMissing=TIA NSVCI braucht .NET Framework 4.8 oder neuer. Es wurde auf diesem PC nicht gefunden.%n%nBitte installiere es von:%n%1%n%nStarte danach dieses Setup erneut.
english.TiaPageTitle=TIA Portal not found
german.TiaPageTitle=TIA Portal nicht gefunden
english.TiaPageDesc=TIA Openness is needed to talk to TIA Portal.
german.TiaPageDesc=Für die Verbindung zu TIA Portal wird TIA Openness gebraucht.
english.TiaPageText=No TIA Portal with TIA Openness was found on this PC.%n%nInstall TIA Portal with the TIA Openness option to use all features. You can continue and install TIA NSVCI now; the system check in the app will remind you.
german.TiaPageText=Auf diesem PC wurde kein TIA Portal mit TIA Openness gefunden.%n%nInstalliere TIA Portal mit der Option TIA Openness, um alle Funktionen zu nutzen. Du kannst trotzdem weitermachen und TIA NSVCI jetzt installieren; der Systemcheck in der App erinnert dich daran.
english.GitPageTitle=Git for Windows
german.GitPageTitle=Git für Windows
english.GitPageDesc=TIA NSVCI uses Git to version your projects.
german.GitPageDesc=TIA NSVCI nutzt Git, um deine Projekte zu versionieren.
english.GitPageText=Git was not found on this PC.
german.GitPageText=Git wurde auf diesem PC nicht gefunden.
english.GitCheckbox=Download and install Git for Windows (about 75 MB)
german.GitCheckbox=Git für Windows herunterladen und installieren (ca. 75 MB)
english.GitDownloadFailed=Git for Windows could not be downloaded.%n%nDownload it manually from https://git-scm.com/download/win. The system check in the app will remind you.%n%nDetails: %1
german.GitDownloadFailed=Git für Windows konnte nicht heruntergeladen werden.%n%nLade es manuell von https://git-scm.com/download/win herunter. Der Systemcheck in der App erinnert dich daran.%n%nDetails: %1
english.GitInstallFailed=The Git for Windows installer did not finish successfully (code %1).%n%nInstall Git manually from https://git-scm.com/download/win. The system check in the app will remind you.
german.GitInstallFailed=Der Git-Installer wurde nicht erfolgreich beendet (Code %1).%n%nInstalliere Git manuell von https://git-scm.com/download/win. Der Systemcheck in der App erinnert dich daran.
english.GitInstalling=Installing Git for Windows...
german.GitInstalling=Git für Windows wird installiert...
english.GroupPageTitle=TIA Openness group
german.GroupPageTitle=TIA-Openness-Gruppe
english.GroupPageDesc=Your Windows user must be in the "Siemens TIA Openness" group.
german.GroupPageDesc=Dein Windows-Benutzer muss in der Gruppe "Siemens TIA Openness" sein.
english.GroupPageText=%1 is not a member of the "Siemens TIA Openness" group. Without it, TIA Portal refuses connections from this tool.
german.GroupPageText=%1 ist nicht Mitglied der Gruppe "Siemens TIA Openness". Ohne sie lehnt TIA Portal Verbindungen von diesem Tool ab.
english.GroupCheckbox=Add %1 to the Openness group
german.GroupCheckbox=%1 zur Openness-Gruppe hinzufügen
english.GroupAddFailed=%1 could not be added to the "Siemens TIA Openness" group (code %2).%n%nAdd the user manually in Computer Management (Local Users and Groups). The system check in the app will remind you.
german.GroupAddFailed=%1 konnte nicht zur Gruppe "Siemens TIA Openness" hinzugefügt werden (Code %2).%n%nFüge den Benutzer manuell in der Computerverwaltung (Lokale Benutzer und Gruppen) hinzu. Der Systemcheck in der App erinnert dich daran.
english.GroupAddedFinish=%1 was added to the "Siemens TIA Openness" group. Sign out of Windows and sign in again so this takes effect.
german.GroupAddedFinish=%1 wurde zur Gruppe "Siemens TIA Openness" hinzugefügt. Melde dich bei Windows ab und wieder an, damit es wirksam wird.
english.DeleteSettings=Also delete your settings in %1?
german.DeleteSettings=Auch deine Einstellungen in %1 löschen?
english.TaskPathGroup=Command line
german.TaskPathGroup=Kommandozeile
english.TaskPath=Add TIA NSVCI to the PATH (for the nsvci command line tool)
german.TaskPath=TIA NSVCI zum PATH hinzufügen (für das Kommandozeilen-Tool nsvci)

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "addtopath"; Description: "{cm:TaskPath}"; GroupDescription: "{cm:TaskPathGroup}"; Flags: unchecked

[Files]
; portable.txt must never be installed (it would switch the app to portable mode).
Source: "{#StageDir}\*"; DestDir: "{app}"; Excludes: "portable.txt,Siemens.Engineering*.dll,*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\TIA NSVCI"; Filename: "{app}\TiaNsvci.exe"
Name: "{autodesktop}\TIA NSVCI"; Filename: "{app}\TiaNsvci.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\TiaNsvci.exe"; Description: "{cm:LaunchProgram,TIA NSVCI}"; Flags: nowait postinstall skipifsilent

[Code]
const
  OpennessGroupName = '{#OpennessGroup}';
  GitUrl = '{#GitUrl}';
  GitSha256 = '{#GitSha256}';
  NetFxUrl = 'https://dotnet.microsoft.com/download/dotnet-framework/net48';

var
  OriginalUser: String;       { DOMAIN\user of whoever launched setup, '' if unknown }
  TiaPage: TOutputMsgWizardPage;
  GitPage: TInputOptionWizardPage;
  GroupPage: TInputOptionWizardPage;
  GitFile: String;            { downloaded Git installer, '' = nothing to run }
  GroupAdded: Boolean;

const
  EnvKey = 'SYSTEM\CurrentControlSet\Control\Session Manager\Environment';

{ Machine PATH (HKLM): setup runs elevated and may be another account than the
  launching user (over-the-shoulder UAC), so HKCU would hit the wrong profile.
  Exact entry match only: ';App;' or ';App\;'. }
function PathHasEntry(const Paths, App: String): Boolean;
var
  S: String;
begin
  S := ';' + Lowercase(Paths) + ';';
  Result := (Pos(';' + Lowercase(App) + ';', S) > 0) or (Pos(';' + Lowercase(App) + '\;', S) > 0);
end;

procedure AddToPath;
var
  Paths, App: String;
begin
  App := ExpandConstant('{app}');
  if not RegQueryStringValue(HKLM, EnvKey, 'Path', Paths) then Paths := '';
  if PathHasEntry(Paths, App) then Exit;
  while (Paths <> '') and (Paths[Length(Paths)] = ';') do Delete(Paths, Length(Paths), 1);
  if Paths <> '' then Paths := Paths + ';';
  RegWriteExpandStringValue(HKLM, EnvKey, 'Path', Paths + App);
end;

procedure RemoveFromPath;
var
  Paths, S, L, App: String;
  P: Integer;
  Changed: Boolean;
begin
  if not RegQueryStringValue(HKLM, EnvKey, 'Path', Paths) then Exit;
  App := ExpandConstant('{app}');
  S := ';' + Paths + ';';
  Changed := False;
  repeat
    L := Lowercase(S);
    P := Pos(';' + Lowercase(App) + ';', L);
    if P = 0 then P := Pos(';' + Lowercase(App) + '\;', L);
    if P > 0 then begin
      { drop ';entry', keep the trailing ';' }
      if Pos(';' + Lowercase(App) + '\;', L) = P then
        Delete(S, P, Length(App) + 2)
      else
        Delete(S, P, Length(App) + 1);
      Changed := True;
    end;
  until P = 0;
  if not Changed then Exit;
  while (S <> '') and (S[1] = ';') do Delete(S, 1, 1);
  while (S <> '') and (S[Length(S)] = ';') do Delete(S, Length(S), 1);
  RegWriteExpandStringValue(HKLM, EnvKey, 'Path', S);
end;

function NetFx48Present: Boolean;
var
  Release: Cardinal;
begin
  Result := RegQueryDWordValue(HKLM, 'SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full', 'Release', Release)
    and (Release >= 528040);
end;

function TiaOpennessPresent: Boolean;
var
  Root: String;
begin
  Root := ExpandConstant('{commonpf64}\Siemens\Automation\');
  { V21 dropped the monolithic Siemens.Engineering.dll: the API is split into
    Siemens.Engineering.Base/Step7/WinCC/... under a net48 sub-folder. Detect
    that too, otherwise a V21-only install looks like "Openness missing". }
  Result :=
    FileExists(Root + 'Portal V20\PublicAPI\V20\Siemens.Engineering.dll') or
    FileExists(Root + 'Portal V21\PublicAPI\V21\Siemens.Engineering.dll') or
    FileExists(Root + 'Portal V21\PublicAPI\V21\net48\Siemens.Engineering.Base.dll') or
    FileExists(Root + 'Portal V21\PublicAPI\V20\Siemens.Engineering.dll');
end;

function GitPresent: Boolean;
var
  Path: String;
begin
  Result := RegQueryStringValue(HKLM, 'SOFTWARE\GitForWindows', 'InstallPath', Path) and (Path <> '');
  if not Result then
    Result := RegQueryStringValue(HKCU, 'SOFTWARE\GitForWindows', 'InstallPath', Path) and (Path <> '');
  if not Result then
    Result := FileSearch('git.exe', GetEnv('PATH')) <> '';
end;

{ Runs a cmd line and returns its console output. As the original user when
  AsOriginal, else in this (elevated) process. The output file goes to the setup temp folder
  (elevated) or ProgramData (original user can create files there, the elevated
  account can read them). }
function RunCapture(CmdLine: String; AsOriginal: Boolean; var Output: TStringList; var ExitCode: Integer): Boolean;
var
  OutFile, Params: String;
begin
  if AsOriginal then
    OutFile := ExpandConstant('{commonappdata}\TiaNsvci-setup-' + GetDateTimeString('yyyymmddhhnnss', #0, #0) + IntToStr(Random(100000)) + '.tmp')
  else
    OutFile := ExpandConstant('{tmp}\group-out.txt');
  Params := '/C ' + CmdLine + ' > "' + OutFile + '" 2>&1';
  if AsOriginal then
    Result := ExecAsOriginalUser(ExpandConstant('{cmd}'), Params, '', SW_HIDE, ewWaitUntilTerminated, ExitCode)
  else
    Result := Exec(ExpandConstant('{cmd}'), Params, '', SW_HIDE, ewWaitUntilTerminated, ExitCode);
  Result := Result and FileExists(OutFile);
  if Result then
    try
      Output.LoadFromFile(OutFile);
    except
      Result := False;
    end;
  DeleteFile(OutFile);
end;

{ '' when whoami fails: then the group page is skipped (no guessing). }
function QueryOriginalUser: String;
var
  Lines: TStringList;
  Code: Integer;
begin
  Result := '';
  Lines := TStringList.Create;
  try
    if RunCapture('whoami', True, Lines, Code) and (Code = 0) and (Lines.Count > 0) then
      Result := Trim(Lines[0])
    else
      Log('whoami as original user failed, code ' + IntToStr(Code));
  finally
    Lines.Free;
  end;
end;

const
  gsMissing = 0;     { group does not exist: skip silently }
  gsMember = 1;
  gsNotMember = 2;
  gsUnknown = 3;     { could not tell: show the page, user decides }

function GroupState(const User: String): Integer;
var
  Lines: TStringList;
  Code, I, P: Integer;
  Line, Short, Dom: String;
begin
  Result := gsUnknown;
  Lines := TStringList.Create;
  try
    { Listing members is allowed for the elevated process. }
    if not RunCapture('net localgroup "' + OpennessGroupName + '"', False, Lines, Code) then begin
      Log('net localgroup could not be run');
      Exit;
    end;
    if Code <> 0 then begin
      { net error 2220 = group not found (message text is localized, the number is not) }
      if (Code = 2) and (Pos('2220', Lines.Text) > 0) then
        Result := gsMissing
      else
        Log('net localgroup failed, code ' + IntToStr(Code) + ': ' + Lines.Text);
      Exit;
    end;
    Result := gsNotMember;
    P := Pos('\', User);
    Short := User;
    Dom := '';
    if P > 0 then begin
      Dom := Copy(User, 1, P - 1);
      Short := Copy(User, P + 1, MaxInt);
    end;
    for I := 0 to Lines.Count - 1 do begin
      Line := Trim(Lines[I]);
      if (CompareText(Line, User) = 0) or
         ((CompareText(Dom, ExpandConstant('{computername}')) = 0) and (CompareText(Line, Short) = 0)) then begin
        Result := gsMember;
        Break;
      end;
    end;
  finally
    Lines.Free;
  end;
end;

{ True if /Name or /Name=... is on the command line. }
function SwitchGiven(const Name: String): Boolean;
var
  I: Integer;
  A: String;
begin
  Result := False;
  for I := 1 to ParamCount do begin
    A := Uppercase(ParamStr(I));
    if (A = '/' + Uppercase(Name)) or (Pos('/' + Uppercase(Name) + '=', A) = 1) then begin
      Result := True;
      Exit;
    end;
  end;
end;

function InitializeSetup: Boolean;
begin
  Result := True;
  if not NetFx48Present then begin
    SuppressibleMsgBox(FmtMessage(CustomMessage('NetFxMissing'), [NetFxUrl]), mbError, MB_OK, IDOK);
    Result := False;
  end;
end;

procedure InitializeWizard;
var
  After: Integer;
  State: Integer;
begin
  After := wpSelectTasks;

  if not TiaOpennessPresent then begin
    TiaPage := CreateOutputMsgPage(After, CustomMessage('TiaPageTitle'), CustomMessage('TiaPageDesc'),
      CustomMessage('TiaPageText'));
    After := TiaPage.ID;
  end;

  if not GitPresent then begin
    GitPage := CreateInputOptionPage(After, CustomMessage('GitPageTitle'), CustomMessage('GitPageDesc'),
      CustomMessage('GitPageText'), False, False);
    GitPage.Add(CustomMessage('GitCheckbox'));
    { silent runs simulate Next on every page, wpReady included: never download
      Git there unless /INSTALLGIT is given }
    GitPage.Values[0] := (not WizardSilent) or SwitchGiven('INSTALLGIT');
    After := GitPage.ID;
  end;

  OriginalUser := QueryOriginalUser;
  if OriginalUser <> '' then
    State := GroupState(OriginalUser)
  else
    State := gsMember;   { unknown user: no group page }
  if (State = gsNotMember) or (State = gsUnknown) then begin
    GroupPage := CreateInputOptionPage(After, CustomMessage('GroupPageTitle'), CustomMessage('GroupPageDesc'),
      FmtMessage(CustomMessage('GroupPageText'), [OriginalUser]), False, False);
    GroupPage.Add(FmtMessage(CustomMessage('GroupCheckbox'), [OriginalUser]));
    { silent runs never change group membership unless /ADDOPENNESSGROUP is given }
    GroupPage.Values[0] := (not WizardSilent) or SwitchGiven('ADDOPENNESSGROUP');
  end;
end;

function WantGit: Boolean;
begin
  Result := (GitPage <> nil) and GitPage.Values[0];
end;

function WantGroup: Boolean;
begin
  Result := (GroupPage <> nil) and GroupPage.Values[0];
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  Dl: TDownloadWizardPage;
begin
  Result := True;
  { WantGit is False when the Git page is unticked or, in silent mode, when
    /INSTALLGIT is missing: then no download and no Git install. }
  if (CurPageID = wpReady) and WantGit then begin
    Dl := CreateDownloadPage(SetupMessage(msgWizardPreparing), SetupMessage(msgPreparingDesc), nil);
    Dl.Clear;
    Dl.Add(GitUrl, 'git-for-windows-setup.exe', GitSha256);
    Dl.Show;
    try
      try
        Dl.Download;
        GitFile := ExpandConstant('{tmp}\git-for-windows-setup.exe');
      except
        GitFile := '';
        if Dl.AbortedByUser then
          Log('Git download aborted by user')
        else
          SuppressibleMsgBox(FmtMessage(CustomMessage('GitDownloadFailed'), [GetExceptionMessage]), mbError, MB_OK, IDOK);
      end;
    finally
      Dl.Hide;
    end;
  end;
end;

procedure InstallGit;
var
  Code: Integer;
begin
  if GitFile = '' then Exit;
  WizardForm.StatusLabel.Caption := CustomMessage('GitInstalling');
  if not Exec(GitFile, '/VERYSILENT /NORESTART /NOCANCEL /SP- /SUPPRESSMSGBOXES', '', SW_HIDE,
              ewWaitUntilTerminated, Code) or (Code <> 0) then
    SuppressibleMsgBox(FmtMessage(CustomMessage('GitInstallFailed'), [IntToStr(Code)]), mbError, MB_OK, IDOK);
end;

procedure AddToGroup;
var
  Code: Integer;
  Ok: Boolean;
begin
  { This process is elevated, so net.exe may change local groups. The user comes
    from the pre-elevation capture. }
  Ok := Exec(ExpandConstant('{sys}\net.exe'),
             'localgroup "' + OpennessGroupName + '" "' + OriginalUser + '" /add',
             '', SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0);
  if (not Ok) and (GroupState(OriginalUser) = gsMember) then
    Ok := True;   { already a member (system error 1378) }
  if Ok then
    GroupAdded := True
  else
    SuppressibleMsgBox(FmtMessage(CustomMessage('GroupAddFailed'), [OriginalUser, IntToStr(Code)]), mbError, MB_OK, IDOK);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then begin
    InstallGit;
    if WizardIsTaskSelected('addtopath') then AddToPath;
    if WantGroup then AddToGroup;
  end;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if (CurPageID = wpFinished) and GroupAdded then
    WizardForm.FinishedLabel.Caption := WizardForm.FinishedLabel.Caption + #13#10#13#10 +
      FmtMessage(CustomMessage('GroupAddedFinish'), [OriginalUser]);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Data: String;
begin
  if CurUninstallStep = usUninstall then
    RemoveFromPath;
  if CurUninstallStep = usPostUninstall then begin
    Data := ExpandConstant('{userappdata}\TIA NSVCI');
    if DirExists(Data) and
       (SuppressibleMsgBox(FmtMessage(CustomMessage('DeleteSettings'), ['%AppData%\TIA NSVCI']),
               mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES) then
      DelTree(Data, True, True, True);
  end;
end;

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\artifacts\staging\self-contained"
#endif
#ifndef OutputDir
  #define OutputDir "..\artifacts\release"
#endif
#ifndef OutputBaseName
  #define OutputBaseName "FokusShot-v" + AppVersion + "-win-x64-Setup"
#endif

[Setup]
AppId={{7B6E689D-2E8B-4B94-B1C0-6F7249F8A3D1}}
AppName=FokusShot
AppVersion={#AppVersion}
AppVerName=FokusShot {#AppVersion}
AppPublisher=Iurii Mironov
AppPublisherURL=https://github.com/IuriiMironov/FokusShot
AppSupportURL=https://github.com/IuriiMironov/FokusShot/issues
AppUpdatesURL=https://github.com/IuriiMironov/FokusShot/releases
DefaultDirName={autopf}\FokusShot
DisableDirPage=no
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir={#OutputDir}
OutputBaseFilename={#OutputBaseName}
SetupIconFile=..\src\FokusShot\Resources\app.ico
UninstallDisplayIcon={app}\FokusShot.exe
UninstallDisplayName=FokusShot
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
AppMutex=Local\FokusShot_SingleInstance
CloseApplications=force
CloseApplicationsFilter=*.exe,*.dll
RestartApplications=no
ShowLanguageDialog=auto

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\FokusShot"; Filename: "{app}\FokusShot.exe"
Name: "{autodesktop}\FokusShot"; Filename: "{app}\FokusShot.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\FokusShot.exe"; Description: "{cm:LaunchProgram,FokusShot}"; Flags: nowait postinstall skipifsilent
Filename: "{app}\FokusShot.exe"; Flags: nowait skipifnotsilent; Check: ShouldLaunchAfterSilentUpdate

[Code]
var
  WasAlreadyInstalled: Boolean;

function InitializeSetup(): Boolean;
begin
  WasAlreadyInstalled := RegKeyExists(
    HKEY_CURRENT_USER,
    'Software\Microsoft\Windows\CurrentVersion\Uninstall\{7B6E689D-2E8B-4B94-B1C0-6F7249F8A3D1}_is1');
  Result := True;
end;

function ShouldLaunchAfterSilentUpdate: Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 1 to ParamCount do
  begin
    if CompareText(ParamStr(I), '/LAUNCHAFTERUPDATE') = 0 then
    begin
      Result := True;
      Exit;
    end;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  RunKey: String;
  RunValue: String;
  TargetCmd: String;
begin
  if CurStep = ssPostInstall then
  begin
    RunKey := 'Software\Microsoft\Windows\CurrentVersion\Run';
    TargetCmd := '"' + ExpandConstant('{app}\FokusShot.exe') + '"';

    if RegQueryStringValue(HKEY_CURRENT_USER, RunKey, 'FokusShot', RunValue) then
    begin
      if Pos('fokusshot.exe', LowerCase(RunValue)) > 0 then
      begin
        RegWriteStringValue(HKEY_CURRENT_USER, RunKey, 'FokusShot', TargetCmd);
      end;
    end
    else if not WasAlreadyInstalled then
    begin
      RegWriteStringValue(HKEY_CURRENT_USER, RunKey, 'FokusShot', TargetCmd);
    end;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  RunValue: String;
  AppDirLower: String;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    if RegQueryStringValue(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Run', 'FokusShot', RunValue) then
    begin
      AppDirLower := LowerCase(RemoveBackslashUnlessRoot(ExpandConstant('{app}')));
      if Pos(AppDirLower, LowerCase(RunValue)) > 0 then
      begin
        RegDeleteValue(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Run', 'FokusShot');
      end;
    end;
  end;
end;

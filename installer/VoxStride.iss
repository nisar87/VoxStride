; VoxStride per-user installer (Inno Setup 6). No administrator rights required.
; Build: ISCC /DAppVersion=0.1.0 /DSourceDir=<publish folder> installer\VoxStride.iss

#ifndef AppVersion
  #define AppVersion "0.1.0"
#endif
#define ExtensionId "ljfgkidknpjooifilobgenemahnnefop"
#ifndef SourceDir
  #define SourceDir "..\artifacts\publish\win-x64"
#endif

[Setup]
AppId={{6A3F1C2E-8B7D-4E59-9C41-5D2E7A9B0F13}
AppName=VoxStride
AppVersion={#AppVersion}
AppPublisher=Nisar Ahmad
AppPublisherURL=https://nisarworks.com/
AppSupportURL=https://github.com/nisar87/VoxStride/issues
AppCopyright=Copyright (c) 2026 Nisar Ahmad. All rights reserved.
AppSupportURL=https://github.com/nisar87/VoxStride/issues
DefaultDirName={localappdata}\Programs\VoxStride
DefaultGroupName=VoxStride
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
OutputDir=..\artifacts\installer
OutputBaseFilename=VoxStride-Setup-{#AppVersion}-x64
SetupIconFile=..\src\VoxStride.Desktop\Assets\voxstride.ico
UninstallDisplayIcon={app}\VoxStride.exe
UninstallDisplayName=VoxStride
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Shortcuts:"; Flags: unchecked
Name: "startup"; Description: "Start VoxStride when I sign in"; GroupDescription: "Startup:"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
; Browser extension for the user's own Chrome/Edge (loaded unpacked by the user; see Settings > Browser).
Source: "..\extension\*"; DestDir: "{app}\browser-extension"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion
Source: "..\THIRD-PARTY-NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{userprograms}\VoxStride"; Filename: "{app}\VoxStride.exe"
Name: "{userdesktop}\VoxStride"; Filename: "{app}\VoxStride.exe"; Tasks: desktopicon

[Registry]
; Native messaging host for the VoxStride extension (per-user; removed on uninstall).
Root: HKCU; Subkey: "Software\Google\Chrome\NativeMessagingHosts\com.voxstride.bridge"; ValueType: string; ValueName: ""; ValueData: "{app}\browser-extension\com.voxstride.bridge.json"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Microsoft\Edge\NativeMessagingHosts\com.voxstride.bridge"; ValueType: string; ValueName: ""; ValueData: "{app}\browser-extension\com.voxstride.bridge.json"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "VoxStride"; ValueData: """{app}\VoxStride.exe"" --background"; Flags: uninsdeletevalue; Tasks: startup

[Run]
Filename: "{app}\VoxStride.exe"; Description: "Launch VoxStride"; Flags: nowait postinstall skipifsilent
; In-app updates run the installer silently with /relaunch=1 so VoxStride restarts itself afterwards.
Filename: "{app}\VoxStride.exe"; Parameters: "--updated"; Flags: nowait runasoriginaluser; Check: ShouldRelaunch

[UninstallRun]
Filename: "{cmd}"; Parameters: "/C taskkill /IM VoxStride.exe /F"; Flags: runhidden; RunOnceId: "StopVoxStride"

[UninstallDelete]
Type: filesandordirs; Name: "{app}"

[Code]
function ShouldRelaunch: Boolean;
begin
  Result := ExpandConstant('{param:relaunch|0}') = '1';
end;

// Native host manifest: only the VoxStride extension id may launch the bridge.
procedure CurStepChanged(CurStep: TSetupStep);
var
  Json, ExePath: string;
begin
  if CurStep = ssPostInstall then
  begin
    ExePath := ExpandConstant('{app}\VoxStride.exe');
    StringChangeEx(ExePath, '\', '\\', True);
    Json := '{' + #13#10 +
            '  "name": "com.voxstride.bridge",' + #13#10 +
            '  "description": "VoxStride browser bridge",' + #13#10 +
            '  "path": "' + ExePath + '",' + #13#10 +
            '  "type": "stdio",' + #13#10 +
            '  "allowed_origins": ["chrome-extension://{#ExtensionId}/"]' + #13#10 +
            '}';
    SaveStringToFile(ExpandConstant('{app}\browser-extension\com.voxstride.bridge.json'), Json, False);
  end;
end;

function GetLongPathName(lpszShortPath: string; lpszLongPath: string; cchBuffer: DWORD): DWORD;
  external 'GetLongPathNameW@kernel32.dll stdcall';

// Long, lower-case form of an existing path (8.3 short names expanded); the input unchanged if Windows can't expand it.
function LongPathLower(Path: string): string;
var
  Buf: string;
  N: DWORD;
begin
  Result := Lowercase(Path);
  SetLength(Buf, 1024);
  N := GetLongPathName(Path, Buf, 1024);
  if (N > 0) and (N < 1024) then Result := Lowercase(Copy(Buf, 1, N));
end;

// "Start with Windows" in VoxStride's own settings writes HKCU Run\VoxStride (AppHost.ApplyStartup), not the [Tasks]
// entry, so the [Registry] uninsdeletevalue flag does not cover it (U12 IU-01). Runs at usUninstall, while the exe still
// exists, so 8.3 short and long spellings of {app}\VoxStride.exe compare equal. Only the VoxStride value is touched,
// and only when it starts this install's exe.
procedure RemoveOwnRunValue;
var
  RunKey, RunValue, Target, Ours: string;
  P: Integer;
begin
  RunKey := 'Software\Microsoft\Windows\CurrentVersion\Run';
  if not RegQueryStringValue(HKCU, RunKey, 'VoxStride', RunValue) then exit;
  Target := Trim(RunValue);
  if Copy(Target, 1, 1) = '"' then
  begin
    Delete(Target, 1, 1);
    P := Pos('"', Target);
    if P > 0 then Target := Copy(Target, 1, P - 1);
  end
  else
  begin
    P := Pos(' ', Target);
    if P > 0 then Target := Copy(Target, 1, P - 1);
  end;
  Ours := ExpandConstant('{app}\VoxStride.exe');
  if (LongPathLower(Target) = LongPathLower(Ours)) or (Pos(Lowercase(Ours), Lowercase(RunValue)) > 0) then
    RegDeleteValue(HKCU, RunKey, 'VoxStride');
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: string;
  RC: Integer;
begin
  if CurUninstallStep = usUninstall then RemoveOwnRunValue;
  if CurUninstallStep = usPostUninstall then
  begin
    DataDir := ExpandConstant('{localappdata}\VoxStride');
    if DirExists(DataDir) then
    begin
      if UninstallSilent or (MsgBox('Also remove VoxStride settings, history, undo data and the VoxStride browser profile?' + #13#10 +
                                    '(API keys in Windows Credential Manager are removed too.)', mbConfirmation, MB_YESNO) = IDYES) then
      begin
        DelTree(DataDir, True, True, True);
        // Saved provider keys go only together with the data, as the question says (audit F-21).
        Exec(ExpandConstant('{sys}\cmdkey.exe'), '/delete:VoxStride/provider/claude', '', SW_HIDE, ewWaitUntilTerminated, RC);
        Exec(ExpandConstant('{sys}\cmdkey.exe'), '/delete:VoxStride/provider/gemini', '', SW_HIDE, ewWaitUntilTerminated, RC);
        Exec(ExpandConstant('{sys}\cmdkey.exe'), '/delete:VoxStride/provider/openai', '', SW_HIDE, ewWaitUntilTerminated, RC);
        Exec(ExpandConstant('{sys}\cmdkey.exe'), '/delete:VoxStride/provider/ollama', '', SW_HIDE, ewWaitUntilTerminated, RC);
      end;
    end;
  end;
end;

#define AppName "Glizz Chat"
#define AppVersion "1.0.0"
#define AppPublisher "Glizz Chat"
#define StageDir "..\artifacts\stage"

[Setup]
AppId={{B1C92A8D-0B19-4C09-A5E1-6A3F4B111927}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#AppPublisher}
DefaultDirName={autopf}\Glizz Chat
DefaultGroupName=Glizz Chat
UninstallDisplayIcon={app}\glizz-chat.ico
SetupIconFile=..\assets\glizz-chat.ico
OutputDir=..\artifacts\dist
OutputBaseFilename=Glizz-Chat-Setup
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
WizardStyle=modern
Compression=lzma2
SolidCompression=yes
DisableProgramGroupPage=yes
LicenseFile=..\LICENSE
CloseApplications=yes
RestartApplications=no
WizardSizePercent=110
VersionInfoProductName=Glizz Chat
VersionInfoProductVersion={#AppVersion}
VersionInfoCompany=Glizz Chat

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Additional shortcuts:"; Flags: unchecked
Name: "devtools"; Description: "Also install the .NET 10 SDK (for developers; not needed to run Glizz Chat)"; GroupDescription: "Developer tools:"; Flags: unchecked

[Files]
Source: "{#StageDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\scripts\Install-Dependencies.ps1"; DestDir: "{tmp}"; Flags: dontcopy

[Icons]
Name: "{autoprograms}\Glizz Chat"; Filename: "{app}\GlizzChat.exe"; WorkingDir: "{app}"; IconFilename: "{app}\glizz-chat.ico"
Name: "{autodesktop}\Glizz Chat"; Filename: "{app}\GlizzChat.exe"; WorkingDir: "{app}"; IconFilename: "{app}\glizz-chat.ico"; Tasks: desktopicon

[Run]
Filename: "{app}\GlizzChat.exe"; Description: "Launch Glizz Chat"; Flags: postinstall nowait skipifsilent

[Code]
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
  Parameters: String;
begin
  Result := '';
  ExtractTemporaryFile('Install-Dependencies.ps1');
  Parameters := '-NoProfile -ExecutionPolicy Bypass -File "' + ExpandConstant('{tmp}\Install-Dependencies.ps1') + '" -Quiet -InstallAllUsers';
  if WizardIsTaskSelected('devtools') then
    Parameters := Parameters + ' -InstallSdk';

  if not Exec('powershell.exe', Parameters, '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
    Result := 'Glizz Chat could not start the dependency installer. Please retry setup as Administrator.'
  else if ResultCode <> 0 then
    Result := 'A required dependency could not be installed. Setup has stopped. Check your internet connection and try again.';
end;
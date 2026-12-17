[Setup]
AppName=AD Manager Pro
AppVersion=1.0.0
AppPublisher=AdManagerPro
DefaultDirName={autopf}\AD Manager Pro
DefaultGroupName=AD Manager Pro
OutputDir=..\artifacts
OutputBaseFilename=ADManagerPro-Setup
Compression=lzma2
SolidCompression=yes
PrivilegesRequired=admin
ArchitecturesInstallIn64BitMode=x64compatible
UninstallDisplayIcon={app}\Desktop\AdManagerPro.Desktop.exe

[Languages]
Name: "zh"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"

[Files]
Source: "..\artifacts\desktop\*"; DestDir: "{app}\Desktop"; Flags: recursesubdirs ignoreversion
Source: "..\artifacts\service\*";  DestDir: "{app}\Service"; Flags: recursesubdirs ignoreversion

[Icons]
Name: "{group}\AD Manager Pro"; Filename: "{app}\Desktop\AdManagerPro.Desktop.exe"
Name: "{group}\卸载 AD Manager Pro"; Filename: "{uninstallexe}"

[Run]
Filename: "{app}\Desktop\AdManagerPro.Desktop.exe"; Description: "启动 AD Manager Pro"; Flags: postinstall nowait skipifsilent

[UninstallRun]
Filename: "{sys}\sc.exe"; Parameters: "stop AdManagerProService"; Flags: runhidden; RunOnceId: "StopSvc"
Filename: "{sys}\sc.exe"; Parameters: "delete AdManagerProService"; Flags: runhidden; RunOnceId: "DeleteSvc"

[Code]
procedure CurStepChanged(CurStep: TSetupStep);
var
  ResultCode: Integer;
begin
  if CurStep = ssPostInstall then
  begin
    Exec(ExpandConstant('{sys}\sc.exe'), 'stop AdManagerProService',
         '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    Exec(ExpandConstant('{sys}\sc.exe'), 'delete AdManagerProService',
         '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    Exec(ExpandConstant('{sys}\sc.exe'),
         'create AdManagerProService binPath= "' +
         ExpandConstant('{app}\Service\AdManagerPro.Service.exe') + '" start= auto',
         '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  end;
end;
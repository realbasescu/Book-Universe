; Installer Book Downloader (Inno Setup 6)
#define AppName "Book Downloader"
; versiunea vine din build.ps1 (/DAppVersion=…), care o citește din src\Program.cs
#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#define AppExe "BookDownloader.exe"

[Setup]
AppId={{6F1E7C2A-4B8D-4E57-9C3A-B00C5D0A1E01}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Book Downloader
AppComments=Caută și descarcă cărți (LibGen) și articole (Sci-Hub)
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
OutputDir=..\dist
OutputBaseFilename=BookDownloader-Setup-{#AppVersion}
SetupIconFile=..\assets\app.ico
UninstallDisplayIcon={app}\{#AppExe}
; după o actualizare, Windows reîmprospătează iconițele (scurtătura de pe desktop și bara de activități)
ChangesAssociations=yes
UninstallDisplayName={#AppName}
LicenseFile=..\LICENSE.txt
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern dark
VersionInfoVersion={#AppVersion}
VersionInfoDescription={#AppName} Setup
CloseApplications=yes
ShowLanguageDialog=no
LanguageDetectionMethod=none
WizardSmallImageFile=..\assets\wizard-small.png

[Languages]
Name: "romanian"; MessagesFile: "Romanian.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "..\dist\app\{#AppExe}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\dist\app\{#AppExe}.config"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\dist\app\LICENSE.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\dist\app\THIRD-PARTY-NOTICES.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\dist\app\Microsoft.Web.WebView2.Core.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\dist\app\Microsoft.Web.WebView2.WinForms.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\dist\app\runtimes\*"; DestDir: "{app}\runtimes"; Flags: ignoreversion recursesubdirs

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{group}\{cm:UninstallProgram,{#AppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent
; la un update pornit din aplicație (/SILENT /UPDATE=1) aplicația repornește singură
Filename: "{app}\{#AppExe}"; Flags: nowait runasoriginaluser; Check: IsUpdate

[Code]
function IsUpdate(): Boolean;
begin
  Result := ExpandConstant('{param:UPDATE|0}') = '1';
end;

// Aplicația are nevoie de .NET Framework 4.8 (inclus în Windows 10 1903+ și Windows 11).
function InitializeSetup(): Boolean;
var
  Release: Cardinal;
  ErrorCode: Integer;
begin
  Result := True;
  if IsUpdate() then Exit;   // aplicația rula deja, deci .NET e instalat
  if not RegQueryDWordValue(HKLM, 'SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full', 'Release', Release) or (Release < 528040) then
  begin
    if MsgBox('Book Downloader are nevoie de Microsoft .NET Framework 4.8, care nu pare să fie instalat.' + #13#10#13#10 +
              'Deschid pagina de descărcare Microsoft? (Instalarea continuă oricum.)', mbConfirmation, MB_YESNO) = IDYES then
      ShellExecAsOriginalUser('open', 'https://dotnet.microsoft.com/download/dotnet-framework/net48', '', '', SW_SHOWNORMAL, ewNoWait, ErrorCode);
  end;
end;

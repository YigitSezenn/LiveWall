; LiveWall kurulum betiği (Inno Setup 6)
; Derleme: önce uygulamayı yayınla, sonra bu betiği derle:
;   dotnet publish LiveWall.csproj -c Release -r win-x64 --self-contained true -o publish
;   "%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe" installer\LiveWall.iss
; Çıktı: dist\LiveWall-Setup-<sürüm>.exe

#define AppName "LiveWall"
#define AppVersion "1.1.3"
#define AppExe "LiveWall.exe"

[Setup]
AppId={{6C1F3B2E-7A54-4E0B-9C1D-5B8E2F4A9D17}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=LiveWall
; Yönetici izni istemeden kullanıcıya kurulur; istenirse kurulumda "tüm kullanıcılar" seçilebilir.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir=..\dist
OutputBaseFilename=LiveWall-Setup-{#AppVersion}
SetupIconFile=..\Assets\LiveWall.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
WizardStyle=modern
Compression=lzma2/ultra64
SolidCompression=yes
; Uygulama açıksa kurulum/kaldırma onu kapatmayı önerir (App.xaml.cs'teki tek örnek mutex'i).
AppMutex=LiveWall.SingleInstance
CloseApplications=yes

[Languages]
Name: "turkish"; MessagesFile: "compiler:Languages\Turkish.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "autostart"; Description: "Windows açılınca LiveWall'u başlat (tepside)"; GroupDescription: "Başlangıç:"

[Files]
Source: "..\publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
; Uygulamanın kendi "Windows ile başlat" ayarıyla aynı kayıt (HKCU\...\Run\LiveWall).
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "LiveWall"; \
  ValueData: """{app}\{#AppExe}"" --tray"; Tasks: autostart

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent
; Uygulamanın kendi "Güncelle" düğmesiyle başlatılan sessiz kurulum (/UPDATE=1): bitince yeni sürümü aç.
Filename: "{app}\{#AppExe}"; Flags: nowait runasoriginaluser; Check: IsUpdate

[Code]
const RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';

function IsUpdate(): Boolean;
begin
  Result := ExpandConstant('{param:UPDATE|0}') = '1';
end;

// Kaldırırken uygulamanın kendi yazdığı başlangıç kaydını da sil (ayarlardan açılmış olabilir), ama sadece bu
// kurulumun exe'sini gösteriyorsa: aynı adı kullanan başka bir LiveWall kopyasının kaydına dokunma.
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var v: String;
begin
  if (CurUninstallStep = usPostUninstall) and RegQueryStringValue(HKCU, RunKey, 'LiveWall', v) and
     (Pos(Lowercase(ExpandConstant('{app}\{#AppExe}')), Lowercase(v)) > 0) then
    RegDeleteValue(HKCU, RunKey, 'LiveWall');
end;

// LiveWall arayüzü ve web duvar kağıtları Microsoft Edge WebView2 Runtime ister (Windows 11'de hazır gelir).
function WebView2Installed(): Boolean;
var v: String;
begin
  Result :=
    RegQueryStringValue(HKLM, 'SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', v) or
    RegQueryStringValue(HKCU, 'Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', v);
  Result := Result and (v <> '') and (v <> '0.0.0.0');
end;

procedure CurStepChanged(CurStep: TSetupStep);
var ErrorCode: Integer;
begin
  if (CurStep = ssPostInstall) and not WebView2Installed() then
    if MsgBox('LiveWall için Microsoft Edge WebView2 Runtime gerekiyor ve bu bilgisayarda bulunamadı.' + #13#10 +
              'İndirme sayfası açılsın mı?', mbConfirmation, MB_YESNO) = IDYES then
      ShellExec('open', 'https://developer.microsoft.com/microsoft-edge/webview2/', '', '', SW_SHOWNORMAL, ewNoWait, ErrorCode);
end;

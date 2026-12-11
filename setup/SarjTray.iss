; Şarj Durumu — Inno Setup betiği
; Derlemek için: proje klasöründe  .\setup\build-setup.ps1

#define AppName "Şarj Durumu"
#define AppExe "SarjTray.exe"
#define AppVersion GetVersionNumbersString(AddBackslash(SourcePath) + "publish\" + AppExe)

[Setup]
AppId={{6F2C8B1E-4A7D-4E39-9B52-3C1D8E7A0F64}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppName}
VersionInfoVersion={#AppVersion}
; Varsayılan: yönetici izni istemeden kullanıcıya kur (%LOCALAPPDATA%\Programs\SarjTray).
; Kurulumda klasör seçilebilir; "tüm kullanıcılar" için yönetici izniyle Program Files'a da kurulabilir.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog commandline
DefaultDirName={autopf}\SarjTray
DisableDirPage=no
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
SetupIconFile=..\app.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
OutputDir=Output
OutputBaseFilename=SarjTray-Setup
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
CloseApplications=no

[Languages]
Name: "turkish"; MessagesFile: "compiler:Languages\Turkish.isl"

[Tasks]
Name: "autostart"; Description: "Windows açılışında otomatik başlat"; GroupDescription: "Ek seçenekler:"
Name: "desktopicon"; Description: "Masaüstüne kısayol oluştur"; GroupDescription: "Ek seçenekler:"; Flags: unchecked

[Files]
Source: "publish\{#AppExe}"; DestDir: "{app}"; Flags: ignoreversion
; Android uygulaması: bilgisayar QR sayfasından telefona sunar
Source: "publish\SarjDurumu-Telefon.apk"; DestDir: "{app}"; Flags: ignoreversion skipifsourcedoesntexist

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
; Uygulamadaki "Windows ile başlat" anahtarıyla aynı kayıt (değer birebir aynı olmalı: tırnaklı tam yol)
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "SarjTray"; \
    ValueData: """{app}\{#AppExe}"""; Tasks: autostart; Flags: uninsdeletevalue
; Kaldırırken, uygulamadan açılmış olsa bile başlangıç kaydını sil
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueName: "SarjTray"; Flags: dontcreatekey uninsdeletevalue

[Run]
; Telefon bağlantısı için güvenlik duvarı izni (yalnızca özel ağlar; yönetici kurulumunda). Kullanıcı kurulumunda
; Windows ilk "Telefon ekle"de izni kendisi sorar. Yeniden kurulumda kural çoğalmasın diye önce silinir.
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""Sarj Durumu - telefon"""; Flags: runhidden; Check: IsAdminInstallMode
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""Sarj Durumu - telefon"" dir=in action=allow program=""{app}\{#AppExe}"" enable=yes profile=private"; Flags: runhidden; Check: IsAdminInstallMode
Filename: "{app}\{#AppExe}"; Description: "{#AppName} uygulamasını şimdi başlat"; Flags: nowait postinstall skipifsilent
; Uygulama içinden yapılan sessiz güncellemeden sonra uygulamayı yeniden aç
Filename: "{app}\{#AppExe}"; Flags: nowait runasoriginaluser; Check: WizardSilent

[UninstallRun]
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""Sarj Durumu - telefon"""; Flags: runhidden; RunOnceId: "FirewallRule"; Check: IsAdminInstallMode

[UninstallDelete]
; Pil geçmişi
Type: filesandordirs; Name: "{userappdata}\SarjTray"

[Code]
procedure StopApp();
var
  Code: Integer;
begin
  // Güncelleme/kaldırma sırasında çalışan uygulama exe'yi kilitlemesin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/f /im {#AppExe}', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Sleep(300);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  StopApp();
  Result := '';
end;

function InitializeUninstall(): Boolean;
begin
  StopApp();
  Result := True;
end;

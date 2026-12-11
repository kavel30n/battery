# Setup dosyasını üretir: setup\Output\SarjTray-Setup-<sürüm>.exe
# Kullanım (proje klasöründe):  .\setup\build-setup.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent

$iscc = @(
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 bulunamadı (https://jrsoftware.org/isdl.php).' }

Write-Host '0/2 Android uygulaması derleniyor (phone-app)...'
$sdk = if ($env:ANDROID_HOME) { $env:ANDROID_HOME } else { "$env:LOCALAPPDATA\Android\Sdk" }
if (Test-Path $sdk) {
    if (-not (Test-Path "$root\phone-app\local.properties")) {
        "sdk.dir=$($sdk -replace '\\', '\\')" | Set-Content "$root\phone-app\local.properties" -Encoding ascii
    }
    Push-Location "$root\phone-app"
    # Gradle uyarılarını stderr'e yazar: PowerShell bunları hata saymasın, yalnızca çıkış koduna bak
    $ErrorActionPreference = 'Continue'
    try { & .\gradlew.bat dist -q --console=plain 2>&1 | Out-Host; if ($LASTEXITCODE -ne 0) { throw 'Android derlemesi başarısız.' } }
    finally { Pop-Location; $ErrorActionPreference = 'Stop' }
} elseif (-not (Test-Path "$root\phone-app\dist\SarjDurumu-Telefon.apk")) {
    Write-Warning 'Android SDK bulunamadı: setup telefon uygulaması olmadan üretilecek.'
}

Write-Host '1/2 Uygulama yayınlanıyor (tek dosya, .NET gerektirmez)...'
Remove-Item "$PSScriptRoot\publish" -Recurse -Force -ErrorAction SilentlyContinue
dotnet publish "$root\SarjTray.csproj" -c Release -p:SetupBuild=true -nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish başarısız.' }

Write-Host '2/2 Setup derleniyor...'
& $iscc /Q "$PSScriptRoot\SarjTray.iss"
if ($LASTEXITCODE -ne 0) { throw 'Inno Setup derlemesi başarısız.' }

Get-ChildItem "$PSScriptRoot\Output\*.exe" | Sort-Object LastWriteTime | Select-Object -Last 1 |
    ForEach-Object { Write-Host "Hazır: $($_.FullName) ($([math]::Round($_.Length / 1MB, 1)) MB)" }

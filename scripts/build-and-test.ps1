# ZapDocs - derleme ve test betiği / build and test script
# Kullanım / Usage: powershell -ExecutionPolicy Bypass -File scripts\build-and-test.ps1

# Temiz ve okunabilir çıktı / clean, readable output:
# - dotnet karşılama/telemetri mesajlarını kapat (PowerShell 5.1 bunları kırmızı NativeCommandError olarak gösteriyordu)
# - derleyici mesajları İngilizce olsun (hata analizi kolay olsun)
# - konsol UTF-8 olsun (Türkçe karakterler bozulmasın)
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$env:DOTNET_CLI_UI_LANGUAGE = 'en'
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }
$OutputEncoding = [System.Text.Encoding]::UTF8

$repoRoot = Split-Path -Parent $PSScriptRoot
Set-Location -LiteralPath $repoRoot

$resultsDir = Join-Path $repoRoot 'TestResults'
$logPath = Join-Path $resultsDir 'test-output.txt'

if (-not (Test-Path -LiteralPath $resultsDir)) {
    New-Item -ItemType Directory -Path $resultsDir | Out-Null
}
if (Test-Path -LiteralPath $logPath) {
    Remove-Item -LiteralPath $logPath -Force
}

function Write-Log {
    param([string]$Message)
    $Message | Out-File -FilePath $logPath -Append -Encoding utf8
    Write-Host $Message
}

# dotnet komutunu çalıştırır; stderr satırlarını düz metne çevirir (kırmızı hata kaydı olmasın),
# her satırı hem konsola hem UTF-8 günlüğe yazar ve çıkış kodunu döndürür.
function Invoke-Dotnet {
    param([string[]]$Arguments)
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    & dotnet @Arguments 2>&1 | ForEach-Object {
        $line = "$_"
        $line | Out-File -FilePath $logPath -Append -Encoding utf8
        Write-Host $line
    }
    $code = $LASTEXITCODE
    $ErrorActionPreference = $previous
    return $code
}

# Günlükteki benzersiz derleme hatalarını özetler / summarizes unique compiler errors in the log.
function Write-ErrorSummary {
    $errors = Get-Content -LiteralPath $logPath -Encoding UTF8 |
        Where-Object { $_ -match ': error [A-Z]+[0-9]+' } |
        ForEach-Object { ($_ -replace '\s*\[[^\]]+\.csproj\]\s*$', '').Trim() } |
        Sort-Object -Unique
    if ($errors) {
        Write-Log ''
        Write-Log "==== HATALAR / ERRORS ($(@($errors).Count)) ===="
        foreach ($e in $errors) { Write-Log $e }
    }
}

function Exit-AtStep {
    param([string]$StepName, [int]$ExitCode)
    Write-ErrorSummary
    Write-Log ''
    Write-Log "FAILED at step $StepName (exit code $ExitCode)"
    Write-Log "BAŞARISIZ: adım $StepName (çıkış kodu $ExitCode)"
    Write-Log "Tam çıktı / Full output: $logPath"
    Write-Log "Bir sorun varsa bu dosyanın içeriğini Claude'a gönderin."
    Write-Log "If anything failed, send the contents of this file to Claude."
    exit $ExitCode
}

# Adım 1: .NET 10 SDK kontrolü / Step 1: .NET 10 SDK check
Write-Log '[1/4] .NET SDK kontrol ediliyor / Checking .NET SDK...'
$sdkVersion = $null
try {
    $sdkVersion = (& dotnet --version 2>$null | Select-Object -First 1)
}
catch {
    $sdkVersion = $null
}

if (-not $sdkVersion -or -not ([string]$sdkVersion).StartsWith('10.')) {
    Write-Log ''
    Write-Log "HATA: .NET 10 SDK bulunamadı. Algılanan sürüm: '$sdkVersion'"
    Write-Log "ERROR: .NET 10 SDK was not found. Detected version: '$sdkVersion'"
    Write-Log 'Lütfen .NET 10 SDK kurun / Please install the .NET 10 SDK: https://dotnet.microsoft.com/download/dotnet/10.0'
    exit 1
}
Write-Log "Bulunan .NET SDK sürümü / Found .NET SDK version: $sdkVersion"

# Adım 2: paket geri yükleme / Step 2: restore
Write-Log ''
Write-Log '[2/4] Paketler geri yükleniyor / Restoring packages...'
$code = Invoke-Dotnet @('restore', 'ZapDocs.sln')
if ($code -ne 0) {
    Exit-AtStep -StepName '2 (restore)' -ExitCode $code
}

# Adım 3: derleme / Step 3: build
Write-Log ''
Write-Log '[3/4] Derleniyor (Release) / Building (Release)...'
# Açık bir ZapDocs penceresi derlenen DLL'leri kilitler / a running ZapDocs locks the DLLs being rebuilt.
$running = @(Get-Process -Name 'ZapDocs', 'ZapDocs.Fidelity' -ErrorAction SilentlyContinue)
if ($running.Count -gt 0) {
    Write-Log ''
    Write-Log ('ZapDocs açık (işlem ' + (($running | ForEach-Object { $_.Id }) -join ', ') + '). Lütfen uygulamayı kapatıp tekrar çalıştırın.')
    Write-Log 'ZapDocs is running and locks its DLLs. Close the app and run this script again.'
    Exit-AtStep -StepName '3 (build: ZapDocs is running)' -ExitCode 2
}
$code = Invoke-Dotnet @('build', 'ZapDocs.sln', '-c', 'Release', '--no-restore', '-v:minimal', '-clp:Summary')
if ($code -ne 0) {
    Exit-AtStep -StepName '3 (build)' -ExitCode $code
}

# Adım 4: testler / Step 4: tests
Write-Log ''
Write-Log '[4/4] Testler çalıştırılıyor / Running tests...'
$code = Invoke-Dotnet @('test', 'tests\ZapDocs.Tests\ZapDocs.Tests.csproj', '-c', 'Release', '--no-build', '--logger', 'console;verbosity=normal', '--logger', 'trx;LogFileName=results.trx', '--results-directory', 'TestResults')
if ($code -ne 0) {
    Exit-AtStep -StepName '4 (test)' -ExitCode $code
}

# Özet / Summary
Write-Log ''
Write-Log '==== ÖZET / SUMMARY ===='
Write-Log 'Adım 1: .NET SDK kontrolü, tamam / Step 1: SDK check, OK'
Write-Log 'Adım 2: geri yükleme, tamam / Step 2: restore, OK'
Write-Log 'Adım 3: derleme, tamam / Step 3: build, OK'
Write-Log 'Adım 4: testler, tamam / Step 4: tests, OK'
Write-Log 'Tüm adımlar başarıyla tamamlandı. / All steps completed successfully.'
Write-Log "Çıktı dosyası / Output file: $logPath"
Write-Log "Bir sorun olursa bu dosyanın içeriğini Claude'a gönderin. / If anything fails, send the contents of this file to Claude."
exit 0

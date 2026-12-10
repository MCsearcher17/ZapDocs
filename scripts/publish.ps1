# ZapDocs - taşınabilir sürüm oluşturma / portable publish script
# Kullanım / Usage: powershell -ExecutionPolicy Bypass -File scripts\publish.ps1 [-SelfContained]

[CmdletBinding()]
param(
    [switch]$SelfContained
)

$repoRoot = Split-Path -Parent $PSScriptRoot
Set-Location -LiteralPath $repoRoot

$projectPath = Join-Path $repoRoot 'src\ZapDocs.App\ZapDocs.App.csproj'
$outputDir = Join-Path $repoRoot 'dist\ZapDocs'

if ($SelfContained) {
    $selfContainedValue = 'true'
    $modeText = 'Kendi içinde çalışan / Self-contained (.NET dahil)'
}
else {
    $selfContainedValue = 'false'
    $modeText = 'Çatı bağımlı / Framework-dependent (.NET 10 Desktop Runtime gerekir / required)'
}

# Eski çıktıyı temizle / Remove previous output
if (Test-Path -LiteralPath $outputDir) {
    Write-Host "Önceki çıktı siliniyor / Removing previous output: $outputDir"
    try {
        Remove-Item -LiteralPath $outputDir -Recurse -Force -ErrorAction Stop
    }
    catch {
        Write-Host 'HATA: Eski çıktı silinemedi. ZapDocs çalışıyor olabilir, kapatıp tekrar deneyin.'
        Write-Host 'ERROR: Could not delete the previous output. ZapDocs may be running; close it and try again.'
        exit 1
    }
}

# Yayımlama / Publish
Write-Host ''
Write-Host "Yayımlama başlıyor / Publishing... ($modeText)"
& dotnet publish $projectPath -c Release -r win-x64 --self-contained $selfContainedValue -p:PublishSingleFile=false -o $outputDir
if ($LASTEXITCODE -ne 0) {
    Write-Host "HATA: Yayımlama başarısız (çıkış kodu $LASTEXITCODE) / Publish failed (exit code $LASTEXITCODE)."
    exit $LASTEXITCODE
}

$exePath = Join-Path $outputDir 'ZapDocs.exe'
if (-not (Test-Path -LiteralPath $exePath)) {
    Write-Host "HATA: ZapDocs.exe bulunamadı / ZapDocs.exe was not found: $exePath"
    exit 1
}

# Boyut bilgisi / Size info
$files = @(Get-ChildItem -LiteralPath $outputDir -Recurse -File)
$fileCount = $files.Count
$totalBytes = ($files | Measure-Object -Property Length -Sum).Sum
$sizeMb = [math]::Round($totalBytes / 1MB, 1)

Write-Host ''
Write-Host '==== TAMAM / DONE ===='
Write-Host "Çıktı klasörü / Output folder: $outputDir"
Write-Host "Çalıştırılabilir dosya / Executable: $exePath"
Write-Host "Toplam boyut / Total size: $sizeMb MB ($fileCount dosya / files)"
Write-Host "Mod / Mode: $modeText"
exit 0

param(
    [switch]$SkipTests = $false
)

$ErrorActionPreference = "Stop"
$rootDir = $PSScriptRoot
Set-Location $rootDir

Write-Host "=========================================" -ForegroundColor Cyan
Write-Host "       Z-DPI Unified Build & Package     " -ForegroundColor Cyan
Write-Host "=========================================" -ForegroundColor Cyan

# 1. Locate Inno Setup Compiler (ISCC.exe)
$isccCandidates = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles (x86)\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
)
$isccPath = $null
foreach ($cand in $isccCandidates) {
    if (Test-Path $cand) {
        $isccPath = $cand
        break
    }
}

if (-not $isccPath) {
    $found = Get-Command iscc.exe -ErrorAction SilentlyContinue
    if ($found) { $isccPath = $found.Source }
}

# 2. Stop running instances
Write-Host "`n[1/5] Stopping running instances to release file locks..." -ForegroundColor Yellow
Get-Process -Name "ZDPI.App", "ZDPI.App.exe" -ErrorAction SilentlyContinue | Stop-Process -Force
& sc.exe stop ZDPI_Service 2>$null | Out-Null
& sc.exe stop WinDivert1.4 2>$null | Out-Null
& sc.exe delete WinDivert1.4 2>$null | Out-Null
Start-Sleep -Seconds 2

# 3. Run Automated Tests
if (-not $SkipTests) {
    Write-Host "`n[2/5] Running test suite..." -ForegroundColor Yellow
    dotnet test --nologo -v q
    if ($LASTEXITCODE -ne 0) {
        Write-Error "Test suite failed! Aborting build."
    }
    Write-Host "All tests passed successfully!" -ForegroundColor Green
} else {
    Write-Host "`n[2/5] Skipping tests as requested." -ForegroundColor DarkGray
}

# 4. Publish Unified Directory (publish/ZDPI) — Self-Contained, no runtime required
Write-Host "`n[3/5] Publishing Service & App (self-contained, single-file) into 'publish/ZDPI'..." -ForegroundColor Yellow
$unifiedDir  = Join-Path $rootDir "publish\ZDPI"
$installerDir = Join-Path $rootDir "publish\Installer"

if (Test-Path $unifiedDir) {
    Remove-Item -Path $unifiedDir -Recurse -Force -ErrorAction SilentlyContinue
}
New-Item -ItemType Directory -Force -Path $unifiedDir  | Out-Null
New-Item -ItemType Directory -Force -Path $installerDir | Out-Null

$SharedProps = @(
    "-c", "Release",
    "-r", "win-x64",
    "--self-contained", "true",
    "/p:PublishSingleFile=true",
    "/p:DebugType=none",
    "--nologo", "-v", "q"
)

# Service first, then App — App overwrites any conflicting assets in the unified dir
dotnet publish src/ZDPI.Service/ZDPI.Service.csproj @SharedProps -o $unifiedDir
dotnet publish src/ZDPI.App/ZDPI.App.csproj         @SharedProps -o $unifiedDir

# Driver files must sit next to the exe (cannot be bundled inside single-file)
Copy-Item "$rootDir\resources\driver\WinDivert.dll"    $unifiedDir -Force
Copy-Item "$rootDir\resources\driver\WinDivert64.sys"  $unifiedDir -Force
if (Test-Path "$rootDir\resources\driver\goodbyedpi.exe") {
    Copy-Item "$rootDir\resources\driver\goodbyedpi.exe" $unifiedDir -Force
}

# Ensure Assets directory exists in unified output (WPF resources)
$assetsDir = Join-Path $unifiedDir "Assets"
New-Item -ItemType Directory -Force -Path $assetsDir | Out-Null
Copy-Item "src\ZDPI.App\Assets\*" $assetsDir -Force -ErrorAction SilentlyContinue

Write-Host "Unified self-contained distribution ready at: $unifiedDir" -ForegroundColor Green

# 5. Create Portable ZIP
Write-Host "`n[4/5] Creating Portable ZIP archive..." -ForegroundColor Yellow
$zipPath = Join-Path $installerDir "ZDPI_Portable_v1.0.zip"
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
Compress-Archive -Path "$unifiedDir\*" -DestinationPath $zipPath -CompressionLevel Optimal
Write-Host "Portable ZIP created: $zipPath" -ForegroundColor Green

# 6. Compile Inno Setup Installer
Write-Host "`n[5/5] Building Installer (.exe)..." -ForegroundColor Yellow
if ($isccPath) {
    $issFile = Join-Path $rootDir "installer\zdpi_setup.iss"
    & "$isccPath" "$issFile"
    if ($LASTEXITCODE -eq 0) {
        $setupExe = Join-Path $installerDir "ZDPI_v1.0_Setup.exe"
        Write-Host "`n=========================================" -ForegroundColor Green
        Write-Host "BUILD COMPLETED SUCCESSFULLY!" -ForegroundColor Green
        Write-Host "Installer: $setupExe" -ForegroundColor Cyan
        Write-Host "Portable:  $zipPath" -ForegroundColor Cyan
        Write-Host "=========================================" -ForegroundColor Green
    } else {
        Write-Warning "Inno Setup compiler returned error code $LASTEXITCODE"
    }
} else {
    Write-Warning "ISCC.exe (Inno Setup) not found. Skipped .exe installer generation."
}

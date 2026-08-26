# Script xuất bản (Publish) ZDPI sang thư mục publish/
# Bản dựng Self-Contained: không cần cài .NET Runtime trên máy đích.
$ErrorActionPreference = "Stop"

$Runtime    = "win-x64"
$PublishDir = "$PSScriptRoot\publish"

$SharedProps = @(
    "-c", "Release",
    "-r", $Runtime,
    "--self-contained", "true",
    "/p:PublishSingleFile=true",       # Gộp mọi DLL vào 1 file exe
    "/p:DebugType=none",               # Không kèm .pdb
    "--nologo"
)

if (Test-Path $PublishDir) {
    Write-Host "Đóng ứng dụng và dừng service để nhả file driver bị lock..." -ForegroundColor DarkGray
    Get-Process -Name "ZDPI.App", "ZDPI.App.exe" -ErrorAction SilentlyContinue | Stop-Process -Force
    & sc.exe stop ZDPI_Service 2>$null | Out-Null
    & sc.exe stop WinDivert1.4 2>$null | Out-Null
    
    # Di chuyển các file .sys có thể bị lock sang TEMP để có thể xoá thư mục publish
    Get-ChildItem -Path $PublishDir -Recurse -Include "*.sys", "*.dll", "*.exe" -File -ErrorAction SilentlyContinue | ForEach-Object {
        $tmp = Join-Path $env:TEMP ([guid]::NewGuid().ToString() + $_.Extension)
        Move-Item $_.FullName $tmp -Force -ErrorAction SilentlyContinue
    }

    Start-Sleep -Seconds 1
    cmd.exe /c "rd /s /q `"$PublishDir`" >NUL 2>NUL"
    if (Test-Path $PublishDir) {
        Start-Sleep -Seconds 2
        cmd.exe /c "rd /s /q `"$PublishDir`" >NUL 2>NUL"
    }
}
New-Item -ItemType Directory -Force -Path $PublishDir -ErrorAction SilentlyContinue | Out-Null

Write-Host "1. Xuất bản ZDPI.Service (self-contained)..." -ForegroundColor Cyan
dotnet publish src/ZDPI.Service/ZDPI.Service.csproj @SharedProps -o "$PublishDir\Service"

Write-Host "2. Xuất bản ZDPI.App (self-contained, WPF GUI)..." -ForegroundColor Cyan
dotnet publish src/ZDPI.App/ZDPI.App.csproj @SharedProps -o "$PublishDir\App"

Write-Host "3. Đồng bộ WinDivert Driver..." -ForegroundColor Cyan
# Driver (.sys) không thể nhúng vào single-file exe — phải ở cạnh exe
Copy-Item "$PSScriptRoot\resources\driver\WinDivert.dll"    "$PublishDir\Service\" -Force
Copy-Item "$PSScriptRoot\resources\driver\WinDivert64.sys"  "$PublishDir\Service\" -Force
Copy-Item "$PSScriptRoot\resources\driver\WinDivert.dll"    "$PublishDir\App\" -Force
Copy-Item "$PSScriptRoot\resources\driver\WinDivert64.sys"  "$PublishDir\App\" -Force
if (Test-Path "$PSScriptRoot\resources\driver\goodbyedpi.exe") {
    Copy-Item "$PSScriptRoot\resources\driver\goodbyedpi.exe" "$PublishDir\Service\" -Force
}

Write-Host ""
Write-Host "Xuất bản thành công (self-contained, no runtime required):" -ForegroundColor Green
Write-Host "  Service : $PublishDir\Service\ZDPI.Service.exe" -ForegroundColor Cyan
Write-Host "  App     : $PublishDir\App\ZDPI.App.exe"         -ForegroundColor Cyan
Write-Host ""
Write-Host "Cài đặt Windows Service (chạy với quyền Admin):" -ForegroundColor Yellow
Write-Host "  sc.exe create ZDPI_Service binPath= `"$PublishDir\Service\ZDPI.Service.exe`" start= auto DisplayName= `"ZDPI Background Service`""
Write-Host "  sc.exe start ZDPI_Service"

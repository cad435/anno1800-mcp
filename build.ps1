# Builds Anno 1800 MCP: the app (out\app) and, if a C++ compiler is installed, the proxy DLL (out\proxy).
# Usage: double-click build.cmd, or: powershell -File build.ps1 [-NoDll] [-NoPrompt]
param([switch]$NoDll, [switch]$NoPrompt)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$out = Join-Path $root 'out'

function Step($text) { Write-Host "`n== $text" -ForegroundColor Yellow }

# 1. .NET SDK (10 or newer)
Step 'Checking .NET SDK'
$sdks = @(& dotnet --list-sdks 2>$null)
$ok = @($sdks | Where-Object { [int]($_ -split '\.')[0] -ge 10 })
if ($ok.Count -eq 0) {
    Write-Host '.NET 10 SDK not found. Install it, then run this script again:' -ForegroundColor Red
    Write-Host '  winget install Microsoft.DotNet.SDK.10'
    Write-Host '  or https://dotnet.microsoft.com/download/dotnet/10.0'
    exit 1
}
Write-Host "found: $($ok[-1])"

# 2. App
Step 'Building app'
& dotnet publish (Join-Path $root 'src\Anno1800Mcp\Anno1800Mcp.csproj') -c Release -o (Join-Path $out 'app') --nologo
if ($LASTEXITCODE -ne 0) { Write-Host 'App build failed.' -ForegroundColor Red; exit 1 }

# 3. Proxy DLL (optional, needs Visual Studio / Build Tools with C++)
if (-not $NoDll) {
    Step 'Building proxy DLL'
    & cmd /c "`"$root\hook\proxy\build.cmd`""
    if ($LASTEXITCODE -eq 0) {
        New-Item -ItemType Directory -Force (Join-Path $out 'proxy') | Out-Null
        Copy-Item (Join-Path $root 'hook\proxy\out\python35.dll') (Join-Path $out 'proxy') -Force
    } else {
        Write-Host 'Skipped: no C++ compiler (Visual Studio Build Tools, "Desktop development with C++"). The app works without it.' -ForegroundColor DarkYellow
    }
}

# 4. Result
$exe = Join-Path $out 'app\Anno1800Mcp.exe'
Step 'Done'
Write-Host "App:   $exe" -ForegroundColor Green
if (Test-Path (Join-Path $out 'proxy\python35.dll')) { Write-Host "Proxy: $(Join-Path $out 'proxy\python35.dll') (install: see README)" -ForegroundColor Green }
if (-not $NoPrompt) {
    $answer = Read-Host 'Start the app now? [y/N]'
    if ($answer -match '^[yYjJ]') { Start-Process $exe }
}

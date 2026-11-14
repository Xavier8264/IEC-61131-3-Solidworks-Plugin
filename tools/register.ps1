# Builds the add-in, copies it to .\deploy and registers it for COM + SOLIDWORKS (Tools > Add-Ins).
# Run from an elevated PowerShell. Close SOLIDWORKS first when updating an already loaded add-in.
param([string]$Configuration = "Release", [switch]$Unregister)
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
$dst = Join-Path $root "deploy"
$regasm = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe"
$admin = (New-Object Security.Principal.WindowsPrincipal ([Security.Principal.WindowsIdentity]::GetCurrent())).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $admin) { Write-Host "[X] Run this script from an elevated (Administrator) PowerShell."; exit 1 }
if ($Unregister) {
    & $regasm /unregister /nologo (Join-Path $dst "IecLd.AddIn.dll")
    if ($LASTEXITCODE -ne 0) { Write-Host "[X] regasm /unregister failed"; exit 1 }
    Write-Host "[OK] Add-in unregistered"; exit 0
}
dotnet build (Join-Path $root "src\IecLd.AddIn") -c $Configuration -nologo -v q
if ($LASTEXITCODE -ne 0) { Write-Host "[X] Build failed"; exit 1 }
New-Item -ItemType Directory -Force $dst | Out-Null
try { Copy-Item (Join-Path $root "src\IecLd.AddIn\bin\$Configuration\net48\IecLd.*.dll") $dst -Force }
catch { Write-Host "[X] Cannot copy to $dst (is SOLIDWORKS running with the add-in loaded?): $($_.Exception.Message)"; exit 1 }
& $regasm /codebase /nologo (Join-Path $dst "IecLd.AddIn.dll")
if ($LASTEXITCODE -ne 0) { Write-Host "[X] regasm failed"; exit 1 }
Write-Host "[OK] Registered $dst\IecLd.AddIn.dll -> restart SOLIDWORKS, then Tools > Add-Ins > 'IEC 61131-3 LD'"

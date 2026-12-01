<#
.SYNOPSIS
  B48 on the clean CI runner: for each variant, installs VoxStride for the current user, walks the INSTALLED app's first-run
  wizard through UI Automation (tests/VoxStride.FirstRunUia), then uninstalls and checks the machine is clean again.
  Runs after scripts/Test-Installer.ps1 (which ends by uninstalling and proving the data folder is gone).
  Only for the disposable CI runner: it installs software, writes and deletes a Credential Manager entry.
.EXAMPLE
  scripts/Test-FirstRun.ps1 -Installer .\artifacts\installer\VoxStride-Setup-0.1.0-x64.exe -Driver .\tests\VoxStride.FirstRunUia\bin\Release\net10.0-windows\VoxStride.FirstRunUia.exe -OutDir TestResults\b48-firstrun
#>
param(
  [Parameter(Mandatory)] [string] $Installer,
  [Parameter(Mandatory)] [string] $Driver,
  [string] $OutDir = "b48-firstrun",
  [string[]] $Variants = @('v01', 'v02', 'v03')
)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true') { Write-Host 'Test-FirstRun.ps1 runs only on the disposable CI runner (GITHUB_ACTIONS=true).'; exit 0 }
$appDir = Join-Path $env:LOCALAPPDATA 'Programs\VoxStride'
$dataDir = Join-Path $env:LOCALAPPDATA 'VoxStride'
$exe = Join-Path $appDir 'VoxStride.exe'
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$failed = @()
foreach ($v in $Variants) {
  Write-Host "===== B48 first-run walkthrough $v ====="
  if (Test-Path $appDir) { throw "${v}: $appDir exists before install (not a clean runner)" }
  if (Test-Path $dataDir) { throw "${v}: $dataDir exists before install (not a clean runner)" }
  $p = Start-Process -FilePath $Installer -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/CURRENTUSER' -Wait -PassThru
  if ($p.ExitCode -ne 0 -or -not (Test-Path $exe)) { throw "${v}: install failed (exit $($p.ExitCode))" }
  # No test hook ships: the driver is a separate test project; nothing named after it is installed, and the installed
  # VoxStride assemblies don't mention it.
  $leak = @(Get-ChildItem $appDir -Recurse -File | Where-Object { $_.Name -like '*FirstRunUia*' })
  $mention = @(Get-ChildItem $appDir -File -Filter 'VoxStride*.dll' | Where-Object { Select-String -Path $_.FullName -Pattern 'FirstRunUia' -SimpleMatch -Quiet })
  Write-Host "B48-UI $v installer-has-no-test-hook: driver files $($leak.Count), VoxStride assemblies mentioning it $($mention.Count)"
  if ($leak.Count -gt 0 -or $mention.Count -gt 0) { throw "${v}: test driver found in the installed app" }
  $out = Join-Path $OutDir "B48.variant.$($v.Substring(1)).json"
  & $Driver --exe $exe --variant $v --out $out
  $code = $LASTEXITCODE
  if ($code -ne 0) {
    $failed += $v
    $log = Join-Path $dataDir 'logs\voxstride.log'
    if (Test-Path $log) { Write-Host "----- voxstride.log (last 60 lines, $v) -----"; Get-Content $log -Tail 60 | ForEach-Object { Write-Host $_ } }
  }
  Get-Process -Name VoxStride -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
  Start-Sleep -Seconds 2
  $u = Start-Process -FilePath (Join-Path $appDir 'unins000.exe') -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -Wait -PassThru
  Start-Sleep -Seconds 3
  if ($u.ExitCode -ne 0 -or (Test-Path $exe) -or (Test-Path $dataDir)) { throw "${v}: uninstall left the machine unclean (exit $($u.ExitCode))" }
  Write-Host "B48-UI $v uninstalled; app and data folder removed"
}
if ($failed.Count -gt 0) { Write-Host "B48 first-run walkthrough failed: $($failed -join ', ')"; exit 1 }
Write-Host 'B48 first-run walkthrough: all variants passed'

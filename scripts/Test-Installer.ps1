<#
.SYNOPSIS
  Installs VoxStride silently for the current user, verifies the install, runs the headless smoke test from the
  installed executable, uninstalls, and verifies removal. Writes a JSON evidence file.
.EXAMPLE
  scripts/Test-Installer.ps1 -Installer .\artifacts\installer\VoxStride-Setup-0.1.0-x64.exe -Evidence .\installer-evidence.json
#>
param(
  [Parameter(Mandatory)] [string] $Installer,
  [string] $Evidence = "installer-evidence.json",
  # optional QA recording of the real companion window (2.5D) playing a scripted conversation; not a pass/fail gate
  [string] $DemoScript = "",
  [string] $DemoOut = ""
)
$ErrorActionPreference = 'Stop'
$appDir = Join-Path $env:LOCALAPPDATA 'Programs\VoxStride'
$exe = Join-Path $appDir 'VoxStride.exe'
$result = [ordered]@{ caseId = 'INST-01'; installer = (Split-Path $Installer -Leaf); os = [Environment]::OSVersion.VersionString; steps = @() }
function Step($name, $ok, $detail) { $script:result.steps += [ordered]@{ name = $name; ok = $ok; detail = $detail }; if (-not $ok) { throw "$name failed: $detail" } }

try {
  $sw = [Diagnostics.Stopwatch]::StartNew()
  $p = Start-Process -FilePath $Installer -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/CURRENTUSER', '/LOG=install.log' -Wait -PassThru
  Step 'install-exit-code' ($p.ExitCode -eq 0) "exit $($p.ExitCode), $([int]$sw.Elapsed.TotalSeconds)s"
  Step 'exe-present' (Test-Path $exe) $exe
  $uninst = Get-ChildItem 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall' | Where-Object { (Get-ItemProperty $_.PSPath).DisplayName -eq 'VoxStride' }
  Step 'uninstall-entry-hkcu' ($null -ne $uninst) 'per-user uninstall registration'
  Step 'no-admin-required' (-not (Test-Path (Join-Path $env:ProgramFiles 'VoxStride'))) 'not installed under Program Files'

  $hostJson = Join-Path $appDir 'browser-extension\com.voxstride.bridge.json'
  Step 'browser-host-manifest' (Test-Path $hostJson) $hostJson
  $hostDef = Get-Content $hostJson -Raw | ConvertFrom-Json
  Step 'browser-host-path' ($hostDef.path -eq $exe) $hostDef.path
  Step 'browser-host-origin' ($hostDef.allowed_origins.Count -eq 1 -and $hostDef.allowed_origins[0] -like 'chrome-extension://*/') ($hostDef.allowed_origins -join ',')
  foreach ($b in @('Google\Chrome', 'Microsoft\Edge')) {
    $k = "HKCU:\Software\$b\NativeMessagingHosts\com.voxstride.bridge"
    Step "browser-host-registered-$($b.Split('\')[0])" ((Get-ItemProperty -Path $k -ErrorAction SilentlyContinue).'(default)' -eq $hostJson) $k
  }
  Step 'extension-files' ((Test-Path (Join-Path $appDir 'browser-extension\manifest.json')) -and (Test-Path (Join-Path $appDir 'browser-extension\background.js'))) 'manifest.json, background.js'
  Step 'licence-and-notices' ((Test-Path (Join-Path $appDir 'LICENSE.txt')) -and (Test-Path (Join-Path $appDir 'THIRD-PARTY-NOTICES.md'))) 'LICENSE.txt, THIRD-PARTY-NOTICES.md'

  $smoke = Join-Path $env:TEMP 'voxstride-smoke-installed.json'
  $p = Start-Process -FilePath $exe -ArgumentList '--smoke-test', '--out', $smoke -Wait -PassThru
  $smokeJson = if (Test-Path $smoke) { Get-Content $smoke -Raw } else { '{}' }
  $result.smoke = $smokeJson | ConvertFrom-Json
  Step 'smoke-test' ($p.ExitCode -eq 0) "exit $($p.ExitCode)"

  # Companion self-test: renders the character in every state and drives a scripted conversation through the real tools.
  # The 2.5D technical fixture is test-only (not shippable art), so it is never in the installer: copy it into the user's
  # development-character folder for the self-test and mode measurements. Uninstall removes that folder.
  $devChars = Join-Path $env:LOCALAPPDATA 'VoxStride\Characters2D'
  New-Item -ItemType Directory -Force -Path $devChars | Out-Null
  # Nova's production art (approved master + blink + owner mouth batch, development assets) when its build is in the repo,
  # so the self-test, the mode measurements and the desktop recording run on the real art; otherwise the technical fixture.
  $novaReview = Join-Path $PSScriptRoot '..\art\characters\nova\build\nova_review.vxart'
  $devPackage = if (Test-Path $novaReview) { $novaReview } else { Join-Path $PSScriptRoot '..\tests\fixtures\artistic\nova-fixture.vxart' }
  Copy-Item $devPackage (Join-Path $devChars 'nova.vxart') -Force
  $result.characterPackage = (Split-Path $devPackage -Leaf)
  # Owner direction 2026-12-03: Nova's approved-art package ships; it must be byte-identical to the reviewed build and never the fixture.
  $shipped = Join-Path $appDir 'Assets\Characters2D\nova.vxart'
  $shippedHash = if (Test-Path $shipped) { (Get-FileHash $shipped -Algorithm SHA256).Hash } else { '' }
  $reviewHash = (Get-FileHash $novaReview -Algorithm SHA256).Hash
  $fixtureHash = (Get-FileHash (Join-Path $PSScriptRoot '..\tests\fixtures\artistic\nova-fixture.vxart') -Algorithm SHA256).Hash
  Step 'artistic-approved-nova-installed' ($shippedHash -eq $reviewHash -and $shippedHash -ne $fixtureHash) "installed $shippedHash"
  $env:VOXSTRIDE_DEV_CHARACTERS = '1'   # the self-test may also use development packages
  $selfDir = Join-Path $env:TEMP 'voxstride-companion'
  $p = Start-Process -FilePath $exe -ArgumentList '--companion-selftest', '--out', $selfDir -Wait -PassThru
  $selfJson = Join-Path $selfDir 'companion-selftest.json'
  if ($DemoScript -and (Test-Path $DemoScript)) {
    try {
      $demoDir = [IO.Path]::GetFullPath($DemoOut)
      $env:VOXSTRIDE_FORCE_WARP = '1'
      $d = Start-Process -FilePath $exe -ArgumentList '--companion-demo', '--script', ([IO.Path]::GetFullPath($DemoScript)), '--out', $demoDir, '--mode', 'artistic' -Wait -PassThru
      $n = (Get-ChildItem (Join-Path $demoDir 'frames') -Filter *.png -ErrorAction SilentlyContinue).Count
      Copy-Item (Join-Path (Split-Path $DemoScript) '*.wav') $demoDir -ErrorAction SilentlyContinue
      Copy-Item $DemoScript $demoDir -ErrorAction SilentlyContinue
      Write-Host "COMPANION-DEMO exit=$($d.ExitCode) frames=$n $(Get-Content (Join-Path $demoDir 'demo.json') -Raw -ErrorAction SilentlyContinue)"
      # the desktop video, printed into the log (artifact storage is not reachable from every review environment)
      $mp4 = Join-Path $demoDir 'companion-desktop.mp4'
      & python -I (Join-Path $PSScriptRoot '..\tools\AvatarArt\demo_encode.py') $demoDir $mp4
      if (Test-Path $mp4) { Write-Host "BEGIN-MP4 companion-desktop.mp4"; [Convert]::ToBase64String([IO.File]::ReadAllBytes($mp4)) -split '(.{1,4000})' | Where-Object { $_ } | ForEach-Object { Write-Host "MP4:$_" }; Write-Host "END-MP4 companion-desktop.mp4" }
    } catch { Write-Host "COMPANION-DEMO failed: $_" }
    finally { Remove-Item Env:VOXSTRIDE_FORCE_WARP -ErrorAction SilentlyContinue }
  }
  # Interactive 3D on the real desktop: walk, talk while walking, sit, talk seated, stand, dance, walk home, gesture, sleep, wake
  # the eight official VoxStride Signature characters (Scarlett Velvet added 2026-12-04; third-party characters removed)
  foreach ($ch in 'nova-celestia', 'zara-kitty', 'ayaan-vector', 'kai-scout', 'sage-oracle', 'rehan-regent', 'vela-prism', 'scarlett-velvet') {
  try {
    $iDir = Join-Path $env:TEMP "voxstride-interactive-$ch"
    $env:VOXSTRIDE_FORCE_WARP = '1'
    $i = Start-Process -FilePath $exe -ArgumentList '--interactive-demo', '--character', $ch, '--out', $iDir, '--fps', '12' -Wait -PassThru
    $iJson = Join-Path $iDir 'demo.json'
    Write-Host "INTERACTIVE-DEMO [$ch] exit=$($i.ExitCode) frames=$((Get-ChildItem (Join-Path $iDir 'frames') -Filter *.png -ErrorAction SilentlyContinue).Count)"
    if (Test-Path $iJson) { Write-Host "----- interactive demo $ch -----"; Get-Content $iJson -Raw | Write-Host }
    $iMp4 = Join-Path $iDir 'interactive-desktop.mp4'; $iSheet = Join-Path $iDir 'interactive-desktop.png'
    & python -I (Join-Path $PSScriptRoot '..\tools\Avatar3D\anim\encode_desktop.py') $iDir $iMp4 $iSheet
    # the video and contact sheet are evidence only: a missing Python package must not fail the installer verification
    if ($LASTEXITCODE -ne 0) { Write-Host "INTERACTIVE-DEMO [$ch] video not encoded (exit $LASTEXITCODE); frames and demo.json are kept"; $global:LASTEXITCODE = 0 }
    foreach ($f in @($iSheet)) { if (Test-Path $f) { Write-Host "BEGIN-PNG interactive-desktop-$ch.png"; [Convert]::ToBase64String([IO.File]::ReadAllBytes($f)) -split '(.{1,4000})' | Where-Object { $_ } | ForEach-Object { Write-Host "PNG:$_" }; Write-Host "END-PNG interactive-desktop-$ch.png" } }
    if (Test-Path $iMp4) { Write-Host "BEGIN-MP4 interactive-desktop-$ch.mp4"; [Convert]::ToBase64String([IO.File]::ReadAllBytes($iMp4)) -split '(.{1,4000})' | Where-Object { $_ } | ForEach-Object { Write-Host "MP4:$_" }; Write-Host "END-MP4 interactive-desktop-$ch.mp4" }
    if ($DemoOut) { $keep = Join-Path ([IO.Path]::GetFullPath($DemoOut)) "interactive-$ch"; New-Item -ItemType Directory -Force $keep | Out-Null; Copy-Item $iJson, $iMp4, $iSheet $keep -ErrorAction SilentlyContinue }
    if ($i.ExitCode -ne 0) { $log = Join-Path $env:LOCALAPPDATA 'VoxStride\logs\voxstride.log'; if (Test-Path $log) { Select-String -Path $log -Pattern 'interactive|cinematic' | Select-Object -Last 20 | ForEach-Object { Write-Host $_.Line } } }
    Step "interactive-3d-desktop-demo-$ch" ($i.ExitCode -eq 0) "exit $($i.ExitCode)"
  } catch { Write-Host "INTERACTIVE-DEMO [$ch] failed: $_"; throw }
  finally { Remove-Item Env:VOXSTRIDE_FORCE_WARP -ErrorAction SilentlyContinue }
  }
  $result.companion = if (Test-Path $selfJson) { Get-Content $selfJson -Raw | ConvertFrom-Json } else { @{ status = 'missing' } }
  Write-Host '----- companion self-test -----'
  if (Test-Path $selfJson) { Get-Content $selfJson -Raw | Write-Host }
  foreach ($png in 'companion-states.png', 'companion-gestures.png', 'companion-characters.png', 'companion-themes.png', 'control-center.png', 'control-center-themes.png', 'cinematic-states.png', 'cinematic-turnaround.png', 'cinematic-desktop.png', 'cinematic-companion.png', 'premium-characters.png', 'artistic-states.png', 'artistic-companion.png') {
    $f = Join-Path $selfDir $png
    if (Test-Path $f) { Write-Host "BEGIN-PNG $png"; [Convert]::ToBase64String([IO.File]::ReadAllBytes($f)) -split '(.{1,4000})' | Where-Object { $_ } | ForEach-Object { Write-Host "PNG:$_" }; Write-Host "END-PNG $png" }
  }
  if ($p.ExitCode -ne 0) {
    $log = Join-Path $env:LOCALAPPDATA 'VoxStride\logs\voxstride.log'
    if (Test-Path $log) { Write-Host '----- voxstride.log (last 60 lines) -----'; Get-Content $log -Tail 60 | ForEach-Object { Write-Host $_ } }
  }
  Step 'companion-selftest' ($p.ExitCode -eq 0) "exit $($p.ExitCode)"

  # G-02 attribution (logging only, never part of a gate): the app writes logs\memory-report.txt at the given second
  # after it started, which is AFTER each measurement below; the report is printed with a MEMORY-REPORT prefix.
  function Show-MemoryReport([int]$appPid, [string]$label, [int]$waitSeconds) {
    $rep = Join-Path $env:LOCALAPPDATA 'VoxStride\logs\memory-report.txt'
    $deadline = (Get-Date).AddSeconds($waitSeconds)
    while ((Get-Date) -lt $deadline) {
      if ((Test-Path $rep) -and ((Get-Content $rep -TotalCount 1) -match "pid=$appPid ")) { Get-Content $rep | ForEach-Object { Write-Host "MEMORY-REPORT [$label] $_" }; Remove-Item $rep -ErrorAction SilentlyContinue
        $log = Join-Path $env:LOCALAPPDATA 'VoxStride\logs\voxstride.log'
        if (Test-Path $log) { Select-String -Path $log -Pattern 'startup complete in' | Select-Object -Last 1 | ForEach-Object { Write-Host "MEMORY-REPORT [$label] $($_.Line)" } }
        return }
      Start-Sleep -Seconds 1
    }
    Write-Host "MEMORY-REPORT [$label] not written within $waitSeconds s"
  }
  $env:VOXSTRIDE_MEMORY_REPORT = '88'

  # Section 11 idle resources: run the installed app in the background for 60 s and measure CPU and memory.
  # The starting state is logged (U0 finding: this gate inherits settings from the self-test and demo steps).
  $idleSettings = Join-Path $env:LOCALAPPDATA 'VoxStride\settings.json'
  $idleState = if (Test-Path $idleSettings) { try { $j = Get-Content $idleSettings -Raw | ConvertFrom-Json; "FirstRunCompleted=$($j.FirstRunCompleted) CharacterMode=$($j.CharacterMode) CompanionVisible=$($j.CompanionVisible) LiveMode=$($j.LiveMode) WakeWordEnabled=$($j.WakeWordEnabled)" } catch { 'unreadable' } } else { 'no settings.json (first run)' }
  Write-Host "IDLE-START-STATE $idleState"
  $app = Start-Process -FilePath $exe -ArgumentList '--background' -PassThru
  Start-Sleep -Seconds 20   # let startup (catalog build, first window) settle
  $p0 = Get-Process -Id $app.Id -ErrorAction SilentlyContinue
  $cpu0 = $p0.TotalProcessorTime.TotalSeconds
  Start-Sleep -Seconds 60
  $p1 = Get-Process -Id $app.Id -ErrorAction SilentlyContinue
  if ($null -eq $p0 -or $null -eq $p1) {
    $log = Join-Path $env:LOCALAPPDATA 'VoxStride\logs\voxstride.log'
    if (Test-Path $log) { Write-Host '----- voxstride.log (last 80 lines) -----'; Get-Content $log -Tail 80 | ForEach-Object { Write-Host $_ } }
  }
  Step 'app-running-at-20s' ($null -ne $p0) "pid $($app.Id) exit=$($app.ExitCode)"
  Step 'app-still-running-after-80s' ($null -ne $p1) "pid $($app.Id) exit=$($app.ExitCode)"
  $cpuPct = [math]::Round((($p1.TotalProcessorTime.TotalSeconds - $cpu0) / 60.0) / [Environment]::ProcessorCount * 100, 2)
  $wsMb = [math]::Round($p1.WorkingSet64 / 1MB, 1)
  $privMb = [math]::Round($p1.PrivateMemorySize64 / 1MB, 1)
  $result.idle = @{ cpuPercentAvg = $cpuPct; workingSetMb = $wsMb; privateMb = $privMb; startState = $idleState; cores = [Environment]::ProcessorCount; seconds = 60; note = 'CI runner: no microphone, so wake-word listening is inactive' }
  Write-Host "IDLE-FIRST-RUN cpu=$cpuPct% ws=$wsMb MB private=$privMb MB"
  if ($null -ne $p1) { Show-MemoryReport $app.Id 'first-run' 30 }   # printed before the gates so a failing gate still shows it
  Step 'idle-cpu-below-2pct' ($cpuPct -lt 2) "$cpuPct %"
  Step 'idle-working-set-below-180mb' ($wsMb -lt 180) "$wsMb MB"
  Stop-Process -Id $app.Id -Force -ErrorAction SilentlyContinue
  Start-Sleep -Seconds 2

  # G-02: the gate above runs before setup is finished, so '--background' is ignored and the Control Center and the
  # setup wizard are both open. This second gate measures idle AFTER setup with default settings (so the companion is
  # visible, as for a real user; wake word off because CI has no microphone) at the SAME 180 MB and 2 % limits. Both
  # gates must pass; the task engine's idle budget is accounted against this state.
  $setSettings = Join-Path $env:LOCALAPPDATA 'VoxStride\settings.json'
  New-Item -ItemType Directory -Force -Path (Split-Path $setSettings) | Out-Null
  @{ FirstRunCompleted = $true; WakeWordEnabled = $false } | ConvertTo-Json | Set-Content -Path $setSettings -Encoding utf8
  $setState = 'FirstRunCompleted=True, WakeWordEnabled=False, everything else default (companion visible)'
  Write-Host "IDLE-AFTER-SETUP-START-STATE $setState"
  $bg = Start-Process -FilePath $exe -ArgumentList '--background' -PassThru
  try {
    Start-Sleep -Seconds 20
    $b0 = Get-Process -Id $bg.Id -ErrorAction SilentlyContinue
    $bc0 = if ($b0) { $b0.TotalProcessorTime.TotalSeconds } else { 0 }
    Start-Sleep -Seconds 60
    $b1 = Get-Process -Id $bg.Id -ErrorAction SilentlyContinue
    if ($null -ne $b0 -and $null -ne $b1) {
      $bCpu = [math]::Round((($b1.TotalProcessorTime.TotalSeconds - $bc0) / 60.0) / [Environment]::ProcessorCount * 100, 2)
      $bWs = [math]::Round($b1.WorkingSet64 / 1MB, 1); $bPriv = [math]::Round($b1.PrivateMemorySize64 / 1MB, 1)
      $result.idleAfterSetup = @{ cpuPercentAvg = $bCpu; workingSetMb = $bWs; privateMb = $bPriv; startState = $setState; cores = [Environment]::ProcessorCount; seconds = 60 }
      Write-Host "IDLE-AFTER-SETUP cpu=$bCpu% ws=$bWs MB private=$bPriv MB"
    }
    if ($null -ne $b1) { Show-MemoryReport $bg.Id 'after-setup' 30 }
    Step 'idle-after-setup-app-running' ($null -ne $b0 -and $null -ne $b1) "pid $($bg.Id)"
    Step 'idle-after-setup-cpu-below-2pct' ($bCpu -lt 2) "$bCpu %"
    Step 'idle-after-setup-working-set-below-180mb' ($bWs -lt 180) "$bWs MB"
  }
  finally {
    Stop-Process -Id $bg.Id -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 2
  }

  # Per character mode: the companion visible and idling (breathing, blinking) for 30 s after a 20 s settle.
  # Measured separately so Classic numbers are never presented as Cinematic ones. CI has no GPU: Cinematic runs on WARP (software).
  $settingsFile = Join-Path $env:LOCALAPPDATA 'VoxStride\settings.json'
  $modes = @{}
  $env:VOXSTRIDE_MEMORY_REPORT = '56'
  foreach ($mode in @('classic', 'premium', 'cinematic', 'artistic')) {
    New-Item -ItemType Directory -Force -Path (Split-Path $settingsFile) | Out-Null
    @{ FirstRunCompleted = $true; CompanionVisible = $true; CharacterMode = $mode; CinematicQuality = 'auto'; WakeWordEnabled = $false } | ConvertTo-Json | Set-Content -Path $settingsFile -Encoding utf8
    $m = Start-Process -FilePath $exe -ArgumentList '--background' -PassThru
    Start-Sleep -Seconds 20
    $q0 = Get-Process -Id $m.Id -ErrorAction SilentlyContinue; $c0 = $q0.TotalProcessorTime.TotalSeconds
    Start-Sleep -Seconds 30
    $q1 = Get-Process -Id $m.Id -ErrorAction SilentlyContinue
    if ($null -ne $q0 -and $null -ne $q1) {
      $cpu = [math]::Round((($q1.TotalProcessorTime.TotalSeconds - $c0) / 30.0) / [Environment]::ProcessorCount * 100, 2)
      $modes[$mode] = @{ cpuPercentAvg = $cpu; workingSetMb = [math]::Round($q1.WorkingSet64 / 1MB, 1); privateMb = [math]::Round($q1.PrivateMemorySize64 / 1MB, 1); seconds = 30 }
      Write-Host "MODE-RESOURCES $mode cpu=$cpu% ws=$([math]::Round($q1.WorkingSet64 / 1MB, 1))MB private=$([math]::Round($q1.PrivateMemorySize64 / 1MB, 1))MB"
      if ($mode -eq 'classic') { Show-MemoryReport $m.Id "mode-$mode" 20 }
    }
    Step "mode-$mode-runs" ($null -ne $q1) "pid $($m.Id)"
    Stop-Process -Id $m.Id -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 2
  }
  Remove-Item Env:\VOXSTRIDE_MEMORY_REPORT -ErrorAction SilentlyContinue
  $result.modes = @{ samples = $modes; note = 'companion visible and idle; CI runner without GPU (Cinematic = WARP software rendering) and without microphone' }
  Remove-Item $settingsFile -ErrorAction SilentlyContinue

  # U12 IU-01: "Start with Windows" in VoxStride's own settings writes this Run value (AppHost.ApplyStartup), not the
  # installer's startup task; uninstall must still remove it, or Windows keeps trying to start a deleted program.
  $runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
  # Written with the 8.3 short spelling of the path when Windows has one (review: short/long variants must both match).
  $runExe = try { (New-Object -ComObject Scripting.FileSystemObject).GetFile($exe).ShortPath } catch { $exe }
  Write-Host "IU-01 Run value uses $(if ($runExe -ne $exe) { 'the 8.3 short path' } else { 'the long path (no 8.3 name on this volume)' })"
  Set-ItemProperty -Path $runKey -Name 'VoxStride' -Value "`"$runExe`" --background"
  # A Run value for another program under a different name must survive.
  Set-ItemProperty -Path $runKey -Name 'VoxStrideTestOther' -Value '"C:\Windows\notepad.exe"'
  $uninstaller = Join-Path $appDir 'unins000.exe'
  $p = Start-Process -FilePath $uninstaller -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -Wait -PassThru
  Start-Sleep -Seconds 3
  Step 'uninstall-exit-code' ($p.ExitCode -eq 0) "exit $($p.ExitCode)"
  Step 'app-removed' (-not (Test-Path $exe)) $exe
  Step 'browser-host-unregistered' (-not (Test-Path 'HKCU:\Software\Google\Chrome\NativeMessagingHosts\com.voxstride.bridge')) 'native host key removed'
  Step 'startup-entry-removed' ($null -eq (Get-ItemProperty -Path $runKey -Name 'VoxStride' -ErrorAction SilentlyContinue)) 'Run value set by the app setting removed on uninstall'
  $other = (Get-ItemProperty -Path $runKey -Name 'VoxStrideTestOther' -ErrorAction SilentlyContinue).VoxStrideTestOther
  Remove-ItemProperty -Path $runKey -Name 'VoxStrideTestOther' -ErrorAction SilentlyContinue
  Step 'other-startup-entries-kept' ($null -ne $other) 'uninstall touched only the VoxStride Run value'
  Step 'data-removed' (-not (Test-Path (Join-Path $env:LOCALAPPDATA 'VoxStride'))) 'user data folder removed on silent uninstall'
  $result.status = 'passed'
}
catch {
  $result.status = 'failed'
  $result.error = $_.ToString()
  if (Test-Path install.log) { $result.installLogTail = (Get-Content install.log -Tail 40) -join "`n" }
}
finally {
  $result | ConvertTo-Json -Depth 8 | Set-Content -Path $Evidence -Encoding utf8
  Get-Content $Evidence
}
if ($result.status -ne 'passed') { exit 1 }
exit 0                                                                   # the verdict is the evidence status, not the last tool's exit code

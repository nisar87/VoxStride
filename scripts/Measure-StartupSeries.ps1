<#
.SYNOPSIS
  Matched repeated clean-start series on one machine (master plan section 8 startup gate: "no more than 10 % p95
  regression on matched clean runs"). Uses the same method as the baseline 319.9 ms (docs/intelligence/PERFORMANCE_BASELINE.md,
  run 46424666391): the installed app's headless smoke test (`VoxStride.exe --smoke-test`), whose startupMs is process start
  of the smoke path -> composition root built and the app catalogue loaded, and whose latency.p95Ms is the direct
  deterministic command (commit -> verified, 30 commands). Every sample is a new process (cold start of the app process;
  the OS file cache is whatever the previous run left, as in the baseline).
  Builds are installed one at a time, interleaved by round (A B A B ...), so slow phases of a shared runner hit both.
  Prints STARTUP-SERIES and DIRECT-COMMAND-SERIES lines and writes a JSON file. Reports only; it changes no gate.
.EXAMPLE
  scripts/Measure-StartupSeries.ps1 -Builds @{ baseline = 'base\VoxStride-Setup.exe'; current = 'cur\VoxStride-Setup.exe' } -Runs 12 -Rounds 2 -Out startup-series.json
#>
param(
  [Parameter(Mandatory)] [hashtable] $Builds,
  [string[]] $Order = @(),
  [int] $Runs = 12,
  [int] $Rounds = 2,
  [string] $Out = 'startup-series.json'
)
$ErrorActionPreference = 'Stop'
$appDir = Join-Path $env:LOCALAPPDATA 'Programs\VoxStride'
$exe = Join-Path $appDir 'VoxStride.exe'
if ($Order.Count -eq 0) { $Order = @($Builds.Keys | Sort-Object) }

# nearest rank, the same rule as SmokeTest.P
function Pct([double[]] $xs, [double] $q) {
  $s = @($xs | Sort-Object)
  if ($s.Count -eq 0) { return [double]::NaN }
  $i = [math]::Min($s.Count - 1, [int][math]::Ceiling($q * $s.Count) - 1)
  return $s[$i]
}

function Uninstall-App {
  $u = Join-Path $appDir 'unins000.exe'
  if (Test-Path $u) {
    $p = Start-Process -FilePath $u -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -Wait -PassThru
    if ($p.ExitCode -ne 0) { throw "uninstall exit $($p.ExitCode)" }
    Start-Sleep -Seconds 3
  }
  if (Test-Path $exe) { throw "app still installed after uninstall" }
}

$samples = [ordered]@{}
foreach ($k in $Order) { $samples[$k] = [ordered]@{ startupMs = New-Object System.Collections.Generic.List[double]; directP95Ms = New-Object System.Collections.Generic.List[double]; directP50Ms = New-Object System.Collections.Generic.List[double]; failed = 0; phases = [ordered]@{}; split = [ordered]@{ loggerMs = New-Object System.Collections.Generic.List[double]; hostMs = New-Object System.Collections.Generic.List[double]; catalogMs = New-Object System.Collections.Generic.List[double] }; assemblies = $null } }

Uninstall-App
for ($round = 1; $round -le $Rounds; $round++) {
  foreach ($k in $Order) {
    $installer = (Resolve-Path $Builds[$k]).Path
    $p = Start-Process -FilePath $installer -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/CURRENTUSER' -Wait -PassThru
    if ($p.ExitCode -ne 0 -or -not (Test-Path $exe)) { throw "install of $k failed (exit $($p.ExitCode))" }
    Start-Sleep -Seconds 2
    for ($i = 1; $i -le $Runs; $i++) {
      $outFile = Join-Path $env:TEMP "voxstride-series-$k-$round-$i.json"
      Remove-Item $outFile -ErrorAction SilentlyContinue
      $sp = Start-Process -FilePath $exe -ArgumentList '--smoke-test', '--out', $outFile -Wait -PassThru
      $j = if (Test-Path $outFile) { Get-Content $outFile -Raw | ConvertFrom-Json } else { $null }
      if ($sp.ExitCode -ne 0 -or $null -eq $j -or $null -eq $j.startupMs) { $samples[$k].failed++; Write-Host "STARTUP-SAMPLE $k round=$round run=$i failed exit=$($sp.ExitCode)"; continue }
      $samples[$k].startupMs.Add([math]::Round([double]$j.startupMs, 1))
      $samples[$k].directP95Ms.Add([double]$j.latency.p95Ms)
      $samples[$k].directP50Ms.Add([double]$j.latency.p50Ms)
      if ($j.startupSplit) { foreach ($n in 'loggerMs', 'hostMs', 'catalogMs') { $samples[$k].split[$n].Add([double]$j.startupSplit.$n) } }
      if ($j.assembliesAtReady -and $null -eq $samples[$k].assemblies) { $samples[$k].assemblies = @($j.assembliesAtReady) }
      if ($j.startupPhases) { foreach ($ph in $j.startupPhases.PSObject.Properties) { if (-not $samples[$k].phases.Contains($ph.Name)) { $samples[$k].phases[$ph.Name] = New-Object System.Collections.Generic.List[double] }; $samples[$k].phases[$ph.Name].Add([double]$ph.Value) } }
      Write-Host "STARTUP-SAMPLE $k round=$round run=$i startupMs=$([math]::Round([double]$j.startupMs, 1)) directP50Ms=$($j.latency.p50Ms) directP95Ms=$($j.latency.p95Ms)"
      Remove-Item $outFile -ErrorAction SilentlyContinue
    }
    Uninstall-App
  }
}

$summary = [ordered]@{
  method = 'installed VoxStride.exe --smoke-test, one new process per sample; startupMs = smoke start -> AppHost built + app catalogue loaded; direct = per-run p95 of 30 direct commands (commit -> verified); same method as the baseline 319.9 ms / 12.8 ms (run 46424666391, d133566)'
  runner = "$([Environment]::OSVersion.VersionString); $([Environment]::ProcessorCount) cores; $env:RUNNER_NAME"
  order = $Order; runsPerRound = $Runs; rounds = $Rounds; series = [ordered]@{}
}
foreach ($k in $Order) {
  $s = $samples[$k]
  $st = [double[]]$s.startupMs; $dp = [double[]]$s.directP95Ms; $d5 = [double[]]$s.directP50Ms
  $summary.series[$k] = [ordered]@{
    n = $st.Count; failed = $s.failed
    startupP50Ms = Pct $st 0.50; startupP95Ms = Pct $st 0.95; startupMinMs = ($st | Measure-Object -Minimum).Minimum; startupMaxMs = ($st | Measure-Object -Maximum).Maximum
    directP95MedianMs = Pct $dp 0.50; directP95P95Ms = Pct $dp 0.95; directP50MedianMs = Pct $d5 0.50
    startupMs = $st; directP95Ms = $dp
  }
  Write-Host ("STARTUP-SERIES {0} n={1} failed={2} p50={3} ms p95={4} ms min={5} max={6} (installed smoke startup, cold process each)" -f $k, $st.Count, $s.failed, (Pct $st 0.50), (Pct $st 0.95), $summary.series[$k].startupMinMs, $summary.series[$k].startupMaxMs)
  if ($s.split.hostMs.Count -gt 0) {
    $summary.series[$k].splitMedianMs = [ordered]@{ loggerMs = Pct ([double[]]$s.split.loggerMs) 0.50; hostMs = Pct ([double[]]$s.split.hostMs) 0.50; catalogMs = Pct ([double[]]$s.split.catalogMs) 0.50 }
    Write-Host ("STARTUP-SPLIT {0} median ms: logger={1} host={2} catalog={3}" -f $k, $summary.series[$k].splitMedianMs.loggerMs, $summary.series[$k].splitMedianMs.hostMs, $summary.series[$k].splitMedianMs.catalogMs)
  }
  if ($s.assemblies) { $summary.series[$k].assembliesAtReady = $s.assemblies }
  if ($s.phases.Count -gt 0) {
    $summary.series[$k].phaseMedianMs = [ordered]@{}
    foreach ($ph in $s.phases.Keys) { $summary.series[$k].phaseMedianMs[$ph] = Pct ([double[]]$s.phases[$ph]) 0.50 }
    Write-Host ("STARTUP-PHASES {0} median ms: {1}" -f $k, (($summary.series[$k].phaseMedianMs.GetEnumerator() | ForEach-Object { "$($_.Key)=$($_.Value)" }) -join ' '))
  }
  Write-Host ("DIRECT-COMMAND-SERIES {0} n={1} per-run p95: median={2} ms p95={3} ms; per-run p50 median={4} ms (30 commands per run)" -f $k, $dp.Count, (Pct $dp 0.50), (Pct $dp 0.95), (Pct $d5 0.50))
}
if ($Order.Count -ge 2) {
  $a = $summary.series[$Order[0]]; $b = $summary.series[$Order[-1]]
  if ($a.n -gt 0 -and $b.n -gt 0) {
    $summary.startupP95Change = [math]::Round(($b.startupP95Ms / $a.startupP95Ms - 1) * 100, 1)
    $summary.directP95Change = [math]::Round(($b.directP95P95Ms / $a.directP95P95Ms - 1) * 100, 1)
    Write-Host ("STARTUP-MATCHED {0} vs {1}: startup p95 {2:+0.0;-0.0} %, p50 {3:+0.0;-0.0} %; direct per-run p95 (p95 of runs) {4:+0.0;-0.0} % (section 8 target: <= +10 % p95)" -f $Order[-1], $Order[0], $summary.startupP95Change, (($b.startupP50Ms / $a.startupP50Ms - 1) * 100), $summary.directP95Change)
  }
}
if ($Order.Count -ge 2 -and $samples[$Order[0]].assemblies -and $samples[$Order[-1]].assemblies) {
  $added = @($samples[$Order[-1]].assemblies | Where-Object { $samples[$Order[0]].assemblies -notcontains $_ })
  $gone = @($samples[$Order[0]].assemblies | Where-Object { $samples[$Order[-1]].assemblies -notcontains $_ })
  Write-Host ("STARTUP-ASSEMBLIES {0} {1} vs {2} {3}; loaded only by {0}: {4}; only by {2}: {5}" -f $Order[-1], $samples[$Order[-1]].assemblies.Count, $Order[0], $samples[$Order[0]].assemblies.Count, ($added -join ','), ($gone -join ','))
}
$summary | ConvertTo-Json -Depth 6 | Set-Content -Path $Out -Encoding utf8
foreach ($k in $Order) { if ($samples[$k].startupMs.Count -lt [math]::Ceiling($Runs * $Rounds * 0.8)) { throw "too few successful samples for $k" } }

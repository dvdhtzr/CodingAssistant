<#
.SYNOPSIS
Repeats the Docker safety checks with the Docker and Node.js versions installed now.

.DESCRIPTION
Runs the checks in tools/m4 one after another, on hand-written samples only. It never runs generated
code, downloads nothing and does not open the execution gate. Docker Desktop must be running.
See docs/qualification/DOCKER_SAFETY_CHECKS.md.

It ends with "DOCKER SAFETY: PASSED" and exit code 0 only when every check passed and no container is left.
Only then CodingAssistant may start the container again: the result is remembered in
%LOCALAPPDATA%\CodingAssistant\docker-safety.json, and an earlier result is removed when this script starts.
Works in Windows PowerShell 5.1 and in PowerShell 7.
#>
[CmdletBinding()]
param(
    # Where the log and the summary go. Default: a new folder in the temporary folder.
    [string]$ReportDirectory
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$failures = New-Object System.Collections.Generic.List[string]
$summary = New-Object System.Collections.Generic.List[string]
$script:memory = 0

function Add-Summary([string]$Line) { $summary.Add($Line); Write-Host $Line }

# Docker's Linux system keeps most of the memory it takes, so reading it after each check shows the highest use closely.
function Update-Memory {
    $size = Get-Process -Name vmmem, vmmemWSL -ErrorAction SilentlyContinue | Measure-Object WorkingSet64 -Sum
    if ($size.Sum -gt $script:memory) { $script:memory = $size.Sum }
}

# A failed check is recorded and the script continues, so one run shows as much as possible.
function Invoke-Check([string]$Name, [scriptblock]$Command) {
    Write-Host ''
    Write-Host "=== $Name"
    $started = Get-Date
    $problem = $null
    $global:LASTEXITCODE = 0
    try {
        # Out-Host sends native output through PowerShell, so the log file contains it.
        & $Command | Out-Host
        if ($LASTEXITCODE -ne 0) { $problem = "exit code $LASTEXITCODE" }
    }
    catch { $problem = $_.Exception.Message }
    Update-Memory
    $seconds = '{0:n0} s' -f ((Get-Date) - $started).TotalSeconds
    if ($problem) {
        $failures.Add($Name)
        Add-Summary "FAILED  $Name ($seconds): $problem"
        return
    }
    Add-Summary "passed  $Name ($seconds)"
}

# --- Before anything runs. These stop the script at once. ---

if ($env:OS -ne 'Windows_NT') { throw 'These checks are for Docker Desktop on Windows.' }
foreach ($tool in 'git', 'node', 'docker') {
    if (-not (Get-Command $tool -CommandType Application -ErrorAction SilentlyContinue)) { throw "'$tool' is not installed or not on PATH." }
}
if ($env:DOCKER_HOST -or $env:DOCKER_CONTEXT) { throw 'DOCKER_HOST or DOCKER_CONTEXT is set. These checks use the local Docker Desktop only.' }
if (-not $ReportDirectory) {
    $ReportDirectory = Join-Path ([System.IO.Path]::GetTempPath()) ('CodingAssistant-docker-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
}
$ReportDirectory = $PSCmdlet.GetUnresolvedProviderPathFromPSPath($ReportDirectory)
if (Test-Path -LiteralPath $ReportDirectory) { throw "The report folder already exists: $ReportDirectory" }

Push-Location $root
$saved = @{}
$passed = $false
$transcript = $false
try {
    $commit = git rev-parse HEAD
    if ($LASTEXITCODE -ne 0) { throw 'This folder is not a Git checkout.' }
    if (git status --porcelain) { throw 'This checkout has local changes. The result must belong to one exact commit.' }
    $engine = docker info --format '{{.ServerVersion}}'
    if ($LASTEXITCODE -ne 0) { throw 'Docker is not running. Start Docker Desktop, wait until it is ready and start this script again.' }

    New-Item -ItemType Directory -Path $ReportDirectory | Out-Null
    # The checks refuse to run with these set, because they could change what Node.js loads.
    foreach ($variable in @(Get-ChildItem Env: | Where-Object { $_.Name -like 'CA_*' -or $_.Name -like 'NODE_*' })) {
        $saved[$variable.Name] = $variable.Value
        Remove-Item -LiteralPath "Env:$($variable.Name)"
    }
    $node = @(Get-Command node -CommandType Application)[0].Source
    $docker = @(Get-Command docker -CommandType Application)[0].Source
    $env:CA_PILOT_NODE_SHA256 = (Get-FileHash -LiteralPath $node -Algorithm SHA256).Hash.ToLowerInvariant()
    $env:CA_PILOT_DOCKER_EXE = $docker
    $env:CA_PILOT_DOCKER_SHA256 = (Get-FileHash -LiteralPath $docker -Algorithm SHA256).Hash.ToLowerInvariant()

    Start-Transcript -LiteralPath (Join-Path $ReportDirectory 'log.txt') | Out-Null
    $transcript = $true
    Add-Summary "CodingAssistant Docker safety checks of $commit"
    Add-Summary "Docker engine $engine, Node.js $(node --version)"
    Add-Summary "node $($env:CA_PILOT_NODE_SHA256)"
    Add-Summary "docker $($env:CA_PILOT_DOCKER_SHA256)"

    # An earlier result must not outlive a check that fails or stops now.
    node tools/m4/simple_web_receipt.mjs --clear
    if ($LASTEXITCODE -ne 0) { throw 'The result of the last check could not be removed.' }

    # One at a time: the checks share one record of the running container, and each may use 2 GB of memory.
    Invoke-Check 'Isolation of a simple container' { node tools/m4/windows_docker_qualification.mjs --run }
    Invoke-Check 'Browser protection inside the container' { node tools/m4/windows_chromium_sandbox_qualification.mjs --run }
    Invoke-Check 'Ten escape attempts, and good, broken and cheating samples' { node tools/m4/windows_aet8_trusted_qualification.mjs --run }
    Invoke-Check 'Container settings are exactly as approved' { node tools/m4/windows_pilot_configuration_qualification.mjs --run }
    Invoke-Check 'A complete run of the good sample' { node tools/m4/windows_pilot_lifecycle_qualification.mjs --run }
    Invoke-Check 'Broken and cheating samples are rejected' { node tools/m4/windows_pilot_lifecycle_qualification.mjs --run-negative-controls }
    Invoke-Check 'The page cannot leave its browser' { node tools/m4/windows_pilot_lifecycle_qualification.mjs --run-browser-boundary }
    Invoke-Check 'Faulty files are rejected before the tests' { node tools/m4/windows_pilot_lifecycle_qualification.mjs --run-build-controls }
    Invoke-Check 'Cancel and crash leave nothing behind' { node tools/m4/windows_pilot_interruption_qualification.mjs --run }
    Invoke-Check 'A run tied to these exact programs' { node tools/m4/windows_pinned_dispatch_qualification.mjs --run-fixed-control }
    Invoke-Check 'Cancel and crash, tied to these exact programs' { node tools/m4/windows_pilot_interruption_qualification.mjs --run-pinned }
    Invoke-Check 'The route for project files, with samples' { node tools/m4/static_web_candidate_dispatch.mjs --run-fixed-controls }
    Invoke-Check 'Any simple web project, with good, broken and cheating samples' { node tools/m4/windows_simple_web_qualification.mjs --run }
    Invoke-Check 'No container is left behind' {
        $left = @(docker ps -a --filter 'name=^/ca-' --format '{{.Names}}')
        if ($LASTEXITCODE -ne 0) { throw 'Docker could not list its containers.' }
        if ($left.Count -gt 0) { throw "Still there: $($left -join ', ')" }
    }

    if ($failures.Count -eq 0) {
        Invoke-Check 'Remember this result for CodingAssistant' { node tools/m4/simple_web_receipt.mjs --write $commit }
    }

    if ($script:memory -gt 0) { Add-Summary ('Highest memory use seen for Docker''s Linux system: {0:n1} GB' -f ($script:memory / 1GB)) }
    $passed = $failures.Count -eq 0
    if ($passed) { Add-Summary 'DOCKER SAFETY: PASSED' }
    else {
        Add-Summary "DOCKER SAFETY: FAILED at $($failures -join ', ')"
        Write-Host 'If a check stopped halfway, "node tools/m4/windows_pilot_lifecycle_qualification.mjs --recover" removes its container.'
    }
    Write-Host "Report: $ReportDirectory"
}
finally {
    if ($transcript) { Stop-Transcript | Out-Null }
    if (Test-Path -LiteralPath $ReportDirectory) { $summary | Set-Content -LiteralPath (Join-Path $ReportDirectory 'summary.txt') -Encoding UTF8 }
    Remove-Item Env:CA_PILOT_NODE_SHA256, Env:CA_PILOT_DOCKER_EXE, Env:CA_PILOT_DOCKER_SHA256 -ErrorAction SilentlyContinue
    foreach ($name in $saved.Keys) { Set-Item -LiteralPath "Env:$name" -Value $saved[$name] }
    Pop-Location
}
if (-not $passed) { exit 1 }
exit 0

<#
.SYNOPSIS
Runs CodingAssistant on separate data, so a rehearsal cannot reach the real data.

.DESCRIPTION
Everything stays in %LOCALAPPDATA%\CodingAssistant-Rehearsal. The real data folder is only ever read, and only
by CopyLive. Nothing is deleted: Restore moves the current data aside. See docs/WINDOWS_ACCEPTANCE.md.

  Start     Starts the application on the rehearsal data, at http://127.0.0.1:5199.
  CopyLive  Copies the real data into the rehearsal folder, which must not have data yet.
  Save      Saves a copy of the rehearsal data.
  Restore   Puts the saved copy back.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateSet('Start', 'CopyLive', 'Save', 'Restore')]
    [string]$Action
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
if ($env:OS -ne 'Windows_NT') { throw 'This script is for Windows.' }

$base = Join-Path $env:LOCALAPPDATA 'CodingAssistant-Rehearsal'
$data = Join-Path $base 'data'
$saved = Join-Path $base 'saved'
$live = $env:CodingAssistant__DataDirectory
if (-not $live) { $live = Join-Path (Join-Path $env:LOCALAPPDATA 'CodingAssistant') 'v2' }
$live = [System.IO.Path]::GetFullPath($live)
if (($live + '\').StartsWith($base + '\', [StringComparison]::OrdinalIgnoreCase)) {
    throw 'CodingAssistant__DataDirectory points into the rehearsal folder. Clear it and try again.'
}

# Windows' own tools, by full path. One earlier on PATH must not stand in for them: a whoami that answers
# differently would stop the copy, and an icacls that exits 0 without setting the access would leave the
# copy readable by other users of this computer.
function Resolve-SystemTool([string]$Name) {
    # Off Windows there is no System32, and only the tests run this script there, against their own stubs.
    if (-not $env:SystemRoot) { return $Name }
    $path = Join-Path $env:SystemRoot "System32\$Name.exe"
    if (-not (Test-Path -LiteralPath $path)) { throw "Could not find $Name in $env:SystemRoot\System32." }
    return $path
}

# A database in use cannot be copied file by file.
function Assert-Stopped {
    if (Get-Process -Name CodingAssistant.Host -ErrorAction SilentlyContinue) {
        throw 'CodingAssistant is running. Close every copy of it and try again.'
    }
}

function Copy-Data([string]$From, [string]$To) {
    if (-not (Test-Path -LiteralPath (Join-Path $From 'codingassistant-v2.db'))) { throw "There is no CodingAssistant database in $From" }
    if (Test-Path -LiteralPath $To) { throw "Already there, and it will not be overwritten: $To" }
    New-Item -ItemType Directory -Path $To | Out-Null
    # The application refuses data that other Windows users can open. Set the access it sets itself:
    # this user, the system and administrators.
    if ([string](& (Resolve-SystemTool 'whoami') /user /fo csv /nh) -notmatch 'S-1-[0-9-]+') { throw 'Could not identify the current Windows user.' }
    $user = $Matches[0]
    & (Resolve-SystemTool 'icacls') $To /inheritance:r /grant:r "*${user}:(OI)(CI)F" '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Could not make $To private." }
    Get-ChildItem -LiteralPath $From -Force | Copy-Item -Destination $To -Recurse -Force
}

switch ($Action) {
    'CopyLive' {
        Assert-Stopped
        Copy-Data $live $data
        Write-Host "Copied the real data to $data"
    }
    'Save' {
        Assert-Stopped
        Copy-Data $data $saved
        Write-Host "Saved the rehearsal data to $saved"
    }
    'Restore' {
        Assert-Stopped
        if (-not (Test-Path -LiteralPath $saved)) { throw 'There is no saved copy. Run Save first.' }
        $aside = $data + '-before-restore-' + (Get-Date -Format 'yyyyMMdd-HHmmss')
        if (Test-Path -LiteralPath $data) { Move-Item -LiteralPath $data -Destination $aside }
        Copy-Data $saved $data
        Write-Host "Restored the saved copy. The data from before is in $aside"
    }
    'Start' {
        New-Item -ItemType Directory -Path $base -Force | Out-Null
        $previous = @{}
        foreach ($entry in @{ CodingAssistant__DataDirectory = $data; CodingAssistant__Port = '5199' }.GetEnumerator()) {
            $previous[$entry.Key] = [Environment]::GetEnvironmentVariable($entry.Key)
            Set-Item -LiteralPath "Env:$($entry.Key)" -Value $entry.Value
        }
        try {
            Write-Host "Rehearsal data: $data"
            Write-Host 'When the application has started, open http://127.0.0.1:5199. Press Ctrl+C here to stop it.'
            & (Join-Path $root 'Start-CodingAssistant.cmd')
        }
        finally {
            foreach ($name in $previous.Keys) {
                if ($null -eq $previous[$name]) { Remove-Item -LiteralPath "Env:$name" -ErrorAction SilentlyContinue }
                else { Set-Item -LiteralPath "Env:$name" -Value $previous[$name] }
            }
        }
    }
}

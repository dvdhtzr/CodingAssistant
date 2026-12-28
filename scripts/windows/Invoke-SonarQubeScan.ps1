<#
.SYNOPSIS
Runs a SonarQube Cloud analysis for the current, clean main checkout.

.DESCRIPTION
This is an owner-started scan. It never stores or prints the token. Set SONAR_TOKEN
in the process environment before calling the script. The scanner wraps the normal
solution build and waits for the quality gate result.
#>
[CmdletBinding()]
param(
    [string]$SonarHostUrl = 'https://sonarqube.us',
    [string]$ProjectKey = 'dvdhtzr_CodingAssistant',
    [string]$Organization = 'dvdhtzr'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)

function Invoke-Checked([string]$Name, [scriptblock]$Command) {
    $global:LASTEXITCODE = -1
    $ErrorActionPreference = 'Continue'
    & $Command
    if ($LASTEXITCODE -ne 0) {
        throw "SONARQUBE SCAN: FAILED at '$Name' (exit code $LASTEXITCODE)"
    }
}

foreach ($tool in 'git', 'dotnet') {
    if (-not (Get-Command $tool -ErrorAction SilentlyContinue)) {
        throw "'$tool' is not installed or not on PATH."
    }
}

$scannerCommand = (Get-Command 'dotnet-sonarscanner' -ErrorAction SilentlyContinue).Source
if (-not $scannerCommand) {
    $globalTool = Join-Path $HOME '.dotnet\tools\dotnet-sonarscanner.exe'
    if (Test-Path -LiteralPath $globalTool) { $scannerCommand = $globalTool }
}
if (-not $scannerCommand) {
    throw "'dotnet-sonarscanner' is not installed. Run 'dotnet tool install --global dotnet-sonarscanner', then open a new PowerShell window."
}

if ([string]::IsNullOrWhiteSpace($env:SONAR_TOKEN)) {
    throw 'SONAR_TOKEN is not set. Set it only in the current PowerShell process, then run this script again.'
}

Push-Location $root
$begun = $false
$failure = $null
try {
    $branch = (git branch --show-current).Trim()
    if ($LASTEXITCODE -ne 0 -or $branch -ne 'main') {
        throw "This script requires the main branch; current branch is '$branch'."
    }
    if (git status --porcelain) {
        throw 'This script requires a clean checkout. Commit or set aside local changes first.'
    }

    $commit = (git rev-parse HEAD).Trim()
    Write-Host "SonarQube scan for $commit"

    $beginArgs = @(
        'begin',
        "/k:$ProjectKey",
        "/d:sonar.host.url=$SonarHostUrl",
        "/d:sonar.token=$env:SONAR_TOKEN",
        '/d:sonar.scanner.scanAll=true',
        '/d:sonar.exclusions=archive/**',
        '/d:sonar.qualitygate.wait=true',
        '/d:sonar.qualitygate.timeout=300'
    )
    if (-not [string]::IsNullOrWhiteSpace($Organization)) { $beginArgs += "/o:$Organization" }
    Invoke-Checked 'sonarscanner begin' { & $scannerCommand @beginArgs }
    $begun = $true

    Invoke-Checked 'dotnet build' { dotnet build CodingAssistant.slnx }
}
catch {
    $failure = $_
}
finally {
    if ($begun) {
        try {
            Invoke-Checked 'sonarscanner end' { & $scannerCommand end "/d:sonar.token=$env:SONAR_TOKEN" }
        }
        catch {
            if ($null -eq $failure) { $failure = $_ }
        }
    }
    Pop-Location
}

if ($null -ne $failure) { throw $failure }
Write-Host 'SONARQUBE SCAN: PASSED'

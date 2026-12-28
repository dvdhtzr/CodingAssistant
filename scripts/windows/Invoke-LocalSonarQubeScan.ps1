<#
.SYNOPSIS
Starts or reuses the local SonarQube container and runs the repository scan.

.DESCRIPTION
The first run asks for a token created in the local SonarQube UI and stores only a
Windows-user-encrypted representation under LOCALAPPDATA. Later runs start the
existing container, wait for it to become healthy, and scan without setup prompts.
#>
[CmdletBinding()]
param(
    [string]$ContainerName = 'codingassistant-sonarqube',
    [string]$Image = 'sonarqube:latest',
    [int]$Port = 9000,
    [int]$TimeoutSeconds = 300,
    [string]$TokenFile = (Join-Path $env:LOCALAPPDATA 'CodingAssistant\sonarqube-token.dpapi'),
    [switch]$ResetToken
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$scanScript = Join-Path $PSScriptRoot 'Invoke-SonarQubeScan.ps1'

function Invoke-DockerChecked([string[]]$Arguments) {
    $global:LASTEXITCODE = -1
    & docker @Arguments
    if ($LASTEXITCODE -ne 0) { throw "Docker failed (exit code $LASTEXITCODE)." }
}

function Test-LocalToken([string]$Candidate, [int]$ServerPort) {
    try {
        $result = Invoke-RestMethod -Uri "http://localhost:$ServerPort/api/authentication/validate" `
            -Headers @{ Authorization = "Bearer $Candidate" } -TimeoutSec 15
        return $result.valid -eq $true
    }
    catch { return $false }
}

function Save-ProtectedToken([string]$Value, [string]$Path) {
    $secure = ConvertTo-SecureString $Value -AsPlainText -Force
    $cipher = $secure | ConvertFrom-SecureString
    [System.IO.File]::WriteAllText($Path, $cipher, [System.Text.Encoding]::ASCII)
}

if (-not (Get-Command docker -ErrorAction SilentlyContinue)) {
    throw 'Docker is not installed or not on PATH.'
}
if (-not (Test-Path -LiteralPath $scanScript)) {
    throw "The scan script is missing: $scanScript"
}
if ([string]::IsNullOrWhiteSpace($env:LOCALAPPDATA)) {
    throw 'LOCALAPPDATA is not set; this Windows-only helper cannot protect the token file.'
}

$inspectOutput = & docker inspect --format '{{.State.Status}}' $ContainerName 2>$null
$inspectExit = $LASTEXITCODE
$containerState = if ($inspectExit -eq 0) {
    ([string]($inspectOutput | Select-Object -First 1)).Trim()
}
else { '' }

if (-not $containerState) {
    $volumePrefix = $ContainerName
    $runArguments = @(
        'run', '-d', '--name', $ContainerName,
        '-e', 'SONAR_ES_BOOTSTRAP_CHECKS_DISABLE=true',
        '-p', ('{0}:9000' -f $Port),
        '-v', "${volumePrefix}_data:/opt/sonarqube/data",
        '-v', "${volumePrefix}_extensions:/opt/sonarqube/extensions",
        '-v', "${volumePrefix}_logs:/opt/sonarqube/logs",
        $Image
    )
    Write-Host "Starting new SonarQube container '$ContainerName'..."
    Invoke-DockerChecked $runArguments
}
elseif ($containerState -ne 'running') {
    Write-Host "Starting existing SonarQube container '$ContainerName'..."
    Invoke-DockerChecked @('start', $ContainerName)
}
else {
    Write-Host "Using running SonarQube container '$ContainerName'."
}

$statusUri = "http://localhost:$Port/api/system/status"
$deadline = (Get-Date).AddSeconds($TimeoutSeconds)
$status = ''
do {
    try {
        $status = (Invoke-RestMethod -Uri $statusUri -TimeoutSec 5).status
        Write-Host "SonarQube status: $status"
    }
    catch {
        $status = 'STARTING'
        Write-Host 'SonarQube status: STARTING'
    }
    if ($status -eq 'UP') { break }
    if ((Get-Date) -ge $deadline) {
        Write-Host 'Recent SonarQube container logs:'
        & docker logs --tail 80 $ContainerName
        throw "SonarQube did not become ready within $TimeoutSeconds seconds."
    }
    Start-Sleep -Seconds 5
} while ($true)

$tokenDirectory = Split-Path -Parent $TokenFile
if (-not (Test-Path -LiteralPath $tokenDirectory)) {
    New-Item -ItemType Directory -Path $tokenDirectory -Force | Out-Null
}

$token = $null
if (-not $ResetToken -and (Test-Path -LiteralPath $TokenFile)) {
    try {
        $protected = [System.IO.File]::ReadAllText($TokenFile) | ConvertTo-SecureString
        $token = (New-Object System.Net.NetworkCredential('', $protected)).Password
        if (-not (Test-LocalToken $token $Port)) {
            Write-Warning 'The protected scanner token is no longer valid. A replacement will be generated.'
            $token = $null
        }
    }
    catch {
        Write-Warning "Could not read the protected token file. A new token will be requested."
    }
}

if ([string]::IsNullOrWhiteSpace($token)) {
    Write-Host 'No protected scanner token was found. A local user token will be generated once.'
    $adminLogin = Read-Host 'Local SonarQube administrator login (default: admin)'
    if ([string]::IsNullOrWhiteSpace($adminLogin)) { $adminLogin = 'admin' }
    $adminPasswordSecure = Read-Host 'Local SonarQube administrator password' -AsSecureString
    if ($null -eq $adminPasswordSecure) { throw 'No administrator password was provided.' }
    $adminPassword = (New-Object System.Net.NetworkCredential('', $adminPasswordSecure)).Password
    $basicBytes = [System.Text.Encoding]::UTF8.GetBytes("${adminLogin}:${adminPassword}")
    $basicHeaders = @{ Authorization = 'Basic ' + [Convert]::ToBase64String($basicBytes) }
    $tokenName = 'codingassistant-local-' + [Guid]::NewGuid().ToString('N')
    try {
        $tokenResponse = Invoke-RestMethod -Method Post -Uri "http://localhost:$Port/api/user_tokens/generate" `
            -Headers $basicHeaders -Body @{ name = $tokenName } -TimeoutSec 15
        $token = $tokenResponse.token
    }
    catch {
        throw "Could not generate a local scanner token through SonarQube. Verify the administrator login/password. $($_.Exception.Message)"
    }
    if ([string]::IsNullOrWhiteSpace($token)) { throw 'SonarQube returned no scanner token.' }
    if (-not (Test-LocalToken $token $Port)) { throw 'SonarQube returned a token that failed authentication validation.' }
    Save-ProtectedToken $token $TokenFile
    Write-Host "Scanner token saved encrypted for this Windows user at $TokenFile"
}

$oldToken = $env:SONAR_TOKEN
try {
    $env:SONAR_TOKEN = $token
    Push-Location $root
    try {
        & $scanScript -SonarHostUrl "http://localhost:$Port" -ProjectKey 'CodingAssistant' -Organization ''
        if ($LASTEXITCODE -ne 0) { throw "Local SonarQube scan failed (exit code $LASTEXITCODE)." }
    }
    finally { Pop-Location }
}
finally {
    if ($null -eq $oldToken) { Remove-Item Env:SONAR_TOKEN -ErrorAction SilentlyContinue }
    else { Set-Item Env:SONAR_TOKEN $oldToken }
}

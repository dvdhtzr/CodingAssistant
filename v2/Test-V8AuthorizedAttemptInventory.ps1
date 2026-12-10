# Read-only inventory; no host startup, inference, approval or execution.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
    [Parameter(Mandatory=$true)][string]$FailedReport
)
$ErrorActionPreference = 'Stop'
$v2 = $PSScriptRoot
$root = Split-Path -Parent $v2
$branch = 'feature/v8-actual-candidate-qualification'
function Git([string[]]$Arguments) {
    $result = & git.exe -C $root @Arguments
    if ($LASTEXITCODE -ne 0) { throw "Git failed: $Arguments" }
    $result
}
if ($env:OS -ne 'Windows_NT') { throw 'Owner Windows required' }
if ([IO.Path]::GetFullPath($root) -ine (Join-Path $env:USERPROFILE 'source\repos\CodingAssistant-Observatory')) { throw 'Wrong worktree' }
if ((Git @('remote','get-url','origin')) -notmatch '^(https://github\.com/|git@github\.com:|ssh://git@github\.com/)dvdhtzr/CodingAssistant(?:\.git)?/?$') { throw 'Wrong origin' }
if ((Git @('rev-parse','HEAD')) -cne $ExpectedCommit -or (Git @('branch','--show-current')) -cne $branch -or
    (Git @('status','--porcelain','--untracked-files=all'))) { throw 'Unexpected checkout or dirty worktree' }
Git @('fetch','origin',$branch) | Out-Host
if ((Git @('rev-parse','FETCH_HEAD')) -cne $ExpectedCommit) { throw 'Remote branch mismatch' }
$report = (Get-Item -LiteralPath $FailedReport).FullName
if (Get-ChildItem Env: | Where-Object { $_.Name -match '^CA_' -and $_.Value -eq '1' }) { throw 'Unset existing qualification opt-ins' }
$old = $env:CA_V8_FAILED_OWNER_REPORT
$oldOutput = $env:CA_V8_INVENTORY_REPORT
$output = Join-Path (Split-Path -Parent $report) ('authorized-attempt-inventory-'+[Guid]::NewGuid().ToString('N')+'.json')
$env:CA_V8_FAILED_OWNER_REPORT = $report
$env:CA_V8_INVENTORY_REPORT = $output
Write-Host "Repository: $root | Branch: $branch | Commit: $ExpectedCommit"
Push-Location $v2
try {
    & dotnet.exe test --project tests/CodingAssistant.Host.Tests --filter Actual_authorized_attempt_has_read_only_recovery_inventory --output Detailed --no-progress --no-ansi
    if ($LASTEXITCODE -ne 0) { throw 'Read-only inventory failed' }
    if (!(Test-Path -LiteralPath $output -PathType Leaf)) { throw 'Inventory output missing; skipped test cannot qualify' }
    Get-Content -LiteralPath $output -Raw | Write-Host
    Write-Host "Inventory report: $output"
} finally {
    Pop-Location
    $env:CA_V8_FAILED_OWNER_REPORT = $old
    $env:CA_V8_INVENTORY_REPORT = $oldOutput
}

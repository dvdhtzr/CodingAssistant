# Separately authorized actual causal investigation only. Never run as validation.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
    [Parameter(Mandatory=$true)][string]$AcceptedValidation,
    [Parameter(Mandatory=$true)][string]$Confirmation
)
$ErrorActionPreference = 'Stop'
$v2 = $PSScriptRoot
$root = Split-Path -Parent $v2
$branch = 'feature/v8-d12-3-causal-investigation'
function Git([string[]]$Arguments) {
    $result = & git.exe -C $root @Arguments
    if ($LASTEXITCODE -ne 0) { throw "Git failed: $Arguments" }
    $result
}
function Guard {
    if ((Git @('rev-parse','HEAD')) -cne $ExpectedCommit) { throw 'HEAD mismatch' }
    if ((Git @('branch','--show-current')) -cne $branch) { throw 'Branch mismatch' }
    if (Git @('status','--porcelain','--untracked-files=all')) { throw 'Dirty worktree' }
}
function Hash([string]$Path) { (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant() }
function ReadJson([string]$Path) { Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json }
if ($env:OS -ne 'Windows_NT') { throw 'Owner Windows required' }
if ([IO.Path]::GetFullPath($root) -ine (Join-Path $env:USERPROFILE 'source\repos\CodingAssistant-Observatory')) { throw 'Wrong worktree' }
if ((Git @('remote','get-url','origin')) -notmatch '^(https://github\.com/|git@github\.com:|ssh://git@github\.com/)dvdhtzr/CodingAssistant(?:\.git)?/?$') { throw 'Wrong origin' }
Guard
Git @('fetch','origin',$branch) | Out-Host
if ((Git @('rev-parse','FETCH_HEAD')) -cne $ExpectedCommit) { throw 'Remote branch mismatch' }
if (Get-ChildItem Env: | Where-Object { $_.Name -match '^CA_|^NODE_|^OPENSSL_(CONF|MODULES)$' }) {
    throw 'Clear existing qualification and Node overrides'
}
$AcceptedValidation = (Resolve-Path -LiteralPath $AcceptedValidation).Path
$acceptedHash = Hash $AcceptedValidation
$accepted = ReadJson $AcceptedValidation
if ($accepted.commit -cne $ExpectedCommit -or $accepted.status -cne 'Passed' -or
    $accepted.marker -cne 'V8_D12_CAUSAL_OWNER_ENTRY_PASS' -or
    (Hash $accepted.privateOwnerEntry) -cne $accepted.ownerEntrySha256 -or
    (Hash $accepted.acceptedOrchestration) -cne $accepted.acceptedOrchestrationSha256) { throw 'Invalid owner entry validation' }
$preview = ReadJson $accepted.privateOwnerEntry
if ($preview.stage -cne 'AwaitingExactActualCausalAuthorization' -or
    $preview.entry.cohort.commit -cne $ExpectedCommit -or
    $preview.entrySha256 -cne $accepted.entryBindingSha256 -or
    $preview.entry.orchestrationValidationSha256 -cne $accepted.acceptedOrchestrationSha256 -or
    $preview.confirmation -cne ('AUTHORIZE D12.3 ACTUAL CAUSAL INVESTIGATION ONLY '+$preview.entrySha256) -or
    $Confirmation -cne $preview.confirmation -or $preview.maximumRounds -ne 21) {
    throw 'Exact actual causal investigation authorization required'
}
foreach ($flag in @('authorizationConsumed','actualInferenceRequested','generatedSourceExecuted','repairAuthorized','executionEnabled','runtimeQualified','productAccepted')) {
    if ($preview.$flag -ne $false) { throw "Unexpected preview flag: $flag" }
}
$fixedDirectory = Join-Path (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-D12CausalCommission') $preview.entry.cohort.historicalLiveSha256
if ($preview.fixedDirectory -ine $fixedDirectory -or (Test-Path -LiteralPath $fixedDirectory)) { throw 'Existing or invalid fixed cohort root; no replay' }
$out = Join-Path (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-D12CausalActual') ($ExpectedCommit.Substring(0,12)+'-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $out | Out-Null
$report = Join-Path (Join-Path $out 'private-review') 'actual-cohort.json'
$state = [ordered]@{
    commit=$ExpectedCommit; branch=$branch; repository=$root; status='Running'; marker=$null
    acceptedValidation=$AcceptedValidation; acceptedValidationSha256=$acceptedHash
    entryBindingSha256=$preview.entrySha256; fixedDirectory=$fixedDirectory; stages=@()
    authorizationConsumed=$null; actualInferenceRequested=$null
    generatedSourceExecuted=$false; repairAuthorized=$false; executionEnabled=$false
    runtimeQualified=$false; productAccepted=$false
}
function SaveState {
    $state | ConvertTo-Json -Depth 15 | Set-Content -LiteralPath (Join-Path $out 'd12-3-actual-cohort-validation.json') -Encoding UTF8
}
function RunStage([string]$Name,[string[]]$Arguments) {
    $stdout = Join-Path $out ($Name+'.stdout.txt')
    $stderr = Join-Path $out ($Name+'.stderr.txt')
    $row = [ordered]@{name=$Name; exitCode=$null; stdout=$stdout; stderr=$stderr}
    $state.stages += $row
    SaveState
    $p = $null
    try {
        Write-Host ">> $Name"
        $p = Start-Process -FilePath 'dotnet.exe' -ArgumentList $Arguments -WorkingDirectory $v2 -NoNewWindow -PassThru -RedirectStandardOutput $stdout -RedirectStandardError $stderr
        $handle = $p.Handle
        while (!$p.WaitForExit(30000)) { Write-Host "$Name still running" }
        $row.exitCode = $p.ExitCode
        if ($null -eq $row.exitCode -or $row.exitCode -ne 0) { throw "Stage $Name failed: $($row.exitCode)" }
    } finally {
        if ($null -ne $p) { $p.Dispose() }
        SaveState
        foreach ($file in @($stdout,$stderr)) {
            if (Test-Path -LiteralPath $file) { Get-Content -LiteralPath $file -Tail 30 | Write-Host }
        }
    }
}
Write-Host "Repository: $root"
Write-Host "Origin: $(Git @('remote','get-url','origin'))"
Write-Host "Branch: $branch | commit: $ExpectedCommit"
Write-Host "Evidence directory: $out"
$oldReuse = [Environment]::GetEnvironmentVariable('MSBUILDDISABLENODEREUSE','Process')
SaveState
try {
    $env:MSBUILDDISABLENODEREUSE = '1'
    RunStage 'format' @('format','CodingAssistant.slnx','--verify-no-changes')
    RunStage 'build' @('build','CodingAssistant.slnx')
    Guard
    if ((Hash $AcceptedValidation) -cne $acceptedHash -or (Test-Path -LiteralPath $fixedDirectory)) { throw 'Authorization context changed' }
    $values = @{
        CA_V8_D12_3_ENTRY_MODE = 'Investigate'
        CA_V8_D12_3_ENTRY_COMMIT = $ExpectedCommit
        CA_V8_D12_3_ENTRY_OUTPUT = $report
        CA_V8_D12_3_ENTRY_ORCHESTRATION = $accepted.acceptedOrchestration
        CA_V8_D12_3_ENTRY_VALIDATION = $AcceptedValidation
        CA_V8_D12_3_ENTRY_CONFIRMATION = $Confirmation
    }
    try {
        foreach ($key in $values.Keys) { [Environment]::SetEnvironmentVariable($key,$values[$key],'Process') }
        RunStage 'actual-causal-cohort' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','D12_3_owner_causal_entry','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        foreach ($key in $values.Keys) { [Environment]::SetEnvironmentVariable($key,$null,'Process') }
    }
    if (!(Select-String -LiteralPath (Join-Path $out 'actual-causal-cohort.stdout.txt') -Pattern '^\s*passed .*\.D12_3_owner_causal_entry(?:\s*\(|\()' -Quiet) -or
        !(Test-Path -LiteralPath $report -PathType Leaf)) { throw 'Missing actual cohort terminal report' }
    $result = ReadJson $report
    if ($result.stage -cne 'AwaitingIndependentSemanticAdjudication' -or
        $result.entrySha256 -cne $preview.entrySha256 -or $result.fixedDirectory -ine $fixedDirectory -or
        $result.outcomes.Count -ne 7 -or $result.rounds -lt 7 -or $result.rounds -gt 21 -or
        $result.authorizationConsumed -ne $true -or $result.actualInferenceRequested -ne $true -or
        !(Test-Path -LiteralPath (Join-Path $fixedDirectory 'cohort.terminal.json') -PathType Leaf)) {
        throw 'Actual cohort terminal mismatch'
    }
    foreach ($flag in @('generatedSourceExecuted','repairAuthorized','executionEnabled','runtimeQualified','productAccepted')) {
        if ($result.$flag -ne $false) { throw "Unexpected actual cohort flag: $flag" }
    }
    Guard
    if ((Hash $AcceptedValidation) -cne $acceptedHash) { throw 'Accepted validation changed' }
    $state['privateReport'] = $report
    $state['reportSha256'] = Hash $report
    $state.authorizationConsumed = $true
    $state.actualInferenceRequested = $true
    $state.status = 'Passed'
    $state.marker = 'V8_D12_ACTUAL_CAUSAL_REVIEW_REQUIRED'
    SaveState
    Write-Host $state.marker -ForegroundColor Green
} catch {
    $state.status = 'Failed'
    $state['error'] = $_.Exception.Message
    $state.authorizationConsumed = Test-Path -LiteralPath $fixedDirectory
    $state.marker = 'V8_D12_ACTUAL_CAUSAL_STOPPED'
    SaveState
    Write-Host $state.marker -ForegroundColor Red
    throw
} finally {
    [Environment]::SetEnvironmentVariable('MSBUILDDISABLENODEREUSE',$oldReuse,'Process')
    Write-Host "Evidence directory: $out"
}

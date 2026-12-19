# Independent model-free readback of the consumed D12.3 actual cohort.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
    [Parameter(Mandatory=$true)][string]$ActualValidation
)
$ErrorActionPreference = 'Stop'
$v2 = $PSScriptRoot
$root = Split-Path -Parent $v2
$branch = 'feature/v8-d12-3-causal-investigation'
$actualCommit = '17b965ef4d8ee2f310633f203032d4b255ea5a2c'
$entryHash = '8e582b159e72b8400321e691a214e30a8ab9e4602d5f611958d0e465032bce3a'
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
function Hash([string]$Path) {
    (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}
function ReadJson([string]$Path) { Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json }
if ($env:OS -ne 'Windows_NT') { throw 'Owner Windows required' }
if ([IO.Path]::GetFullPath($root) -ine (Join-Path $env:USERPROFILE 'source\repos\CodingAssistant-Observatory')) { throw 'Wrong worktree' }
if ((Git @('remote','get-url','origin')) -notmatch '^(https://github\.com/|git@github\.com:|ssh://git@github\.com/)dvdhtzr/CodingAssistant(?:\.git)?/?$') { throw 'Wrong origin' }
Guard
Git @('fetch','origin',$branch) | Out-Host
if ((Git @('rev-parse','FETCH_HEAD')) -cne $ExpectedCommit) { throw 'Remote branch mismatch' }
Git @('merge-base','--is-ancestor',$actualCommit,$ExpectedCommit) | Out-Host
$allowed = @(
    'v2/Read-V8D12CausalCohort.ps1',
    'v2/tests/CodingAssistant.Host.Tests/D12CausalActualReadbackTests.cs',
    'v2/docs/V8_D12_3_CAUSAL_INVESTIGATION_ADR.md'
)
$changed = @(Git @('diff','--name-only',$actualCommit,$ExpectedCommit))
if (@($changed | Where-Object { $_ -cnotin $allowed }).Count -or
    @($allowed | Where-Object { $_ -cnotin $changed }).Count) { throw 'Unexpected readback implementation delta' }
if (Get-ChildItem Env: | Where-Object { $_.Name -match '^CA_|^NODE_|^OPENSSL_(CONF|MODULES)$' }) {
    throw 'Clear existing qualification and Node overrides'
}
$ActualValidation = (Resolve-Path -LiteralPath $ActualValidation).Path
$actualHash = Hash $ActualValidation
$actual = ReadJson $ActualValidation
if ($actual.commit -cne $actualCommit -or $actual.status -cne 'Passed' -or
    $actual.marker -cne 'V8_D12_ACTUAL_CAUSAL_REVIEW_REQUIRED' -or
    $actual.entryBindingSha256 -cne $entryHash -or
    $actual.authorizationConsumed -ne $true -or $actual.actualInferenceRequested -ne $true -or
    (Hash $actual.privateReport) -cne $actual.reportSha256) { throw 'Invalid actual cohort evidence' }
$report = ReadJson $actual.privateReport
$fixed = Join-Path (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-D12CausalCommission') $report.entry.cohort.historicalLiveSha256
if ($report.stage -cne 'AwaitingIndependentSemanticAdjudication' -or
    $report.entrySha256 -cne $entryHash -or $report.fixedDirectory -ine $fixed -or
    !(Test-Path -LiteralPath $fixed -PathType Container) -or
    $report.outcomes.Count -ne 7 -or $report.rounds -lt 7 -or $report.rounds -gt 21) { throw 'Invalid consumed cohort' }
$databaseHash = Hash $report.isolatedDatabase
$out = Join-Path (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-D12CausalReadback') ($ExpectedCommit.Substring(0,12)+'-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $out | Out-Null
$packet = Join-Path (Join-Path $out 'private-review') 'd12-3-independent-semantic-review-packet.json'
$state = [ordered]@{
    commit=$ExpectedCommit; branch=$branch; repository=$root; status='Running'; marker=$null
    actualValidation=$ActualValidation; actualValidationSha256=$actualHash; actualReportSha256=$actual.reportSha256
    actualDatabaseSha256=$databaseHash; entryBindingSha256=$entryHash; fixedDirectory=$fixed; stages=@()
    historicalAuthorizationConsumed=$true; newActualInferenceRequested=$false
    generatedSourceExecuted=$false; repairAuthorized=$false; executionEnabled=$false
    runtimeQualified=$false; productAccepted=$false
}
function SaveState {
    $state | ConvertTo-Json -Depth 15 | Set-Content -LiteralPath (Join-Path $out 'd12-3-actual-readback-validation.json') -Encoding UTF8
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
    foreach ($test in @('D12_3_causal_commission_controls','D12_3_causal_persistent_receipt_controls','D12_3_causal_receipt_bound_dispatch_controls','D12_3_causal_cohort_orchestration_controls')) {
        RunStage $test @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter',$test,'--output','Detailed','--no-progress','--no-ansi')
        if (!(Select-String -LiteralPath (Join-Path $out ($test+'.stdout.txt')) -Pattern ('^\s*passed .*\.'+[regex]::Escape($test)+'(?:\s*\(|\()') -Quiet)) { throw "Missing passing control: $test" }
    }
    $values = @{
        CA_V8_D12_3_READBACK_ACTUAL = $ActualValidation
        CA_V8_D12_3_READBACK_OUTPUT = $packet
    }
    try {
        foreach ($key in $values.Keys) { [Environment]::SetEnvironmentVariable($key,$values[$key],'Process') }
        RunStage 'actual-causal-readback' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','D12_3_owner_actual_causal_readback','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        foreach ($key in $values.Keys) { [Environment]::SetEnvironmentVariable($key,$null,'Process') }
    }
    if (!(Select-String -LiteralPath (Join-Path $out 'actual-causal-readback.stdout.txt') -Pattern '^\s*passed .*\.D12_3_owner_actual_causal_readback(?:\s*\(|\()' -Quiet) -or
        !(Test-Path -LiteralPath $packet -PathType Leaf)) { throw 'Missing actual readback packet' }
    $read = ReadJson $packet
    if ($read.stage -cne 'AwaitingIndependentSemanticAdjudication' -or
        $read.entrySha256 -cne $entryHash -or $read.actualValidationSha256 -cne $actualHash -or
        $read.actualReportSha256 -cne $actual.reportSha256 -or $read.actualDatabaseSha256 -cne $databaseHash -or
        $read.acceptedRounds -ne $report.rounds -or $read.criteria.Count -ne 7 -or
        ($read.selectionCompleteCriteria+$read.exhaustedCriteria) -ne 7) { throw 'Readback packet mismatch' }
    foreach ($flag in @('semanticSufficiencyEstablished','newActualInferenceRequested','generatedSourceExecuted','repairAuthorized','executionEnabled','runtimeQualified','productAccepted')) {
        if ($read.$flag -ne $false) { throw "Unexpected readback flag: $flag" }
    }
    if ((Hash $ActualValidation) -cne $actualHash -or
        (Hash $actual.privateReport) -cne $actual.reportSha256 -or (Hash $report.isolatedDatabase) -cne $databaseHash) {
        throw 'Historical actual evidence changed'
    }
    Guard
    $state['reviewPacket'] = $packet
    $state['reviewPacketSha256'] = Hash $packet
    $state['ledgerSha256'] = $read.ledgerSha256
    $state['acceptedRounds'] = $read.acceptedRounds
    $state['selectionCompleteCriteria'] = $read.selectionCompleteCriteria
    $state['exhaustedCriteria'] = $read.exhaustedCriteria
    $state.status = 'Passed'
    $state.marker = 'V8_D12_ACTUAL_CAUSAL_READBACK_PASS'
    SaveState
    Write-Host $state.marker -ForegroundColor Green
    Write-Host "Accepted rounds: $($read.acceptedRounds)"
    Write-Host "Selection-complete criteria: $($read.selectionCompleteCriteria)"
    Write-Host "Exhausted unresolved criteria: $($read.exhaustedCriteria)"
    Write-Host "Independent semantic review packet: $packet"
    Write-Host "Packet SHA256: $($state.reviewPacketSha256)"
    $read.criteria | Select-Object criterionId,status,@{Name='rounds';Expression={$_.rounds.Count}} | Format-Table -AutoSize
} catch {
    $state.status = 'Failed'
    $state['error'] = $_.Exception.Message
    $state.marker = 'V8_D12_ACTUAL_CAUSAL_READBACK_FAIL'
    SaveState
    Write-Host $state.marker -ForegroundColor Red
    throw
} finally {
    [Environment]::SetEnvironmentVariable('MSBUILDDISABLENODEREUSE',$oldReuse,'Process')
    Write-Host "Evidence directory: $out"
}

# D12.3 owner-local, model-free persistent causal receipt validation.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
    [string]$AcceptedReadback
)
$ErrorActionPreference = 'Stop'
$v2 = $PSScriptRoot
$root = Split-Path -Parent $v2
$branch = 'feature/v8-d12-3-causal-investigation'
$baseline = '472eb025f74a8a59ebd35f7c6dc4775615bbe356'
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
Git @('merge-base','--is-ancestor',$baseline,$ExpectedCommit) | Out-Host
$allowed = @(
    'v2/Test-V8D12CausalInvestigation.ps1',
    'v2/docs/V8_D12_3_CAUSAL_INVESTIGATION_ADR.md',
    'v2/src/CodingAssistant.CodeAtlas/CausalEvidenceCatalog.cs',
    'v2/src/CodingAssistant.CodeAtlas/CausalInvestigationProjection.cs',
    'v2/src/CodingAssistant.CodeAtlas/CausalInvestigationProtocol.cs',
    'v2/src/CodingAssistant.CodeAtlas/CodeAtlasEcmaIndexer.Causal.cs',
    'v2/src/CodingAssistant.CodeAtlas/CodeAtlasEcmaIndexer.Lexer.cs',
    'v2/tests/CodingAssistant.CodeAtlas.Tests/CausalInvestigationTests.cs',
    'v2/tests/CodingAssistant.Host.Tests/D12CausalCommissioningTests.cs',
    'v2/tests/CodingAssistant.Host.Tests/D12CausalPersistentReceiptTests.cs'
)
$changed = @(Git @('diff','--name-only',$baseline,$ExpectedCommit))
if (@($changed | Where-Object { $_ -cnotin $allowed }).Count -or
    @($allowed | Where-Object { $_ -cnotin $changed }).Count) { throw 'D12.3 exact foundation delta mismatch' }
if (Get-ChildItem Env: | Where-Object { $_.Name -match '^CA_|^NODE_|^OPENSSL_(CONF|MODULES)$' }) {
    throw 'Clear existing qualification and Node overrides'
}
$readbackRoot = Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-D12HostBoundRecovery'
if (!$AcceptedReadback) {
    $matches = @(Get-ChildItem -LiteralPath $readbackRoot -Filter 'd12-host-bound-recovery-validation.json' -Recurse -File |
        Where-Object {
            $data = ReadJson $_.FullName
            $data.commit -ceq $baseline -and $data.status -ceq 'Passed' -and
                $data.marker -ceq 'V8_D12_CONTINUATION_EVIDENCE_READBACK_PASS' -and
                $data.liveSha256 -ceq '1cbfdb1f7a4be22bb1e7b8a6cde69e7baae6b92db7162231e4c9d22c0888459b'
        })
    if ($matches.Count -ne 1) { throw "Expected one exact accepted D12.2C readback; found $($matches.Count). Supply -AcceptedReadback if ambiguous." }
    $AcceptedReadback = $matches[0].FullName
}
$validation = ReadJson $AcceptedReadback
if ($validation.commit -cne $baseline -or $validation.status -cne 'Passed' -or
    $validation.marker -cne 'V8_D12_CONTINUATION_EVIDENCE_READBACK_PASS' -or
    $validation.liveSha256 -cne '1cbfdb1f7a4be22bb1e7b8a6cde69e7baae6b92db7162231e4c9d22c0888459b') {
    throw 'Invalid accepted D12.2C readback'
}
$report = ReadJson $validation.privateReview
if ((Hash $validation.privateReview) -cne $validation.reportSha256 -or
    (Hash $validation.reviewPacket) -cne $validation.reviewPacketSha256 -or
    $report.reviewPacketSha256 -cne $validation.reviewPacketSha256 -or
    $report.stage -cne 'AwaitingIndependentSemanticAdjudication' -or
    $report.acceptedRounds -ne 16 -or $report.protocolAcceptedRounds -ne 2 -or $report.resolvedRounds -ne 0) {
    throw 'D12.2C retained report/packet mismatch'
}
foreach ($flag in @('actualInferenceRequested','generatedSourceExecuted','repairAuthorized','executionEnabled','runtimeQualified','productAccepted')) {
    if ($report.$flag -ne $false) { throw "Unexpected historical authority flag: $flag" }
}
$inputs = @($AcceptedReadback,$validation.privateReview,$validation.reviewPacket)
$before = @{}
foreach ($path in $inputs) { $before[$path] = Hash $path }
$out = Join-Path (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-D12CausalInvestigation') ($ExpectedCommit.Substring(0,12)+'-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $out | Out-Null
$state = [ordered]@{commit=$ExpectedCommit; branch=$branch; repository=$root; status='Running'; marker=$null; error=$null; stages=@(); retainedHashes=$before; actualInferenceRequested=$false; generatedSourceExecuted=$false; repairAuthorized=$false; executionEnabled=$false; runtimeQualified=$false; productAccepted=$false}
function SaveState {
    $state | ConvertTo-Json -Depth 15 | Set-Content -LiteralPath (Join-Path $out 'd12-3-persistent-receipt-validation.json') -Encoding UTF8
}
function RunStage([string]$Name,[string[]]$Arguments) {
    $stdout = Join-Path $out ($Name+'.stdout.txt')
    $stderr = Join-Path $out ($Name+'.stderr.txt')
    $row = [ordered]@{name=$Name; arguments=$Arguments; exitCode=$null; stdout=$stdout; stderr=$stderr}
    $state.stages += $row
    SaveState
    Write-Host ">> $Name | dotnet $($Arguments -join ' ')"
    $p = $null
    try {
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
Write-Host "Branch: $branch | commit: $ExpectedCommit"
Write-Host "Origin: $(Git @('remote','get-url','origin'))"
Write-Host "Accepted readback: $AcceptedReadback"
Write-Host "Evidence directory: $out"
$oldReuse = [Environment]::GetEnvironmentVariable('MSBUILDDISABLENODEREUSE','Process')
SaveState
try {
    $env:MSBUILDDISABLENODEREUSE = '1'
    RunStage 'format' @('format','CodingAssistant.slnx','--verify-no-changes')
    RunStage 'build' @('build','CodingAssistant.slnx')
    try {
        $env:CA_V8_D12_3_FROZEN_PACKET = $validation.reviewPacket
        RunStage 'causal-fixture' @('test','--project','tests/CodingAssistant.CodeAtlas.Tests','--no-build','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        Remove-Item Env:CA_V8_D12_3_FROZEN_PACKET -ErrorAction SilentlyContinue
    }
    foreach ($test in @('D12_3_catalog_and_projection_bind_exact_source_and_generic_state','D12_3_selection_rejects_invented_evidence_and_bounds_correction','D12_3_retained_packet_reproduces_frozen_causal_candidates','D12_3_independent_readback_reconstructs_rounds_and_rejects_replay','D12_3_requirement_forwarding_traces_bind_specific_events_and_markup')) {
        if (!(Select-String -LiteralPath (Join-Path $out 'causal-fixture.stdout.txt') -Pattern ('^\s*passed .*\.'+[regex]::Escape($test)+'(?:\s*\(|\()') -Quiet)) { throw "Missing explicit passing test: $test" }
    }
    RunStage 'historical-host-controls' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','D12_2C_host_bound_recovery_controls','--output','Detailed','--no-progress','--no-ansi')
    if (!(Select-String -LiteralPath (Join-Path $out 'historical-host-controls.stdout.txt') -Pattern '^\s*passed .*\.D12_2C_host_bound_recovery_controls(?:\s*\(|\()' -Quiet)) { throw 'Missing historical controls pass' }
    RunStage 'causal-commission-controls' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','D12_3_causal_commission_controls','--output','Detailed','--no-progress','--no-ansi')
    if (!(Select-String -LiteralPath (Join-Path $out 'causal-commission-controls.stdout.txt') -Pattern '^\s*passed .*\.D12_3_causal_commission_controls(?:\s*\(|\()' -Quiet)) { throw 'Missing causal commission controls pass' }
    RunStage 'causal-persistent-receipt' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','D12_3_causal_persistent_receipt_controls','--output','Detailed','--no-progress','--no-ansi')
    if (!(Select-String -LiteralPath (Join-Path $out 'causal-persistent-receipt.stdout.txt') -Pattern '^\s*passed .*\.D12_3_causal_persistent_receipt_controls(?:\s*\(|\()' -Quiet)) { throw 'Missing causal persistent receipt controls pass' }
    foreach ($path in $inputs) {
        if ((Hash $path) -cne $before[$path]) { throw 'Historical evidence changed' }
    }
    Guard
    $state.status = 'Passed'
    $state.marker = 'V8_D12_CAUSAL_PERSISTENT_RECEIPT_PASS'
    SaveState
    Write-Host $state.marker -ForegroundColor Green
} catch {
    $state.status = 'Failed'
    $state.error = $_.Exception.Message
    $state.marker = 'V8_D12_CAUSAL_PERSISTENT_RECEIPT_FAIL'
    SaveState
    Write-Host $state.marker -ForegroundColor Red
    throw
} finally {
    [Environment]::SetEnvironmentVariable('MSBUILDDISABLENODEREUSE',$oldReuse,'Process')
    Write-Host "Evidence directory: $out"
}

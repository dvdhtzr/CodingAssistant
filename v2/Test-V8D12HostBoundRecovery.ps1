# D12.2C recovery and qualification default to model-free; investigation requires exact separate authorization.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
    [string]$FailureValidation,
    [string]$D11PreparationEvidence,
    [string]$AcceptedReadback,
    [string]$AcceptedSuccessor,
    [switch]$PrepareContinuation,
    [string]$AcceptedRecovery,
    [switch]$QualifyLiveContinuation,
    [switch]$InvestigateContinuation,
    [string]$AcceptedAdapter,
    [string]$LiveValidation,
    [string]$LiveAuthorization,
    [switch]$ReadbackContinuation,
    [string]$ActualValidation
)
$ErrorActionPreference = 'Stop'
if (@(@($QualifyLiveContinuation,$InvestigateContinuation,$ReadbackContinuation) | Where-Object { $_ }).Count -gt 1) { throw 'Select exactly one live phase' }
if ($QualifyLiveContinuation -or $InvestigateContinuation -or $ReadbackContinuation) { $PrepareContinuation = $true }
if (!$InvestigateContinuation -and $LiveAuthorization) { throw 'Live authorization is investigation-only' }
if (!$InvestigateContinuation -and !$ReadbackContinuation -and $LiveValidation) { throw 'Live validation requires investigation or readback' }
if ($InvestigateContinuation -and (!$LiveValidation -or !$LiveAuthorization)) { throw 'Exact live validation and authorization required' }
if (!$ReadbackContinuation -and $ActualValidation) { throw 'Actual validation requires readback' }
if (!$QualifyLiveContinuation -and !$InvestigateContinuation -and !$ReadbackContinuation -and $AcceptedAdapter) { throw 'AcceptedAdapter requires a live phase' }
$v2 = $PSScriptRoot
$root = Split-Path -Parent $v2
$branch = 'feature/v8-actual-candidate-qualification'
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
if ($env:OS -ne 'Windows_NT') { throw 'Owner Windows required' }
if ([IO.Path]::GetFullPath($root) -ine (Join-Path $env:USERPROFILE 'source\repos\CodingAssistant-Observatory')) { throw 'Wrong worktree' }
if ((Git @('remote','get-url','origin')) -notmatch '^(https://github\.com/|git@github\.com:|ssh://git@github\.com/)dvdhtzr/CodingAssistant(?:\.git)?/?$') { throw 'Wrong origin' }
Guard
Git @('fetch','origin',$branch) | Out-Host
if ((Git @('rev-parse','FETCH_HEAD')) -cne $ExpectedCommit) { throw 'Remote branch mismatch' }
$baseline = '8610add7936d137fcb72b470364e0f95c4282b2a'
$commissionCommit = '787022db76e2bd43a6f33db9042f6db9deef7950'
$consumedCommit = '7ae6f8073962c7b465c82c750f3000b9f3d13efb'
$readbackCommit = '873f31a0df3aa7b50bdbcbd92b18adb8b4651067'
$successorCommit = 'bab6d13f0ad5959deffebd08c93dae2f509038e8'
$actualSuccessorCommit = '692e4f555d9dee98b3388d3349be645518851452'
Git @('merge-base','--is-ancestor',$actualSuccessorCommit,$ExpectedCommit) | Out-Host
$allowed = @(
    'v2/Test-V8D12HostBoundRecovery.ps1',
    'v2/docs/COORDINATED_ROADMAP.md',
    'v2/src/CodingAssistant.Domain/Review/HostBoundInvestigation.cs',
    'v2/tests/CodingAssistant.Host.Tests/D12HostBoundRecoveryTests.cs',
    'v2/tests/CodingAssistant.Host.Tests/D12EscalationReadbackTests.cs'
)
$changed = @(Git @('diff','--name-only',$actualSuccessorCommit,$ExpectedCommit))
if (@($changed | Where-Object { $_ -cnotin $allowed }).Count -ne 0 -or
    @($allowed | Where-Object { $_ -cnotin $changed }).Count -ne 0) { throw 'D12.2C recovery delta is not exact' }
$optIns = @(Get-ChildItem Env: | Where-Object { $_.Name -match '^CA_|^NODE_|^OPENSSL_(CONF|MODULES)$' })
if ($optIns.Count -gt 0) { throw "Clear existing qualification overrides: $($optIns.Name -join ', ')" }
# Windows PowerShell 5.1 Get-FileHash resolves paths through the legacy
# provider, which can fail for existing ledger files longer than MAX_PATH.
# Open the exact extended-length path read-only; never rename or copy evidence.
function LongPathHash([string]$Path) {
    if (-not ('CodingAssistant.Validation.D12LongPathHash' -as [type])) {
        Add-Type -Language CSharp -ErrorAction Stop -TypeDefinition @'
using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace CodingAssistant.Validation
{
    public static class D12LongPathHash
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        private static extern SafeFileHandle CreateFileW(string path, uint access,
            uint share, IntPtr security, uint creation, uint flags, IntPtr template);

        public static string Compute(string path)
        {
            if (String.IsNullOrEmpty(path) || path.Length < 3 ||
                path[1] != ':' || path[2] != '\\')
                throw new ArgumentException("Expected an absolute local drive path.", "path");

            using (var handle = CreateFileW(@"\\?\" + path, 0x80000000u,
                1u, IntPtr.Zero, 3u, 0x08000000u, IntPtr.Zero))
            {
                if (handle.IsInvalid)
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Cannot open evidence read-only: " + path);

                using (var stream = new FileStream(handle, FileAccess.Read))
                using (var sha = SHA256.Create())
                    return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
            }
        }
    }
}
'@
    }
    [CodingAssistant.Validation.D12LongPathHash]::Compute($Path)
}
function Hash([string]$Path) {
    if ($Path.Length -ge 260) {
        return (LongPathHash $Path)
    }
    (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}
function Read-Json([string]$Path) { Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json }
$prior = Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-CorrectiveLiveAdapter'
$commission = Join-Path $prior '787022db76e2-147c3ca40bbf4929929f042f2e60c2ed\d11-live-validation.json'
$preview = Join-Path $prior '787022db76e2-96eba81cb1e34901ba4437584d2aa216\d11-live-validation.json'
$failed = Join-Path $prior '787022db76e2-7c73713d15eb45f0bf199093e9a31bd9\d11-live-validation.json'
$commissionData = Read-Json $commission
$previewData = Read-Json $preview
$binding = '2244a76e0b42180f93c05a5142b7843aff9379b21523749918d9433471878ec6'
if ($commissionData.status -cne 'Passed' -or $commissionData.marker -cne 'V8_D11_LIVE_SOURCE_ONLY_PASS' -or
    $commissionData.bindingSha256 -cne $binding -or $commissionData.commit -cne $commissionCommit -or
    $previewData.status -cne 'Passed' -or $previewData.marker -cne 'V8_D11_LIVE_ADAPTER_PASS' -or
    $previewData.bindingSha256 -cne $binding -or $previewData.commit -cne $commissionCommit) { throw 'Accepted commission or preview mismatch' }
if (!$D11PreparationEvidence) {
    $matches = @(Get-ChildItem -LiteralPath (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-CorrectivePreparationValidation') -Filter 'd11-preparation-validation.json' -Recurse -File |
        Where-Object {
            $candidate = Read-Json $_.FullName
            $candidate.commit -ceq 'efb8445b331f9c93b58f21aeaa52b98dc466bf6d' -and $candidate.status -ceq 'Passed' -and $candidate.marker -ceq 'V8_D11_PREPARATION_FOUNDATION_PASS'
        })
    if ($matches.Count -ne 1) { throw 'Expected one accepted D11 foundation; supply -D11PreparationEvidence if ambiguous' }
    $D11PreparationEvidence = $matches[0].FullName
}
$D11PreparationEvidence = (Get-Item -LiteralPath $D11PreparationEvidence).FullName
$inputs = @($commission,$preview,$failed,$commissionData.privateReview,$previewData.privateReview,$D11PreparationEvidence)
$qa = Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-D11RetainedCoverage\cbeeba1f65bb-68aa71ded3294dc0bdd5fe84757030dd\d11-retained-coverage-validation.json'
$qaData = Read-Json $qa
if ($qaData.commit -cne 'cbeeba1f65bbdc8f25037b0b364c5af22c88ce89' -or $qaData.status -cne 'Passed' -or
    $qaData.marker -cne 'V8_D11_INDEPENDENT_QA_PASS' -or
    $qaData.bindingSha256 -cne 'c3fb8674f35179aeca025ff101aa8512404f58716905c5a8dd8e0446bea227c6' -or
    $qaData.reportSha256 -cne (Hash $qaData.privateReview)) { throw 'Accepted QA evidence mismatch' }
$inputs += @($qa,$qaData.privateReview)
$integration = Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-D11CoverageIntegration\68fe1345596b-4587e9c97d69488c9294e359bafe0c3b\d11-coverage-integration-validation.json'
$integrationData = Read-Json $integration
if ($integrationData.commit -cne '68fe1345596bc7590d248b20aae4112661307960' -or $integrationData.status -cne 'Passed' -or
    $integrationData.marker -cne 'V8_D11_COVERAGE_INTEGRATION_PASS' -or
    $integrationData.reportSha256 -cne (Hash $integrationData.privateReview)) { throw 'Accepted integration evidence mismatch' }
$inputs += @($integration,$integrationData.privateReview)
$readinessMatches = @(Get-ChildItem -LiteralPath (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-D11NativeReadiness') -Filter 'd11-native-readiness-validation.json' -Recurse -File |
    Where-Object {
        $data = Read-Json $_.FullName
        $data.commit -ceq '07d6f59c338871b622f0db2e8036f8f45cc06d44' -and $data.status -ceq 'Passed' -and $data.marker -ceq 'V8_D11_NATIVE_READINESS_PASS'
    })
if ($readinessMatches.Count -ne 1) { throw 'Expected one accepted native readiness validation' }
$readiness = $readinessMatches[0].FullName
$ready = Read-Json $readiness
if ($ready.reportSha256 -cne (Hash $ready.privateReview)) { throw 'Readiness report hash mismatch' }
$inputs += @($readiness,$ready.privateReview)
$ownerRoot = Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-D11PositiveOwnerSession'
$failedRuntime = Join-Path $ownerRoot 'babaf839c0c0-05bd16004dc64b4aad05beaccf6925f7\d11-positive-owner-validation.json'
$failure = Read-Json $failedRuntime
if ($failure.commit -cne 'babaf839c0c0a2ea55acb16dee5bfe7f7ace2bfb' -or $failure.phase -cne 'Live' -or $failure.status -cne 'Failed' -or
    $failure.marker -cne 'V8_D11_POSITIVE_RUNTIME_ATTEMPT_FAIL' -or $failure.generatedSourceExecuted -ne $true) { throw 'Wrong retained failure' }
$preparedMatches = @(Get-ChildItem -LiteralPath $ownerRoot -Filter 'd11-positive-owner-validation.json' -Recurse -File |
    Where-Object {
        $data = Read-Json $_.FullName
        $data.commit -ceq 'babaf839c0c0a2ea55acb16dee5bfe7f7ace2bfb' -and $data.phase -ceq 'Prepare' -and $data.status -ceq 'Passed' -and
            $data.marker -ceq 'V8_D11_POSITIVE_OWNER_PREPARATION_PASS'
    })
if ($preparedMatches.Count -ne 1) { throw 'Expected one accepted positive preparation report' }
$preparedPath = $preparedMatches[0].FullName
$prepared = Read-Json $preparedPath
if ($prepared.reportSha256 -cne (Hash $prepared.privateReview)) { throw 'Preparation report hash mismatch' }
$inputs += @($failedRuntime,(Join-Path (Split-Path -Parent $failedRuntime) 'private-review\d11-positive-owner.json'),$preparedPath,$prepared.privateReview)
$ledger = Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-CorrectiveCohort\6630da078ed609a1b899726fe4f553ca5f38720ed309cd7b2acd59e2eb098a10-host-d12-investigation'
$terminalPath = Join-Path $ledger 'terminal.json'
if ((Hash $terminalPath) -cne '510ad1a7dc19a015ceb3262522dd2f9a342f20fecb49fa8c6f57b548edc52c1f') { throw 'Historical terminal changed' }
$terminal = Read-Json $terminalPath
$historicalFailureHash = $terminal.binding.failureValidationSha256
if ($historicalFailureHash -cnotmatch '^[a-f0-9]{64}$') { throw 'Invalid historical failure validation hash' }
$failureRoot = Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-D12RuntimeFailure'
if ($FailureValidation) {
    $selected = Get-Item -LiteralPath $FailureValidation
    if ($selected.PSIsContainer -or $selected.Name -cne 'd12-runtime-failure-validation.json' -or
        !$selected.FullName.StartsWith(([IO.Path]::GetFullPath($failureRoot).TrimEnd('\')+'\'),[StringComparison]::OrdinalIgnoreCase)) {
        throw 'Explicit D12 validation must be a retained runtime failure validation file'
    }
    $failureValidation = $selected.FullName
} else {
    $accepted = @(Get-ChildItem -LiteralPath $failureRoot -Filter 'd12-runtime-failure-validation.json' -Recurse -File |
        Where-Object {
            $data = Read-Json $_.FullName
            $data.commit -ceq $baseline -and $data.status -ceq 'Passed' -and $data.marker -ceq 'V8_D12_RUNTIME_FAILURE_READBACK_PASS' -and (Hash $_.FullName) -ceq $historicalFailureHash
        })
    if ($accepted.Count -ne 1) {
        Write-Host "Matching D12 runtime failure validations: $($accepted.Count)"
        $accepted | Select-Object -ExpandProperty FullName | Write-Host
        throw 'Expected one accepted D12 runtime failure validation; use -FailureValidation to select an exact retained report'
    }
    $failureValidation = $accepted[0].FullName
}
if ((Hash $failureValidation) -cne $historicalFailureHash) { throw 'Wrong exact historical failure validation' }
$failureData = Read-Json $failureValidation
if ($failureData.commit -cne $baseline -or $failureData.status -cne 'Passed' -or
    $failureData.marker -cne 'V8_D12_RUNTIME_FAILURE_READBACK_PASS' -or
    $failureData.bindingSha256 -cnotmatch '^[a-f0-9]{64}$' -or
    $failureData.reportSha256 -cne (Hash $failureData.privateReview)) { throw 'D12 failure validation or report hash mismatch' }
$inputs += @($failureValidation,$failureData.privateReview)
Write-Host "Selected D12 failure validation: $failureValidation"
Write-Host "D12 failure binding: $($failureData.bindingSha256)"
Write-Host "D12 failure report SHA256: $($failureData.reportSha256)"
$ledger = Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-CorrectiveCohort\6630da078ed609a1b899726fe4f553ca5f38720ed309cd7b2acd59e2eb098a10-host-d12-investigation'

if (!(Test-Path -LiteralPath $ledger -PathType Container)) { throw 'Consumed D12 investigation ledger required' }
$claim = Read-Json (Join-Path $ledger 'investigation.claim')
if ($claim.bindingSha256 -cne '7b7c3ebad2467cb8f84e9a1b684dee6bf447d318b81177bb173f71ec3ee27a94' -or
    (Hash (Join-Path $ledger 'investigation.claim')) -cne '55f0694e52d25df451bb7680c00c79054c213dd5241faf8f0936bfbc9ec2e582') { throw 'Wrong consumed D12 claim' }
$d12Root = Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-D12Investigation'
$preparations = @(Get-ChildItem -LiteralPath $d12Root -Filter 'd12-investigation-validation.json' -Recurse -File |
    Where-Object { (Hash $_.FullName) -ceq $claim.preparationValidationSha256 })
if ($preparations.Count -ne 1) { throw 'Expected exact consumed D12 preparation validation' }
$prepPath = $preparations[0].FullName
$prep = Read-Json $prepPath
if ($prep.commit -cne $consumedCommit -or $prep.marker -cne 'V8_D12_INVESTIGATION_PREPARATION_PASS' -or
    $prep.status -cne 'Passed' -or $prep.bindingSha256 -cne $claim.bindingSha256 -or
    $prep.reportSha256 -cne $claim.preparationReportSha256 -or (Hash $prep.privateReview) -cne $claim.preparationReportSha256) {
    throw 'Consumed preparation evidence mismatch'
}
$actual = @(Get-ChildItem -LiteralPath $d12Root -Filter 'd12-investigation-validation.json' -Recurse -File |
    Where-Object {
        $candidate = Read-Json $_.FullName
        $candidate.commit -ceq $consumedCommit -and $candidate.status -ceq 'Passed' -and
            $candidate.marker -ceq 'V8_D12_INVESTIGATION_ESCALATED' -and $candidate.bindingSha256 -ceq $claim.bindingSha256
    })
if ($actual.Count -ne 1) { throw 'Expected exact escalated investigation validation' }
$actualData = Read-Json $actual[0].FullName
if ($actualData.reportSha256 -cne (Hash $actualData.privateReview) -or
    $actualData.reportSha256 -cne (Hash (Join-Path $ledger 'terminal.json'))) { throw 'Escalated private report differs from durable terminal' }
$inputs += @($prepPath,$prep.privateReview,$actual[0].FullName,$actualData.privateReview)
$ledgerEntries = @(Get-ChildItem -LiteralPath $ledger -Force)
if ($ledgerEntries.Count -ne 34 -or @($ledgerEntries | Where-Object { $_.PSIsContainer -or ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) }).Count -ne 0) {
    throw 'Unexpected D12 ledger shape'
}
$inputs += @($ledgerEntries | Select-Object -ExpandProperty FullName)
$successorRoot = Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-D12SuccessorPreparation'
if (!$AcceptedSuccessor) {
    $successorMatches = @(Get-ChildItem -LiteralPath $successorRoot -Filter 'd12-successor-preparation-validation.json' -Recurse -File |
        Where-Object {
            $candidate = Read-Json $_.FullName
            $candidate.commit -ceq $successorCommit -and $candidate.status -ceq 'Passed' -and
                $candidate.marker -ceq 'V8_D12_SUCCESSOR_PREPARATION_PASS'
        })
    if ($successorMatches.Count -ne 1) {
        $successorMatches | Select-Object -ExpandProperty FullName | Write-Host
        throw 'Expected one accepted successor preparation; supply -AcceptedSuccessor if ambiguous'
    }
    $AcceptedSuccessor = $successorMatches[0].FullName
}
$AcceptedSuccessor = (Get-Item -LiteralPath $AcceptedSuccessor).FullName
$priorSuccessor = Read-Json $AcceptedSuccessor
if ($priorSuccessor.commit -cne $successorCommit -or $priorSuccessor.status -cne 'Passed' -or
    $priorSuccessor.marker -cne 'V8_D12_SUCCESSOR_PREPARATION_PASS' -or
    $priorSuccessor.reportSha256 -cne (Hash $priorSuccessor.privateReview)) { throw 'Invalid accepted successor preparation' }
$priorSuccessorReport = Read-Json $priorSuccessor.privateReview
if ($priorSuccessorReport.bindingSha256 -cne $priorSuccessor.bindingSha256 -or
    $priorSuccessorReport.binding.acceptedValidationSha256 -cnotmatch '^[a-f0-9]{64}$') { throw 'Invalid prior successor binding' }
$inputs += @($AcceptedSuccessor,$priorSuccessor.privateReview)
$readbackRoot = Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-D12EscalationReadback'
if (!$AcceptedReadback) {
    $acceptedMatches = @(Get-ChildItem -LiteralPath $readbackRoot -Filter 'd12-escalation-readback-validation.json' -Recurse -File |
        Where-Object {
            $candidate = Read-Json $_.FullName
            $candidate.commit -ceq $readbackCommit -and $candidate.status -ceq 'Passed' -and
                $candidate.marker -ceq 'V8_D12_ESCALATION_READBACK_PASS' -and (Hash $_.FullName) -ceq $priorSuccessorReport.binding.acceptedValidationSha256
        })
    if ($acceptedMatches.Count -ne 1) {
        $acceptedMatches | Select-Object -ExpandProperty FullName | Write-Host
        throw 'Expected one accepted D12.2B readback; supply -AcceptedReadback if ambiguous'
    }
    $AcceptedReadback = $acceptedMatches[0].FullName
}
$AcceptedReadback = (Get-Item -LiteralPath $AcceptedReadback).FullName
if ((Hash $AcceptedReadback) -cne $priorSuccessorReport.binding.acceptedValidationSha256) { throw 'Wrong accepted readback for prior successor' }
$readback = Read-Json $AcceptedReadback
if ($readback.commit -cne $readbackCommit -or $readback.status -cne 'Passed' -or
    $readback.marker -cne 'V8_D12_ESCALATION_READBACK_PASS' -or $readback.consumedBindingSha256 -cne $claim.bindingSha256 -or
    $readback.reportSha256 -cne (Hash $readback.privateReview)) { throw 'Invalid accepted readback' }
$successorLedger = $ledger+'-successor'
$successorClaimPath = Join-Path $successorLedger 'successor-investigation.claim'
$successorTerminalPath = Join-Path $successorLedger 'terminal.json'
$successorClaim = Read-Json $successorClaimPath
$successorTerminal = Read-Json $successorTerminalPath
if ($successorTerminal.commit -cne $actualSuccessorCommit -or $successorTerminal.stage -cne 'ClaimConsumed' -or
    $successorTerminal.passed -ne $false -or $successorTerminal.acceptedRounds -ne 2 -or
    $successorTerminal.bindingSha256 -cne $successorClaim.bindingSha256) { throw 'Wrong consumed successor' }
$actualReport = Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-D12SuccessorActual\692e4f555d9d-1bfd9692eaf5452dba21d61ce37be800\private-review\d12-successor-actual.json'
$isolatedDatabase = Join-Path (Split-Path -Parent $actualReport) 'successor-private-host\codingassistant-v2.db'
if ((Hash $actualReport) -cne (Hash $successorTerminalPath)) { throw 'Actual terminal mismatch' }
$successorFiles = @(Get-ChildItem -LiteralPath $successorLedger -Force)
if ($successorFiles.Count -ne 6 -or @($successorFiles | Where-Object { $_.PSIsContainer -or ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) }).Count -ne 0) { throw 'Unexpected consumed successor ledger shape' }
$adapterMatches = @(Get-ChildItem -LiteralPath (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-D12SuccessorAdapterPreparation') -Filter 'd12-successor-adapter-preparation-validation.json' -Recurse -File |
    Where-Object { (Hash $_.FullName) -ceq $successorClaim.preparationValidationSha256 })
if ($adapterMatches.Count -ne 1) { throw 'Expected exact consumed adapter validation' }
$adapterValidation = $adapterMatches[0].FullName
$adapterData = Read-Json $adapterValidation
if ($adapterData.commit -cne $actualSuccessorCommit -or $adapterData.status -cne 'Passed' -or
    $adapterData.marker -cne 'V8_D12_SUCCESSOR_ADAPTER_PREPARATION_PASS' -or
    $adapterData.bindingSha256 -cne $successorClaim.bindingSha256 -or
    $adapterData.reportSha256 -cne $successorClaim.preparationReportSha256 -or
    (Hash $adapterData.privateReview) -cne $successorClaim.preparationReportSha256) { throw 'Consumed adapter preparation mismatch' }
$adapterReport = Read-Json $adapterData.privateReview
if ($adapterReport.priorValidationSha256 -cne (Hash $AcceptedSuccessor) -or
    $adapterReport.priorReportSha256 -cne $priorSuccessor.reportSha256 -or
    $adapterReport.binding.acceptedValidationSha256 -cne (Hash $AcceptedReadback) -or
    $adapterReport.binding.acceptedReportSha256 -cne $readback.reportSha256) { throw 'Historical successor chain mismatch' }
$inputs += @($actualReport,$isolatedDatabase,$adapterValidation,$adapterData.privateReview)
if ($PrepareContinuation) {
    $acceptedRecoveryCommit = 'e269031f6c3ae7e0b6c85c6b30c8002a4afa3057'
    Git @('merge-base','--is-ancestor',$acceptedRecoveryCommit,$ExpectedCommit) | Out-Host
    if (!$AcceptedRecovery) {
        $matches = @(Get-ChildItem -LiteralPath (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-D12HostBoundRecovery') -Filter 'd12-host-bound-recovery-validation.json' -Recurse -File |
            Where-Object {
                $candidate = Read-Json $_.FullName
                $candidate.commit -ceq $acceptedRecoveryCommit -and $candidate.status -ceq 'Passed' -and
                    $candidate.marker -ceq 'V8_D12_HOST_BOUND_RECOVERY_PASS'
            })
        if ($matches.Count -ne 1) { throw 'Expected one accepted recovery validation; specify -AcceptedRecovery' }
        $AcceptedRecovery = $matches[0].FullName
    }
    $AcceptedRecovery = [IO.Path]::GetFullPath($AcceptedRecovery)
    $acceptedRecoveryData = Read-Json $AcceptedRecovery
    if ($acceptedRecoveryData.commit -cne $acceptedRecoveryCommit -or $acceptedRecoveryData.status -cne 'Passed' -or
        $acceptedRecoveryData.marker -cne 'V8_D12_HOST_BOUND_RECOVERY_PASS' -or
        $acceptedRecoveryData.reportSha256 -cne (Hash $acceptedRecoveryData.privateReview)) { throw 'Invalid accepted recovery' }
    $inputs += @($AcceptedRecovery,$acceptedRecoveryData.privateReview)
} elseif ($AcceptedRecovery) { throw 'AcceptedRecovery requires PrepareContinuation' }
if ($QualifyLiveContinuation -or $InvestigateContinuation -or $ReadbackContinuation) {
    $acceptedAdapterCommit = '14adaa5ee22710f808bb431b5096eca134b3b22e'
    Git @('merge-base','--is-ancestor',$acceptedAdapterCommit,$ExpectedCommit) | Out-Host
    if (!$AcceptedAdapter) {
        $adapterCandidates = @(Get-ChildItem -LiteralPath (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-D12HostBoundRecovery') -Filter 'd12-host-bound-recovery-validation.json' -Recurse -File |
            Where-Object {
                $candidate = Read-Json $_.FullName
                $candidate.commit -ceq $acceptedAdapterCommit -and $candidate.status -ceq 'Passed' -and
                    $candidate.marker -ceq 'V8_D12_CONTINUATION_ADAPTER_PREPARATION_PASS'
            })
        if ($adapterCandidates.Count -ne 1) { throw 'Expected one accepted adapter preparation; specify -AcceptedAdapter' }
        $AcceptedAdapter = $adapterCandidates[0].FullName
    }
    $AcceptedAdapter = [IO.Path]::GetFullPath($AcceptedAdapter)
    $acceptedAdapterData = Read-Json $AcceptedAdapter
    if ($acceptedAdapterData.commit -cne $acceptedAdapterCommit -or $acceptedAdapterData.status -cne 'Passed' -or
        $acceptedAdapterData.marker -cne 'V8_D12_CONTINUATION_ADAPTER_PREPARATION_PASS' -or
        $acceptedAdapterData.reportSha256 -cne (Hash $acceptedAdapterData.privateReview) -or
        $acceptedAdapterData.acceptedRecoverySha256 -cne (Hash $AcceptedRecovery)) { throw 'Invalid accepted continuation adapter' }
    $inputs += @($AcceptedAdapter,$acceptedAdapterData.privateReview)
    $liveLedger = $successorLedger+'-host-bound-continuation'
    if (!$ReadbackContinuation -and (Test-Path -LiteralPath $liveLedger)) { throw 'Live continuation ledger exists; readback only, never replay' }
    if ($ReadbackContinuation) {
        $acceptedLiveCommit = 'e6700a2fa4ed634539aa11a831f4f83b1715880c'
        Git @('merge-base','--is-ancestor',$acceptedLiveCommit,$ExpectedCommit) | Out-Host
        if (!(Test-Path -LiteralPath $liveLedger -PathType Container)) { throw 'Consumed live continuation required' }
        $liveTerminal = Read-Json (Join-Path $liveLedger 'terminal.json')
        $liveClaim = Read-Json (Join-Path $liveLedger 'live.claim')
        if ($liveTerminal.stage -cne 'AwaitingIndependentSemanticReview' -or $liveTerminal.passed -ne $true -or
            $liveTerminal.liveSha256 -cne $liveClaim.liveSha256 -or $liveTerminal.commit -cne $acceptedLiveCommit) { throw 'Wrong consumed continuation' }
        $liveFiles = @(Get-ChildItem -LiteralPath $liveLedger -Force)
        if ($liveFiles.Count -ne 52 -or @($liveFiles | Where-Object { $_.PSIsContainer -or ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) }).Count -ne 0) { throw 'Unexpected consumed continuation ledger shape' }
        $evidenceRoot = Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-D12HostBoundRecovery'
        $candidateFiles = @(Get-ChildItem -LiteralPath $evidenceRoot -Filter 'd12-host-bound-recovery-validation.json' -Recurse -File)
        if (!$LiveValidation) {
            $qualifications = @($candidateFiles | Where-Object { (Hash $_.FullName) -ceq $liveClaim.qualificationHash })
            if ($qualifications.Count -ne 1) { throw 'Expected exact consumed qualification' }
            $LiveValidation = $qualifications[0].FullName
        }
        $LiveValidation = [IO.Path]::GetFullPath($LiveValidation)
        if ((Hash $LiveValidation) -cne $liveClaim.qualificationHash) { throw 'Wrong consumed qualification' }
        $qualificationData = Read-Json $LiveValidation
        if ($qualificationData.commit -cne $acceptedLiveCommit -or $qualificationData.status -cne 'Passed' -or
            $qualificationData.marker -cne 'V8_D12_CONTINUATION_LIVE_QUALIFICATION_PASS' -or
            $qualificationData.liveSha256 -cne $liveClaim.liveSha256 -or
            (Hash $qualificationData.privateReview) -cne $liveClaim.qualificationReportHash -or
            $qualificationData.reportSha256 -cne $liveClaim.qualificationReportHash) { throw 'Invalid consumed qualification' }
        $terminalHash = Hash (Join-Path $liveLedger 'terminal.json')
        if ((LongPathHash (Join-Path $liveLedger 'terminal.json')) -cne $terminalHash) { throw 'Extended-path SHA256 implementation mismatch' }
        Write-Host 'D12 extended-path SHA256 control passed'
        if (!$ActualValidation) {
            $actualCandidates = @($candidateFiles | Where-Object {
                $candidate = Read-Json $_.FullName
                $candidate.commit -ceq $acceptedLiveCommit -and $candidate.status -ceq 'Passed' -and
                    $candidate.marker -ceq 'V8_D12_CONTINUATION_INVESTIGATION_REVIEW_REQUIRED' -and
                    $candidate.liveSha256 -ceq $liveClaim.liveSha256 -and $candidate.reportSha256 -ceq $terminalHash
            })
            if ($actualCandidates.Count -ne 1) { throw 'Expected one accepted actual continuation; specify -ActualValidation' }
            $ActualValidation = $actualCandidates[0].FullName
        }
        $ActualValidation = [IO.Path]::GetFullPath($ActualValidation)
        $actualContinuationData = Read-Json $ActualValidation
        if ($actualContinuationData.commit -cne $acceptedLiveCommit -or $actualContinuationData.status -cne 'Passed' -or
            $actualContinuationData.marker -cne 'V8_D12_CONTINUATION_INVESTIGATION_REVIEW_REQUIRED' -or
            $actualContinuationData.liveSha256 -cne $liveClaim.liveSha256 -or
            $actualContinuationData.reportSha256 -cne $terminalHash -or
            (Hash $actualContinuationData.privateReview) -cne $terminalHash) { throw 'Invalid consumed continuation validation' }
        $actualContinuationDb = Join-Path (Split-Path -Parent $actualContinuationData.privateReview) 'continuation-private-host\codingassistant-v2.db'
        $inputs += @($LiveValidation,$qualificationData.privateReview,$ActualValidation,$actualContinuationData.privateReview,$actualContinuationDb)
        $inputs += @($liveFiles | Select-Object -ExpandProperty FullName)
    }
    if ($InvestigateContinuation) {
        $LiveValidation = [IO.Path]::GetFullPath($LiveValidation)
        $liveData = Read-Json $LiveValidation
        if ($liveData.commit -cne $ExpectedCommit -or $liveData.status -cne 'Passed' -or
            $liveData.marker -cne 'V8_D12_CONTINUATION_LIVE_QUALIFICATION_PASS' -or
            $liveData.reportSha256 -cne (Hash $liveData.privateReview) -or
            $liveData.acceptedAdapterSha256 -cne (Hash $AcceptedAdapter)) { throw 'Invalid live qualification' }
        $liveReport = Read-Json $liveData.privateReview
        if ($liveReport.stage -cne 'AwaitingExactLiveInvestigationAuthorization' -or
            $liveReport.liveSha256 -cne $liveData.liveSha256 -or
            $LiveAuthorization -cne ('AUTHORIZE D12.2C LIVE INVESTIGATION '+$liveData.liveSha256) -or
            $liveReport.liveConfirmation -cne $LiveAuthorization) { throw 'Exact live authorization mismatch' }
        $inputs += @($LiveValidation,$liveData.privateReview)
    }
}
$inputs += @($successorFiles | Select-Object -ExpandProperty FullName)
$inputs += @($AcceptedReadback,$readback.privateReview)
$inputHashes = @{}
foreach ($file in $inputs) { $inputHashes[$file] = Hash $file }
$out = Join-Path (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-D12HostBoundRecovery') ($ExpectedCommit.Substring(0,12)+'-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $out | Out-Null
$report = Join-Path (Join-Path $out 'private-review') 'd12-host-bound-recovery.json'
$state = [ordered]@{commit=$ExpectedCommit; branch=$branch; repository=$root; status='Running'; marker=$null; error=$null; stages=@(); actualInferenceRequested=$false; generatedSourceExecuted=$false; executionEnabled=$false; runtimeQualified=$false; productAccepted=$false}
function SaveState { $state | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $out 'd12-host-bound-recovery-validation.json') -Encoding UTF8 }
function RunStage([string]$Name,[string[]]$Arguments,[string]$Executable = 'dotnet.exe',[string]$WorkingDirectory = $v2) {
    $stdout = Join-Path $out ($Name+'.stdout.txt')
    $stderr = Join-Path $out ($Name+'.stderr.txt')
    $row = [ordered]@{name=$Name; executable=$Executable; workingDirectory=$WorkingDirectory; arguments=$Arguments; exitCode=$null; seconds=$null; stdout=$stdout; stderr=$stderr}
    $state.stages += $row
    $timer = [Diagnostics.Stopwatch]::StartNew()
    Write-Host ">> $Name | $Executable $($Arguments -join ' ')"
    SaveState
    $p = $null
    try {
        $p = Start-Process -FilePath $Executable -ArgumentList $Arguments -WorkingDirectory $WorkingDirectory -NoNewWindow -PassThru -RedirectStandardOutput $stdout -RedirectStandardError $stderr
        $handle = $p.Handle
        while (!$p.WaitForExit(30000)) { Write-Host "$Name elapsed $([Math]::Round($timer.Elapsed.TotalSeconds))s" }
        $row.exitCode = $p.ExitCode
        if ($null -eq $row.exitCode -or $row.exitCode -ne 0) { throw "Stage $Name failed: $($row.exitCode)" }
    } finally {
        if ($null -ne $p) { $p.Dispose() }
        $row.seconds = [Math]::Round($timer.Elapsed.TotalSeconds,2)
        SaveState
        foreach ($file in @($stdout,$stderr)) {
            if (Test-Path -LiteralPath $file) {
                Get-Content -LiteralPath $file -Tail 25 | Write-Host
                if ($row.exitCode -ne 0) {
                    Select-String -LiteralPath $file -Pattern '^\s*failed ', 'Assert\.', 'error [A-Z]+[0-9]+:', 'error WHITESPACE:', 'Exception:' -Context 0,6 |
                        Select-Object -First 20 | ForEach-Object { Write-Host $_.ToString() }
                }
            }
        }
        Write-Host "$Name elapsed $($row.seconds)s | exit $($row.exitCode)"
    }
}

$oldReuse = [Environment]::GetEnvironmentVariable('MSBUILDDISABLENODEREUSE','Process')
Write-Host "Repository: $root | branch: $branch | commit: $ExpectedCommit"
Write-Host "Origin: $(Git @('remote','get-url','origin'))"
$mode = if ($ReadbackContinuation) { 'Model-free consumed continuation readback' } elseif ($InvestigateContinuation) { 'Authorized live investigation' } elseif ($QualifyLiveContinuation) { 'Model-free live qualification' } else { 'Model-free host-bound recovery' }
Write-Host "$mode | evidence directory: $out"
SaveState
try {
    $env:MSBUILDDISABLENODEREUSE = '1'
    RunStage 'format' @('format','CodingAssistant.slnx','--verify-no-changes')
    RunStage 'build' @('build','CodingAssistant.slnx')
    RunStage 'escalation-controls' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','D12_2B_model_free_context_and_adjudication_controls','--output','Detailed','--no-progress','--no-ansi')
    if (!(Select-String -LiteralPath (Join-Path $out 'escalation-controls.stdout.txt') -Pattern '^\s*passed .*\.D12_2B_model_free_context_and_adjudication_controls(?:\s*\(|\()' -Quiet)) { throw 'Missing explicit model-free controls pass' }
    RunStage 'successor-controls' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','D12_2B_successor_coordinator_model_free_controls','--output','Detailed','--no-progress','--no-ansi')
    if (!(Select-String -LiteralPath (Join-Path $out 'successor-controls.stdout.txt') -Pattern '^\s*passed .*\.D12_2B_successor_coordinator_model_free_controls(?:\s*\(|\()' -Quiet)) { throw 'Missing explicit successor controls pass' }
    RunStage 'persistent-receipt-controls' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','D12_2B_persistent_receipt_controls','--output','Detailed','--no-progress','--no-ansi')
    if (!(Select-String -LiteralPath (Join-Path $out 'persistent-receipt-controls.stdout.txt') -Pattern '^\s*passed .*\.D12_2B_persistent_receipt_controls(?:\s*\(|\()' -Quiet)) { throw 'Missing explicit persistent receipt controls pass' }
    RunStage 'host-bound-controls' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','D12_2C_host_bound_recovery_controls','--output','Detailed','--no-progress','--no-ansi')
    if (!(Select-String -LiteralPath (Join-Path $out 'host-bound-controls.stdout.txt') -Pattern '^\s*passed .*\.D12_2C_host_bound_recovery_controls(?:\s*\(|\()' -Quiet)) { throw 'Missing explicit host-bound controls pass' }
    if ($PrepareContinuation) {
        RunStage 'receipt-bound-continuation-controls' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','D12_2C_receipt_bound_continuation_controls','--output','Detailed','--no-progress','--no-ansi')
        if (!(Select-String -LiteralPath (Join-Path $out 'receipt-bound-continuation-controls.stdout.txt') -Pattern '^\s*passed .*\.D12_2C_receipt_bound_continuation_controls(?:\s*\(|\()' -Quiet)) { throw 'Missing explicit continuation controls pass' }
    }
    RunStage 'backend' @('test','--solution','CodingAssistant.slnx','--no-build','--output','Detailed','--no-progress','--no-ansi')
    RunStage 'ef' @('ef','migrations','has-pending-model-changes','--project','src\CodingAssistant.Infrastructure','--startup-project','src\CodingAssistant.Infrastructure','--no-build')
    $values = @{
        CA_V8_D12_2B_READBACK = '1'
        CA_V8_D12C_RECOVERY = '1'
        CA_V8_D12C_ACTUAL_REPORT = $actualReport
        CA_V8_D12C_ADAPTER_VALIDATION = $adapterValidation
        CA_V8_D11_RETAINED_COMMISSION_VALIDATION = $commission
        CA_V8_D11_RETAINED_PREVIEW_VALIDATION = $preview
        CA_V8_D11_PREPARATION_EVIDENCE = $D11PreparationEvidence
        CA_V8_D11_QA_VALIDATION = $qa
        CA_V8_D11_INTEGRATION_VALIDATION = $integration
        CA_V8_D12_FAILURE_VALIDATION = $failureValidation
        CA_V8_D12_2B_PREPARATION_VALIDATION = $prepPath
        CA_V8_D12_2B_REPORT = $report
        CA_V8_REPO = $root
        CA_V8_COMMIT = $ExpectedCommit
    }
    if ($PrepareContinuation) { $values['CA_V8_D12C_ACCEPTED_RECOVERY'] = $AcceptedRecovery }
    if ($QualifyLiveContinuation -or $InvestigateContinuation -or $ReadbackContinuation) {
        $values['CA_V8_D12C_ACCEPTED_ADAPTER'] = $AcceptedAdapter
        $values['CA_V8_D12C_LIVE_PHASE'] = if ($ReadbackContinuation) { 'Readback' } elseif ($InvestigateContinuation) { 'Investigate' } else { 'Qualify' }
    }
    if ($ReadbackContinuation) {
        $values['CA_V8_D12C_LIVE_VALIDATION'] = $LiveValidation
        $values['CA_V8_D12C_ACTUAL_VALIDATION'] = $ActualValidation
    }
    if ($InvestigateContinuation) {
        $values['CA_V8_D12C_LIVE_VALIDATION'] = $LiveValidation
        $values['CA_V8_D12C_LIVE_AUTHORIZATION'] = $LiveAuthorization
    }
    try {
        foreach ($key in $values.Keys) { [Environment]::SetEnvironmentVariable($key,$values[$key],'Process') }
        RunStage 'owner-host-bound-recovery' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','D12_2B_owner_consumed_investigation_readback','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        foreach ($key in $values.Keys) { [Environment]::SetEnvironmentVariable($key,$null,'Process') }
    }
    if (!(Select-String -LiteralPath (Join-Path $out 'owner-host-bound-recovery.stdout.txt') -Pattern '^\s*passed .*\.D12_2B_owner_consumed_investigation_readback(?:\s*\(|\()' -Quiet)) { throw 'Missing explicit owner readback pass' }
    $data = Read-Json $report
    if ($ReadbackContinuation) {
        if ($data.commit -cne $ExpectedCommit -or $data.passed -ne $true -or
            $data.stage -cne 'AwaitingIndependentSemanticAdjudication' -or
            $data.liveSha256 -cne $liveClaim.liveSha256 -or $data.actualReportSha256 -cne $terminalHash -or
            $data.actualValidationSha256 -cne (Hash $ActualValidation) -or
            $data.actualDatabaseSha256 -cne (Hash $actualContinuationDb) -or
            $data.acceptedRounds -ne 16 -or $data.protocolAcceptedRounds -ne $liveTerminal.protocolAcceptedRounds -or
            $data.resolvedRounds -ne 0 -or $data.reviewPacketSha256 -cne (Hash $data.reviewPacket)) { throw 'Invalid independent readback report' }
        foreach ($flag in @('actualInferenceRequested','generatedSourceExecuted','repairAuthorized','executionEnabled','runtimeQualified','productAccepted')) {
            if ($data.$flag -ne $false) { throw "Unexpected authority flag: $flag" }
        }
        foreach ($file in $inputs) { if ((Hash $file) -cne $inputHashes[$file]) { throw 'Historical evidence changed' } }
        Guard
        $state['liveSha256'] = $data.liveSha256
        $state['privateReview'] = $report
        $state['reportSha256'] = Hash $report
        $state['reviewPacket'] = $data.reviewPacket
        $state['reviewPacketSha256'] = $data.reviewPacketSha256
        $state.marker = 'V8_D12_CONTINUATION_EVIDENCE_READBACK_PASS'
        $state.status = 'Passed'
        SaveState
        Write-Host $state.marker -ForegroundColor Green
        Write-Host "Private report: $report"
        $data | Select-Object stage,liveSha256,acceptedRounds,protocolAcceptedRounds,resolvedRounds,reviewPacket,reviewPacketSha256,actualInferenceRequested,executionEnabled | Format-List
        return
    }
    if ($QualifyLiveContinuation -or $InvestigateContinuation) {
        $expectedLiveStage = if ($InvestigateContinuation) { 'AwaitingIndependentSemanticReview' } else { 'AwaitingExactLiveInvestigationAuthorization' }
        if ($data.commit -cne $ExpectedCommit -or $data.passed -ne $true -or $data.stage -cne $expectedLiveStage -or
            $data.liveSha256 -cnotmatch '^[a-f0-9]{64}$' -or
            $data.live.preparationValidationSha256 -cne (Hash $AcceptedAdapter) -or
            $data.live.preparationReportSha256 -cne $acceptedAdapterData.reportSha256) { throw 'Invalid live continuation report' }
        foreach ($flag in @('generatedSourceExecuted','repairAuthorized','executionEnabled','runtimeQualified','productAccepted')) {
            if ($data.$flag -ne $false) { throw "Unexpected authority flag: $flag" }
        }
        if ($InvestigateContinuation) {
            if ($data.actualInferenceRequested -ne $true -or $data.acceptedRounds -ne 16 -or
                $data.adjudicatedRounds -ne 16 -or $data.independentReviewRequired -ne $true -or
                $data.liveSha256 -cne $liveData.liveSha256 -or
                (Hash $report) -cne (Hash (Join-Path $liveLedger 'terminal.json'))) { throw 'Incomplete live investigation' }
            $state.actualInferenceRequested = $true
        } else {
            if ($data.actualInferenceRequested -ne $false -or $data.maximumRounds -ne 16 -or
                $data.liveConfirmation -cne ('AUTHORIZE D12.2C LIVE INVESTIGATION '+$data.liveSha256) -or
                (Test-Path -LiteralPath $liveLedger)) { throw 'Invalid live qualification' }
        }
        foreach ($file in $inputs) { if ((Hash $file) -cne $inputHashes[$file]) { throw 'Historical evidence changed' } }
        Guard
        $state['liveSha256'] = $data.liveSha256
        $state['acceptedAdapterSha256'] = Hash $AcceptedAdapter
        $state['privateReview'] = $report
        $state['reportSha256'] = Hash $report
        $state.marker = if ($InvestigateContinuation) { 'V8_D12_CONTINUATION_INVESTIGATION_REVIEW_REQUIRED' } else { 'V8_D12_CONTINUATION_LIVE_QUALIFICATION_PASS' }
        $state.status = 'Passed'
        SaveState
        Write-Host $state.marker -ForegroundColor Green
        Write-Host "Private report: $report"
        Write-Host "Validation: $(Join-Path $out 'd12-host-bound-recovery-validation.json')"
        $data | Select-Object stage,liveSha256,liveConfirmation,maximumRounds,acceptedRounds,protocolAcceptedRounds,actualInferenceRequested,executionEnabled | Format-List
        return
    }
    $expectedStage = if ($PrepareContinuation) { 'AwaitingSeparateLiveEntryAndAuthorization' } else { 'AwaitingSeparateContinuationAdapterAndAuthorization' }
    if ($data.commit -cne $ExpectedCommit -or $data.passed -ne $true -or
        $data.stage -cne $expectedStage -or
        $data.consumedBindingSha256 -cne $successorClaim.bindingSha256 -or
        $data.contextSha256 -cne $readback.contextSha256 -or
        $data.historicalDecisions.Count -ne 2 -or
        @($data.historicalDecisions | Where-Object { $_.transportAccepted -eq $true }).Count -ne 2 -or
        @($data.historicalDecisions | Where-Object { $_.protocolAccepted -eq $true }).Count -ne 1 -or
        @($data.historicalDecisions | Where-Object { $_.resolved -eq $true }).Count -ne 0 -or
        $data.maximumRounds -ne 16 -or $data.continuation.unresolved.Count -ne 16 -or
        $data.continuationSha256 -cnotmatch '^[a-f0-9]{64}$' -or
        $data.continuationConfirmation -cne ('AUTHORIZE D12.2C CONTINUATION '+$data.continuationSha256)) { throw 'Incomplete host-bound recovery' }
    if ($PrepareContinuation) {
        if ($data.adapterSha256 -cnotmatch '^[a-f0-9]{64}$' -or
            $data.adapterConfirmation -cne ('AUTHORIZE D12.2C RECEIPT-BOUND CONTINUATION '+$data.adapterSha256) -or
            $data.adapter.acceptedValidationSha256 -cne (Hash $AcceptedRecovery) -or
            $data.adapter.acceptedReportSha256 -cne $acceptedRecoveryData.reportSha256) { throw 'Invalid continuation adapter preparation' }
        $state['adapterSha256'] = $data.adapterSha256
        $state['acceptedRecoverySha256'] = Hash $AcceptedRecovery
    }
    foreach ($flag in @('actualInferenceRequested','generatedSourceExecuted','repairAuthorized','executionEnabled','runtimeQualified','productAccepted')) {
        if ($data.$flag -ne $false) { throw "Unexpected authority flag: $flag" }
    }
    foreach ($file in $inputs) { if ((Hash $file) -cne $inputHashes[$file]) { throw 'Historical evidence changed' } }
    Guard
    $state['bindingSha256'] = $data.continuationSha256
    $state['consumedBindingSha256'] = $data.consumedBindingSha256
    $state['ledgerSha256'] = $data.ledgerSha256
    $state['contextSha256'] = $data.contextSha256
    $state['privateReview'] = $report
    $state['reportSha256'] = Hash $report
    $state.marker = if ($PrepareContinuation) { 'V8_D12_CONTINUATION_ADAPTER_PREPARATION_PASS' } else { 'V8_D12_HOST_BOUND_RECOVERY_PASS' }
    $state.status = 'Passed'
    SaveState
    Write-Host $state.marker -ForegroundColor Green
    Write-Host "Private report: $report"
    $data | Select-Object stage,continuationSha256,adapterSha256,maximumRounds,actualInferenceRequested,repairAuthorized,executionEnabled | Format-List
} catch {
    $state.status = 'Failed'
    $state.marker = if ($ReadbackContinuation) { 'V8_D12_CONTINUATION_EVIDENCE_READBACK_FAIL' } elseif ($InvestigateContinuation) { 'V8_D12_CONTINUATION_INVESTIGATION_STOPPED' } elseif ($QualifyLiveContinuation) { 'V8_D12_CONTINUATION_LIVE_QUALIFICATION_FAIL' } elseif ($PrepareContinuation) { 'V8_D12_CONTINUATION_ADAPTER_PREPARATION_FAIL' } else { 'V8_D12_HOST_BOUND_RECOVERY_FAIL' }
    if ($InvestigateContinuation -and (Test-Path -LiteralPath (Join-Path $liveLedger 'live.claim'))) {
        $state['claimConsumed'] = $true
        $state['liveLedger'] = $liveLedger
        $state['actualInferenceRequested'] = $null
        if (Test-Path -LiteralPath $report) {
            $terminal = Read-Json $report
            $state['actualInferenceRequested'] = $terminal.actualInferenceRequested
            $state['privateReview'] = $report
            $state['reportSha256'] = Hash $report
        }
    }
    $state.error = $_.Exception.Message
    SaveState
    Write-Host $state.marker -ForegroundColor Red
    throw
} finally {
    [Environment]::SetEnvironmentVariable('MSBUILDDISABLENODEREUSE',$oldReuse,'Process')
    Write-Host "Evidence directory: $out"
}

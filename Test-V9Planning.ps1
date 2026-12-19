# V9.2/3 connected workflow and combined V9.4/5 engineering schema gate.
# No generated-source execution, production activation, Ollama calls, or cloud inference.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
    [string]$ResumeEvidence
)
$ErrorActionPreference = 'Stop'
$v2 = $PSScriptRoot
$root = Split-Path -Parent $v2
$branch = 'feature/v9-product-frontend'
$web = Join-Path $v2 'src\CodingAssistant.Web'

function Git([string[]]$Arguments) {
    $result = & git.exe -C $root @Arguments
    if ($LASTEXITCODE -ne 0) { throw "Git failed: $Arguments" }
    $result
}
function Guard {
    if ((Git @('remote','get-url','origin')) -notmatch '^(https://github\.com/|git@github\.com:|ssh://git@github\.com/)dvdhtzr/CodingAssistant(?:\.git)?/?$') { throw 'Wrong origin' }
    if ((Git @('rev-parse','HEAD')) -cne $ExpectedCommit) { throw 'HEAD mismatch' }
    if ((Git @('branch','--show-current')) -cne $branch) { throw 'Branch mismatch' }
    if (Git @('status','--porcelain','--untracked-files=all')) { throw 'Dirty worktree' }
}
if ($env:OS -ne 'Windows_NT') { throw 'Owner Windows required' }
$expectedRoot = Join-Path $env:USERPROFILE 'source\repos\CodingAssistant'
if ([IO.Path]::GetFullPath($root) -ine [IO.Path]::GetFullPath($expectedRoot)) { throw 'Use consolidated checkout' }
if ([IO.Path]::GetFullPath((Git @('rev-parse','--show-toplevel')).Replace('/','\')) -ine [IO.Path]::GetFullPath($root)) { throw 'Git root mismatch' }
Guard
Git @('fetch','origin',$branch) | Out-Host
if ((Git @('rev-parse','FETCH_HEAD')) -cne $ExpectedCommit) { throw 'Remote branch mismatch' }
$unexpected = @(Get-ChildItem Env: | Where-Object {
    $_.Name -match '^CodingAssistant(__|:)' -or $_.Name -eq 'CA_V9_SCHEMA_OUTPUT' -or
    ($_.Name -match '^CA_' -and $_.Value -eq '1')
})
if ($unexpected.Count -gt 0) { throw "Unset explicit configuration/qualification overrides before isolated contract capture: $($unexpected.Name -join ', ')" }

$out = Join-Path (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V9Planning') ($ExpectedCommit.Substring(0,12)+'-'+[Guid]::NewGuid().ToString('N'))
if ([IO.Path]::GetFullPath($out).StartsWith([IO.Path]::GetFullPath($root)+'\',[StringComparison]::OrdinalIgnoreCase)) { throw 'Evidence must be outside repository' }
New-Item -ItemType Directory -Path $out | Out-Null
$statePath = Join-Path $out 'v9-planning-evidence.json'
$state = [ordered]@{commit=$ExpectedCommit; branch=$branch; status='Running'; marker=$null; error=$null; stages=@(); files=@(); actualInferenceRequested=$false; generatedSourceExecuted=$false; executionEnabled=$false; protectedCaptureEnabled=$false; fixture='Isolated in-memory TestHost with fresh temporary private storage'}
function Hash([string]$Path) { (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant() }
function SaveState { $state | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $statePath -Encoding UTF8 }
function RunStage([string]$Name,[string]$Executable,[string[]]$Arguments,[string]$WorkingDirectory=$v2) {
    $stdout=Join-Path $out ($Name+'.stdout.txt')
    $stderr=Join-Path $out ($Name+'.stderr.txt')
    $row=[ordered]@{name=$Name; executable=$Executable; arguments=$Arguments; exitCode=$null; stdoutSha256=$null; stderrSha256=$null}
    $state.stages += $row
    SaveState
    Write-Host ">> $Name"
    $quoted = @($Arguments | ForEach-Object {
        if ($_ -match '"') { throw 'Unexpected quoted argument' }
        if ($_ -match '\s') { '"'+$_+'"' } else { $_ }
    })
    $p=$null
    try {
        $p=Start-Process -FilePath $Executable -ArgumentList $quoted -WorkingDirectory $WorkingDirectory -NoNewWindow -PassThru -RedirectStandardOutput $stdout -RedirectStandardError $stderr
        $handle=$p.Handle
        while (!$p.WaitForExit(30000)) { Write-Host "$Name still running locally" }
        $row.exitCode=$p.ExitCode
        if ($null -eq $row.exitCode -or $row.exitCode -ne 0) { throw "Stage $Name failed: $($row.exitCode)" }
    } finally {
        if ($null -ne $p) { $p.Dispose() }
        if (Test-Path -LiteralPath $stdout) { $row.stdoutSha256=Hash $stdout; Get-Content -LiteralPath $stdout -Tail 35 | Write-Host }
        if (Test-Path -LiteralPath $stderr) { $row.stderrSha256=Hash $stderr; Get-Content -LiteralPath $stderr -Tail 35 | Write-Host }
        SaveState
    }
}

$core=Join-Path $out 'core.openapi.json'
$optional=Join-Path $out 'optional.openapi.json'
$types=Join-Path $out 'product.generated.ts'
$report=Join-Path $out 'operation-inventory.json'
$repeatTypes=Join-Path $out 'product.generated.repeat.ts'
$repeatReport=Join-Path $out 'operation-inventory.repeat.json'
$generator=Join-Path $web 'scripts\generate-product-contract.mjs'
$nextGenerator=Join-Path $web 'scripts\generate-next-contract.mjs'
$nextTypes=Join-Path $out 'next.generated.ts'
$nextRepeat=Join-Path $out 'next.generated.repeat.ts'
$retainedCore=Join-Path $web 'src\product\generated\product.generated.ts'
$retainedNext=Join-Path $web 'src\product\generated\next.generated.ts'
$engineeringGenerator=Join-Path $web 'scripts\generate-engineering-contract.mjs'
$engineeringTypes=Join-Path $out 'engineering.generated.ts'
$engineeringRepeat=Join-Path $out 'engineering.generated.repeat.ts'

Write-Host "Evidence directory: $out"
SaveState
try {
    # These tests use only fresh isolated fixture state, not the owner's V1/V2 databases.
    $env:CA_V9_SCHEMA_OUTPUT=$out
    try {
        RunStage 'host-schema' 'dotnet.exe' @('test','--project','tests/CodingAssistant.Host.Tests','--filter-class','CodingAssistant.Host.Tests.V9ProductContractTests','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        Remove-Item Env:CA_V9_SCHEMA_OUTPUT -ErrorAction SilentlyContinue
    }
    foreach ($path in @($core,$optional)) {
        if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "Host did not generate $path" }
    }
    RunStage 'generator-tests' 'node.exe' @('--test','tests/product-contract.test.mjs') $web
    RunStage 'generate' 'node.exe' @($generator,$core,$optional,$types,$report) $web
    RunStage 'regenerate' 'node.exe' @($generator,$core,$optional,$repeatTypes,$repeatReport) $web
    if ((Hash $types) -cne (Hash $repeatTypes) -or (Hash $report) -cne (Hash $repeatReport)) { throw 'Generated schema drift' }

    # The accepted retained artifact must match fresh generation. Normalize only checkout CRLF.
    $retainedText=[IO.File]::ReadAllText($retainedCore).Replace("`r`n","`n")
    $generatedText=[IO.File]::ReadAllText($types)
    if ($retainedText -cne $generatedText) { throw 'Accepted core generated contract changed' }
    RunStage 'generate-next' 'node.exe' @($nextGenerator,$core,$optional,$nextTypes) $web
    RunStage 'regenerate-next' 'node.exe' @($nextGenerator,$core,$optional,$nextRepeat) $web
    if ((Hash $nextTypes) -cne (Hash $nextRepeat)) { throw 'Next generated schema drift' }

    $retainedNextText=[IO.File]::ReadAllText($retainedNext).Replace("`r`n","`n")
    if ($retainedNextText -cne [IO.File]::ReadAllText($nextTypes)) { throw 'Accepted discovery/planning contract changed' }
    RunStage 'generate-engineering' 'node.exe' @($engineeringGenerator,$core,$optional,$engineeringTypes) $web
    RunStage 'regenerate-engineering' 'node.exe' @($engineeringGenerator,$core,$optional,$engineeringRepeat) $web
    if ((Hash $engineeringTypes) -cne (Hash $engineeringRepeat)) { throw 'Engineering generated schema drift' }

    # The existing exact-pinned TypeScript compiler is sufficient; no new dependency.
    $compiler=Join-Path $web 'node_modules\typescript\bin\tsc'
    $compilerPackage=Join-Path $web 'node_modules\typescript\package.json'
    $package=Get-Content -LiteralPath (Join-Path $web 'package.json') -Raw | ConvertFrom-Json
    $installedVersion = if (Test-Path -LiteralPath $compilerPackage) {
        (Get-Content -LiteralPath $compilerPackage -Raw | ConvertFrom-Json).version
    } else { '' }
    if (!(Test-Path -LiteralPath $compiler) -or $installedVersion -cne $package.devDependencies.typescript) {
        RunStage 'locked-install' 'cmd.exe' @('/d','/c','npm.cmd','ci','--ignore-scripts') $web
    }
    if (!(Test-Path -LiteralPath $compilerPackage) -or
        (Get-Content -LiteralPath $compilerPackage -Raw | ConvertFrom-Json).version -cne $package.devDependencies.typescript) {
        throw 'Locked TypeScript compiler version mismatch'
    }
    RunStage 'generated-typecheck' 'node.exe' @($compiler,'--noEmit','--strict','--skipLibCheck','--target','ES2022','--module','ESNext','--moduleResolution','Bundler',$types) $web

    RunStage 'next-generated-typecheck' 'node.exe' @($compiler,'--noEmit','--strict','--skipLibCheck','--target','ES2022','--module','ESNext','--moduleResolution','Bundler',$nextTypes) $web

    RunStage 'engineering-generated-typecheck' 'node.exe' @($compiler,'--noEmit','--strict','--skipLibCheck','--target','ES2022','--module','ESNext','--moduleResolution','Bundler',$engineeringTypes) $web

    # Existing model-free Host contract regressions for newly connected workspaces.
    # Retain V9.1 shell/CRUD/Observatory/Activity evidence; broad re-run at V9.7.
    # Reuse only exact-source Host results from the prior run. Schemas are recaptured.
    $reused=@()
    if ($ResumeEvidence) {
        $oldCommit='ea10f3d231ab01aa0a280bb9029871e18f564747'
        $delta=@(Git @('diff','--name-only',$oldCommit,$ExpectedCommit))
        if ($delta.Count -ne 1 -or $delta[0] -cne 'v2/Test-V9Planning.ps1') { throw 'Resume requires runner-only correction' }
        $prior=[IO.Path]::GetFullPath($ResumeEvidence)
        $priorRoot=Join-Path $env:LOCALAPPDATA 'CodingAssistant-V9Planning'
        if ((Split-Path -Parent $prior) -ine $priorRoot -or (Split-Path -Leaf $prior) -cnotmatch '^ea10f3d231ab-[a-f0-9]{32}$') { throw 'Wrong prior evidence directory' }
        $manifest=Join-Path $prior 'v9-planning-evidence.json'
        $old=Get-Content -LiteralPath $manifest -Raw | ConvertFrom-Json
        if ($old.commit -cne $oldCommit -or $old.branch -cne $branch -or $old.marker -cne 'V9_PLANNING_FAIL' -or
            $old.status -cne 'Failed' -or $old.actualInferenceRequested -ne $false -or $old.generatedSourceExecuted -ne $false -or
            $old.executionEnabled -ne $false -or $old.protectedCaptureEnabled -ne $false) { throw 'Prior evidence mismatch' }
        $last=@($old.stages)[-1]
        if ($last.name -cne 'host-CollaborationWorkflowTests' -or $last.exitCode -ne 8) { throw 'Wrong prior failure' }
        Copy-Item -LiteralPath $manifest -Destination (Join-Path $out 'prior-v9-planning-evidence.json')
        foreach ($row in $old.stages) {
            if ($row.name -cnotmatch '^[A-Za-z0-9-]+$') { throw 'Invalid prior stage name' }
            foreach ($stream in @('stdout','stderr')) {
                $name=$row.name+'.'+$stream+'.txt'
                $file=Join-Path $prior $name
                $property=$stream+'Sha256'
                if ($row.$property -cnotmatch '^[a-f0-9]{64}$' -or (Hash $file) -cne $row.$property) { throw "Prior log mismatch: $name" }
                Copy-Item -LiteralPath $file -Destination (Join-Path $out ('prior-'+$name))
            }
        }
        foreach ($class in @('DiscoveryEndpointTests','PlanningEndpointTests','DelegationEndpointTests')) {
            $name='host-'+$class
            $rows=@($old.stages | Where-Object { $_.name -ceq $name })
            if ($rows.Count -ne 1 -or $null -eq $rows[0].exitCode -or $rows[0].exitCode -ne 0) { throw "Prior stage not passed: $name" }
            $row=$rows[0]
            $argsExpected=@('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter-class',('CodingAssistant.Host.Tests.'+$class),'--output','Detailed','--no-progress','--no-ansi')
            if ($row.executable -cne 'dotnet.exe' -or ($row.arguments -join '|') -cne ($argsExpected -join '|')) { throw "Prior selector mismatch: $name" }
            $log=Get-Content -LiteralPath (Join-Path $prior ($name+'.stdout.txt')) -Raw
            if ($log -notmatch '(?m)^\s*succeeded:\s*[1-9][0-9]*\s*$' -or $log -notmatch '(?m)^\s*failed:\s*0\s*$' -or $log -notmatch '(?m)^\s*skipped:\s*0\s*$') { throw "Prior counts not accepted: $name" }
            foreach ($stream in @('stdout','stderr')) {
                $fileName=$name+'.'+$stream+'.txt'
                Copy-Item -LiteralPath (Join-Path $prior $fileName) -Destination (Join-Path $out $fileName)
            }
            $reused+=@($row)
        }
        $state['reusedEvidence']=[ordered]@{commit=$oldCommit; manifestSha256=(Hash $manifest); stages=@($reused | ForEach-Object name); sourceUnchanged=$true}
        SaveState
    }
    foreach ($class in @('DiscoveryEndpointTests','PlanningEndpointTests','DelegationEndpointTests')) {
        $name='host-'+$class
        $saved=@($reused | Where-Object { $_.name -ceq $name })
        if ($saved.Count -eq 1) {
            $state.stages+=@($saved[0])
            SaveState
            Write-Host ">> $name (retained exact-source PASS)"
        } else {
            RunStage $name 'dotnet.exe' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter-class',('CodingAssistant.Host.Tests.'+$class),'--output','Detailed','--no-progress','--no-ansi')
        }
    }
    $workflowMethods=@(
        'CodingAssistant.Host.Tests.VerificationScopeTests.Collaboration_preview_admission_is_exact_idempotent_and_does_not_dispatch',
        'CodingAssistant.Host.Tests.VerificationScopeTests.Collaboration_restart_requires_exact_resume_and_revocation_still_allows_stop',
        'CodingAssistant.Host.Tests.VerificationScopeTests.Collaboration_refuses_tampered_delegation_operations_without_a_new_approval_digest',
        'CodingAssistant.Host.Tests.VerificationScopeTests.Communication_requires_exact_accepted_reply_and_has_durable_filtered_readback_without_authority',
        'CodingAssistant.Host.Tests.VerificationScopeTests.Late_communication_is_rejected_after_interruption_and_resume_even_with_accepted_lease',
        'CodingAssistant.Host.Tests.VerificationScopeTests.Lead_review_runs_through_real_job_pipeline_and_persists_exact_lease_bound_assessment',
        'CodingAssistant.Host.Tests.VerificationScopeTests.Lead_review_rejects_wrong_source_and_missing_lineage_before_admission',
        'CodingAssistant.Host.Tests.VerificationScopeTests.Lead_review_cancellation_is_durable_and_duplicate_admission_is_refused',
        'CodingAssistant.Host.Tests.VerificationScopeTests.Lead_review_startup_interrupts_unscheduled_admission_without_replaying_it',
        'CodingAssistant.Host.Tests.VerificationScopeTests.Lead_review_history_is_not_current_after_source_lineage_changes',
        'CodingAssistant.Host.Tests.VerificationScopeTests.Lead_review_refuses_report_without_matching_inference_lease',
        'CodingAssistant.Host.Tests.VerificationScopeTests.Lead_review_requires_an_independent_report_for_every_saved_file',
        'CodingAssistant.Host.Tests.VerificationScopeTests.Invalid_reviewer_responses_leave_no_accepted_review',
        'CodingAssistant.Host.Tests.VerificationScopeTests.Qa_and_Lead_share_the_ledger_but_cannot_read_or_cancel_each_others_reviews',
        'CodingAssistant.Host.Tests.VerificationScopeTests.Qa_finding_and_positive_indicator_are_static_criterion_evidence_not_verification',
        'CodingAssistant.Host.Tests.VerificationScopeTests.Qa_admission_and_cancellation_use_the_shared_active_review_fence',
        'CodingAssistant.Host.Tests.VerificationScopeTests.Qa_startup_interrupts_unscheduled_review_without_replay',
        'CodingAssistant.Host.Tests.VerificationScopeTests.Qa_review_history_is_not_current_when_its_exact_model_receipt_is_lost'
    )
    $workflowArgs=@('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter-method') + $workflowMethods + @('--output','Detailed','--no-progress','--no-ansi')
    RunStage 'host-VerificationScopeWorkflows' 'dotnet.exe' $workflowArgs
    $workflowLog=Get-Content -LiteralPath (Join-Path $out 'host-VerificationScopeWorkflows.stdout.txt') -Raw
    if ($workflowLog -notmatch '(?m)^\s*total:\s*18\s*$' -or $workflowLog -notmatch '(?m)^\s*succeeded:\s*18\s*$' -or
        $workflowLog -notmatch '(?m)^\s*failed:\s*0\s*$' -or $workflowLog -notmatch '(?m)^\s*skipped:\s*0\s*$') { throw 'All 18 workflow tests must execute and pass' }
    RunStage 'frontend-unit' 'cmd.exe' @('/d','/c','npm.cmd','test') $web
    RunStage 'frontend-build' 'cmd.exe' @('/d','/c','npm.cmd','run','build') $web
    RunStage 'product-browser' 'node.exe' @('--test','--test-concurrency=1','tests/product.browser.test.mjs') $web

    Guard
    $artifacts=@($core,$optional,$types,$report,$repeatTypes,$repeatReport,$nextTypes,$nextRepeat,$engineeringTypes,$engineeringRepeat)
    $artifacts+=@(Get-ChildItem -LiteralPath $out -File | Where-Object { $_.Name -like '*.stdout.txt' -or $_.Name -like '*.stderr.txt' -or $_.Name -eq 'prior-v9-planning-evidence.json' } | ForEach-Object FullName)
    foreach ($path in $artifacts) {
        $state.files += [ordered]@{name=(Split-Path -Leaf $path); sha256=(Hash $path); bytes=(Get-Item -LiteralPath $path).Length}
    }
    $state.status='Passed'
    $state.marker='V9_PLANNING_PASS_PENDING_READBACK'
    SaveState
    $zip=Join-Path $out 'V9-Planning.zip'
    $bundle=@($artifacts)+@($statePath)
    Compress-Archive -LiteralPath $bundle -DestinationPath $zip
    Write-Host ""
    Write-Host "=========================================" -ForegroundColor Green
    Write-Host "$($state.marker): $ExpectedCommit" -ForegroundColor Green
    Write-Host "Evidence ZIP: $zip"
    Write-Host "ZIP SHA256: $(Hash $zip)"
    Write-Host "No formal V9 product acceptance or live-model qualification claimed."
    Write-Host "=========================================" -ForegroundColor Green
} catch {
    $state.status='Failed'
    $state.marker='V9_PLANNING_FAIL'
    $state.error=$_.Exception.Message
    SaveState
    Write-Host "$($state.marker): $ExpectedCommit" -ForegroundColor Red
    Write-Host "Evidence directory: $out"
    throw
}

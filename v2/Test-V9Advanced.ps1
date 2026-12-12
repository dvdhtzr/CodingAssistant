# V9 advanced engineering and optional capability contract checkpoint.
# No generated-source execution, production activation, Ollama calls, or cloud inference.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
    [Parameter(Mandatory=$true)][string]$EngineeringEvidence,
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

$out = Join-Path (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V9Advanced') ($ExpectedCommit.Substring(0,12)+'-'+[Guid]::NewGuid().ToString('N'))
if ([IO.Path]::GetFullPath($out).StartsWith([IO.Path]::GetFullPath($root)+'\',[StringComparison]::OrdinalIgnoreCase)) { throw 'Evidence must be outside repository' }
New-Item -ItemType Directory -Path $out | Out-Null
$statePath = Join-Path $out 'v9-advanced-evidence.json'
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


Write-Host "Evidence directory: $out"
SaveState
try {
    $priorCommit='4506f38da25e95ffc3fe4e0373923a3cbeb64fda'
    $priorHash='290d80f7584223ea604b3121abccc3a2e47f0a3a6d3333793694da9f66d9b743'
    if ((Hash $EngineeringEvidence) -cne $priorHash) { throw 'Prior engineering evidence digest mismatch' }
    & git.exe -C $root merge-base --is-ancestor $priorCommit $ExpectedCommit
    if ($LASTEXITCODE -ne 0) { throw 'Prior engineering commit is not an ancestor' }
    $priorDir=Join-Path $out 'verified-engineering'
    Expand-Archive -LiteralPath $EngineeringEvidence -DestinationPath $priorDir
    $priorManifest=Join-Path $priorDir 'v9-engineering-evidence.json'
    $old=Get-Content -LiteralPath $priorManifest -Raw | ConvertFrom-Json
    if ($old.commit -cne $priorCommit -or $old.branch -cne $branch -or $old.status -cne 'Passed' -or
        $old.marker -cne 'V9_ENGINEERING_PASS_PENDING_READBACK' -or @($old.stages).Count -ne 3 -or
        @($old.stages | Where-Object { $null -eq $_.exitCode -or $_.exitCode -ne 0 }).Count -gt 0 -or
        $old.actualInferenceRequested -ne $false -or $old.generatedSourceExecuted -ne $false -or
        $old.executionEnabled -ne $false -or $old.protectedCaptureEnabled -ne $false -or @($old.files).Count -ne 7) {
        throw 'Prior engineering evidence invalid'
    }
    foreach ($entry in $old.files) {
        if ($entry.name -cnotmatch '^[A-Za-z0-9._-]+$') { throw 'Invalid prior artifact name' }
        $file=Join-Path $priorDir $entry.name
        if ((Hash $file) -cne $entry.sha256 -or (Get-Item -LiteralPath $file).Length -ne $entry.bytes) { throw "Prior artifact mismatch: $($entry.name)" }
    }
    $retainedManifest=Join-Path $out 'prior-engineering-evidence.json'
    Copy-Item -LiteralPath $priorManifest -Destination $retainedManifest
    $state['priorEvidence']=[ordered]@{commit=$priorCommit;zipSha256=$priorHash;manifestSha256=(Hash $retainedManifest);verifiedArtifactCount=7}
    SaveState

    # Actual authenticated TestHost schemas; optional routes remain default-off.
    $retainedResume=@()
    if ($ResumeEvidence) {
        $failedCommit='25555ca9c4b48b78b96f333fd5a23b5a371f0e3d'
        $delta=@(Git @('diff','--name-only',$failedCommit,$ExpectedCommit))
        $allowed=@('v2/Test-V9Advanced.ps1','v2/src/CodingAssistant.Web/scripts/generate-advanced-contract.mjs')
        if ($delta.Count -ne 2 -or @($delta | Where-Object { $_ -cnotin $allowed }).Count -ne 0) { throw 'Resume requires exact runner and selector-only correction' }
        & git.exe -C $root merge-base --is-ancestor $failedCommit $ExpectedCommit
        if ($LASTEXITCODE -ne 0) { throw 'Wrong correction ancestry' }
        $resume=[IO.Path]::GetFullPath($ResumeEvidence)
        if ((Split-Path -Parent $resume) -ine (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V9Advanced') -or
            (Split-Path -Leaf $resume) -cnotmatch '^25555ca9c4b4-[a-f0-9]{32}$') { throw 'Wrong resume evidence location' }
        $manifest=Join-Path $resume 'v9-advanced-evidence.json'
        $failed=Get-Content -LiteralPath $manifest -Raw | ConvertFrom-Json
        if ($failed.commit -cne $failedCommit -or $failed.branch -cne $branch -or $failed.status -cne 'Failed' -or
            $failed.marker -cne 'V9_ADVANCED_FAIL' -or $failed.actualInferenceRequested -ne $false -or
            $failed.generatedSourceExecuted -ne $false -or $failed.executionEnabled -ne $false -or
            $failed.protectedCaptureEnabled -ne $false) { throw 'Wrong failed checkpoint identity' }
        $stages=@($failed.stages)
        if (($stages.name -join '|') -cne 'host-schema|generate-core|generate-next|generate-engineering|generate-advanced') { throw 'Unexpected failed checkpoint stages' }
        for ($i=0;$i -lt $stages.Count;$i++) {
            $row=$stages[$i]
            $expectedExit=if ($i -eq 4) { 1 } else { 0 }
            if ($null -eq $row.exitCode -or $row.exitCode -ne $expectedExit) { throw 'Unexpected failed checkpoint exit code' }
            foreach ($stream in @('stdout','stderr')) {
                $name=$row.name+'.'+$stream+'.txt'
                $file=Join-Path $resume $name
                $key=$stream+'Sha256'
                if ($row.$key -cnotmatch '^[a-f0-9]{64}$' -or (Hash $file) -cne $row.$key) { throw "Prior log digest mismatch: $name" }
                $copy=Join-Path $out ('resume-'+$name)
                Copy-Item -LiteralPath $file -Destination $copy
                $retainedResume+=@($copy)
            }
        }
        $savedError=Get-Content -LiteralPath (Join-Path $resume 'generate-advanced.stderr.txt') -Raw
        if (!$savedError.Contains('GET /api/projects/{projectId}/atlas-imports response: missing field fileCount')) { throw 'Wrong original generator failure' }
        $schemaLog=Get-Content -LiteralPath (Join-Path $resume 'host-schema.stdout.txt') -Raw
        if ($schemaLog -notmatch '(?m)^\s*succeeded:\s*1\s*$' -or $schemaLog -notmatch '(?m)^\s*failed:\s*0\s*$' -or $schemaLog -notmatch '(?m)^\s*skipped:\s*0\s*$') { throw 'Prior schema test count mismatch' }
        $schemaArgs=@('test','--project','tests/CodingAssistant.Host.Tests','--filter-class','CodingAssistant.Host.Tests.V9ProductContractTests','--output','Detailed','--no-progress','--no-ansi')
        if ($stages[0].executable -cne 'dotnet.exe' -or ($stages[0].arguments -join '|') -cne ($schemaArgs -join '|')) { throw 'Prior schema test selector mismatch' }
        $schemaHashes=[ordered]@{}
        foreach ($name in @('core.openapi.json','optional.openapi.json')) {
            $source=Join-Path $resume $name
            $target=Join-Path $out $name
            $sha=Hash $source
            Copy-Item -LiteralPath $source -Destination $target
            if ((Hash $target) -cne $sha) { throw 'Copied schema digest mismatch' }
            $schemaHashes[$name]=$sha
        }
        $savedManifest=Join-Path $out 'resume-v9-advanced-evidence.json'
        Copy-Item -LiteralPath $manifest -Destination $savedManifest
        $retainedResume+=@($savedManifest)
        foreach ($stream in @('stdout','stderr')) {
            $name='host-schema.'+$stream+'.txt'
            Copy-Item -LiteralPath (Join-Path $resume $name) -Destination (Join-Path $out $name)
        }
        $state.stages+=@($stages[0])
        $state['resumedSchemaEvidence']=[ordered]@{commit=$failedCommit;manifestSha256=(Hash $savedManifest);
            hostSourceUnchanged=$true;schemaSha256MeasuredAtResume=$schemaHashes;originalSchemaArtifactHashesAvailable=$false;
            finalFreshCaptureRequired=$true}
        SaveState
        Write-Host 'Retained exact-source Host schema test and captured schemas; fresh capture required at final acceptance.'
    } else {
        $env:CA_V9_SCHEMA_OUTPUT=$out
        try {
            RunStage 'host-schema' 'dotnet.exe' @('test','--project','tests/CodingAssistant.Host.Tests','--filter-class','CodingAssistant.Host.Tests.V9ProductContractTests','--output','Detailed','--no-progress','--no-ansi')
        } finally {
            Remove-Item Env:CA_V9_SCHEMA_OUTPUT -ErrorAction SilentlyContinue
        }
    }
    $core=Join-Path $out 'core.openapi.json'
    $optional=Join-Path $out 'optional.openapi.json'
    foreach ($path in @($core,$optional)) {
        if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing Host schema: $path" }
    }
    $types=Join-Path $out 'product.generated.ts'
    $report=Join-Path $out 'operation-inventory.json'
    $next=Join-Path $out 'next.generated.ts'
    $engineering=Join-Path $out 'engineering.generated.ts'
    $advanced=Join-Path $out 'advanced.generated.ts'
    $capabilities=Join-Path $out 'capabilities.generated.ts'
    $advancedRepeat=Join-Path $out 'advanced.generated.repeat.ts'
    $capabilitiesRepeat=Join-Path $out 'capabilities.generated.repeat.ts'
    $generator=Join-Path $web 'scripts\generate-advanced-contract.mjs'
    RunStage 'generate-core' 'node.exe' @((Join-Path $web 'scripts\generate-product-contract.mjs'),$core,$optional,$types,$report) $web
    RunStage 'generate-next' 'node.exe' @((Join-Path $web 'scripts\generate-next-contract.mjs'),$core,$optional,$next) $web
    RunStage 'generate-engineering' 'node.exe' @((Join-Path $web 'scripts\generate-engineering-contract.mjs'),$core,$optional,$engineering) $web
    foreach ($generated in @($types,$next,$engineering)) {
        $name=Split-Path -Leaf $generated
        $retained=Join-Path $web ('src\product\generated\'+$name)
        if ([IO.File]::ReadAllText($retained).Replace([string][char]13+[string][char]10,[string][char]10) -cne [IO.File]::ReadAllText($generated)) {
            throw "Previously retained contract drift: $name"
        }
    }
    RunStage 'generate-advanced' 'node.exe' @($generator,$core,$optional,$advanced,$capabilities) $web
    RunStage 'regenerate-advanced' 'node.exe' @($generator,$core,$optional,$advancedRepeat,$capabilitiesRepeat) $web
    if ((Hash $advanced) -cne (Hash $advancedRepeat) -or (Hash $capabilities) -cne (Hash $capabilitiesRepeat)) { throw 'New generated contract drift' }

    $compiler=Join-Path $web 'node_modules\typescript\bin\tsc'
    $compilerPackage=Join-Path $web 'node_modules\typescript\package.json'
    $package=Get-Content -LiteralPath (Join-Path $web 'package.json') -Raw | ConvertFrom-Json
    $installedVersion=if (Test-Path -LiteralPath $compilerPackage) {
        (Get-Content -LiteralPath $compilerPackage -Raw | ConvertFrom-Json).version
    } else { '' }
    if (!(Test-Path -LiteralPath $compiler) -or $installedVersion -cne $package.devDependencies.typescript) {
        RunStage 'locked-install' 'cmd.exe' @('/d','/c','npm.cmd','ci','--ignore-scripts') $web
    }
    if (!(Test-Path -LiteralPath $compilerPackage) -or (Get-Content -LiteralPath $compilerPackage -Raw | ConvertFrom-Json).version -cne $package.devDependencies.typescript) { throw 'Locked compiler version mismatch' }
    RunStage 'advanced-typecheck' 'node.exe' @($compiler,'--noEmit','--strict','--skipLibCheck','--target','ES2022','--module','ESNext','--moduleResolution','Bundler',$advanced,$capabilities) $web

    # Exact fixture methods only: no actual-local Knowledge/MCP qualification tests.
    $workflowMethods=@(
        'CodingAssistant.Host.Tests.WorkPlanEndpointTests.Technical_lead_proposal_is_applied_as_one_revision_and_read_back',
        'CodingAssistant.Host.Tests.WorkPlanEndpointTests.Technical_lead_proposal_for_a_source_that_changed_is_refused_before_the_model_and_writes_nothing',
        'CodingAssistant.Host.Tests.VerificationScopeTests.Owner_disposition_of_a_static_architecture_issue_reads_back_dispositioned_with_owner_and_rationale',
        'CodingAssistant.Host.Tests.VerificationScopeTests.Disposition_of_a_correctness_issue_is_refused_and_the_issue_stays_open',
        'CodingAssistant.Host.Tests.VerificationScopeTests.Standalone_issue_verification_pins_original_occurrence_and_current_candidate_without_closing_issue',
        'CodingAssistant.Host.Tests.VerificationScopeTests.Technical_lead_job_commits_one_exact_lease_bound_message_and_dispatches_independent_lead_review',
        'CodingAssistant.Host.Tests.VerificationScopeTests.Review_only_session_cannot_approve_a_repair_grant',
        'CodingAssistant.Host.Tests.VerificationScopeTests.Delegated_repair_consumes_grant_once_and_commits_exact_child_without_manual_owner_flag',
        'CodingAssistant.Host.Tests.VerificationScopeTests.Technical_lead_triage_appends_exact_receipt_and_adaptive_plan_without_repair_or_plan_approval',
        'CodingAssistant.Host.Tests.VerificationScopeTests.Lineage_repair_consumes_once_and_automatically_rechecks_exact_child',
        'CodingAssistant.Host.Tests.AtlasImportEndpointTests.Imports_are_pinned_idempotent_scoped_and_compared_without_new_downloads',
        'CodingAssistant.Host.Tests.KnowledgeEndpointTests.Knowledge_routes_are_disabled_by_default_and_require_owner_authentication_when_enabled',
        'CodingAssistant.Host.Tests.KnowledgeEndpointTests.Model_free_knowledge_vertical_slice_enforces_authority_receipts_and_untrusted_prompt_boundary',
        'CodingAssistant.Host.Tests.KnowledgePlanningEndpointTests.Curated_role_context_preserves_canonical_proposal_and_exact_authority',
        'CodingAssistant.Host.Tests.KnowledgeJobEndpointTests.Knowledge_engineering_and_independent_reviews_share_canonical_source_and_durable_receipts',
        'CodingAssistant.Host.Tests.McpFixtureEndpointTests.Feature_is_default_off_and_enabled_routes_require_owner_authentication',
        'CodingAssistant.Host.Tests.McpFixtureEndpointTests.Real_protocol_and_receipt_bound_model_free_flow_preserves_untrusted_data_and_source_boundaries'
    )
    $workflowArgs=@('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter-method') + $workflowMethods + @('--output','Detailed','--no-progress','--no-ansi')
    RunStage 'host-advanced-workflows' 'dotnet.exe' $workflowArgs
    $workflowLog=Get-Content -LiteralPath (Join-Path $out 'host-advanced-workflows.stdout.txt') -Raw
    foreach ($method in $workflowMethods) {
        if ($workflowLog -notmatch [regex]::Escape(($method.Split('.')[-1]))) { throw "Selected method absent from detailed output: $method" }
    }
    if ($workflowLog -notmatch '(?m)^\s*failed:\s*0\s*$' -or $workflowLog -notmatch '(?m)^\s*skipped:\s*0\s*$') { throw 'Advanced fixture regressions did not all pass' }

    RunStage 'frontend-unit' 'cmd.exe' @('/d','/c','npm.cmd','test') $web
    RunStage 'frontend-build' 'cmd.exe' @('/d','/c','npm.cmd','run','build') $web
    RunStage 'product-browser' 'node.exe' @('--test','--test-concurrency=1','tests/product.browser.test.mjs') $web

    Guard
    $artifacts=@($retainedManifest,$core,$optional,$types,$report,$next,$engineering,$advanced,$capabilities,$advancedRepeat,$capabilitiesRepeat)
    $artifacts+=@($retainedResume | Where-Object { $_ -notlike '*.stdout.txt' -and $_ -notlike '*.stderr.txt' })
    $artifacts+=@(Get-ChildItem -LiteralPath $out -File | Where-Object { $_.Name -like '*.stdout.txt' -or $_.Name -like '*.stderr.txt' } | ForEach-Object FullName)
    foreach ($path in $artifacts) {
        $state.files += [ordered]@{name=(Split-Path -Leaf $path); sha256=(Hash $path); bytes=(Get-Item -LiteralPath $path).Length}
    }
    $state.status='Passed'
    $state.marker='V9_ADVANCED_PASS_PENDING_READBACK'
    SaveState
    $zip=Join-Path $out 'V9-Advanced.zip'
    Compress-Archive -LiteralPath (@($artifacts)+@($statePath)) -DestinationPath $zip
    Write-Host ''
    Write-Host '=========================================' -ForegroundColor Green
    Write-Host "$($state.marker): $ExpectedCommit" -ForegroundColor Green
    Write-Host "Evidence ZIP: $zip"
    Write-Host "ZIP SHA256: $(Hash $zip)"
    Write-Host 'Contract and targeted workflow checkpoint only. No full V9 acceptance or live-model qualification.'
    Write-Host '=========================================' -ForegroundColor Green
} catch {
    $state.status='Failed'
    $state.marker='V9_ADVANCED_FAIL'
    $state.error=$_.Exception.Message
    SaveState
    Write-Host "$($state.marker): $ExpectedCommit" -ForegroundColor Red
    Write-Host "Evidence directory: $out"
    throw
}

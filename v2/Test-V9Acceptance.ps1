# Consolidated V9.7 owner-local validation; retains all prior acceptance boundaries.
# No generated-source execution, production activation, Ollama calls, or cloud inference.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit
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

$out = Join-Path (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V9Acceptance') ($ExpectedCommit.Substring(0,12)+'-'+[Guid]::NewGuid().ToString('N'))
if ([IO.Path]::GetFullPath($out).StartsWith([IO.Path]::GetFullPath($root)+'\',[StringComparison]::OrdinalIgnoreCase)) { throw 'Evidence must be outside repository' }
New-Item -ItemType Directory -Path $out | Out-Null
$statePath = Join-Path $out 'v9-acceptance-evidence.json'
$state = [ordered]@{commit=$ExpectedCommit; branch=$branch; status='Running'; marker=$null; error=$null; stages=@(); files=@(); actualInferenceRequested=$false; generatedSourceExecuted=$false; executionEnabled=$false; protectedCaptureEnabled=$false; fixture='Isolated TestHost and real loopback Kestrel with fresh temporary private storage';priorContractCommit='4ffdbe6f71f658e7bdb0fb759169896b5dbbc0c1';priorContractZipSha256='5ceacfe4875278e8b553998405226e62d2c77a7bf3f0ea3174af3fd4a764f3b0';ao4TimingDisposition='Unchanged; accepted by disposition, not a new performance pass';ownerAcceptance=$false}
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
$names=@('product.generated.ts','next.generated.ts','engineering.generated.ts','advanced.generated.ts','capabilities.generated.ts')
$first=Join-Path $out 'first'
$repeat=Join-Path $out 'repeat'
New-Item -ItemType Directory -Path $first,$repeat | Out-Null
$prior=@{}
function WithQualification([hashtable]$Settings,[scriptblock]$Work) {
    foreach ($name in $Settings.Keys) {
        $prior[$name]=[Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$Settings[$name],'Process')
    }
    try { & $Work } finally {
        foreach ($name in $Settings.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    }
}
function RequireReport([string]$Path,[string]$Classification,[string[]]$RequiredFlags) {
    if (!(Test-Path -LiteralPath $Path -PathType Leaf)) { throw "Missing browser evidence: $Path" }
    $report=Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json
    if ($report.passed -ne $true -or $report.classification -cne $Classification -or
        $report.executionEnabled -ne $false -or $report.generatedSourceExecuted -ne $false) { throw "Invalid browser evidence: $Path" }
    foreach ($flag in $RequiredFlags) {
        if ($report.$flag -ne $true) { throw "Browser evidence failed: $flag" }
    }
    return $report
}
Write-Host "Evidence directory: $out"
SaveState
try {
    RunStage 'format' 'dotnet.exe' @('format','CodingAssistant.slnx','--verify-no-changes')
    RunStage 'build' 'dotnet.exe' @('build','CodingAssistant.slnx')
    # Capture fresh schema as part of the full suite; do not repeat the schema test.
    WithQualification @{CA_V9_SCHEMA_OUTPUT=$out} {
        RunStage 'backend' 'dotnet.exe' @('test','--solution','CodingAssistant.slnx','--no-build','--output','Detailed','--no-progress','--no-ansi')
    }
    foreach ($path in @($core,$optional)) {
        if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "Fresh Host schema missing: $path" }
    }
    $backend=Get-Content -LiteralPath (Join-Path $out 'backend.stdout.txt') -Raw
    if ($backend -notmatch 'V9ProductContractTests.Generates_authenticated_core_and_opt_in_contracts_without_admission' -or
        $backend -notmatch 'Staged_repair_keeps_first_stage_private_and_commits_all_or_none' -or
        $backend -notmatch 'Durable_recheck_persists_gated_verdicts_and_reads_back_by_id_and_latest' -or
        $backend -notmatch 'Alternate_cycle_is_admitted_from_the_child_proposal_and_marked_on_the_lineage') {
        throw 'Required Host regression names absent from full backend evidence'
    }
    RunStage 'ef' 'dotnet.exe' @('ef','migrations','has-pending-model-changes','--project','src\CodingAssistant.Infrastructure','--startup-project','src\CodingAssistant.Infrastructure','--no-build')

    foreach ($pass in @('first','repeat')) {
        $dir=Join-Path $out $pass
        RunStage "$pass-core" 'node.exe' @((Join-Path $web 'scripts\generate-product-contract.mjs'),$core,$optional,(Join-Path $dir $names[0]),(Join-Path $dir 'operation-inventory.json')) $web
        RunStage "$pass-next" 'node.exe' @((Join-Path $web 'scripts\generate-next-contract.mjs'),$core,$optional,(Join-Path $dir $names[1])) $web
        RunStage "$pass-engineering" 'node.exe' @((Join-Path $web 'scripts\generate-engineering-contract.mjs'),$core,$optional,(Join-Path $dir $names[2])) $web
        RunStage "$pass-advanced" 'node.exe' @((Join-Path $web 'scripts\generate-advanced-contract.mjs'),$core,$optional,(Join-Path $dir $names[3]),(Join-Path $dir $names[4])) $web
    }
    $state['retainedContracts']=@()
    foreach ($name in $names) {
        $generated=Join-Path $first $name
        if ((Hash $generated) -cne (Hash (Join-Path $repeat $name))) { throw "Generated schema drift: $name" }
        $retained=Join-Path $web ('src\product\generated\'+$name)
        $same=[IO.File]::ReadAllText($retained).Replace([string][char]13+[string][char]10,[string][char]10) -ceq [IO.File]::ReadAllText($generated)
        if (!$same) { throw "Fresh Host/retained contract mismatch: $name" }
        $state.retainedContracts += [ordered]@{name=$name;retainedSha256=(Hash $retained);generatedSha256=(Hash $generated);normalizedEqual=$true}
    }
    if ((Hash (Join-Path $first 'operation-inventory.json')) -cne (Hash (Join-Path $repeat 'operation-inventory.json'))) { throw 'Core inventory drift' }

    $node=(Get-Command node.exe -ErrorAction Stop).Source
    $npm=(Get-Command npm.cmd -ErrorAction Stop).Source
    $npmCli=Join-Path (Split-Path -Parent $npm) 'node_modules\npm\bin\npm-cli.js'
    if (!(Test-Path -LiteralPath $npmCli)) { throw "npm CLI missing: $npmCli" }
    RunStage 'frontend-install' $node @($npmCli,'ci','--no-audit','--no-fund') $web
    RunStage 'frontend-audit-production' $node @($npmCli,'audit','--omit=dev') $web
    RunStage 'frontend-audit' $node @($npmCli,'audit') $web
    RunStage 'frontend-typecheck' $node @($npmCli,'run','typecheck') $web
    RunStage 'frontend-unit' $node @($npmCli,'test') $web
    RunStage 'frontend-build' $node @($npmCli,'run','build') $web
    RunStage 'frontend-browser' $node @($npmCli,'run','test:browser') $web
    $browserReport=Join-Path $out 'v9-product-browser.json'
    WithQualification @{CA_V9_QUALIFY='1';CA_V9_WEB=$web;CA_V9_NODE=$node;CA_V9_REPORT=$browserReport} {
        RunStage 'real-host-product' 'dotnet.exe' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter-class','CodingAssistant.Host.Tests.V9ProductBrowserAcceptanceTests','--output','Detailed','--no-progress','--no-ansi')
    }
    $product=RequireReport $browserReport 'MODEL_FREE_REAL_HOST_V9_PRODUCT' @('projectIsolation','discoveryAndSpecification','approvedPlanning','sourceAndAtlas','independentReviews','disabledFeatureGuards','keyboard','narrowLayout','reducedMotion','reopenedSource','credentialsNotPersisted','noExecutionRequests','exactObservatoryReadback','reconnected')
    foreach ($field in @('projectId','deletedProjectId','runId','leadReviewId','qaReviewId')) {
        if ($product.$field -cnotmatch '^[a-f0-9]{32}$') { throw "Missing persisted identity: $field" }
    }
    foreach ($field in @('specificationSha256','planSha256','fileSha256','zipSha256')) {
        if ($product.$field -cnotmatch '^[a-f0-9]{64}$') { throw "Missing digest: $field" }
    }
    foreach ($name in @('v9-desktop.png','v9-narrow.png')) {
        $screenshot=Join-Path $out $name
        if (!(Test-Path -LiteralPath $screenshot -PathType Leaf) -or (Get-Item -LiteralPath $screenshot).Length -lt 1024) { throw "Missing layout evidence: $name" }
    }
    $persisted=Get-Content -LiteralPath (Join-Path $out 'v9-product-persisted.json') -Raw | ConvertFrom-Json
    foreach ($field in @('projectId','deletedProjectId','runId','specificationSha256','planSha256','fileSha256','zipSha256')) {
        if ($persisted.$field -cne $product.$field) { throw "Host/browser persisted identity mismatch: $field" }
    }
    foreach ($field in @('verified','executionEnabled','productAccepted','deliveryAllowed')) {
        if ($persisted.delivery.$field -ne $false) { throw "Unexpected delivery authority: $field" }
    }

    # Preserve the existing AO5 product-to-Observatory behavior regression. No new AO4 timing claim.
    $workflowReport=Join-Path $out 'ao5-workflow-browser.json'
    WithQualification @{CA_AO5_QUALIFY='1';CA_AO5_WEB=$web;CA_AO5_NODE=$node;CA_AO5_REPORT=$workflowReport} {
        RunStage 'real-host-observatory-workflow' 'dotnet.exe' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter-class','CodingAssistant.Host.Tests.Ao5WorkflowBrowserAcceptanceTests','--output','Detailed','--no-progress','--no-ansi')
    }
    $workflow=RequireReport $workflowReport 'MODEL_FREE_REAL_HOST_AO5_WORKFLOW' @('projectIsolation','keyboard','reducedMotion','layoutPersisted','boundedWindow','noMutationRequests')
    $db=Get-Content -LiteralPath (Join-Path $out 'ao5-expected-evidence.json') -Raw | ConvertFrom-Json
    if (($workflow.handoffs -join ',') -cne (($db.handoffs | ForEach-Object { $_.sequence }) -join ',') -or
        ($workflow.retries.sequence -join ',') -cne ($db.retry.sequence -join ',') -or
        @($workflow.interactions.samples).Count -ne 20 -or $null -eq $workflow.interactions.p95Ms -or $workflow.interactions.p95Ms -gt 500 -or
        $null -eq $workflow.first100Ms -or $workflow.first100Ms -gt 2000) { throw 'AO5 retained behavioral/budget regression failed' }
    Guard
    if ((Git @('rev-parse','FETCH_HEAD')) -cne $ExpectedCommit) { throw 'Remote evidence binding mismatch' }
    foreach ($name in ($names+@('operation-inventory.json'))) {
        Copy-Item -LiteralPath (Join-Path $first $name) -Destination (Join-Path $out $name)
        Copy-Item -LiteralPath (Join-Path $repeat $name) -Destination (Join-Path $out ('repeat-'+$name))
    }
    $artifacts=@(Get-ChildItem -LiteralPath $out -File | Where-Object { $_.FullName -ne $statePath } | ForEach-Object FullName)
    foreach ($path in $artifacts) {
        $state.files += [ordered]@{name=(Split-Path -Leaf $path);sha256=(Hash $path);bytes=(Get-Item -LiteralPath $path).Length}
    }
    $state.status='Passed'
    $state.marker='V9_VALIDATION_PASS_PENDING_ACCEPTANCE'
    SaveState
    $zip=Join-Path $out 'V9-Acceptance.zip'
    Compress-Archive -LiteralPath (@($artifacts)+@($statePath)) -DestinationPath $zip
    Write-Host "$($state.marker): $ExpectedCommit" -ForegroundColor Green
    Write-Host "Evidence ZIP: $zip"
    Write-Host "ZIP SHA256: $(Hash $zip)"
    Write-Host 'Automated validation only. Independent AC01-16 evidence review and explicit owner product acceptance/merge remain required.'
} catch {
    $state.status='Failed'
    $state.marker='V9_VALIDATION_FAIL'
    $state.error=$_.Exception.Message
    SaveState
    Write-Host "$($state.marker): $ExpectedCommit" -ForegroundColor Red
    Write-Host "Evidence directory: $out"
    throw
}

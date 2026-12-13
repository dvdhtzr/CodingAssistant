# AET-11 guided journey: isolated, model-free consolidated WP5 automated gate.
# No generated-source execution, production activation, Ollama calls, or cloud inference.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit
)
$ErrorActionPreference = 'Stop'
$v2 = $PSScriptRoot
$root = Split-Path -Parent $v2
$branch = 'feature/aet11-live-agent-qualification'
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

$out = Join-Path (Join-Path $env:LOCALAPPDATA 'CodingAssistant-AET11GuidedJourney') ($ExpectedCommit.Substring(0,12)+'-'+[Guid]::NewGuid().ToString('N'))
if ([IO.Path]::GetFullPath($out).StartsWith([IO.Path]::GetFullPath($root)+'\',[StringComparison]::OrdinalIgnoreCase)) { throw 'Evidence must be outside repository' }
New-Item -ItemType Directory -Path $out | Out-Null
$candidate=Join-Path $out 'candidate'
$evidence=Join-Path $out 'evidence'
New-Item -ItemType Directory -Path $evidence | Out-Null
$out=$evidence
$statePath = Join-Path $out 'aet11-guided-journey-evidence.json'
$state = [ordered]@{commit=$ExpectedCommit; branch=$branch; status='Running'; marker=$null; error=$null; stages=@(); files=@(); actualInferenceRequested=$false; generatedSourceExecuted=$false; executionEnabled=$false; protectedCaptureEnabled=$false; fixture='Isolated TestHost and real loopback Kestrel with fresh temporary private storage';ownerAcceptance=$false}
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
    Git @('worktree','add','--detach',$candidate,$ExpectedCommit) | Out-Host
    if ((& git.exe -C $candidate rev-parse HEAD) -cne $ExpectedCommit -or $LASTEXITCODE -ne 0) { throw 'Isolated candidate mismatch' }
    $v2=Join-Path $candidate 'v2'
    $web=Join-Path $v2 'src\CodingAssistant.Web'
    $state['candidateDirectory']=$candidate
    SaveState
    RunStage 'build' 'dotnet.exe' @('build','CodingAssistant.slnx')
    RunStage 'backend' 'dotnet.exe' @('test','--solution','CodingAssistant.slnx','--no-build','--output','Detailed','--no-progress','--no-ansi')
    $node=(Get-Command node.exe -ErrorAction Stop).Source
    $npm=(Get-Command npm.cmd -ErrorAction Stop).Source
    $npmCli=Join-Path (Split-Path -Parent $npm) 'node_modules\npm\bin\npm-cli.js'
    if (!(Test-Path -LiteralPath $npmCli)) { throw "npm CLI missing: $npmCli" }
    RunStage 'frontend-install' $node @($npmCli,'ci','--no-audit','--no-fund') $web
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

    if ($product.guidedInteraction.counts.'exact-approval' -ne 4 -or $product.guidedInteraction.counts.'exact-authorization' -ne 3 -or $product.guidedInteraction.counts.'contextual-navigation' -ne 1) { throw 'Missing guided interaction evidence' }
    $state['guidedInteraction']=$product.guidedInteraction
    # Preserve the existing AO5 product-to-Observatory behavior regression. No new AO4 timing claim.
    $workflowReport=Join-Path $out 'ao5-workflow-browser.json'
    WithQualification @{CA_AO5_QUALIFY='1';CA_AO5_WEB=$web;CA_AO5_NODE=$node;CA_AO5_REPORT=$workflowReport} {
        RunStage 'real-host-observatory-workflow' 'dotnet.exe' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter-class','CodingAssistant.Host.Tests.Ao5WorkflowBrowserAcceptanceTests','--output','Detailed','--no-progress','--no-ansi')
    }
    $workflow=RequireReport $workflowReport 'MODEL_FREE_REAL_HOST_AO5_WORKFLOW' @('projectIsolation','keyboard','reducedMotion','layoutPersisted','boundedWindow','noMutationRequests')
    Guard
    Git @('fetch','origin',$branch) | Out-Host
    if ((Git @('rev-parse','FETCH_HEAD')) -cne $ExpectedCommit) { throw 'Remote evidence binding mismatch' }
    $artifacts=@(Get-ChildItem -LiteralPath $out -File | Where-Object { $_.FullName -ne $statePath } | ForEach-Object FullName)
    foreach ($path in $artifacts) {
        $state.files += [ordered]@{name=(Split-Path -Leaf $path);sha256=(Hash $path);bytes=(Get-Item -LiteralPath $path).Length}
    }
    $state.status='Passed'
    $state.marker='AET11_GUIDED_JOURNEY_AUTOMATED_PASS_PENDING_OWNER_REVIEW'
    SaveState
    $zip=Join-Path $out 'AET11-GuidedJourney.zip'
    Compress-Archive -LiteralPath (@($artifacts)+@($statePath)) -DestinationPath $zip
    Write-Host "$($state.marker): $ExpectedCommit" -ForegroundColor Green
    Write-Host "Evidence ZIP: $zip"
    Write-Host "ZIP SHA256: $(Hash $zip)"
    Write-Host 'Automated model-free evidence only. Calculation Journal usability review and separate acceptance remain required.'
} catch {
    $state.status='Failed'
    $state.marker='AET11_GUIDED_JOURNEY_AUTOMATED_FAIL'
    $state.error=$_.Exception.Message
    SaveState
    Write-Host "$($state.marker): $ExpectedCommit" -ForegroundColor Red
    Write-Host "Evidence directory: $out"
    throw
}

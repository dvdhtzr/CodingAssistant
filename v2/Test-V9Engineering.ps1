# V9.4/5 ordinary engineering and quality workflow checkpoint.
# No generated-source execution, production activation, Ollama calls, or cloud inference.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
    [Parameter(Mandatory=$true)][string]$PlanningEvidence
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

$out = Join-Path (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V9Engineering') ($ExpectedCommit.Substring(0,12)+'-'+[Guid]::NewGuid().ToString('N'))
if ([IO.Path]::GetFullPath($out).StartsWith([IO.Path]::GetFullPath($root)+'\',[StringComparison]::OrdinalIgnoreCase)) { throw 'Evidence must be outside repository' }
New-Item -ItemType Directory -Path $out | Out-Null
$statePath = Join-Path $out 'v9-engineering-evidence.json'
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


$priorCommit='30a0af2d997c8427ff871c1296393c08d5655e27'
$priorHash='5455d494d4b19e0f9bf8703395efef9c3ea17dadc945f0ec7652e0263bef973d'
Write-Host "Evidence directory: $out"
SaveState
try {
    # Reuse the accepted Host/schema evidence only when the entire change set is
    # product frontend, frontend tests, documentation or this runner.
    $delta=@(Git @('diff','--name-only',$priorCommit,$ExpectedCommit))
    if (!$delta.Count -or @($delta | Where-Object {
        $_ -notmatch '^(v2/src/CodingAssistant\.Web/(src/product/|tests/)|v2/src/CodingAssistant\.Web/package\.json$|v2/docs/|docs/|v2/Test-V9Engineering\.ps1$)'
    }).Count -gt 0) { throw 'Host or unrelated source changed; prior Host evidence cannot be reused' }
    & git.exe -C $root merge-base --is-ancestor $priorCommit $ExpectedCommit
    if ($LASTEXITCODE -ne 0) { throw 'Planning candidate is not an ancestor' }
    if ((Hash $PlanningEvidence) -cne $priorHash) { throw 'Prior planning ZIP digest mismatch' }

    $priorDir=Join-Path $out 'verified-planning'
    Expand-Archive -LiteralPath $PlanningEvidence -DestinationPath $priorDir
    $priorManifest=Join-Path $priorDir 'v9-planning-evidence.json'
    $old=Get-Content -LiteralPath $priorManifest -Raw | ConvertFrom-Json
    if ($old.commit -cne $priorCommit -or $old.branch -cne $branch -or $old.status -cne 'Passed' -or
        $old.marker -cne 'V9_PLANNING_PASS_PENDING_READBACK' -or @($old.stages).Count -ne 18 -or
        @($old.stages | Where-Object { $null -eq $_.exitCode -or $_.exitCode -ne 0 }).Count -gt 0 -or
        $old.actualInferenceRequested -ne $false -or $old.generatedSourceExecuted -ne $false -or
        $old.executionEnabled -ne $false -or $old.protectedCaptureEnabled -ne $false) { throw 'Prior planning evidence invalid' }
    if (@($old.files).Count -ne 77) { throw 'Prior artifact count mismatch' }
    foreach ($entry in $old.files) {
        if ($entry.name -cnotmatch '^[A-Za-z0-9._-]+$') { throw 'Invalid prior artifact name' }
        $file=Join-Path $priorDir $entry.name
        if ((Hash $file) -cne $entry.sha256 -or (Get-Item -LiteralPath $file).Length -ne $entry.bytes) { throw "Prior artifact mismatch: $($entry.name)" }
    }
    $bindings=@(
        @{name='product.generated.ts';sha='9dadf3cc826179de8a415a94c58a54afebd60f7af48b66d5878509e2aa723ef0';blob='d551cb6b877e0d11750f2e726212b0828e9e5eb8'},
        @{name='next.generated.ts';sha='b980528fcaef597eeea1baa9604d7d5f06d2ca5100e7074445233f100bf6925c';blob='0b6486a1f1f332cffd3651de56d05d4e067846a1'},
        @{name='engineering.generated.ts';sha='782ddf9b3b81afbef37feb5d5a5156531326948148264a058a183764c027e0a4';blob='9b8d32891c43817bcdfd3bf8524309d7b1b076d4'}
    )
    foreach ($binding in $bindings) {
        $path='v2/src/CodingAssistant.Web/src/product/generated/'+$binding.name
        $file=Join-Path $root $path
        $priorFile=Join-Path $priorDir $binding.name
        if ((Hash $priorFile) -cne $binding.sha -or (Git @('rev-parse',('HEAD:'+$path))) -cne $binding.blob) { throw "Generated contract identity mismatch: $($binding.name)" }
        if ([IO.File]::ReadAllText($file).Replace([string][char]13+[string][char]10,[string][char]10) -cne [IO.File]::ReadAllText($priorFile)) { throw "Generated contract checkout drift: $($binding.name)" }
    }
    $retainedManifest=Join-Path $out 'prior-planning-evidence.json'
    Copy-Item -LiteralPath $priorManifest -Destination $retainedManifest
    $state['priorEvidence']=[ordered]@{commit=$priorCommit;zipSha256=$priorHash;manifestSha256=(Hash $retainedManifest);hostSourceUnchanged=$true;
        acceptedHostTests=32;verifiedArtifactCount=77;contracts=$bindings}
    SaveState
    Write-Host 'CODINGASSISTANT_PRIOR_PLANNING_EVIDENCE_PASS' -ForegroundColor Green

    # Use the exact locked dependency versions; no new package or model download.
    $compiler=Join-Path $web 'node_modules\typescript\bin\tsc'
    $compilerPackage=Join-Path $web 'node_modules\typescript\package.json'
    $package=Get-Content -LiteralPath (Join-Path $web 'package.json') -Raw | ConvertFrom-Json
    $installedVersion=if (Test-Path -LiteralPath $compilerPackage) {
        (Get-Content -LiteralPath $compilerPackage -Raw | ConvertFrom-Json).version
    } else { '' }
    if (!(Test-Path -LiteralPath $compiler) -or $installedVersion -cne $package.devDependencies.typescript) {
        RunStage 'locked-install' 'cmd.exe' @('/d','/c','npm.cmd','ci','--ignore-scripts') $web
    }
    if (!(Test-Path -LiteralPath $compilerPackage) -or (Get-Content -LiteralPath $compilerPackage -Raw | ConvertFrom-Json).version -cne $package.devDependencies.typescript) {
        throw 'Locked TypeScript compiler version mismatch'
    }

    RunStage 'frontend-unit' 'cmd.exe' @('/d','/c','npm.cmd','test') $web
    RunStage 'frontend-build' 'cmd.exe' @('/d','/c','npm.cmd','run','build') $web
    RunStage 'product-browser' 'node.exe' @('--test','--test-concurrency=1','tests/product.browser.test.mjs') $web

    Guard
    $artifacts=@($retainedManifest)
    $artifacts+=@(Get-ChildItem -LiteralPath $out -File | Where-Object { $_.Name -like '*.stdout.txt' -or $_.Name -like '*.stderr.txt' } | ForEach-Object FullName)
    foreach ($path in $artifacts) {
        $state.files += [ordered]@{name=(Split-Path -Leaf $path); sha256=(Hash $path); bytes=(Get-Item -LiteralPath $path).Length}
    }
    $state.status='Passed'
    $state.marker='V9_ENGINEERING_PASS_PENDING_READBACK'
    SaveState
    $zip=Join-Path $out 'V9-Engineering.zip'
    Compress-Archive -LiteralPath (@($artifacts)+@($statePath)) -DestinationPath $zip
    Write-Host ""
    Write-Host "=========================================" -ForegroundColor Green
    Write-Host "$($state.marker): $ExpectedCommit" -ForegroundColor Green
    Write-Host "Evidence ZIP: $zip"
    Write-Host "ZIP SHA256: $(Hash $zip)"
    Write-Host 'Targeted ordinary workflow checkpoint only. No full V9 acceptance or live-model qualification.'
    Write-Host "=========================================" -ForegroundColor Green
} catch {
    $state.status='Failed'
    $state.marker='V9_ENGINEERING_FAIL'
    $state.error=$_.Exception.Message
    SaveState
    Write-Host "$($state.marker): $ExpectedCommit" -ForegroundColor Red
    Write-Host "Evidence directory: $out"
    throw
}

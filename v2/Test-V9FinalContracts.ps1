# V9.7 prerequisite: fresh isolated Host schemas for exact recovery and recheck product wiring.
# No generated-source execution, production activation, Ollama calls, or cloud inference.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
    [string]$ResumeEvidenceDirectory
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

$out = Join-Path (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V9FinalContracts') ($ExpectedCommit.Substring(0,12)+'-'+[Guid]::NewGuid().ToString('N'))
if ([IO.Path]::GetFullPath($out).StartsWith([IO.Path]::GetFullPath($root)+'\',[StringComparison]::OrdinalIgnoreCase)) { throw 'Evidence must be outside repository' }
New-Item -ItemType Directory -Path $out | Out-Null
$statePath = Join-Path $out 'v9-final-contract-evidence.json'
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
$names=@('product.generated.ts','next.generated.ts','engineering.generated.ts','advanced.generated.ts','capabilities.generated.ts')
$first=Join-Path $out 'first'
$repeat=Join-Path $out 'repeat'
New-Item -ItemType Directory -Path $first,$repeat | Out-Null

Write-Host "Evidence directory: $out"
SaveState
try {
    $methods=@(
        'CodingAssistant.Host.Tests.VerificationScopeTests.Durable_recheck_persists_gated_verdicts_and_reads_back_by_id_and_latest',
        'CodingAssistant.Host.Tests.VerificationScopeTests.Staged_repair_keeps_first_stage_private_and_commits_all_or_none',
        'CodingAssistant.Host.Tests.VerificationScopeTests.Recovery_of_a_proposal_without_any_cycle_is_empty_and_scoped_to_its_defect_path',
        'CodingAssistant.Host.Tests.VerificationScopeTests.Recovery_after_a_cycle_whose_finding_stays_open_is_no_progress_and_changes_strategy',
        'CodingAssistant.Host.Tests.VerificationScopeTests.Alternate_cycle_is_admitted_from_the_child_proposal_and_marked_on_the_lineage'
    )
    if ($ResumeEvidenceDirectory) {
        $priorCommit='c7c8af276ed20c2937f31046c6cd4a3ed67a62c8'
        $priorRoot=Join-Path $env:LOCALAPPDATA 'CodingAssistant-V9FinalContracts'
        $expectedPrior=Join-Path $priorRoot 'c7c8af276ed2-a72e13ca0f7f40f8a3490cb85f159263'
        $prior=(Resolve-Path -LiteralPath $ResumeEvidenceDirectory).Path
        if ($prior -ine $expectedPrior) { throw 'Unexpected retained evidence directory' }
        & git.exe -C $root merge-base --is-ancestor $priorCommit $ExpectedCommit
        if ($LASTEXITCODE -ne 0) { throw 'Retained commit is not an ancestor' }
        $delta=@(Git @('diff','--name-only',$priorCommit,$ExpectedCommit))
        if ($delta.Count -ne 1 -or $delta[0] -cne 'v2/Test-V9FinalContracts.ps1') { throw 'Source changed since retained Host tests' }
        $priorManifest=Join-Path $prior 'v9-final-contract-evidence.json'
        $saved=Get-Content -LiteralPath $priorManifest -Raw | ConvertFrom-Json
        if ($saved.commit -cne $priorCommit -or $saved.branch -cne $branch -or
            $saved.status -cne 'Failed' -or $saved.marker -cne 'V9_FINAL_CONTRACTS_FAIL' -or
            $saved.error -cne 'Expected exactly 11 targeted Host cases with zero failed or skipped' -or
            $saved.actualInferenceRequested -ne $false -or $saved.generatedSourceExecuted -ne $false -or
            $saved.executionEnabled -ne $false -or $saved.protectedCaptureEnabled -ne $false) { throw 'Unexpected retained state' }
        $stageNames=@('format','host-schema','host-recovery-regressions')
        if (@($saved.stages).Count -ne 3 -or ($saved.stages.name -join ',') -cne ($stageNames -join ',')) { throw 'Unexpected retained stage sequence' }
        foreach ($row in $saved.stages) {
            if ($null -eq $row.exitCode -or $row.exitCode -ne 0 -or $row.executable -cne 'dotnet.exe') { throw "Retained stage did not pass: $($row.name)" }
            foreach ($stream in @('stdout','stderr')) {
                $name=$row.name+'.'+$stream+'.txt'
                $source=Join-Path $prior $name
                $property=$stream+'Sha256'
                if ($row.$property -cnotmatch '^[a-f0-9]{64}$' -or (Hash $source) -cne $row.$property) { throw "Retained log mismatch: $name" }
                Copy-Item -LiteralPath $source -Destination (Join-Path $out $name)
                if ((Hash (Join-Path $out $name)) -cne $row.$property) { throw "Copied log mismatch: $name" }
            }
        }
        $schemaHashes=[ordered]@{}
        foreach ($name in @('core.openapi.json','optional.openapi.json')) {
            $source=Join-Path $prior $name
            $sha=Hash $source
            Copy-Item -LiteralPath $source -Destination (Join-Path $out $name)
            if ((Hash (Join-Path $out $name)) -cne $sha) { throw "Copied schema mismatch: $name" }
            $schemaHashes[$name]=$sha
        }
        Copy-Item -LiteralPath $priorManifest -Destination (Join-Path $out 'retained-failed-manifest.json')
        $state.stages=@($saved.stages)
        $state['resumedEvidence']=[ordered]@{commit=$priorCommit;manifestSha256=(Hash $priorManifest);sourceUnchanged=$true;
            originalSchemaArtifactHashesAvailable=$false;schemaSha256MeasuredAtResume=$schemaHashes;originalFailure=$saved.error}
        SaveState
        Write-Host 'Retained three zero-exit stages and verified their original log hashes. Schema hashes measured at resume, not historically bound.'
    } else {
        RunStage 'format' 'dotnet.exe' @('format','CodingAssistant.slnx','--verify-no-changes')
        $env:CA_V9_SCHEMA_OUTPUT=$out
        try {
            RunStage 'host-schema' 'dotnet.exe' @('test','--project','tests/CodingAssistant.Host.Tests','--filter-class','CodingAssistant.Host.Tests.V9ProductContractTests','--output','Detailed','--no-progress','--no-ansi')
        } finally {
            Remove-Item Env:CA_V9_SCHEMA_OUTPUT -ErrorAction SilentlyContinue
        }
        foreach ($path in @($core,$optional)) {
            if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "Host did not generate $path" }
        }
        $args=@('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter-method') + $methods + @('--output','Detailed','--no-progress','--no-ansi')
        RunStage 'host-recovery-regressions' 'dotnet.exe' $args
    }
    $log=Get-Content -LiteralPath (Join-Path $out 'host-recovery-regressions.stdout.txt') -Raw
    foreach ($method in $methods) {
        if ($log -notmatch [regex]::Escape(($method.Split('.')[-1]))) { throw "Selected method absent: $method" }
    }
    if ($log -notmatch '(?m)^\s*Test run summary: Passed!\s*$' -or
        $log -notmatch '(?m)^\s*total:\s*11\s*$' -or
        $log -notmatch '(?m)^\s*failed:\s*0\s*$' -or
        $log -notmatch '(?m)^\s*skipped:\s*0\s*$' -or
        $log -notmatch '(?m)^\s*succeeded:\s*11\s*$') { throw 'Expected exactly 11 targeted Host cases with zero failed or skipped' }

    RunStage 'generator-tests' 'node.exe' @('--test','tests/product-contract.test.mjs') $web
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
        $unchanged=[IO.File]::ReadAllText($retained).Replace([string][char]13+[string][char]10,[string][char]10) -ceq [IO.File]::ReadAllText($generated)
        $state.retainedContracts += [ordered]@{name=$name; retainedSha256=(Hash $retained); generatedSha256=(Hash $generated); normalizedEqual=$unchanged}
        if ($name -ne 'engineering.generated.ts' -and !$unchanged) { throw "Unexpected retained contract drift: $name" }
        if ($name -eq 'engineering.generated.ts' -and $unchanged) { throw 'Expected new engineering operations are absent' }
    }
    if ((Hash (Join-Path $first 'operation-inventory.json')) -cne (Hash (Join-Path $repeat 'operation-inventory.json'))) { throw 'Core inventory drift' }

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
    $typeArgs=@($compiler,'--noEmit','--strict','--skipLibCheck','--target','ES2022','--module','ESNext','--moduleResolution','Bundler')
    $typeArgs+=@($names | ForEach-Object { Join-Path $first $_ })
    RunStage 'generated-typecheck' 'node.exe' $typeArgs $web

    Guard
    if ((Git @('rev-parse','FETCH_HEAD')) -cne $ExpectedCommit) { throw 'Remote evidence binding mismatch' }
    # Flatten generated artifacts with distinct prefixes so ZIP entries and manifest names are unambiguous.
    foreach ($name in ($names+@('operation-inventory.json'))) {
        Copy-Item -LiteralPath (Join-Path $first $name) -Destination (Join-Path $out $name)
        Copy-Item -LiteralPath (Join-Path $repeat $name) -Destination (Join-Path $out ('repeat-'+$name))
    }
    $artifacts=@(Get-ChildItem -LiteralPath $out -File | Where-Object { $_.FullName -ne $statePath } | ForEach-Object FullName)
    foreach ($path in $artifacts) {
        $state.files += [ordered]@{name=(Split-Path -Leaf $path); sha256=(Hash $path); bytes=(Get-Item -LiteralPath $path).Length}
    }
    $state.status='Passed'
    $state.marker='V9_FINAL_CONTRACTS_PASS_PENDING_READBACK'
    SaveState
    $zip=Join-Path $out 'V9-FinalContracts.zip'
    Compress-Archive -LiteralPath (@($artifacts)+@($statePath)) -DestinationPath $zip
    Write-Host "$($state.marker): $ExpectedCommit" -ForegroundColor Green
    Write-Host "Evidence ZIP: $zip"
    Write-Host "ZIP SHA256: $(Hash $zip)"
    Write-Host 'Contract prerequisite only; engineering contract changes require independent readback before frontend wiring. No full V9 acceptance.'
} catch {
    $state.status='Failed'
    $state.marker='V9_FINAL_CONTRACTS_FAIL'
    $state.error=$_.Exception.Message
    SaveState
    Write-Host "$($state.marker): $ExpectedCommit" -ForegroundColor Red
    Write-Host "Evidence directory: $out"
    throw
}

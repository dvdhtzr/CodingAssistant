# V9.2/3 connected workflow and combined V9.4/5 engineering schema gate.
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
    foreach ($class in @('DiscoveryEndpointTests','PlanningEndpointTests','DelegationEndpointTests','CollaborationWorkflowTests','LeadReviewWorkflowTests','QaReviewWorkflowTests')) {
        RunStage ("host-"+$class) 'dotnet.exe' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter-class',("CodingAssistant.Host.Tests."+$class),'--output','Detailed','--no-progress','--no-ansi')
    }
    RunStage 'frontend-unit' 'cmd.exe' @('/d','/c','npm.cmd','test') $web
    RunStage 'frontend-build' 'cmd.exe' @('/d','/c','npm.cmd','run','build') $web
    RunStage 'product-browser' 'node.exe' @('--test','--test-concurrency=1','tests/product.browser.test.mjs') $web

    Guard
    $artifacts=@($core,$optional,$types,$report,$repeatTypes,$repeatReport,$nextTypes,$nextRepeat,$engineeringTypes,$engineeringRepeat)
    $artifacts+=@(Get-ChildItem -LiteralPath $out -File | Where-Object { $_.Name -like '*.stdout.txt' -or $_.Name -like '*.stderr.txt' } | ForEach-Object FullName)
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

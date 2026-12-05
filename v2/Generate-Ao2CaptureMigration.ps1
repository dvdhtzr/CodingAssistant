# Generates the approved G1 schema migration using the owner-local .NET EF tooling.
# Explicit -Publish pushes only the generated migration commit to the AO2 draft branch.
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidatePattern('^[a-f0-9]{40}$')]
    [string] $ExpectedCommit,
    [switch] $Publish
)
$ErrorActionPreference = 'Stop'
$v2 = $PSScriptRoot
$root = Split-Path -Parent $v2
$branch = 'feature/agent-observatory-ao2'
$expectedRoot = Join-Path $env:USERPROFILE 'source\repos\CodingAssistant-Observatory'
if ([IO.Path]::GetFullPath($root) -ine [IO.Path]::GetFullPath($expectedRoot)) {
    throw 'Refusing to generate outside the dedicated Observatory worktree.'
}
function Invoke-Checked {
    param([string] $Executable, [string[]] $Arguments)
    Write-Host ">> $Executable $($Arguments -join ' ')"
    & $Executable @Arguments
    if ($LASTEXITCODE -ne 0) { throw "Command failed ($LASTEXITCODE): $Executable" }
}
$head = & git -C $root rev-parse HEAD
if ($LASTEXITCODE -ne 0 -or $head -cne $ExpectedCommit) { throw "Unexpected HEAD: $head" }
$dirty = & git -C $root status --porcelain
if ($LASTEXITCODE -ne 0 -or $dirty) { throw 'Worktree is dirty or unavailable.' }
Invoke-Checked git @('-C', $root, 'fetch', 'origin', $branch)
$remote = & git -C $root rev-parse "origin/$branch"
if ($LASTEXITCODE -ne 0 -or $remote -cne $ExpectedCommit) { throw "Unexpected remote HEAD: $remote" }

$project = 'src\CodingAssistant.Infrastructure'
$migrationDir = 'v2/src/CodingAssistant.Infrastructure/Persistence/Migrations'
$snapshot = "$migrationDir/AppDbContextModelSnapshot.cs"
Push-Location $v2
try {
    Invoke-Checked dotnet @('format', 'CodingAssistant.slnx', '--verify-no-changes')
    Invoke-Checked dotnet @('build', 'CodingAssistant.slnx')
    Invoke-Checked dotnet @('ef', 'migrations', 'add', 'ObservatoryProtectedCapture',
        '--project', $project, '--startup-project', $project, '--output-dir', 'Persistence/Migrations')
    $tracked = @(& git -C $root diff --name-only)
    if ($LASTEXITCODE -ne 0) { throw 'Cannot inspect generated snapshot.' }
    $new = @(& git -C $root ls-files --others --exclude-standard)
    if ($LASTEXITCODE -ne 0) { throw 'Cannot inspect generated migration.' }
    if ($tracked.Count -ne 1 -or $tracked[0] -cne $snapshot -or $new.Count -ne 2) {
        throw 'Unexpected generated file set. Do not publish; inspect git status.'
    }
    $migration = @($new | Where-Object {
        $_ -cmatch ('^' + [regex]::Escape($migrationDir) + '/[0-9]{14}_ObservatoryProtectedCapture\.cs$')
    })
    if ($migration.Count -ne 1) { throw 'Expected exactly one generated migration.' }
    $designer = $migration[0] -replace '\.cs$', '.Designer.cs'
    if ($new -cnotcontains $designer) { throw 'Generated migration designer missing.' }
    $source = Get-Content (Join-Path $root $migration[0]) -Raw
    $downIndex = $source.IndexOf('protected override void Down', [StringComparison]::Ordinal)
    if ($downIndex -lt 0) { throw 'Cannot locate generated migration Down.' }
    $up = $source.Substring(0, $downIndex)
    $down = $source.Substring($downIndex)
    $upOps = @([regex]::Matches($up, 'migrationBuilder\.(\w+)\(') | ForEach-Object { $_.Groups[1].Value })
    $downOps = @([regex]::Matches($down, 'migrationBuilder\.(\w+)\(') | ForEach-Object { $_.Groups[1].Value })
    if (@($upOps | Where-Object { $_ -cnotin @('CreateTable', 'CreateIndex') }).Count -ne 0 -or
        @($upOps | Where-Object { $_ -ceq 'CreateTable' }).Count -ne 2 -or
        $downOps.Count -ne 2 -or @($downOps | Where-Object { $_ -cne 'DropTable' }).Count -ne 0) {
        throw 'Migration is not strictly additive; do not publish.'
    }
    foreach ($table in @('observatory_recording_policies', 'observatory_protected_captures')) {
        $name = 'name:\s*"' + $table + '"'
        if ($up -cnotmatch $name -or $down -cnotmatch $name) { throw "Expected table missing: $table" }
    }
    Write-Host 'Generated migration (reviewed operation types and table names):'
    Write-Host $source
    Invoke-Checked dotnet @('format', 'CodingAssistant.slnx', '--verify-no-changes')
    Invoke-Checked dotnet @('build', 'CodingAssistant.slnx')
    Invoke-Checked dotnet @('ef', 'migrations', 'has-pending-model-changes',
        '--project', $project, '--startup-project', $project)
    $files = @($migration[0], $designer, $snapshot)
    Invoke-Checked git (@('-C', $root, 'add', '--') + $files)
    $staged = @(& git -C $root diff --cached --name-only)
    if ($LASTEXITCODE -ne 0 -or $staged.Count -ne 3 -or
        @(Compare-Object ($files | Sort-Object) ($staged | Sort-Object)).Count -ne 0) {
        throw 'Unexpected staged changes; do not publish.'
    }
    Invoke-Checked git @('-C', $root, 'commit', '-m', 'feat(observatory): generate additive protected capture EF migration')
    $generated = & git -C $root rev-parse HEAD
    if ($LASTEXITCODE -ne 0 -or $generated -cnotmatch '^[a-f0-9]{40}$') { throw 'Cannot resolve migration commit.' }
    $parent = & git -C $root rev-parse 'HEAD^'
    if ($LASTEXITCODE -ne 0 -or $parent -cne $ExpectedCommit) { throw 'Unexpected migration parent.' }
    $dirty = & git -C $root status --porcelain
    if ($LASTEXITCODE -ne 0 -or $dirty) { throw 'Unexpected worktree changes after migration commit.' }
    if ($Publish) {
        Invoke-Checked git @('-C', $root, 'fetch', 'origin', $branch)
        $remote = & git -C $root rev-parse "origin/$branch"
        if ($LASTEXITCODE -ne 0 -or $remote -cne $ExpectedCommit) { throw 'Draft branch changed; do not overwrite.' }
        Invoke-Checked git @('-C', $root, 'push', 'origin', "HEAD:refs/heads/$branch")
        Write-Host 'AO2_G1_MIGRATION_PUBLISHED' -ForegroundColor Green
    }
    Write-Host "Migration commit: $generated"
} finally {
    Pop-Location
}

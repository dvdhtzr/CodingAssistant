<#
.SYNOPSIS
Runs the full validation on Windows and measures how much of the Windows-only code the tests reach.

.DESCRIPTION
Run it from a clean checkout of the exact commit to accept. It checks that commit only, uses no model,
and never opens the application's real data. See docs/WINDOWS_ACCEPTANCE.md.

It ends with "WINDOWS ACCEPTANCE: PASSED" and exit code 0 only when every step passed.
Works in Windows PowerShell 5.1 and in PowerShell 7.
#>
[CmdletBinding()]
param(
    # Where the log, test results, coverage and summary go. Default: a new folder in the temporary folder.
    [string]$ReportDirectory
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$failures = New-Object System.Collections.Generic.List[string]
$summary = New-Object System.Collections.Generic.List[string]

function Add-Summary([string]$Line) { $summary.Add($Line); Write-Host $Line }

# Native programs do not stop a script when they fail, so every one goes through here.
# A failed step is recorded and the script continues, so one run shows as much as possible.
function Invoke-Step([string]$Name, [scriptblock]$Command) {
    Write-Host ''
    Write-Host "=== $Name"
    $started = Get-Date
    $problem = $null
    $global:LASTEXITCODE = 0
    try {
        # Out-Host sends native output through PowerShell, so the log file contains it.
        & $Command | Out-Host
        if ($LASTEXITCODE -ne 0) { $problem = "exit code $LASTEXITCODE" }
    }
    catch { $problem = $_.Exception.Message }
    $minutes = '{0:n1} min' -f ((Get-Date) - $started).TotalMinutes
    if ($problem) {
        $failures.Add($Name)
        Add-Summary "FAILED  $Name ($minutes): $problem"
        return
    }
    Add-Summary "passed  $Name ($minutes)"
}

# An empty value is not the same as no value in every PowerShell version, so remove what was not set before.
function Restore-Environment([hashtable]$Saved) {
    foreach ($name in $Saved.Keys) {
        if ($null -eq $Saved[$name]) { Remove-Item -LiteralPath "Env:$name" -ErrorAction SilentlyContinue }
        else { Set-Item -LiteralPath "Env:$name" -Value $Saved[$name] }
    }
}

# Name, size and time of every file. Contents are never read.
function Get-Fingerprint([string]$Directory) {
    if (-not (Test-Path -LiteralPath $Directory)) { return 'absent' }
    $files = Get-ChildItem -LiteralPath $Directory -Recurse -Force -File | Sort-Object FullName |
        ForEach-Object { '{0}|{1}|{2}' -f $_.FullName, $_.Length, $_.LastWriteTimeUtc.Ticks }
    return (@($files) -join "`n")
}

function Show-TestResults {
    $results = @(Get-ChildItem -LiteralPath $ReportDirectory -Filter *.trx)
    if ($results.Count -eq 0) { throw 'No test results were written.' }
    $total = 0
    $failed = New-Object System.Collections.Generic.List[string]
    $skipped = New-Object System.Collections.Generic.List[string]
    $reported = New-Object System.Collections.Generic.HashSet[string]
    foreach ($file in $results) {
        $document = New-Object System.Xml.XmlDocument
        $document.Load($file.FullName)
        foreach ($method in $document.GetElementsByTagName('TestMethod')) {
            [void]$reported.Add((($method.GetAttribute('codeBase') -split '[\\/]')[-1] -replace '\.dll$', ''))
        }
        foreach ($result in $document.GetElementsByTagName('UnitTestResult')) {
            $total++
            $name = $result.GetAttribute('testName')
            if ($result.GetAttribute('outcome') -eq 'Failed') { $failed.Add($name) }
            elseif ($result.GetAttribute('outcome') -eq 'NotExecuted') {
                $skipped.Add(('{0}: {1}' -f $name, ($result.InnerText -replace '\s+', ' ').Trim()))
            }
        }
    }
    $skipped | Sort-Object | Set-Content -LiteralPath (Join-Path $ReportDirectory 'skipped-tests.txt') -Encoding UTF8
    Add-Summary "        .NET tests: $total, failed: $($failed.Count), skipped: $($skipped.Count) (reasons in skipped-tests.txt)"
    foreach ($name in $failed) { Add-Summary "        failed test: $name" }

    # A test project that crashes writes no results, so its tests are missing above instead of failed.
    $silent = @(Get-ChildItem -LiteralPath (Join-Path $root 'tests') -Recurse -Filter *.Tests.csproj -File |
            ForEach-Object { $_.BaseName } | Where-Object { -not $reported.Contains($_) } | Sort-Object)
    if ($silent.Count -gt 0) { throw "No results from $($silent -join ', '). See log.txt." }
}

# Measures every source file that asks for Windows or calls it. The list comes from the source,
# so new Windows-only code is included without changing this script.
function Show-WindowsCoverage {
    $report = Join-Path $ReportDirectory 'coverage.cobertura.xml'
    if (-not (Test-Path -LiteralPath $report)) { throw 'No coverage report was written.' }
    $lines = @{}
    $source = Join-Path $root 'src'
    Get-ChildItem -LiteralPath $source -Recurse -Filter *.cs -File |
        Where-Object { $_.FullName -notmatch '[\\/](bin|obj|node_modules)[\\/]' } |
        Where-Object { Select-String -LiteralPath $_.FullName -Quiet -Pattern 'OperatingSystem\.IsWindows\(', 'SupportedOSPlatform\("windows"\)', '\[DllImport\(' } |
        ForEach-Object { $lines[$_.FullName] = @{} }

    # The report can be tens of megabytes, so read it as a stream and skip every other file.
    $reader = [System.Xml.XmlReader]::Create($report, (New-Object System.Xml.XmlReaderSettings -Property @{ DtdProcessing = 'Ignore' }))
    try {
        $current = $null
        $more = $reader.Read()
        while ($more) {
            if ($reader.NodeType -eq 'Element' -and $reader.Name -eq 'class') {
                $current = $lines[$reader.GetAttribute('filename')]
                if ($null -eq $current) { $reader.Skip(); $more = -not $reader.EOF; continue }
            }
            elseif ($reader.NodeType -eq 'Element' -and $reader.Name -eq 'line') {
                # One line can appear for several classes or methods. It counts as covered if any of them ran it.
                $number = $reader.GetAttribute('number')
                $current[$number] = $current[$number] -or ([long]$reader.GetAttribute('hits') -gt 0)
            }
            $more = $reader.Read()
        }
    }
    finally { $reader.Dispose() }

    $rows = foreach ($file in $lines.Keys) {
        $all = $lines[$file].Count
        if ($all -eq 0) { continue } # Declarations only, or a project no test loads. Listed below.
        $covered = @($lines[$file].Values | Where-Object { $_ }).Count
        [pscustomobject]@{
            Percent = [math]::Round(100 * $covered / $all); Covered = $covered; Lines = $all
            File = $file.Substring($source.Length + 1)
        }
    }
    $rows = @($rows | Sort-Object Percent, File)
    if ($rows.Count -eq 0) { throw 'The coverage report contains none of the Windows-only files.' }
    $rows | Export-Csv -LiteralPath (Join-Path $ReportDirectory 'windows-coverage.csv') -NoTypeInformation -Encoding UTF8
    $sum = $rows | Measure-Object Covered, Lines -Sum
    Add-Summary ('        Files with Windows-only code: {0}, lines covered: {1} of {2} ({3}%)' -f $rows.Count, $sum[0].Sum, $sum[1].Sum,
        [math]::Round(100 * $sum[0].Sum / $sum[1].Sum))
    foreach ($row in $rows) { Add-Summary ('        {0,4}%  {1,4} of {2,4}  {3}' -f $row.Percent, $row.Covered, $row.Lines, $row.File) }
    foreach ($file in ($lines.Keys | Where-Object { $lines[$_].Count -eq 0 } | Sort-Object)) {
        Add-Summary "        no measured lines    $($file.Substring($source.Length + 1))"
    }
}

# --- Checks before anything runs. These stop the script at once. ---

if ($env:OS -ne 'Windows_NT') { throw 'This script accepts the application on Windows. On another system, see docs/LOCAL_VALIDATION.md.' }
foreach ($tool in 'git', 'dotnet', 'node', 'npm') {
    if (-not (Get-Command $tool -ErrorAction SilentlyContinue)) { throw "'$tool' is not installed or not on PATH." }
}
if (Get-Process -Name CodingAssistant.Host -ErrorAction SilentlyContinue) {
    throw 'CodingAssistant is running. Close it and start this script again.'
}
if (-not $ReportDirectory) {
    $ReportDirectory = Join-Path ([System.IO.Path]::GetTempPath()) ('CodingAssistant-acceptance-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
}
$ReportDirectory = $PSCmdlet.GetUnresolvedProviderPathFromPSPath($ReportDirectory)
if (Test-Path -LiteralPath $ReportDirectory) { throw "The report folder already exists: $ReportDirectory" }

# The location only. It is never passed to the application or its tests.
$realData = $env:CodingAssistant__DataDirectory
if (-not $realData) {
    $realData = Join-Path (Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'CodingAssistant') 'v2'
}

Push-Location $root
$savedEnvironment = @{}
$passed = $false
try {
    $commit = git rev-parse HEAD
    if ($LASTEXITCODE -ne 0) { throw 'This folder is not a Git checkout.' }
    if (git status --porcelain) { throw 'This checkout has local changes. Use a clean one, as docs/WINDOWS_ACCEPTANCE.md describes.' }
    # The build enforces formatting, and on Windows that includes Windows line endings.
    if (-not [System.IO.File]::ReadAllText((Join-Path $root 'Directory.Build.props')).Contains("`r`n")) {
        throw 'This checkout has Linux line endings, which fail the build on Windows. Clone it again with "git clone -c core.autocrlf=true".'
    }

    New-Item -ItemType Directory -Path $ReportDirectory | Out-Null
    # CA_* variables switch on live-model and owner-evidence tests, and CodingAssistant__* changes the app's
    # settings. Clear both for this run, and send anything that forgets its own data folder to an empty one.
    foreach ($variable in @(Get-ChildItem Env: | Where-Object { $_.Name -like 'CA_*' -or $_.Name -like 'CodingAssistant__*' })) {
        $savedEnvironment[$variable.Name] = $variable.Value
        Remove-Item -LiteralPath "Env:$($variable.Name)"
    }
    foreach ($entry in @{
            CodingAssistant__DataDirectory = Join-Path $ReportDirectory 'data'
            DOTNET_CLI_TELEMETRY_OPTOUT = '1'; DOTNET_COVERAGE_TELEMETRY_OPTOUT = '1'
        }.GetEnumerator()) {
        if (-not $savedEnvironment.ContainsKey($entry.Key)) { $savedEnvironment[$entry.Key] = [Environment]::GetEnvironmentVariable($entry.Key) }
        Set-Item -LiteralPath "Env:$($entry.Key)" -Value $entry.Value
    }

    Start-Transcript -LiteralPath (Join-Path $ReportDirectory 'log.txt') | Out-Null
    $before = Get-Fingerprint $realData
    Add-Summary "CodingAssistant Windows acceptance of $commit"
    Add-Summary "$([Environment]::OSVersion.VersionString), PowerShell $($PSVersionTable.PSVersion), .NET SDK $(dotnet --version), Node.js $(node --version)"

    # The browser must be there before the validation starts, or it would fail near its end.
    Invoke-Step 'Install the test browser' {
        Push-Location (Join-Path (Join-Path $root 'src') 'CodingAssistant.Web')
        try {
            npm ci
            if ($LASTEXITCODE -eq 0) { npx playwright install chromium }
        }
        finally { Pop-Location }
    }
    Invoke-Step 'Full validation' { & (Join-Path $root 'Test-CodingAssistant.ps1') -Full -ReportDirectory $ReportDirectory }
    Invoke-Step 'Database upgrades match the code' {
        $infrastructure = 'src/CodingAssistant.Infrastructure'
        dotnet tool restore
        if ($LASTEXITCODE -eq 0) {
            dotnet tool run dotnet-ef migrations has-pending-model-changes --project $infrastructure --startup-project $infrastructure --no-build
        }
    }
    Invoke-Step 'Read the test results' { Show-TestResults }
    Invoke-Step 'Measure the Windows-only code' { Show-WindowsCoverage }
    Invoke-Step 'Real data is unchanged' {
        if ((Get-Fingerprint $realData) -cne $before) { throw "Files in $realData changed during this run." }
    }
    Invoke-Step 'Checkout is unchanged' {
        if (git status --porcelain) { throw 'The validation changed files in the checkout.' }
    }
    $passed = $failures.Count -eq 0
}
finally {
    Restore-Environment $savedEnvironment
    Pop-Location
    if ($summary.Count -gt 0) {
        Write-Host ''
        if ($passed) { Add-Summary 'WINDOWS ACCEPTANCE: PASSED' }
        elseif ($failures.Count -gt 0) { Add-Summary "WINDOWS ACCEPTANCE: FAILED at $($failures -join ', ')" }
        else { Add-Summary 'WINDOWS ACCEPTANCE: FAILED, the run did not finish' }
        $summary | Set-Content -LiteralPath (Join-Path $ReportDirectory 'summary.txt') -Encoding UTF8
        Write-Host "Report: $ReportDirectory"
        Stop-Transcript | Out-Null
    }
}
if (-not $passed) { exit 1 }

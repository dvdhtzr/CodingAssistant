[CmdletBinding()]
param(
    [switch]$Full,
    # An existing folder. When given, the .NET tests also write test results (.trx) and coverage there.
    [string]$ReportDirectory
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$web = Join-Path $root 'src\CodingAssistant.Web'

# $ErrorActionPreference does not apply to native programs. Every build and test command
# must go through this function, or its failure would be ignored and reported as PASSED.
function Invoke-Checked([string]$Name, [scriptblock]$Command) {
    # Windows PowerShell turns redirected native warnings into errors, which 'Stop' would end the
    # run on. The exit code decides instead, and it starts at -1 so that a program that is
    # missing also fails. The setting lasts until the function returns.
    $global:LASTEXITCODE = -1
    $ErrorActionPreference = 'Continue'
    & $Command
    if ($LASTEXITCODE -ne 0) {
        throw "CODINGASSISTANT CONSOLIDATED VALIDATION: FAILED at '$Name' (exit code $LASTEXITCODE)"
    }
}

Push-Location $root
try {
    Write-Host "CodingAssistant consolidated validation: $(git rev-parse --short HEAD)"
    Invoke-Checked 'dotnet build' { dotnet build CodingAssistant.slnx }
    Invoke-Checked 'dotnet format' { dotnet format CodingAssistant.slnx --verify-no-changes }
    if ($ReportDirectory) {
        # Same tests, run once. The coverage tool returns the exit code of the command it wraps.
        $coverage = Join-Path $ReportDirectory 'coverage.cobertura.xml'
        Invoke-Checked 'dotnet tool restore' { dotnet tool restore }
        Write-Host 'Running the .NET tests with coverage. This takes several minutes and shows little until it ends.'
        Invoke-Checked 'dotnet test' {
            dotnet tool run dotnet-coverage collect --output-format cobertura --output $coverage -- `
                dotnet test --solution CodingAssistant.slnx --no-build --no-progress `
                    --results-directory $ReportDirectory --report-xunit-trx
        }
    }
    else { Invoke-Checked 'dotnet test' { dotnet test --solution CodingAssistant.slnx } }

    Push-Location $web
    try {
        if ($Full) { Invoke-Checked 'npm ci' { npm ci } }
        Invoke-Checked 'npm run lint' { npm run lint }
        Invoke-Checked 'npm run format:check' { npm run format:check }
        Invoke-Checked 'npm test' { npm test }
        Invoke-Checked 'npm run build' { npm run build }
        if ($Full) { Invoke-Checked 'npm run test:browser' { npm run test:browser } }
    }
    finally { Pop-Location }

    Write-Host 'CODINGASSISTANT CONSOLIDATED VALIDATION: PASSED'
}
finally { Pop-Location }

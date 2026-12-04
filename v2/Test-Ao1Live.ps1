# Owner-local AO1 acceptance: an isolated v2 host and one explicitly requested
# local Product Owner interview. This does not run generated code or change existing data.
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string] $Model,
    [ValidateRange(1024, 65535)]
    [int] $Port = 5100,
    [switch] $VerifyBrowserCorrelation
)
$ErrorActionPreference = 'Stop'
$hostDir = Join-Path $PSScriptRoot 'src\CodingAssistant.Host'
$dll = Join-Path $hostDir 'bin\Debug\net10.0\CodingAssistant.Host.dll'
$index = Join-Path $hostDir 'wwwroot\observatory\index.html'
if (!(Test-Path $dll) -or !(Test-Path $index)) {
    throw 'Build the v2 solution and frontend first.'
}
$web = Join-Path $PSScriptRoot 'src\CodingAssistant.Web'
if ($VerifyBrowserCorrelation) {
    $node = (Get-Command node.exe -ErrorAction Stop).Source
    if (!(Test-Path (Join-Path $web 'node_modules\playwright\package.json'))) {
        throw 'Playwright is not installed in the Observatory frontend. Run the locked frontend setup first.'
    }
}
$probe = New-Object System.Net.Sockets.TcpClient
try {
    try { $probe.Connect('127.0.0.1', $Port) } catch [System.Net.Sockets.SocketException] {}
    if ($probe.Connected) { throw "Port $Port is occupied; select a free port." }
} finally { $probe.Dispose() }

$bytes = New-Object byte[] 32
$rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
try { $rng.GetBytes($bytes) } finally { $rng.Dispose() }
$token = [BitConverter]::ToString($bytes).Replace('-', '').ToLowerInvariant()
[Array]::Clear($bytes, 0, $bytes.Length)
$data = Join-Path $env:LOCALAPPDATA ('CodingAssistant\ao1-validation\' + [Guid]::NewGuid().ToString('N'))
$settings = @{
    CodingAssistant__Port = [string]$Port
    CodingAssistant__DataDirectory = $data
    CodingAssistant__OwnerToken = $token
    CodingAssistant__ObservatoryEnabled = 'true'
}
$prior = @{}
$process = $null
try {
    foreach ($name in $settings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
        [Environment]::SetEnvironmentVariable($name, $settings[$name], 'Process')
    }
    try {
        $process = Start-Process -FilePath 'dotnet' -ArgumentList ('"' + $dll + '"') -WorkingDirectory $hostDir -PassThru
    } finally {
        foreach ($name in $prior.Keys) {
            [Environment]::SetEnvironmentVariable($name, $prior[$name], 'Process')
        }
    }

    $base = "http://127.0.0.1:$Port"
    $headers = @{ Authorization = "Bearer $token" }
    $ready = $false
    for ($i = 0; $i -lt 60; $i++) {
        if ($process.HasExited) { throw 'Isolated v2 host exited during startup.' }
        try {
            $status = Invoke-RestMethod -Uri "$base/api/status" -Headers $headers -TimeoutSec 2
            if ($status.generation -eq 'v2' -and !$status.executionEnabled) { $ready = $true; break }
        } catch { Start-Sleep -Milliseconds 500 }
    }
    if (!$ready) { throw 'Isolated host readiness not established.' }

    $installed = (Invoke-RestMethod -Uri "$base/api/models" -Headers $headers).models
    if ($installed -cnotcontains $Model) { throw 'Selected model is not installed; choose an exact installed Ollama tag.' }
    $project = Invoke-RestMethod -Method Post -Uri "$base/api/projects" -Headers $headers -ContentType 'application/json' -Body (@{
        requestId = [Guid]::NewGuid().ToString('N')
        title = 'AO1 owner-local acceptance'
        objective = 'Plan a simple offline notes application. Product discovery only.'
    } | ConvertTo-Json -Compress)
    $path = "$base/api/projects/$($project.id)"
    Write-Host "Isolated host: $base; project: $($project.id); model: $Model"
    if (!$VerifyBrowserCorrelation) {
        Start-Process "$base/observatory"
        Write-Host 'Select the acceptance project and verify Live. Arrange the browser alongside this terminal.'
        $null = Read-Host 'Press Enter to request one actual local Product Owner interview turn'
    }
    $turnFailed = $false
    try {
        $null = Invoke-RestMethod -Method Post -Uri "$path/interview/turns" -Headers $headers -ContentType 'application/json' -TimeoutSec 1800 -Body (@{
            expectedSequence = 0
            message = $null
            model = $Model
        } | ConvertTo-Json -Compress)
    } catch {
        $turnFailed = $true
        Write-Warning 'Interview did not complete successfully; inspect the recorded lifecycle below.'
    }
    $page = Invoke-RestMethod -Uri "$path/activity?limit=200" -Headers $headers
    $page.events | Select-Object sequence, kind, actor, referenceId | Format-Table -AutoSize
    $leaseRows = (Invoke-RestMethod -Uri "$path/inference-leases?limit=200" -Headers $headers).leases
    $leaseRows | Select-Object id, role, model, state, startedUtc, finishedUtc | Format-Table -AutoSize
    $starts = @($page.events | Where-Object { $_.kind -eq 'OllamaRequestStarted' -and $_.actor -eq 'ProductOwner' })
    $accepted = @($page.events | Where-Object { $_.kind -eq 'OllamaResponseAccepted' -and $_.referenceId -in $starts.referenceId })
    if (!$turnFailed -and $starts.Count -gt 0 -and $accepted.Count -gt 0) {
        Write-Host 'AO1_LIVE_PROVIDER_PATH_PASS (API evidence only; browser/performance acceptance still pending)'
    } else {
        Write-Warning 'AO1_LIVE_PROVIDER_PATH_NOT_QUALIFIED'
    }
    if ($VerifyBrowserCorrelation) {
        # Exactly one known matching pair in this disposable project is sufficient.
        if ($turnFailed -or $starts.Count -ne 1 -or $accepted.Count -ne 1) {
            throw 'Expected one successful actual-provider lifecycle; browser correlation not qualified.'
        }
        $start = $starts[0]
        $end = $accepted[0]
        $lease = @($leaseRows | Where-Object { $_.id -ceq $start.referenceId })
        if ($lease.Count -ne 1 -or $lease[0].state -cne 'ResponseAccepted' -or
            $lease[0].role -cne 'ProductOwner' -or $lease[0].model -cne $Model -or
            $end.referenceId -cne $start.referenceId -or $end.sequence -le $start.sequence -or
            $start.referenceType -cne 'OllamaRequest' -or $end.referenceType -cne 'OllamaRequest') {
            throw 'Persisted event/lease correlation failed.'
        }
        if ($page.events.Count -gt 100) { throw 'Unexpected event count for this one-turn fixture.' }
        $sequences = ($page.events | ForEach-Object { $_.sequence }) -join ','
        # Run the installed Playwright module from the frontend directory; no API
        # interception, no owner token passed to Node, no production browser profile.
        $browserCheck = @'
import assert from 'node:assert/strict';
import { chromium } from 'playwright';

const [base, project, start, end, leaseId, sequenceCsv] = process.argv.slice(2);
assert.match(base, /^http:\/\/127\.0\.0\.1:\d+$/);
assert.match(project, /^[a-f0-9]{32}$/);
assert.ok(leaseId);
const expected = sequenceCsv.split(',').map(Number).reverse();
assert.equal(new Set(expected).size, expected.length);
const browser = await chromium.launch();
try {
  const context = await browser.newContext({ viewport: { width: 1920, height: 1080 } });
  const page = await context.newPage();
  async function verifyRows(p) {
    const projectSelect = p.getByRole('combobox', { name: 'Project', exact: true });
    await projectSelect.locator('option[value="' + project + '"]').waitFor({ state: 'attached' });
    if (await projectSelect.inputValue() !== project) await projectSelect.selectOption(project);
    await p.getByText('Live', { exact: true }).and(p.getByRole('status')).waitFor({ timeout: 20_000 });
    await p.waitForFunction(ids => {
      const rows = [...document.querySelectorAll('.event-seq')].map(row => Number(row.textContent.slice(1)));
      return JSON.stringify(rows) === JSON.stringify(ids);
    }, expected, { timeout: 20_000 });
    assert.deepEqual(await p.locator('.event-seq').evaluateAll(rows =>
      rows.map(row => Number(row.textContent.slice(1)))), expected);
  }
  async function inspect(p, sequence, kind) {
    await p.locator('.event').filter({ has: p.getByText('#' + sequence, { exact: true }) }).click();
    const fields = { Sequence: sequence, Kind: kind, Actor: 'ProductOwner',
      'Reference type': 'OllamaRequest', 'Reference ID': leaseId,
      'Lease state (at readback)': 'ResponseAccepted' };
    await p.waitForFunction(expectedFields => {
      const actual = Object.fromEntries([...document.querySelectorAll('.inspector dl > div')].map(row =>
        [row.querySelector('dt').textContent, row.querySelector('dd').textContent]));
      return Object.entries(expectedFields).every(([key, value]) => actual[key] === value);
    }, fields, { timeout: 20_000 });
    console.log(kind + ': sequence, actor, reference and persisted lease state match');
  }
  async function verify(p) {
    await verifyRows(p);
    await inspect(p, start, 'OllamaRequestStarted');
    await inspect(p, end, 'OllamaResponseAccepted');
  }
  await page.goto(base + '/observatory');
  await verify(page);
  await page.reload();
  await verify(page);
  console.log('Refresh: exact retained events and inspector correlation preserved');
  const second = await browser.newContext({ viewport: { width: 1920, height: 1080 } });
  try {
    const other = await second.newPage();
    await other.goto(base + '/observatory');
    await verify(other);
    await other.getByRole('button', { name: 'Pause display', exact: true }).click();
    assert.equal(await page.getByRole('button', { name: 'Pause display', exact: true }).count(), 1);
  } finally {
    await second.close();
  }
  await verify(page);
  console.log('Second independent browser: exact correlation; pause and close did not affect first');
} finally {
  await browser.close();
}
'@
        Push-Location $web
        try {
            $browserCheck | & $node --input-type=module - $base $project.id ([string]$start.sequence) ([string]$end.sequence) $start.referenceId $sequences
            if ($LASTEXITCODE -ne 0) { throw 'Actual-provider browser correlation failed.' }
        } finally {
            Pop-Location
        }
        Write-Host 'AO1_ACTUAL_PROVIDER_BROWSER_CORRELATION_PASS' -ForegroundColor Green
    } else {
        Write-Host 'Compare the exact sequence/lease IDs in Observatory, refresh, pause/return live, and verify connection state.'
        $null = Read-Host 'Press Enter to stop only the isolated validation host'
    }
} finally {
    if ($null -ne $process -and !$process.HasExited) {
        Stop-Process -Id $process.Id -ErrorAction SilentlyContinue
    }
    Remove-Variable token, headers, settings -ErrorAction SilentlyContinue
    Write-Host "Validation data retained locally at $data (do not commit private runtime data)."
}

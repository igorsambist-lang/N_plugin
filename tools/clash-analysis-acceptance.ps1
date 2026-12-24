param(
    [string]$OutputDirectory = '',
    [switch]$SkipManage,
    [switch]$IncludePublication,
    [string]$BcfSchemaDirectory = ''
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if ([string]::IsNullOrWhiteSpace($OutputDirectory)) { $OutputDirectory = Join-Path $root 'dist\clash-analysis-acceptance' }
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
New-Item -ItemType Directory -Force $OutputDirectory | Out-Null
$script:StartedAtUtc = [DateTime]::UtcNow
$script:Steps = New-Object System.Collections.Generic.List[object]
$script:ManageVerified = $false
$script:ManageSkipped = [bool]$SkipManage
$script:PublicationVerified = $false
$script:BcfVerified = $false
if ($IncludePublication -and $SkipManage) { throw '-IncludePublication requires Manage integration; remove -SkipManage.' }
$script:Succeeded = $false
$summaryPath = Join-Path $OutputDirectory 'acceptance.json'
$manager = Join-Path $root 'src\NPlugin.Manager\bin\Debug\net8.0-windows\NPlugin.Manager.exe'

function Write-Summary {
    $status = [ordered]@{
        schemaVersion = '1.0'
        startedAtUtc = $script:StartedAtUtc.ToString('O')
        completedAtUtc = [DateTime]::UtcNow.ToString('O')
        succeeded = $script:Succeeded
        manageVerified = $script:ManageVerified
        manageSkipped = $script:ManageSkipped
        publicationVerified = $script:PublicationVerified
        publicationRequested = [bool]$IncludePublication
        bcfVerified = $script:BcfVerified
        steps = $script:Steps
        interactiveNotRun = @(
            'Revit interactive sidecar export and model verification',
            'Navisworks interactive RenderPlugin/picking/camera synchronization',
            'Coordinator pilot, real revision transition and Desktop UI mass publish',
            'Third-party BCF viewer import'
        )
        artifacts = [ordered]@{
            ui1000 = Join-Path $OutputDirectory 'ui-1000.png'
            ui50000 = Join-Path $OutputDirectory 'ui-50000.png'
            policyEditor = Join-Path $OutputDirectory 'priority-policy-editor.png'
            bcf = Join-Path $OutputDirectory 'bcf\analysis.bcf'
            manage = Join-Path $OutputDirectory 'manage'
            publication = Join-Path $OutputDirectory 'manage\publication\publication-result.json'
        }
    }
    $status | ConvertTo-Json -Depth 8 | Set-Content -Path $summaryPath -Encoding UTF8
}

function Invoke-Step([string]$Name, [scriptblock]$Action) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    Write-Host "`n=== $Name ==="
    try {
        & $Action
        $watch.Stop()
        $script:Steps.Add([ordered]@{ name = $Name; succeeded = $true; elapsedMilliseconds = $watch.ElapsedMilliseconds })
        Write-Summary
    }
    catch {
        $watch.Stop()
        $script:Steps.Add([ordered]@{ name = $Name; succeeded = $false; elapsedMilliseconds = $watch.ElapsedMilliseconds; error = $_.Exception.Message })
        Write-Summary
        throw
    }
}

function Invoke-NativeProcess([string]$FilePath, [string[]]$Arguments, [string]$LogPrefix) {
    $stdout = Join-Path $OutputDirectory ($LogPrefix + '.stdout.log')
    $stderr = Join-Path $OutputDirectory ($LogPrefix + '.stderr.log')
    $quoted = @($Arguments | ForEach-Object { if ($null -eq $_) { '""' } else { '"' + $_ + '"' } })
    $process = Start-Process -FilePath $FilePath -ArgumentList $quoted -Wait -PassThru -NoNewWindow -RedirectStandardOutput $stdout -RedirectStandardError $stderr
    return [PSCustomObject]@{ ExitCode = $process.ExitCode; StdOut = $stdout; StdErr = $stderr }
}
function Assert-NativeSuccess($Result) {
    if ($Result.ExitCode -ne 0) {
        $details = ''
        if (Test-Path $Result.StdErr) { $details = (Get-Content $Result.StdErr -Raw) }
        throw "Native process failed with exit code $($Result.ExitCode): $details"
    }
}

try {
    Invoke-Step 'Unit and integration tests' {
        & dotnet test (Join-Path $root 'tests\NPlugin.Core.Tests\NPlugin.Core.Tests.csproj') --no-restore --verbosity minimal
        if ($LASTEXITCODE -ne 0) { throw "dotnet test failed: $LASTEXITCODE" }
    }
    Invoke-Step 'Debug build' {
        & dotnet build (Join-Path $root 'NPlugin.sln') --no-restore --verbosity quiet
        if ($LASTEXITCODE -ne 0) { throw "Debug build failed: $LASTEXITCODE" }
    }
    Invoke-Step 'Release build' {
        & dotnet build (Join-Path $root 'NPlugin.sln') -c Release --no-restore --verbosity quiet
        if ($LASTEXITCODE -ne 0) { throw "Release build failed: $LASTEXITCODE" }
    }
    Invoke-Step 'Linked WPF 1000' {
        $image = Join-Path $OutputDirectory 'ui-1000.png'
        $native = Invoke-NativeProcess $manager @('--clash-analysis-ui-probe', '1000', $image) 'wpf-1000'
        Assert-NativeSuccess $native
        $probe = Get-Content ($image + '.json') -Raw | ConvertFrom-Json
        if ($probe.resultCount -ne 1000 -or $probe.firstPageRows -ne 100 -or $probe.nextPageRows -ne 100 -or $probe.snapshotResultsRetained -ne 0 -or
            -not (Test-Path $image) -or (Get-Item $image).Length -eq 0) { throw 'WPF 1000 process, JSON invariants or PNG failed.' }
    }
    Invoke-Step 'Linked WPF 50000' {
        $image = Join-Path $OutputDirectory 'ui-50000.png'
        $native = Invoke-NativeProcess $manager @('--clash-analysis-ui-probe', '50000', $image) 'wpf-50000'
        Assert-NativeSuccess $native
        $probe = Get-Content ($image + '.json') -Raw | ConvertFrom-Json
        if ($probe.resultCount -ne 50000 -or $probe.firstPageRows -ne 100 -or $probe.nextPageRows -ne 100 -or $probe.snapshotResultsRetained -ne 0 -or
            -not (Test-Path $image) -or (Get-Item $image).Length -eq 0) { throw 'WPF 50000 process, JSON invariants or PNG failed.' }
    }
    Invoke-Step 'PriorityPolicy editor WPF' {
        $image = Join-Path $OutputDirectory 'priority-policy-editor.png'
        $native = Invoke-NativeProcess $manager @('--priority-policy-editor-probe', $image) 'priority-policy-editor'
        Assert-NativeSuccess $native
        if (-not (Test-Path $image) -or (Get-Item $image).Length -eq 0) { throw 'Policy editor process succeeded but PNG is missing or empty.' }
    }
    if (-not [string]::IsNullOrWhiteSpace($BcfSchemaDirectory)) {
        Invoke-Step 'BCF official/external XSD validation' {
            $schemaPath = [IO.Path]::GetFullPath($BcfSchemaDirectory)
            $native = Invoke-NativeProcess $manager @('--clash-analysis-bcf-probe', (Join-Path $OutputDirectory 'bcf'), $schemaPath) 'bcf-validation'
            Assert-NativeSuccess $native
            $probe = Get-Content (Join-Path $OutputDirectory 'bcf\probe.json') -Raw | ConvertFrom-Json
            if (-not $probe.valid -or $probe.topicCount -ne 1 -or $probe.errors.Count -ne 0 -or -not (Test-Path $probe.path) -or (Get-Item $probe.path).Length -eq 0) {
                throw 'BCF process, XSD result or archive verification failed.'
            }
            $script:BcfVerified = $true
        }
    }
    if ($SkipManage) {
        $script:Steps.Add([ordered]@{ name = 'Manage 2025'; succeeded = $false; skipped = $true; reason = 'Explicit -SkipManage; not verified.' })
        Write-Summary
    }
    else {
        Invoke-Step 'Manage 2025 integration' {
            $manageOutput = Join-Path $OutputDirectory 'manage'
            & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'tools\navisworks-integration.ps1') -ManageYear 2025 -OutputDirectory $manageOutput
            if ($LASTEXITCODE -ne 0) { throw "Manage integration failed: $LASTEXITCODE" }
            $manage = Get-Content (Join-Path $manageOutput 'adapter-response.json') -Raw | ConvertFrom-Json
            $analysis = Get-Content (Join-Path $manageOutput 'analysis\adapter-response.json') -Raw | ConvertFrom-Json
            if (-not $manage.succeeded -or -not $manage.reopenVerified -or -not $manage.updateVerified -or -not $analysis.succeeded -or $manage.tests[0].resultCount -le 0) {
                throw 'Manage response does not confirm analysis, reopen, update and non-empty clash results.'
            }
            $script:ManageVerified = $true
        }
    }
    if ($IncludePublication) {
        Invoke-Step 'Manage Approved publication and idempotent repeat' {
            $manageOutput = Join-Path $OutputDirectory 'manage'
            $publicationOutput = Join-Path $manageOutput 'publication'
            & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'tools\clash-analysis-publication-integration.ps1') -ManageYear 2025 -SourceDirectory $manageOutput -OutputDirectory $publicationOutput
            if ($LASTEXITCODE -ne 0) { throw "Manage publication integration failed: $LASTEXITCODE" }
            $publication = Get-Content (Join-Path $publicationOutput 'publication-result.json') -Raw | ConvertFrom-Json
            if (-not $publication.succeeded -or -not $publication.readbackVerified -or -not $publication.repeatIdempotent -or
                -not $publication.conflictRejectedAtomically -or -not $publication.sourceNwfUnchanged -or -not $publication.sourceNwcUnchanged) {
                throw 'Manage publication response does not confirm Approved, idempotency, atomic conflict rejection and unchanged inputs.'
            }
            $script:PublicationVerified = $true
        }
    }
    Invoke-Step 'Native process failure propagation' {
        $failure = Invoke-NativeProcess 'powershell.exe' @('-NoProfile', '-Command', 'exit 7') 'negative-process'
        if ($failure.ExitCode -ne 7) { throw "Expected exit code 7, actual $($failure.ExitCode)." }
        $detected = $false
        try { Assert-NativeSuccess $failure } catch { $detected = $_.Exception.Message.Contains('exit code 7') }
        if (-not $detected) { throw 'Native nonzero exit code was not propagated with diagnostic details.' }
    }
    Invoke-Step 'Git diff check' {
        & git -C $root diff --check
        if ($LASTEXITCODE -ne 0) { throw "git diff --check failed: $LASTEXITCODE" }
    }
    $script:Succeeded = $true
    Write-Summary
    Write-Host "`nAcceptance artifacts: $OutputDirectory"
}
catch {
    Write-Summary
    throw
}

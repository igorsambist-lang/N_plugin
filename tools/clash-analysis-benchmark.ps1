param(
    [ValidateRange(1, 10)]
    [int]$Iterations = 3,
    [string]$OutputDirectory = '',
    [switch]$SkipWpf
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if ([string]::IsNullOrWhiteSpace($OutputDirectory)) { $OutputDirectory = Join-Path $root 'dist\clash-analysis-benchmark' }
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
New-Item -ItemType Directory -Force $OutputDirectory | Out-Null
$summaryPath = Join-Path $OutputDirectory 'benchmark.json'
$testProject = Join-Path $root 'tests\NPlugin.Core.Tests\NPlugin.Core.Tests.csproj'
$manager = Join-Path $root 'src\NPlugin.Manager\bin\Debug\net8.0-windows\NPlugin.Manager.exe'
$pipeline = New-Object System.Collections.Generic.List[object]
$wpf = New-Object System.Collections.Generic.List[object]

function Percentile([array]$Values, [double]$Fraction) {
    $sorted = @($Values | Sort-Object)
    return $sorted[[Math]::Ceiling($sorted.Count * $Fraction) - 1]
}
function Statistics([array]$Values) {
    return [ordered]@{
        min = ($Values | Measure-Object -Minimum).Minimum
        p50 = Percentile $Values 0.50
        p95 = Percentile $Values 0.95
        max = ($Values | Measure-Object -Maximum).Maximum
    }
}
function Write-Result([bool]$Succeeded, [string]$Error = '') {
    [ordered]@{
        schemaVersion = '1.0'
        completedAtUtc = [DateTime]::UtcNow.ToString('O')
        succeeded = $Succeeded
        error = $Error
        iterations = $Iterations
        pipeline = $pipeline
        wpf = $wpf
        notes = 'Synthetic single-process measurements; no SLA; no real model, RenderPlugin, network or GPU assertion.'
    } | ConvertTo-Json -Depth 8 | Set-Content -Path $summaryPath -Encoding UTF8
}

try {
    & dotnet build $testProject --no-restore --nologo --verbosity quiet
    if ($LASTEXITCODE -ne 0) { throw 'Benchmark test build failed.' }
    if (-not $SkipWpf) {
        & dotnet build (Join-Path $root 'src\NPlugin.Manager\NPlugin.Manager.csproj') --no-restore --nologo --verbosity quiet
        if ($LASTEXITCODE -ne 0) { throw 'Benchmark WPF build failed.' }
    }

    foreach ($count in @(1000, 10000, 50000)) {
        $elapsed = New-Object System.Collections.Generic.List[long]
        $managed = New-Object System.Collections.Generic.List[long]
        $artifacts = New-Object System.Collections.Generic.List[long]
        for ($iteration = 1; $iteration -le $Iterations; $iteration++) {
            Write-Host "Pipeline $count iteration $iteration/$Iterations"
            $output = & dotnet test $testProject --no-build --filter 'FullyQualifiedName~FullRuleOnlyPipeline_RecordsObservedTimeMemoryAndArtifactSize' --logger 'console;verbosity=detailed' --verbosity minimal 2>&1 | Out-String
            if ($LASTEXITCODE -ne 0) { throw "Pipeline test failed for ${count}: `n$output" }
            $match = [regex]::Match($output, "full-pipeline clashes=$count; elapsedMs=(\d+); managedBytes=(-?\d+); artifactBytes=(\d+)")
            if (-not $match.Success) { throw "Cannot parse pipeline output for ${count}: `n$output" }
            $elapsed.Add([long]$match.Groups[1].Value)
            $managed.Add([long]$match.Groups[2].Value)
            $artifacts.Add([long]$match.Groups[3].Value)
        }
        $pipeline.Add([ordered]@{
            clashes = $count
            elapsedMilliseconds = Statistics $elapsed
            managedBytes = Statistics $managed
            artifactBytes = Statistics $artifacts
            samples = $elapsed
        })
        Write-Result $false
    }

    if (-not $SkipWpf) {
        foreach ($count in @(1000, 50000)) {
            $load = New-Object System.Collections.Generic.List[long]
            $next = New-Object System.Collections.Generic.List[long]
            $render = New-Object System.Collections.Generic.List[long]
            $memory = New-Object System.Collections.Generic.List[long]
            for ($iteration = 1; $iteration -le $Iterations; $iteration++) {
                Write-Host "WPF $count iteration $iteration/$Iterations"
                $image = Join-Path $OutputDirectory "wpf-$count.png"
                $output = & $manager --clash-analysis-ui-probe $count $image | Out-String
                if ($LASTEXITCODE -ne 0) { throw "WPF probe failed for ${count}: `n$output" }
                $probe = $output | ConvertFrom-Json
                if ($probe.resultCount -ne $count -or $probe.firstPageRows -ne 100 -or $probe.nextPageRows -ne 100 -or $probe.snapshotResultsRetained -ne 0) {
                    throw "WPF probe invariants failed for ${count}: `n$output"
                }
                $load.Add([long]$probe.vmLoadMilliseconds)
                $next.Add([long]$probe.nextPageMilliseconds)
                $render.Add([long]$probe.renderMilliseconds)
                $memory.Add([long]$probe.managedBytesAfterRender)
            }
            $wpf.Add([ordered]@{
                records = $count
                vmLoadMilliseconds = Statistics $load
                nextPageMilliseconds = Statistics $next
                renderMilliseconds = Statistics $render
                managedBytesAfterRender = Statistics $memory
                loadSamples = $load
            })
            Write-Result $false
        }
    }
    Write-Result $true
    Write-Host "Benchmark artifacts: $OutputDirectory"
}
catch {
    Write-Result $false $_.Exception.Message
    throw
}

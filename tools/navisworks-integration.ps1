param(
    [string]$ManageYear = '2025',
    [string]$OutputDirectory = ''
)

$ErrorActionPreference = 'Stop'
if ($ManageYear -ne '2025') { throw 'The included adapter currently supports Navisworks Manage 2025 only.' }
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if ([string]::IsNullOrWhiteSpace($OutputDirectory)) { $OutputDirectory = Join-Path $root 'dist\navisworks-integration' }
$manage = Join-Path ${env:ProgramFiles} "Autodesk\Navisworks Manage $ManageYear"
$samples = Join-Path $manage 'Samples\Getting Started'
foreach ($name in 'MEP.nwc', 'Structure.nwc') {
    if (-not (Test-Path (Join-Path $samples $name))) { throw "Autodesk sample not found: $name" }
}
New-Item -ItemType Directory -Force $OutputDirectory | Out-Null
$mep = Join-Path $OutputDirectory 'MEP.nwc'
$structure = Join-Path $OutputDirectory 'Structure.nwc'
$replacement = Join-Path $OutputDirectory 'Structure-revision.nwc'
Copy-Item (Join-Path $samples 'MEP.nwc') $mep -Force
Copy-Item (Join-Path $samples 'Structure.nwc') $structure -Force
Copy-Item $structure $replacement -Force

& dotnet build (Join-Path $root 'src\NPlugin.Navisworks.Runner\NPlugin.Navisworks.Runner.csproj') -c Debug --nologo
if ($LASTEXITCODE -ne 0) { throw 'Adapter build failed.' }
$runner = Join-Path $root 'src\NPlugin.Navisworks.Runner\bin\Debug\net48\NPlugin.Navisworks.Runner.exe'
$env:NPLUGIN_NAVISWORKS_DIR = $manage
$runId = 'R-' + [DateTime]::UtcNow.ToString('yyyyMMddHHmmss')

$analysisDirectory = Join-Path $OutputDirectory 'analysis'
New-Item -ItemType Directory -Force $analysisDirectory | Out-Null
$analysis = @{
    schemaVersion = 1
    runId = "$runId-analysis"
    operation = 'AnalyzeNwc'
    outputDirectory = $analysisDirectory
    analysisJsonPath = (Join-Path $analysisDirectory 'nwc-analysis.json')
    nwcFiles = @($mep)
    modelIds = @('MEP')
    tests = @()
    updatedModelIndex = -1
}
$analysisRequest = Join-Path $analysisDirectory 'request.json'
$analysis | ConvertTo-Json -Depth 10 | Set-Content -Path $analysisRequest -Encoding UTF8
& $runner $analysisRequest
if ($LASTEXITCODE -ne 0) { throw "NWC analysis failed with exit code $LASTEXITCODE" }

$probe = @{
    schemaVersion = 1
    runId = $runId
    projectId = 'P01'
    sourceRevision = 'sample-revision'
    operation = 'IntegrationProbe'
    outputDirectory = $OutputDirectory
    workingNwfPath = (Join-Path $OutputDirectory 'Working.nwf')
    publishedNwdPath = (Join-Path $OutputDirectory 'Published.nwd')
    exchangeXmlPath = (Join-Path $OutputDirectory 'Clashes.xml')
    nwcFiles = @($mep, $structure)
    modelIds = @('MEP', 'STRUCTURE')
    tests = @(@{
        testId = 'T-MEP-STRUCTURE-HARD'
        displayName = 'MEP_STRUCTURE'
        type = 'Hard'
        toleranceMeters = 0.00002
        selectionAModelIndex = 0
        selectionBModelIndex = 1
        selectionAModelIndices = @(0)
        selectionBModelIndices = @(1)
        selfIntersect = $false
        frozen = $false
    })
    updatedModelIndex = 1
    updatedModelReplacementPath = $replacement
}
$probeRequest = Join-Path $OutputDirectory 'request.json'
$probe | ConvertTo-Json -Depth 10 | Set-Content -Path $probeRequest -Encoding UTF8
& $runner $probeRequest
if ($LASTEXITCODE -ne 0) { throw "Manage integration probe failed with exit code $LASTEXITCODE" }

& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'tools\navisworks-identity-audit.ps1') -Directory $OutputDirectory
if ($LASTEXITCODE -ne 0) { throw "Identity audit failed with exit code $LASTEXITCODE" }

Write-Host "Integration artifacts: $OutputDirectory"
Write-Host 'The replacement NWC has identical payload and exercises reference reload, not changed-geometry reconciliation.'

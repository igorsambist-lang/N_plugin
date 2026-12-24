param(
    [string]$ManageYear = '2025',
    [string]$SourceDirectory = '',
    [string]$OutputDirectory = ''
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if ($ManageYear -ne '2025') { throw 'The included adapter currently supports Navisworks Manage 2025 only.' }
if ([string]::IsNullOrWhiteSpace($SourceDirectory)) { $SourceDirectory = Join-Path $root 'dist\navisworks-integration' }
$SourceDirectory = [IO.Path]::GetFullPath($SourceDirectory)
if ([string]::IsNullOrWhiteSpace($OutputDirectory)) { $OutputDirectory = Join-Path $SourceDirectory 'publication' }
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
New-Item -ItemType Directory -Force $OutputDirectory | Out-Null
$summaryPath = Join-Path $OutputDirectory 'publication-result.json'
$sourceResponsePath = Join-Path $SourceDirectory 'adapter-response.json'
$sourceNwf = Join-Path $SourceDirectory 'Working.nwf'
$workingNwf = Join-Path $SourceDirectory 'Publication.nwf'
$manage = Join-Path ${env:ProgramFiles} "Autodesk\Navisworks Manage $ManageYear"
$runner = Join-Path $root 'src\NPlugin.Navisworks.Runner\bin\Debug\net48\NPlugin.Navisworks.Runner.exe'
$env:NPLUGIN_NAVISWORKS_DIR = $manage

function Hash([string]$Path) {
    $sha = [Security.Cryptography.SHA256]::Create()
    $stream = [IO.File]::OpenRead($Path)
    try { return [Convert]::ToBase64String($sha.ComputeHash($stream)) }
    finally { $stream.Dispose(); $sha.Dispose() }
}
function Write-Request([string]$Directory, [string]$RunId, [string]$ExpectedHash, [array]$Responses) {
    New-Item -ItemType Directory -Force $Directory | Out-Null
    $request = @{
        schemaVersion = 1
        runId = $RunId
        projectId = 'P01'
        operation = 'ApplyResponses'
        outputDirectory = $Directory
        workingNwfPath = $workingNwf
        expectedNwfSha256 = $ExpectedHash
        requireAllUpdates = $true
        exchangeXmlPath = (Join-Path $Directory 'Clashes.xml')
        responses = $Responses
    }
    $path = Join-Path $Directory 'request.json'
    $request | ConvertTo-Json -Depth 10 | Set-Content -Path $path -Encoding UTF8
    return $path
}
function Read-Response([string]$Directory) {
    return Get-Content (Join-Path $Directory 'adapter-response.json') -Raw | ConvertFrom-Json
}
function Assert-SourceFilesUnchanged {
    if ((Hash $sourceNwf) -ne $sourceNwfHash) { throw 'Source Working.nwf changed during publication probe.' }
    for ($index = 0; $index -lt $nwcPaths.Count; $index++) {
        if ((Hash $nwcPaths[$index]) -ne $nwcHashes[$index]) { throw "Source NWC changed: $($nwcPaths[$index])" }
    }
}

try {
    foreach ($path in @($sourceResponsePath, $sourceNwf)) {
        if (-not (Test-Path $path)) { throw "Required integration artifact not found: $path" }
    }
    $source = Get-Content $sourceResponsePath -Raw | ConvertFrom-Json
    if (-not $source.succeeded -or $source.results.Count -lt 4) { throw 'Source integration response does not contain enough clash results.' }
    $reviewed = $source.results | Where-Object { $_.status -eq 'Reviewed' } | Select-Object -First 1
    $newResults = @($source.results | Where-Object { $_.status -eq 'New' } | Select-Object -First 2)
    if ($null -eq $reviewed -or $newResults.Count -ne 2) { throw 'Expected one Reviewed and two New results in the source NWF.' }

    $sourceNwfHash = Hash $sourceNwf
    $nwcPaths = @((Join-Path $SourceDirectory 'MEP.nwc'), (Join-Path $SourceDirectory 'Structure.nwc'))
    foreach ($path in $nwcPaths) { if (-not (Test-Path $path)) { throw "Source NWC not found: $path" } }
    $nwcHashes = @($nwcPaths | ForEach-Object { Hash $_ })
    Copy-Item $sourceNwf $workingNwf -Force

    & dotnet build (Join-Path $root 'src\NPlugin.Navisworks.Runner\NPlugin.Navisworks.Runner.csproj') -c Debug --no-restore --nologo --verbosity quiet
    if ($LASTEXITCODE -ne 0) { throw 'Adapter build failed.' }

    $stamp = [DateTime]::UtcNow.ToString('yyyyMMddHHmmss')
    $responses = @()
    $index = 0
    foreach ($result in @($reviewed) + @($newResults[0])) {
        $index++
        $responses += @{
            responseId = "APPROVED-$stamp-$index"
            testId = $result.testId
            resultGuid = $result.nativeGuid
            status = 'Approved'
            expectedStatus = $result.status
            comment = "ReasonCode=INTEGRATION_EXCEPTION`nEvidence=publication-result.json`nScope=Result`nPolicy=integration-v1"
            author = 'N Plugin Integration'
        }
    }

    $firstDirectory = Join-Path $OutputDirectory 'first'
    $firstRequest = Write-Request $firstDirectory "PUBLISH-$stamp-1" (Hash $workingNwf) $responses
    & $runner $firstRequest
    if ($LASTEXITCODE -ne 0) { throw "Approved publication failed with exit code $LASTEXITCODE" }
    $first = Read-Response $firstDirectory
    if (-not $first.succeeded -or -not $first.reopenVerified -or $first.responseUpdates.Count -ne 2 -or
        @($first.responseUpdates | Where-Object { $_.state -ne 'Synchronized' }).Count -ne 0) {
        throw 'Approved publication did not confirm two synchronized results with readback.'
    }
    $publishedHash = Hash $workingNwf
    if ($publishedHash -eq (Hash $sourceNwf)) { throw 'Publication NWF hash did not change.' }
    if (-not (Test-Path (Join-Path $firstDirectory 'Previous.nwf'))) { throw 'Publication backup was not created.' }
    Assert-SourceFilesUnchanged

    $repeatDirectory = Join-Path $OutputDirectory 'repeat'
    $repeatRequest = Write-Request $repeatDirectory "PUBLISH-$stamp-REPEAT" $publishedHash $responses
    & $runner $repeatRequest
    if ($LASTEXITCODE -ne 0) { throw "Repeated publication failed with exit code $LASTEXITCODE" }
    $repeat = Read-Response $repeatDirectory
    if (-not $repeat.succeeded -or @($repeat.responseUpdates | Where-Object { $_.state -ne 'Synchronized' }).Count -ne 0) {
        throw 'Repeated ResponseIds were not recognized as synchronized.'
    }
    if ((Hash $workingNwf) -ne $publishedHash) { throw 'Idempotent repeat rewrote Publication.nwf.' }
    Assert-SourceFilesUnchanged

    $conflictResponses = @(
        @{
            responseId = "CONFLICT-$stamp-1"
            testId = $reviewed.testId
            resultGuid = $reviewed.nativeGuid
            status = 'Approved'
            expectedStatus = 'Reviewed'
            comment = 'Expected native status conflict'
            author = 'N Plugin Integration'
        },
        @{
            responseId = "CONFLICT-$stamp-2"
            testId = $newResults[1].testId
            resultGuid = $newResults[1].nativeGuid
            status = 'Approved'
            expectedStatus = 'New'
            comment = 'Must remain unwritten when another item conflicts'
            author = 'N Plugin Integration'
        }
    )
    $conflictDirectory = Join-Path $OutputDirectory 'conflict'
    $conflictRequest = Write-Request $conflictDirectory "PUBLISH-$stamp-CONFLICT" $publishedHash $conflictResponses
    & $runner $conflictRequest
    $conflictExit = $LASTEXITCODE
    if ($conflictExit -eq 0) { throw 'Conflicting batch unexpectedly succeeded.' }
    $conflict = Read-Response $conflictDirectory
    if ($conflict.responseUpdates[0].state -ne 'Conflict' -or $conflict.responseUpdates[1].state -ne 'Validated') {
        throw 'Conflict probe did not produce the expected per-result validation states.'
    }
    if ((Hash $workingNwf) -ne $publishedHash) { throw 'Rejected batch changed Publication.nwf.' }
    Assert-SourceFilesUnchanged

    $summary = [ordered]@{
        schemaVersion = '1.0'
        succeeded = $true
        approvedCount = 2
        readbackVerified = $true
        repeatIdempotent = $true
        repeatNwfUnchanged = $true
        conflictRejectedAtomically = $true
        conflictExitCode = $conflictExit
        sourceNwfUnchanged = $true
        sourceNwcUnchanged = $true
        publicationNwfPath = $workingNwf
        publicationNwfSha256 = (Hash $workingNwf)
        firstResponse = $first.responseUpdates
        repeatResponse = $repeat.responseUpdates
        conflictResponse = $conflict.responseUpdates
    }
    $summary | ConvertTo-Json -Depth 8 | Set-Content -Path $summaryPath -Encoding UTF8
    Write-Host "Publication integration artifacts: $OutputDirectory"
}
catch {
    [ordered]@{
        schemaVersion = '1.0'
        succeeded = $false
        error = $_.Exception.Message
        publicationNwfPath = $workingNwf
    } | ConvertTo-Json -Depth 4 | Set-Content -Path $summaryPath -Encoding UTF8
    throw
}

param(
    [Parameter(Mandatory = $true)]
    [string]$Directory
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$Directory = [IO.Path]::GetFullPath($Directory)
$requestPath = Join-Path $Directory 'request.json'
$metadataPath = Join-Path $Directory 'Clashes.xml.nplugin.json'
$responsePath = Join-Path $Directory 'adapter-response.json'
$resultPath = Join-Path $Directory 'identity-audit.json'
foreach ($path in @($requestPath, $metadataPath, $responsePath)) {
    if (-not (Test-Path $path)) { throw "Identity audit input not found: $path" }
}
$request = Get-Content $requestPath -Raw | ConvertFrom-Json
$metadata = Get-Content $metadataPath -Raw | ConvertFrom-Json
$response = Get-Content $responsePath -Raw | ConvertFrom-Json
$objects = @($metadata.tests | ForEach-Object { $_.results } | ForEach-Object { $_.objects })
$zeroGuid = '00000000-0000-0000-0000-000000000000'
$expectedModels = @($request.modelIds | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
$actualModels = @($objects | ForEach-Object { $_.modelId } | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Sort-Object -Unique)
$missingExpected = @($expectedModels | Where-Object { $actualModels -notcontains $_ })
$missingModel = @($objects | Where-Object { [string]::IsNullOrWhiteSpace($_.modelId) }).Count
$missingPath = @($objects | Where-Object { [string]::IsNullOrWhiteSpace($_.instancePath) }).Count
$missingUnique = @($objects | Where-Object { [string]::IsNullOrWhiteSpace($_.uniqueId) }).Count
$missingElementId = @($objects | Where-Object { $null -eq $_.PSObject.Properties['elementId'] -or $null -eq $_.elementId }).Count
$zeroGuidCount = @($objects | Where-Object { $_.stableItemGuid -eq $zeroGuid }).Count
$pathOnly = @($objects | Where-Object { [string]::IsNullOrWhiteSpace($_.uniqueId) -and $_.stableItemGuid -eq $zeroGuid -and -not [string]::IsNullOrWhiteSpace($_.instancePath) }).Count
$fakeHash = @($objects | Where-Object { $_.modelId -eq 'e3b0c44298fc1c14' }).Count
$emptyLinkPath = @($objects | Where-Object { $null -eq $_.linkInstancePath }).Count
$success = $objects.Count -gt 0 -and $missingModel -eq 0 -and $missingPath -eq 0 -and $missingExpected.Count -eq 0 -and $fakeHash -eq 0 -and $emptyLinkPath -eq 0
$audit = [ordered]@{
    schemaVersion = '1.0'
    succeeded = $success
    objectCount = $objects.Count
    responseResultCount = @($response.results).Count
    modelIds = $actualModels
    missingExpectedModelIds = $missingExpected
    missingModelId = $missingModel
    missingInstancePath = $missingPath
    missingUniqueId = $missingUnique
    missingElementId = $missingElementId
    zeroInstanceGuid = $zeroGuidCount
    nativePathOnly = $pathOnly
    fakeEmptyStringHash = $fakeHash
    nullLinkInstancePath = $emptyLinkPath
    notes = 'Revit UniqueId may be absent in source NWC; no fallback identity is invented. NativePathOnly is view-only and cannot be transferred between revisions.'
}
$audit | ConvertTo-Json -Depth 6 | Set-Content -Path $resultPath -Encoding UTF8
if (-not $success) { throw "Identity audit failed: $resultPath" }
Write-Host "Identity audit: $($objects.Count) objects; models=$($actualModels -join ','); missingUniqueId=$missingUnique; nativePathOnly=$pathOnly"

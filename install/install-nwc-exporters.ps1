param(
    [Parameter(Mandatory = $true)][string]$Source,
    [switch]$CheckOnly,
    [ValidateRange(2022, 2027)][int]$Year
)

$ErrorActionPreference = 'Stop'
$sourcePath = (Resolve-Path -LiteralPath $Source).Path
$years = if ($PSBoundParameters.ContainsKey('Year')) { @($Year) } else { 2022..2027 }
foreach ($revitYear in $years) {
    $year = $revitYear
    $revit = Join-Path $env:ProgramFiles "Autodesk\Revit $year\Revit.exe"
    if (-not (Test-Path -LiteralPath $revit)) { continue }
    $exporter = Join-Path $env:ProgramFiles "Autodesk\Navisworks Exporters $year"
    if (Test-Path -LiteralPath $exporter -PathType Container) {
        Write-Host "Revit ${year}: пакет Autodesk уже установлен."
        continue
    }
    Write-Host "Revit ${year}: требуется Autodesk Navisworks Exporters."
    if ($CheckOnly) { continue }

    $setup = Join-Path (Join-Path $sourcePath $year.ToString()) 'Setup.exe'
    if (-not (Test-Path -LiteralPath $setup -PathType Leaf)) {
        $archives = @(Get-ChildItem -LiteralPath $sourcePath -File -Filter "Autodesk_Navisworks_Exporters_${year}*.sfx.exe")
        if ($archives.Count -ne 1) {
            Write-Warning "Укажите один архив Autodesk для Revit $year или положите распакованный дистрибутив в папку $year."
            continue
        }
        $signature = Get-AuthenticodeSignature -LiteralPath $archives[0].FullName
        if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'Autodesk') {
            throw "Подпись архива Autodesk для Revit $year не подтверждена."
        }
        $staging = Join-Path $env:TEMP ('NPlugin-NWC-' + $year + '-' + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $staging | Out-Null
        & tar.exe -xf $archives[0].FullName -C $staging
        if ($LASTEXITCODE -ne 0) { throw "Не удалось распаковать архив для Revit $year." }
        $setup = Join-Path $staging 'Setup.exe'
        if (-not (Test-Path -LiteralPath $setup)) {
            $innerArchives = @(Get-ChildItem -LiteralPath $staging -File -Filter 'Autodesk_Navisworks_Exporters_*.7z')
            if ($innerArchives.Count -eq 0) { throw "Setup.exe не найден в пакете Autodesk $year." }
            $image = Join-Path $staging 'image'
            New-Item -ItemType Directory -Path $image | Out-Null
            foreach ($inner in $innerArchives) {
                & tar.exe -xf $inner.FullName -C $image
                if ($LASTEXITCODE -ne 0) { throw "Внутренний архив Autodesk $year неполный или повреждён." }
            }
            $setup = Join-Path $image 'Setup.exe'
        }
    }
    $signature = Get-AuthenticodeSignature -LiteralPath $setup
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'Autodesk') {
        throw "Подпись Setup.exe для Revit $year не подтверждена."
    }
    $installer = Start-Process -FilePath $setup -WorkingDirectory (Split-Path -Parent $setup) -Verb RunAs -PassThru -Wait
    if ($installer.ExitCode -notin 0, 3010 -or -not (Test-Path -LiteralPath $exporter -PathType Container)) {
        Write-Warning "Установка для Revit $year не подтверждена (код $($installer.ExitCode))."
    }
}

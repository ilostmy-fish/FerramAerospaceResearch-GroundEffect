param(
    [ValidateSet('Debug', 'Release')]
    [string] $Configuration = 'Debug',
    [switch] $UnitTests,
    [switch] $Deploy,
    [switch] $DisableLegacyFarge,
    [switch] $Launch
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repo = Split-Path -Path $PSScriptRoot -Parent
$solution = Join-Path $repo 'FerramAerospaceResearch.sln'
$approvedGame = [IO.Path]::GetFullPath('C:\KSP\Kerbal Space Program (far-ge)').TrimEnd('\')
$localProperties = Join-Path $repo 'Directory.Build.props.user'
if (-not (Test-Path -LiteralPath $localProperties)) {
    throw 'Missing Directory.Build.props.user: configure an isolated build reference first.'
}
[xml] $settings = Get-Content -LiteralPath $localProperties -Raw
$buildNode = $settings.SelectSingleNode('/Project/PropertyGroup/KSP_DIR_BUILD')
$installNode = $settings.SelectSingleNode('/Project/PropertyGroup/KSP_DIR_INSTALL')
if ($null -eq $buildNode -or [string]::IsNullOrWhiteSpace($buildNode.InnerText)) {
    throw "KSP_DIR_BUILD must point to the dedicated FAR development installation: $approvedGame"
}
$buildGame = [IO.Path]::GetFullPath($buildNode.InnerText.Trim()).TrimEnd('\')
if (-not [string]::Equals($buildGame, $approvedGame, [StringComparison]::OrdinalIgnoreCase)) {
    throw "This helper only builds against the dedicated FAR development installation: $approvedGame"
}
if ($null -ne $installNode -and -not [string]::IsNullOrWhiteSpace($installNode.InnerText)) {
    throw 'KSP_DIR_INSTALL must be empty: the upstream automatic install target deletes the destination FAR folder.'
}
if ($UnitTests -and $Configuration -ne 'Release') {
    throw 'Unit tests are configured to consume the Release build; pass -Configuration Release.'
}
if ($Deploy -and $Configuration -ne 'Release') {
    throw 'Test-game deployment requires -Configuration Release.'
}
if ($Launch -and -not $Deploy) {
    throw 'Launching KSP requires -Deploy.'
}
if ($Launch) {
    $exePath = Join-Path $approvedGame 'KSP_x64.exe'
    if (-not (Test-Path -LiteralPath $exePath -PathType Leaf)) {
        throw "KSP executable not found: $exePath"
    }
    # Verify that the lifetime helper can load before changing the game installation.
    Add-Type -Path (Join-Path $PSScriptRoot 'FarGeLaunchedProcessJob.cs') -ErrorAction Stop
}

Write-Host "Building FAR-GE ($Configuration)..."
& dotnet build $solution -c $Configuration --nologo
if ($LASTEXITCODE -ne 0) { throw "FAR build failed ($LASTEXITCODE)." }

if ($UnitTests) {
    $testProject = Join-Path $repo 'KspTests\FerramAerospaceResearch.UnitTests\FerramAerospaceResearch.UnitTests.csproj'
    & dotnet test $testProject -c Release --nologo '--logger:console;verbosity=minimal'
    if ($LASTEXITCODE -ne 0) { throw "FAR unit tests failed ($LASTEXITCODE)." }
}

if (-not $Deploy) {
    Write-Host 'Build/test-only complete. No KSP installation was modified.'
    exit 0
}

# Explicit opt-in deployment: restricted to the dedicated FAR development installation.
if (Get-Process -Name KSP_x64, KSP -ErrorAction SilentlyContinue) {
    throw 'Close all KSP game instances before deployment. No files were modified.'
}

$gameData = Join-Path $approvedGame 'GameData'
$sourceFAR = Join-Path $repo 'GameData\FerramAerospaceResearch'
$targetFAR = Join-Path $gameData 'FerramAerospaceResearch'
$originalFarge = Join-Path $gameData 'GroundEffectFAR\FARGE2.dll'
$hasFarge = Test-Path -LiteralPath $originalFarge
if ($hasFarge -and -not $DisableLegacyFarge) {
    throw 'Legacy FARGE2.dll is installed in the FAR development game. Add -DisableLegacyFarge to back it up and disable it before testing.'
}

foreach ($name in @('FerramAerospaceResearch.dll', 'FerramAerospaceResearch.Base.dll', 'ferramGraph.dll')) {
    $built = Join-Path (Join-Path $sourceFAR 'Plugins') $name
    if (-not (Test-Path -LiteralPath $built)) {
        throw "Missing freshly built FAR plugin: $built"
    }
}
if (-not (Test-Path -LiteralPath $gameData)) {
    throw "Missing KSP GameData folder: $gameData"
}

$backupRoot = Join-Path $repo ('local\test-backups\' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
New-Item -ItemType Directory -Path $backupRoot -Force | Out-Null
$backupFar = Join-Path $backupRoot 'FerramAerospaceResearch'
$backupFarge = Join-Path $backupRoot 'FARGE2.dll'
$farMoved = $false
$fargeMoved = $false

try {
    if (Test-Path -LiteralPath $targetFAR) {
        Move-Item -LiteralPath $targetFAR -Destination $backupFar -ErrorAction Stop
        $farMoved = $true
    }
    Copy-Item -LiteralPath $sourceFAR -Destination $targetFAR -Recurse -Force -ErrorAction Stop
    if ($hasFarge) {
        Move-Item -LiteralPath $originalFarge -Destination $backupFarge -ErrorAction Stop
        $fargeMoved = $true
    }
}
catch {
    Write-Warning 'Deployment failed. Attempting to restore the previous test-game FAR and FARGE state.'
    if ($fargeMoved -and (Test-Path -LiteralPath $backupFarge)) {
        Move-Item -LiteralPath $backupFarge -Destination $originalFarge -Force
    }
    if (Test-Path -LiteralPath $targetFAR) {
        Remove-Item -LiteralPath $targetFAR -Recurse -Force
    }
    if ($farMoved -and (Test-Path -LiteralPath $backupFar)) {
        Move-Item -LiteralPath $backupFar -Destination $targetFAR -Force
    }
    throw
}

Write-Host "Deployed FAR $Configuration to $targetFAR"
if ($fargeMoved) { Write-Host 'Disabled the legacy FARGE2.dll in the FAR development game.' }
Write-Host "Deployment backup folder: $backupRoot"

if ($Launch) {
    Write-Host "Launching $exePath"
    # Keep KSP bound to Rider's run, even if Rider forcibly stops PowerShell.
    $gameJob = New-Object FarGeLaunchedProcessJob
    $gameProcess = $null
    try {
        $gameProcess = Start-Process -FilePath $exePath -WorkingDirectory $approvedGame -PassThru
        try {
            $gameJob.Assign($gameProcess)
        }
        catch {
            if (-not $gameProcess.HasExited) {
                Stop-Process -Id $gameProcess.Id -Force -ErrorAction SilentlyContinue
            }
            throw
        }

        Write-Host "KSP started (PID $($gameProcess.Id)). Waiting for exit; stopping this run will also close KSP."
        $gameProcess.WaitForExit()
        Write-Host "KSP exited with code $($gameProcess.ExitCode)."
        if ($gameProcess.ExitCode -ne 0) {
            exit $gameProcess.ExitCode
        }
    }
    finally {
        $gameJob.Dispose()
        if ($null -ne $gameProcess) {
            $gameProcess.Dispose()
        }
    }
}

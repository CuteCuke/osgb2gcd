param(
    [string]$OdaSourceDir = "C:\Program Files\ODA\ODAFileConverter 27.11.0"
)

$ErrorActionPreference = "Stop"
$projectRoot = Split-Path -Parent $PSScriptRoot
$nativeBuildDir = Join-Path $projectRoot "native\build"
$nativeEngine = Join-Path $nativeBuildDir "Release\osgb2cass_engine.exe"
$odaExecutable = Join-Path $OdaSourceDir "ODAFileConverter.exe"
$installerProject = Join-Path $PSScriptRoot "OSGB2CASS.Installer.wixproj"
$bootstrapperProject = Join-Path $PSScriptRoot "bootstrapper\OSGB2CASS.Bootstrapper.wixproj"
$artifactDir = Join-Path $projectRoot "artifacts"
$installerOutput = Join-Path $artifactDir "OSGB2CASS-Setup-x64.msi"
$bootstrapperOutput = Join-Path $artifactDir "OSGB2CASS-Setup-x64.exe"
$publishDir = Join-Path $env:TEMP ("OSGB2CASS-publish-" + [guid]::NewGuid().ToString("N"))

if (-not (Test-Path -LiteralPath $nativeEngine)) {
    throw "Native parser not found at '$nativeEngine'. Configure and build native\ first."
}
if (-not (Test-Path -LiteralPath $odaExecutable)) {
    throw "ODA File Converter not found at '$odaExecutable'. Pass its installation directory with -OdaSourceDir."
}

& cmake --build $nativeBuildDir --config Release --parallel
if ($LASTEXITCODE -ne 0) {
    throw "Building the native parser failed with exit code $LASTEXITCODE."
}

try {
    $winFormsProject = Join-Path $projectRoot "OSGB2CASS.WinForms\OSGB2CASS.WinForms.csproj"
    & dotnet publish $winFormsProject -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -o $publishDir
    if ($LASTEXITCODE -ne 0) {
        throw "Publishing the WinForms application failed with exit code $LASTEXITCODE."
    }

    $requiredRuntimePaths = @(
        "OSGB2CASS.WinForms.exe",
        "osgb2cass_engine.exe",
        "msvcp140.dll",
        "msvcp140_1.dll",
        "msvcp140_2.dll",
        "msvcp140_atomic_wait.dll",
        "msvcp140_codecvt_ids.dll",
        "vcruntime140.dll",
        "vcruntime140_1.dll",
        "vcruntime140_threads.dll",
        "concrt140.dll",
        "vccorlib140.dll",
        "plugins\osgPlugins-3.6.5",
        "gdal-data",
        "proj-data"
    )
    foreach ($relativePath in $requiredRuntimePaths) {
        if (-not (Test-Path -LiteralPath (Join-Path $publishDir $relativePath))) {
            throw "Published application is missing required runtime content: $relativePath"
        }
    }

    & dotnet build $installerProject -c Release -p:PublishDir="$publishDir" -p:OdaSourceDir="$OdaSourceDir" -p:Platform=x64
    if ($LASTEXITCODE -ne 0) {
        throw "Building the Windows Installer package failed with exit code $LASTEXITCODE."
    }

    $builtInstaller = Join-Path $PSScriptRoot "bin\x64\Release\OSGB2CASS-Setup-x64.msi"
    if (-not (Test-Path -LiteralPath $builtInstaller)) {
        throw "Installer build succeeded but the expected package was not found at '$builtInstaller'."
    }

    & dotnet build $bootstrapperProject -c Release -p:MsiPath="$builtInstaller" -p:Platform=x64
    if ($LASTEXITCODE -ne 0) {
        throw "Building the setup executable failed with exit code $LASTEXITCODE."
    }

    $builtBootstrapper = Join-Path $PSScriptRoot "bootstrapper\bin\x64\Release\OSGB2CASS-Setup-x64.exe"
    if (-not (Test-Path -LiteralPath $builtBootstrapper)) {
        throw "Setup build succeeded but the expected executable was not found at '$builtBootstrapper'."
    }

    New-Item -ItemType Directory -Path $artifactDir -Force | Out-Null
    Copy-Item -LiteralPath $builtInstaller -Destination $installerOutput -Force
    Copy-Item -LiteralPath $builtBootstrapper -Destination $bootstrapperOutput -Force
    Write-Output "Setup executable created: $bootstrapperOutput"
    Write-Output "Standalone MSI created: $installerOutput"
}
finally {
    if (Test-Path -LiteralPath $publishDir) {
        Remove-Item -LiteralPath $publishDir -Recurse -Force
    }
}

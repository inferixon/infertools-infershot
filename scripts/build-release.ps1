[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$OutputDirectory,
    [Parameter(Mandatory)]
    [string]$InnoCompiler,
    [string]$Dotnet = 'dotnet'
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$compiler = Get-Item -LiteralPath $InnoCompiler
if ($compiler.VersionInfo.FileVersionRaw -ne [version]'6.7.4.0') {
    throw 'Use Inno Setup 6.7.4 to build the installer.'
}
$version = (Get-Content -LiteralPath (Join-Path $repo 'VERSION') -Raw).Trim()
if ($version -notmatch '^\d+\.\d+\.\d+$') {
    throw 'VERSION must contain a major.minor.patch version.'
}
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
if (Test-Path -LiteralPath $output) {
    throw 'Choose a new output directory for this build.'
}
$publish = Join-Path $output 'publish'
$project = Join-Path $repo 'src/Infershot/Infershot.csproj'
$script = Join-Path $repo 'packaging/installer.iss'

Push-Location -LiteralPath $repo
try {
    & $Dotnet publish $project --artifacts-path (Join-Path $output 'build') -c Release -r win-x64 `
        --self-contained true -p:PublishTrimmed=false -p:DebugType=none -warnaserror -o $publish
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish returned $LASTEXITCODE." }

    & $compiler.FullName "/DAppVersion=$version" "/DPublishDir=$publish" "/O$output" $script
    if ($LASTEXITCODE -ne 0) { throw "ISCC returned $LASTEXITCODE." }

    Get-FileHash -LiteralPath (Join-Path $output "Infershot-Setup-$version-x64.exe") -Algorithm SHA256
}
finally {
    Pop-Location
}

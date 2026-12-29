<#
.SYNOPSIS
Builds the Windows app and makes its installer and update packages. Publishes nothing.

.PARAMETER Version
The version, such as 0.1.0. A newer version must have a higher number, or installed copies won't take it.

.PARAMETER Output
The folder for the installer and packages. Packages of earlier versions already there make a small update possible.

.PARAMETER UpdateFeed
Where the installed app looks for new versions: the project's releases unless given. Give a folder to try an update
before publishing it.
#>
param(
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
    [string]$Output = 'artifacts/installer',
    [string]$UpdateFeed = ''
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
# A tool of this repository is only found from inside it.
Push-Location $root
try {
    $app = Join-Path $root "artifacts/publish/$Version"
    if (Test-Path $app) { Remove-Item -Recurse -Force $app }

    $publish = @(
        'publish', 'XtremeAgentDeck/XtremeAgentDeck.csproj', '-c', 'Release', '-f', 'net10.0-desktop', '-r', 'win-x64',
        '--self-contained', 'true', '-p:AppTargets=net10.0-desktop', "-p:ApplicationDisplayVersion=$Version", '-o', $app)
    if ($UpdateFeed) { $publish += "-p:UpdateFeed=$UpdateFeed" }
    & dotnet @publish
    if ($LASTEXITCODE -ne 0) { throw "The build failed ($LASTEXITCODE)." }

    & dotnet tool restore
    if ($LASTEXITCODE -ne 0) { throw "Getting the packaging tool failed ($LASTEXITCODE)." }

    # The id names the install folder, %LocalAppData%\XtremeAgentDeck.App. It must never be "XtremeAgentDeck": that is
    # the folder with the app's settings and history, and uninstalling would delete it.
    & dotnet vpk pack --packId XtremeAgentDeck.App --packVersion $Version --packDir $app --mainExe XtremeAgentDeck.exe `
        --packTitle XtremeAgentDeck --packAuthors XtremeAgentDeck --icon (Join-Path $app 'icon.ico') `
        --runtime win-x64 --outputDir $Output
    if ($LASTEXITCODE -ne 0) { throw "Making the installer failed ($LASTEXITCODE)." }
}
finally {
    Pop-Location
}

<#
.SYNOPSIS
    Builds TeachingStudioSetup.exe: the installer wizard with Teaching Studio and its command line inside.

.DESCRIPTION
    Publishes the app and the command line, zips them with the README and embeds the zip in Setup (a single exe).
    Setup needs the .NET 10 Desktop Runtime, like Teaching Studio itself.

.EXAMPLE
    .\build-setup.ps1 -OutDir C:\Users\me\TeachingStudio-setup
#>
param(
    [Parameter(Mandatory)] [string] $OutDir,
    [string] $Configuration = 'Release'
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$stage = Join-Path ([IO.Path]::GetTempPath()) ('TeachingStudioSetup-' + [guid]::NewGuid().ToString('N'))
$app = Join-Path $stage 'app'
$zip = Join-Path $stage 'payload.zip'
New-Item -ItemType Directory -Force -Path $app | Out-Null
try {
    dotnet publish "$root\src\TeachingStudio.App\TeachingStudio.App.csproj" -c $Configuration -o $app -nologo -v q
    if ($LASTEXITCODE) { throw 'Publishing the app failed.' }
    dotnet publish "$root\src\TeachingStudio.Cli\TeachingStudio.Cli.csproj" -c $Configuration -o $app -nologo -v q
    if ($LASTEXITCODE) { throw 'Publishing the command line failed.' }
    Copy-Item -LiteralPath "$root\README.md" -Destination $app

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($app, $zip, [IO.Compression.CompressionLevel]::Optimal, $false)

    New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
    dotnet publish "$root\src\TeachingStudio.Setup\TeachingStudio.Setup.csproj" -c $Configuration -r win-x64 --self-contained false `
        -p:PublishSingleFile=true "-p:PayloadZip=$zip" -o $OutDir -nologo -v q
    if ($LASTEXITCODE) { throw 'Publishing Setup failed.' }
    Get-Item -LiteralPath (Join-Path $OutDir 'TeachingStudioSetup.exe') | Select-Object FullName, Length, LastWriteTime
}
finally {
    Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue
}

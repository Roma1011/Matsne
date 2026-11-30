<#
.SYNOPSIS
    Builds ShowBrightSetup.exe: the installer wizard with ShowBright, its command line and .NET inside.

.DESCRIPTION
    Publishes the app and the command line together with the .NET they run on, zips them with the README and the
    uninstaller, and embeds the zip in Setup (a single exe). Setup itself runs on the .NET Framework that is part of
    Windows. So nothing has to be installed before it, on any computer with Windows 10 version 2004 or newer.

    At the end the new Setup is tried out in a temporary folder: it installs, both programs have to start without the
    .NET of this computer, and it removes everything again. Shortcuts and Installed apps are left alone.

.EXAMPLE
    .\build-setup.ps1 -OutDir C:\Users\me\ShowBright-setup
#>
param(
    [Parameter(Mandatory)] [string] $OutDir,
    [string] $Configuration = 'Release'
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$stage = Join-Path ([IO.Path]::GetTempPath()) ('ShowBrightSetup-' + [guid]::NewGuid().ToString('N'))
$app = Join-Path $stage 'app'
$zip = Join-Path $stage 'payload.zip'
New-Item -ItemType Directory -Force -Path $app | Out-Null

function Publish([string] $Project, [string] $To, [string[]] $More) {
    dotnet publish "$root\src\$Project\$Project.csproj" -c $Configuration -o $To -nologo -v q @More
    if ($LASTEXITCODE) { throw "Publishing $Project failed." }
}

try {
    # .NET comes with the programs; its messages only in English, like the programs themselves.
    $withDotNet = '-r', 'win-x64', '--self-contained', 'true', '-p:SatelliteResourceLanguages=en'
    Publish TeachingStudio.App $app $withDotNet
    # Both programs share the .NET of the app. The command line's own has a WindowsBase.dll without WPF, so only its own files are taken.
    Publish TeachingStudio.Cli "$stage\cli" $withDotNet
    Copy-Item "$stage\cli\ShowBright.Cli.*" $app
    Publish TeachingStudio.Setup "$stage\uninstaller" @()
    Copy-Item "$stage\uninstaller\ShowBrightSetup.exe" $app
    Copy-Item -LiteralPath "$root\README.md" -Destination $app

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($app, $zip, [IO.Compression.CompressionLevel]::SmallestSize, $false)
    Publish TeachingStudio.Setup "$stage\setup" @("-p:PayloadZip=$zip")

    # The try-out. A program that looks for the .NET of this computer is sent to an empty folder and finds none, as on a
    # new computer. (The folder has to exist: otherwise Windows' usual place is searched after all.)
    $setup = "$stage\setup\ShowBrightSetup.exe"
    $there = "$stage\check\ShowBright"
    $quiet = '/silent', "/dir=`"$there`"", '/nostartmenu', '/nodesktop', '/norun', '/noregister'
    if ((Start-Process $setup $quiet -Wait -PassThru).ExitCode) { throw 'The new Setup does not install.' }
    $before = $env:DOTNET_ROOT, $env:DOTNET_ROOT_X64
    try {
        $env:DOTNET_ROOT = $env:DOTNET_ROOT_X64 = (New-Item -ItemType Directory -Force "$stage\no .NET").FullName
        & "$there\ShowBright.Cli.exe" help | Out-Null
        if ($LASTEXITCODE) { throw 'The installed command line does not start without the .NET of this computer.' }
        New-Item -ItemType Directory -Force "$stage\data" | Out-Null
        Set-Content "$stage\data\studio.json" '{ "SetupCompleted": true }' # without its guide
        $program = Start-Process "$there\ShowBright.exe" '--data', "`"$stage\data`"" -PassThru -WindowStyle Minimized
        try {
            # "-eq 0": to PowerShell a handle of zero is not false.
            for ($i = 0; $i -lt 80 -and -not $program.HasExited -and $program.MainWindowHandle -eq 0; $i++) { Start-Sleep -Milliseconds 250; $program.Refresh() }
            if ($program.HasExited -or $program.MainWindowHandle -eq 0) { throw 'The installed ShowBright does not start without the .NET of this computer.' }
            $used = ($program.Modules | Where-Object ModuleName -eq 'coreclr.dll').FileName
            if ($used -ne "$there\coreclr.dll") { throw "The installed ShowBright runs on another .NET: $used" }
        }
        finally { if (-not $program.HasExited) { $program.Kill(); $program.WaitForExit() } }
    }
    finally { $env:DOTNET_ROOT, $env:DOTNET_ROOT_X64 = $before }
    if ((Start-Process $setup (@('/uninstall') + $quiet) -Wait -PassThru).ExitCode -or (Test-Path $there)) { throw 'The new Setup does not remove everything.' }

    New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
    Copy-Item -LiteralPath $setup -Destination $OutDir -Force
    Get-Item -LiteralPath (Join-Path $OutDir 'ShowBrightSetup.exe') | Select-Object FullName, Length, LastWriteTime
}
finally {
    Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue
}

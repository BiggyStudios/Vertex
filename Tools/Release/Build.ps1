# Makes a release's downloads for one system, in dist/:
#   Vertex-<version>-<runtime>.zip (Windows) or .tar.gz (Linux, macOS)
#                                   the editor, ready to open: Vertex.exe (Windows) or Vertex (Linux) at the top with the
#                                   editor's own files in Data beside it, or Vertex.app (macOS); and a README
#   Vertex-Samples-<version>.zip    the samples and a starter game, with the engine's package they're built with
#                                   (the same on every system)
#   Vertex.Engine.<version>.nupkg   the engine's package on its own, for games written in code (the same on every system)
# The release workflow (.github/workflows/release.yml) runs it on each system; it runs on a PC too:
#   pwsh -File Tools/Release/Build.ps1 -Version 0.1.0 -Runtime win-x64     (or linux-x64, osx-arm64)
# Build on the system the download is for: on a Mac, .NET signs the editor so macOS will run it.

param(
    [string]$Version = "0.0.0-dev",
    [string]$Runtime = "win-x64"
)

$ErrorActionPreference = "Stop"
$root = (Resolve-Path (Join-Path $PSScriptRoot "../..")).Path
$dist = Join-Path $root "dist"
$work = Join-Path $dist "work"
$name = "Vertex-$Version"
$folder = Join-Path $dist $name
$samplesName = "Vertex-Samples-$Version"
$samplesFolder = Join-Path $dist $samplesName

function Invoke-Dotnet
{
    # Its errors are repeated as annotations when run on GitHub, so they show on the run's page.
    & dotnet @args | ForEach-Object {
        $line = "$_"
        Write-Host $line
        if ($env:GITHUB_ACTIONS -and $line -match '\berror\b') { Write-Host "::error::$line" }
    }
    if ($LASTEXITCODE -ne 0) { throw "dotnet $args failed" }
}

# A folder's files, without what building leaves in it (bin, obj).
function Copy-Source([string]$from, [string]$to)
{
    $base = (Resolve-Path $from).Path
    foreach ($file in Get-ChildItem $base -Recurse -File)
    {
        $relative = $file.FullName.Substring($base.Length + 1)
        if ($relative -match '(^|[\\/])(bin|obj)[\\/]') { continue }
        $target = Join-Path $to $relative
        New-Item -ItemType Directory -Force (Split-Path $target) | Out-Null
        Copy-Item $file.FullName $target
    }
}

# A folder packed into a zip, with the folder itself inside so it unpacks tidily.
function New-Zip([string]$from, [string]$zip)
{
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($from, $zip, [IO.Compression.CompressionLevel]::Optimal, $true)
}

$windows = $Runtime.StartsWith("win")
$mac = $Runtime.StartsWith("osx")

# What the README says to open, what's beside it, and anything to know on this system.
$editor = if ($windows) { "Vertex.exe" } elseif ($mac) { "Vertex.app" } else { "Vertex from a terminal in this folder (./Vertex)" }
$files = if ($mac)
{
    "  Vertex.app       The editor.`n"
}
else
{
    $program = if ($windows) { "Vertex.exe" } else { "Vertex    " }
    "  $program       The editor.`n" +
    "  Data/            The editor's own files. Leave them beside $($program.Trim()).`n"
}
$notes = if ($mac)
{
    "macOS won't open programs from the internet that aren't signed with an Apple developer account. Once, before the`n" +
    "first time, open a terminal in this folder and run:  xattr -dr com.apple.quarantine Vertex.app`n`n"
}
elseif (-not $windows)
{
    "It needs your distribution's Vulkan drivers (Mesa, or the GPU maker's).`n`n"
}
else { "" }

# A text file from Tools/Release with the version (and the system's details) filled in.
function Write-WithVersion([string]$from, [string]$to)
{
    $text = [IO.File]::ReadAllText($from).Replace('$(VertexVersion)', $Version).Replace('$(VertexEditor)', $editor)
    $text = [regex]::Replace($text, '\$\(VertexFiles\)\r?\n', $files.Replace('$', '$$'))
    $text = [regex]::Replace($text, '\$\(VertexPlatformNotes\)\r?\n', $notes.Replace('$', '$$'))
    [IO.File]::WriteAllText($to, $text)
}

if (Test-Path $dist) { Remove-Item -Recurse -Force $dist }
New-Item -ItemType Directory -Force $folder, $work | Out-Null

# ------------------------------------------------------------------ The editor

# Not self-contained: it builds games with the .NET SDK, which brings the runtime anyway, and compiles them against the
# engine files beside it, which mustn't include a copy of the framework's.
$published = Join-Path $work "Editor"
Invoke-Dotnet publish (Join-Path $root "Vertex.Editor/Vertex.Editor.csproj") -c Release -r $Runtime --self-contained false `
    "-p:Version=$Version" -o $published -nologo

if ($mac)
{
    # A Mac app: the editor's files in Contents/MacOS, the icon in Contents/Resources, and an Info.plist saying what it is.
    $contents = Join-Path $folder "Vertex.app/Contents"
    New-Item -ItemType Directory -Force (Join-Path $contents "Resources") | Out-Null
    Move-Item $published (Join-Path $contents "MacOS")
    Copy-Item (Join-Path $root "Vertex.Editor/Icon/Vertex.icns") (Join-Path $contents "Resources/Vertex.icns")
    $number = ($Version -split "-")[0]
    [IO.File]::WriteAllText((Join-Path $contents "Info.plist"), @"
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>Vertex</string>
  <key>CFBundleDisplayName</key><string>Vertex</string>
  <key>CFBundleIdentifier</key><string>io.github.biggystudios.vertex</string>
  <key>CFBundleVersion</key><string>$number</string>
  <key>CFBundleShortVersionString</key><string>$number</string>
  <key>CFBundleExecutable</key><string>Vertex.Editor</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleIconFile</key><string>Vertex.icns</string>
  <key>NSHighResolutionCapable</key><true/>
  <key>LSMinimumSystemVersion</key><string>12.0</string>
</dict>
</plist>

"@)
}
else
{
    Move-Item $published (Join-Path $folder "Data")
    if ($windows)
    {
        # Vertex.exe: a small program, one file, that starts the editor in Data (single-file and using the installed .NET,
        # as its project says).
        $launcher = Join-Path $work "Launcher"
        Invoke-Dotnet publish (Join-Path $PSScriptRoot "Launcher/Launcher.csproj") -c Release -r $Runtime "-p:Version=$Version" -o $launcher -nologo
        Copy-Item (Join-Path $launcher "Vertex.exe") $folder
    }
    else
    {
        # Vertex: a script that starts the editor in Data, kept marked as a program by the .tar.gz.
        $script = Join-Path $folder "Vertex"
        [IO.File]::WriteAllText($script, "#!/bin/sh`n# Starts the Vertex editor, whose files are in the Data folder beside this script.`n" +
            'exec "$(dirname "$(readlink -f "$0")")/Data/Vertex.Editor" "$@"' + "`n")
        & chmod +x $script
        if ($LASTEXITCODE -ne 0) { throw "chmod failed" }
    }
}

Write-WithVersion (Join-Path $PSScriptRoot "README.txt") (Join-Path $folder "README.txt")
Copy-Item (Join-Path $root "LICENSE") (Join-Path $folder "LICENSE.txt")

# A zip for Windows, and for Linux and macOS a .tar.gz, which keeps the editor marked as a program that can be run.
if ($windows) { New-Zip $folder (Join-Path $dist "$name-$Runtime.zip") }
else
{
    & tar -czf (Join-Path $dist "$name-$Runtime.tar.gz") -C $dist $name
    if ($LASTEXITCODE -ne 0) { throw "tar failed" }
}

# ------------------------------------------------------------------ The engine's package, and the samples

Invoke-Dotnet pack (Join-Path $root "Vertex/Vertex.csproj") -c Release "-p:Version=$Version" -o (Join-Path $samplesFolder "Packages") -nologo
Copy-Item (Join-Path $samplesFolder "Packages/Vertex.Engine.$Version.nupkg") $dist

# The samples and the starter, using the engine's package instead of the engine's project (the editor swaps in its own
# engine when it builds them).
foreach ($sample in "CodeOnly", "Duel", "NeonCity")
{
    $to = Join-Path $samplesFolder "Samples/$sample"
    Copy-Source (Join-Path $root "Samples/$sample") $to
    $project = Get-ChildItem $to -Filter *.csproj | Select-Object -First 1
    $text = [IO.File]::ReadAllText($project.FullName)
    $text = [regex]::Replace($text, '<ProjectReference Include="[^"]*Vertex\.csproj"\s*/>', "<PackageReference Include=`"Vertex.Engine`" Version=`"$Version`" />")
    [IO.File]::WriteAllText($project.FullName, $text)
}

$starter = Join-Path $samplesFolder "Starter"
New-Item -ItemType Directory -Force $starter | Out-Null
Copy-Item (Join-Path $PSScriptRoot "Starter/Program.cs") $starter
Write-WithVersion (Join-Path $PSScriptRoot "Starter/MyGame.csproj") (Join-Path $starter "MyGame.csproj")
Write-WithVersion (Join-Path $PSScriptRoot "Samples/README.txt") (Join-Path $samplesFolder "README.txt")
Copy-Item (Join-Path $PSScriptRoot "nuget.release.config") (Join-Path $samplesFolder "nuget.config")
Copy-Item (Join-Path $root "LICENSE") (Join-Path $samplesFolder "LICENSE.txt")
New-Zip $samplesFolder (Join-Path $dist "$samplesName.zip")

Remove-Item -Recurse -Force $work

Write-Host "Made:"
Get-ChildItem $dist -File | ForEach-Object { Write-Host ("  {0} ({1:N1} MB)" -f $_.Name, ($_.Length / 1MB)) }

# Fills ThirdParty/NuGet with every NuGet package Vertex is built with (everything in Vertex.slnx: the engine, the
# editor, the tests, the samples and the tools, with the packages they use in turn), and takes out ones no longer used.
# Run it after adding or updating a package, and commit what it changes:
#   pwsh -File ThirdParty/Update.ps1        (or powershell -File ThirdParty/Update.ps1 on Windows)

$ErrorActionPreference = "Stop"
$root = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$solution = Join-Path $root "Vertex.slnx"
$feed = Join-Path $PSScriptRoot "NuGet"
$fresh = Join-Path ([IO.Path]::GetTempPath()) ("VertexPackages-" + [Guid]::NewGuid().ToString("N"))

try
{
    # Restored into an empty folder of its own, so every package used is fetched and lands there.
    & dotnet restore $solution --packages $fresh --source https://api.nuget.org/v3/index.json --source $feed --force
    if ($LASTEXITCODE -ne 0) { throw "dotnet restore failed" }

    New-Item -ItemType Directory -Force $feed | Out-Null
    $used = @{}
    foreach ($package in Get-ChildItem $fresh -Recurse -Filter *.nupkg)
    {
        $used[$package.Name] = $true
        $to = Join-Path $feed $package.Name
        if (-not (Test-Path $to))
        {
            Copy-Item $package.FullName $to
            Write-Host "Added $($package.Name)"
        }
    }

    foreach ($old in Get-ChildItem $feed -Filter *.nupkg)
    {
        if ($used.ContainsKey($old.Name)) { continue }
        Remove-Item $old.FullName
        Write-Host "Removed $($old.Name)"
    }
    Write-Host "ThirdParty/NuGet has $($used.Count) packages."
}
finally
{
    if (Test-Path $fresh) { Remove-Item -Recurse -Force $fresh }

    # The restore above pointed the projects at that folder: restored again as usual, so builds use the normal one.
    & dotnet restore $solution | Out-Null
}

<#
.SYNOPSIS
  Builds Who Did That into one exe that needs no .NET, and optionally the files for a release.
.EXAMPLE
  .\scripts\build.ps1              # publish\WhoDidThat.exe
  .\scripts\build.ps1 -Installer   # also dist\WhoDidThat-Setup-x.y.z.exe (small, fetches .NET when it is missing) and dist\WhoDidThat-Portable-x.y.z.exe
#>
[CmdletBinding()]
param([switch]$Installer, [string]$Version)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src\WhoDidThat\WhoDidThat.csproj'
if (-not $Version) { $Version = ([xml](Get-Content $project)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1 }

# Support for .NET 8 has ended, so the exe that carries .NET inside takes .NET 10 where its SDK is installed.
$inside = @()
if (dotnet --list-sdks | Where-Object { $_ -match '^10\.' }) { $inside = '-p:AppFramework=net10.0-windows', '-p:TreatWarningsAsErrors=false' }
dotnet publish $project @inside -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none "-p:Version=$Version" -o (Join-Path $root 'publish') -nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed.' }

if ($Installer) {
    $iscc = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe" | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $iscc) { throw 'Inno Setup 6 not found. Get it from https://jrsoftware.org/isdl.php' }
    # The installer carries only the app itself; without .NET inside, that is about 1 MB instead of 60.
    dotnet publish $project -c Release -r win-x64 --self-contained false `
        -p:PublishSingleFile=true -p:DebugType=none "-p:Version=$Version" -o (Join-Path $root 'publish\small') -nologo -v q
    if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed.' }
    & $iscc /Q "/DAppVersion=$Version" (Join-Path $root 'installer\WhoDidThat.iss')
    if ($LASTEXITCODE -ne 0) { throw 'Inno Setup failed.' }
    Copy-Item (Join-Path $root 'publish\WhoDidThat.exe') (Join-Path $root "dist\WhoDidThat-Portable-$Version.exe") -Force
}
Get-ChildItem (Join-Path $root 'publish\*.exe'), (Join-Path $root 'dist\*.exe') -ErrorAction SilentlyContinue |
    ForEach-Object { '{0}  {1:N1} MB' -f $_.FullName, ($_.Length / 1MB) }

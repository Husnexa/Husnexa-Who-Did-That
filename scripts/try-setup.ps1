<#
.SYNOPSIS
  Installs, starts, updates and removes a finished setup in a folder of its own. Fails when something is wrong or stays behind.
.EXAMPLE
  .\scripts\try-setup.ps1 .\dist\WhoDidThat-Setup-1.0.0.exe -Folder $env:TEMP\who-trial
#>
param([Parameter(Mandatory)][string]$Setup, [Parameter(Mandatory)][string]$Folder, [string]$Name = 'Who Did That')

$ErrorActionPreference = 'Stop'
$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$exe = Join-Path $Folder 'WhoDidThat.exe'
function Need($ok, $what) { if (-not $ok) { throw "Wrong: $what" }; "OK   $what" }
function Install { (Start-Process $Setup -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/CURRENTUSER', "`"/DIR=$Folder`"" -Wait -PassThru).ExitCode }
function Running { @(Get-Process WhoDidThat -ErrorAction SilentlyContinue | Where-Object Path -eq $exe) }

if (Get-Process WhoDidThat -ErrorAction SilentlyContinue) { throw 'Who Did That is running. Close it first.' }
Need ((Install) -eq 0) 'setup installs'
Need ((Get-ItemProperty $run).$Name -eq "`"$exe`" --quiet") 'starts with Windows'
$p = Start-Process $exe '--quiet' -PassThru
Start-Sleep 4
Need ((Running).Count -eq 1) 'the app runs quietly'
$second = Start-Process $exe -PassThru
Need ($second.WaitForExit(10000)) 'a second start ends by itself'
Need ((Running).Count -eq 1) 'only one stays'
Need ((Install) -eq 0 -and $p.HasExited) 'an update closes the running app first'
$null = Start-Process $exe '--quiet' -PassThru
Start-Sleep 4
Need ((Running).Count -eq 1) 'the updated app runs'
Start-Process (Join-Path $Folder 'unins000.exe') -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES' -Wait
Start-Sleep 3
Need ((Running).Count -eq 0) 'uninstalling closes the app'
Need (-not (Test-Path $exe)) 'the app is gone'
Need (-not (Get-ItemProperty $run).$Name) 'it no longer starts with Windows'

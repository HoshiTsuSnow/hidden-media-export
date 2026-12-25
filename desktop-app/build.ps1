<#
.SYNOPSIS
    Builds HiddenMediaExport.exe from src/ using the C# compiler that ships
    with .NET Framework. No SDK, no NuGet, no network access required.
#>
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path

$candidates = @(
    'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe',
    'C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe'
)
$csc = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $csc) { throw 'csc.exe not found (requires .NET Framework 4.x).' }

$sources = Get-ChildItem (Join-Path $root 'src\*.cs') | ForEach-Object { $_.FullName }
$common = @(
    '/nologo', '/platform:x64', '/optimize+', '/codepage:65001',
    '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll'
) + $sources

$exe = Join-Path $root 'HiddenMediaExport.exe'
$icon = Join-Path $root 'icon.ico'
$manifest = Join-Path $root 'app.manifest'

& $csc (@('/target:winexe', "/out:$exe") + $(if (Test-Path $icon) { "/win32icon:$icon" }) + $(if (Test-Path $manifest) { "/win32manifest:$manifest" }) + $common)
if ($LASTEXITCODE -ne 0) { throw "compile failed ($LASTEXITCODE)" }

Get-Item $exe | Select-Object FullName, Length, LastWriteTime

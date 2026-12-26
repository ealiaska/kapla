# Собирает dist\Kapla-Setup.exe из готовой сборки в dist.
# Запуск: powershell -ExecutionPolicy Bypass -File installer\build.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$dist = Join-Path $root 'dist'
$work = Join-Path $root 'obj\installer'
$stage = Join-Path $work 'stage'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$csc = Join-Path $framework 'csc.exe'
$zip = Join-Path $PSScriptRoot '7zip'

function Invoke-Tool([string]$exe, [string[]]$arguments) {
    & $exe @arguments
    if ($LASTEXITCODE -ne 0) { throw "$exe завершился с кодом $LASTEXITCODE" }
}

if (Test-Path $work) { Remove-Item $work -Recurse -Force }
New-Item -ItemType Directory $stage | Out-Null

Copy-Item "$dist\Kapla.exe" $stage
Copy-Item "$dist\extension" $stage -Recurse
robocopy "$dist\dragshift" "$stage\dragshift" /E /NFL /NDL /NJH /NJS /NP | Out-Null
if ($LASTEXITCODE -ge 8) { throw "robocopy завершился с кодом $LASTEXITCODE" }
if (-not (Test-Path "$stage\dragshift\DragShift.exe")) { throw 'В dist нет DragShift' }

$icon = "$stage\Kapla.ico" # рисует icon.ps1
Copy-Item "$root\Kapla.ico" $icon

$common = '/nologo', '/target:winexe', '/platform:x64', '/optimize+', '/codepage:65001', '/warnaserror+',
    '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll', '/r:System.Web.Extensions.dll',
    '/r:PresentationFramework.dll', '/r:PresentationCore.dll', '/r:WindowsBase.dll', '/r:System.Xaml.dll', '/r:System.Numerics.dll', "/lib:$framework\WPF",
    "/r:$framework\System.Runtime.dll", "/r:$framework\System.Runtime.WindowsRuntime.dll", "/r:$framework\System.Numerics.Vectors.dll",
    "/r:$env:WINDIR\System32\WinMetadata\Windows.Foundation.winmd", "/r:$env:WINDIR\System32\WinMetadata\Windows.UI.winmd",
    "/win32icon:$icon", "/win32manifest:$PSScriptRoot\setup.manifest", "/resource:$PSScriptRoot\Look.xaml,Look.xaml"
$sources = "$PSScriptRoot\Setup.cs", "$PSScriptRoot\Windows.cs", "$PSScriptRoot\Glass.cs", "$root\Liquid.cs"
Invoke-Tool $csc ($common + "/out:$stage\Uninstall.exe" + $sources)

Push-Location $stage
try { Invoke-Tool "$zip\7z.exe" @('a', '-t7z', '-mx=5', '-bso0', '-bsp0', "$work\payload.7z", '*') } finally { Pop-Location }

$setup = "$dist\Kapla-Setup.exe"
Invoke-Tool $csc ($common + "/out:$setup" + "/resource:$work\payload.7z,payload.7z" + "/resource:$zip\7z.exe,7z.exe" + "/resource:$zip\7z.dll,7z.dll" + $sources)
Remove-Item $work -Recurse -Force
'{0}: {1:N0} МБ' -f $setup, ((Get-Item $setup).Length / 1MB)

param([switch]$IncludeTests)

$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (!(Test-Path -LiteralPath $compiler)) { throw '.NET Framework 4.x x64 compiler was not found.' }
$source = @(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'src') -Filter '*.cs' -File |
    Sort-Object Name | ForEach-Object FullName)
$build = Join-Path $PSScriptRoot 'build'
New-Item -ItemType Directory -Path $build -Force | Out-Null
$manifest = Join-Path $PSScriptRoot 'src\SGVpn.manifest'
$wpf = Join-Path (Split-Path -Parent $compiler) 'WPF'
$baseFlags = @('/nologo', '/platform:x64', '/optimize+', '/warnaserror+', '/codepage:65001', '/utf8output',
    '/r:System.dll', '/r:System.Core.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll',
    '/r:System.Web.Extensions.dll', '/r:System.Security.dll', "/r:$wpf\WindowsBase.dll", "/r:$wpf\UIAutomationClient.dll",
    "/r:$wpf\UIAutomationTypes.dll")

$helper = Join-Path $build 'SgVpnIcon.exe'
$icon = Join-Path $build 'SGVpn.ico'
$application = Join-Path $build 'SGVpn.exe'
try {
    & $compiler @baseFlags /target:exe /main:Program "/out:$helper" "/win32manifest:$manifest" @source
    if ($LASTEXITCODE -ne 0) { throw 'Icon helper compilation failed.' }
    & $helper --write-icon $icon
    if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $icon)) { throw 'Icon generation failed.' }
    & $compiler @baseFlags /target:winexe /main:Program "/out:$application" "/win32manifest:$manifest" "/win32icon:$icon" @source
    if ($LASTEXITCODE -ne 0) { throw 'SG VPN compilation failed.' }
} finally {
    Remove-Item -LiteralPath $helper,$icon -ErrorAction SilentlyContinue
}

if ($IncludeTests) {
    $tests = Join-Path $PSScriptRoot 'tests\NetworkChecks.cs'
    $testRunner = Join-Path $build 'SGVpnChecks.exe'
    & $compiler @baseFlags /target:exe /main:NetworkChecks "/out:$testRunner" @source $tests
    if ($LASTEXITCODE -ne 0) { throw 'Test runner compilation failed.' }
}
Get-Item -LiteralPath $application

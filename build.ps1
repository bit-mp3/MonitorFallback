[CmdletBinding()]
param([string]$DriverArchive, [switch]$Test)
$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
$csc = Join-Path $framework 'csc.exe'
$dist = Join-Path $PSScriptRoot 'dist'
$src = Join-Path $PSScriptRoot 'src'
New-Item -ItemType Directory -Force "$dist\driver" | Out-Null
if (!$DriverArchive) {
    $DriverArchive = Join-Path $dist 'vdd.zip'
    if (!(Test-Path -LiteralPath $DriverArchive)) {
        Invoke-WebRequest 'https://github.com/VirtualDrivers/Virtual-Display-Driver/releases/download/25.7.23/VirtualDisplayDriver-x86.Driver.Only.zip' -OutFile $DriverArchive -UseBasicParsing
    }
}
if ((Get-FileHash -LiteralPath $DriverArchive).Hash -ne 'E24210692B442B39AF763536330CE78B423F19342B7A7792C26DE3944E418B3A') {
    throw 'Unexpected Virtual Display Driver archive hash.'
}
Expand-Archive -LiteralPath $DriverArchive -DestinationPath "$dist\vendor" -Force
foreach ($file in 'MttVDD.dll','mttvdd.cat','MttVDD.inf') {
    $path = Join-Path "$dist\vendor\VirtualDisplayDriver" $file
    if ($file -notlike '*.inf' -and (Get-AuthenticodeSignature -LiteralPath $path).Status -ne 'Valid') {
        throw "Invalid signature for $file"
    }
    Copy-Item -LiteralPath $path -Destination "$dist\driver" -Force
}
Copy-Item "$PSScriptRoot\DRIVER-LICENSE.txt" "$dist\driver\LICENSE.txt" -Force
Copy-Item "$PSScriptRoot\scripts\*" $dist -Force
$common = @('/nologo','/warnaserror','/platform:x64','/optimize+','/codepage:65001',
    "$src\Version.cs","$src\DriverModes.cs","$src\Resolution.cs","$src\DisplayTopology.cs","$src\DisplayDevices.cs")
$ui = @("$src\Language.cs","$src\Panel.cs","$src\Program.cs","/resource:$src\Panel.xaml,Panel.xaml","/r:$framework\System.Xaml.dll")
foreach ($language in Get-ChildItem -LiteralPath "$src\Languages" -Filter '*.txt') {
    $ui += "/resource:$($language.FullName),Languages.$($language.Name)"
}
foreach ($name in 'PresentationFramework','PresentationCore','WindowsBase','UIAutomationTypes','UIAutomationProvider') {
    $ui += "/r:$framework\WPF\$name.dll"
}
& $csc /target:winexe "/out:$dist\MonitorFallback.Background.exe" @common "$src\Program.cs"
if ($LASTEXITCODE) {throw 'Worker build failed'}
& $csc /target:winexe /main:Panel "/out:$dist\MonitorFallback.exe" @common @ui
if ($LASTEXITCODE) {throw 'Panel build failed'}
$hashes = [ordered]@{}
foreach ($file in 'MonitorFallback.Background.exe','driver\MttVDD.inf','driver\MttVDD.dll','driver\mttvdd.cat','driver\LICENSE.txt') {
    $hashes[$file] = (Get-FileHash -LiteralPath (Join-Path $dist $file)).Hash
}
$hashes | ConvertTo-Json | Set-Content -LiteralPath "$dist\checksums.json" -Encoding UTF8
if ($Test) {
    & $csc /target:exe "/out:$dist\Check.exe" @common "$src\Program.cs"
    if ($LASTEXITCODE) {throw 'Diagnostic build failed'}
    & "$dist\Check.exe" --test
    if ($LASTEXITCODE) {throw 'Switching test failed'}
    & $csc /main:PanelTest /target:exe "/out:$dist\PanelTest.exe" @common @ui "$PSScriptRoot\tests\PanelTest.cs"
    if ($LASTEXITCODE) {throw 'UI test build failed'}
    & "$dist\PanelTest.exe" "$dist\preview.png"
    if ($LASTEXITCODE) {throw 'UI test failed'}
}

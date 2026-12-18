# Builds sayrgb with the C# compiler that ships with Windows. No Visual Studio, no SDK, no NuGet.
#   powershell -ExecutionPolicy Bypass -File build.ps1
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$bin  = Join-Path $root 'bin'
$fw   = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
$csc  = Join-Path $fw 'csc.exe'
$wpf  = Join-Path $fw 'WPF'
New-Item -ItemType Directory -Force $bin | Out-Null

$src  = @("$root\src\SayRGB.cs", "$root\src\App.cs")
$refs = @('System.Drawing.dll', 'System.Web.Extensions.dll', 'System.Xaml.dll', "$wpf\PresentationCore.dll", "$wpf\WindowsBase.dll")
$common = @('/nologo', '/optimize', '/platform:x64', '/nowarn:618', "/win32icon:$root\assets\icon.ico") + ($refs | ForEach-Object { "/r:$_" })

# command line tool for you and your agent
& $csc @common /target:exe "/out:$bin\sayrgb.exe" @src
if ($LASTEXITCODE) { throw 'build failed: sayrgb.exe' }

# tray: keeps everything running, shows CPU and GPU temperature, hosts the UI
$res = @("/resource:$root\ui\index.html,ui.html")
Get-ChildItem "$root\ui\fonts\*.woff2" | ForEach-Object { $res += "/resource:$($_.FullName),font.$($_.Name)" }
& $csc @common /target:winexe /define:TRAY /r:System.Windows.Forms.dll @res "/out:$bin\sayrgb-tray.exe" @src
if ($LASTEXITCODE) { throw 'build failed: sayrgb-tray.exe' }

# CPU temperature on AMD Ryzen: PawnIO module (LGPL 2.1, https://github.com/namazso/PawnIO.Modules), pinned and verified
$mod = Join-Path $bin 'AMDFamily17.bin'
if (-not (Test-Path $mod)) {
    $zip = Join-Path $env:TEMP 'pawnio-modules.zip'
    Invoke-WebRequest 'https://github.com/namazso/PawnIO.Modules/releases/download/0.2.12/release_0_2_12.zip' -OutFile $zip -UseBasicParsing
    if ((Get-FileHash $zip -Algorithm SHA256).Hash -ne '09698897CE19B92F1043A2E322CFCF0B1FE823E0B576971B178A65244FB0AF9D') { throw 'PawnIO modules: checksum mismatch' }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $z = [IO.Compression.ZipFile]::OpenRead($zip)
    try { [IO.Compression.ZipFileExtensions]::ExtractToFile(($z.Entries | Where-Object Name -eq 'AMDFamily17.bin'), $mod, $true) } finally { $z.Dispose() }
    Remove-Item $zip
}

# first build: draw the demo animation and create config.ini, so a fresh clone plays right away
& "$bin\sayrgb.exe" demo | Out-Null
if (-not (Test-Path "$root\config.ini")) { Copy-Item "$root\config.example.ini" "$root\config.ini" }

Get-ChildItem $bin | ForEach-Object { '{0,-22} {1,8:N0} KB' -f $_.Name, ($_.Length / 1KB) }

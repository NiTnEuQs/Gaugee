# Construit dist\ (application autonome, .NET inclus ; demande le SDK .NET 10) et l'installateur Gaugee-Setup-<version>.exe.
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$dist = Join-Path $root 'dist'
$obj = Join-Path $root 'Gaugee\obj\setup'
$version = (Get-Content (Join-Path $root "..\VERSION") -Raw).Trim()

foreach ($d in $dist, $obj) { if (Test-Path $d) { Remove-Item $d -Recurse -Force }; [void](New-Item $d -ItemType Directory) }
dotnet publish (Join-Path $root 'Gaugee') -c Release -o $dist --self-contained -p:DebugType=none
if ($LASTEXITCODE) { throw 'Échec de la compilation.' }
$net = Split-Path (Get-Command dotnet).Source
foreach ($file in 'LICENSE', 'ThirdPartyNotices') { if (Test-Path "$net\$file.txt") { Copy-Item "$net\$file.txt" "$dist\$file-dotnet.txt" } }

$info = "$obj\Version.cs"
[IO.File]::WriteAllText($info, "using System.Reflection;[assembly:AssemblyTitle(`"Installation de Gaugee`")][assembly:AssemblyProduct(`"Gaugee`")][assembly:AssemblyVersion(`"$version.0`")][assembly:AssemblyInformationalVersion(`"$version`")]")
function Build-Setup($out, $extra) {
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /utf8output /codepage:65001 /optimize /target:winexe /platform:x64 "/out:$out" "/win32icon:$root\Gaugee\app.ico" `
        "/resource:$root\Gaugee\app.ico,app.ico" $extra /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll /r:Microsoft.CSharp.dll "$root\installer\Setup.cs" $info
    if ($LASTEXITCODE) { throw "Échec de la création de $out." }
}
Build-Setup "$dist\Uninstall.exe" @()
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($dist, "$obj\payload.zip", 'Optimal', $false)
$setup = Join-Path $root "Gaugee-Setup-$version.exe"
Build-Setup $setup @("/resource:$obj\payload.zip,payload.zip")
Remove-Item $obj -Recurse -Force
"{0} : {1:N0} Mo" -f $setup, ((Get-Item $setup).Length / 1MB)

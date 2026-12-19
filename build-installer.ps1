<#
  Builds dist\Kadr-Setup-<version>.exe:
    1. publishes Kadr for Microsoft's .NET 10 (the installer installs it when missing): a few MB;
    2. compresses everything into a zip package;
    3. compiles the installer (.NET Framework 4.8, already present in Windows 10 and 11);
    4. appends the package to the end of the installer;
    5. runs the installer self-test (can be skipped with -SkipTests).

  Usage:  powershell -ExecutionPolicy Bypass -File build-installer.ps1
#>
param(
    [switch]$SkipTests
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$clock = [Diagnostics.Stopwatch]::StartNew()

[xml]$proj = Get-Content (Join-Path $root 'Kadr.csproj') -Encoding UTF8
$version = @($proj.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ })[0]
if (-not $version) { throw "Version introuvable dans Kadr.csproj" }

$work = Join-Path $root 'obj\installer'
$dist = Join-Path $root 'dist'
if (Test-Path $work) { Remove-Item $work -Recurse -Force }
New-Item -ItemType Directory -Force -Path $work, $dist | Out-Null

Write-Host "1/4  Publication de Kadr $version (pour .NET 10, Windows x64)..."
dotnet publish (Join-Path $root 'Kadr.csproj') -c Release -r win-x64 --self-contained false `
    -p:PublishReadyToRun=true -o "$work\app" --nologo -v quiet
if ($LASTEXITCODE) { throw "La publication de Kadr a échoué." }

Write-Host "2/4  Compression du paquet..."
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = Join-Path $work 'payload.zip'
[IO.Compression.ZipFile]::CreateFromDirectory("$work\app", $zip, [IO.Compression.CompressionLevel]::Optimal, $false)

Write-Host "3/4  Compilation de l'installateur..."
dotnet build (Join-Path $root 'Setup\KadrSetup.csproj') -c Release "-p:Version=$version" -o "$work\setup" --nologo -v quiet
if ($LASTEXITCODE) { throw "La compilation de l'installateur a échoué." }

Write-Host "4/4  Assemblage..."
$out = Join-Path $dist "Kadr-Setup-$version.exe"
$fs = [IO.File]::Create($out)
try {
    foreach ($part in (Join-Path $work 'setup\KadrSetup.exe'), $zip) {
        $in = [IO.File]::OpenRead($part)
        try { $in.CopyTo($fs) } finally { $in.Dispose() }
    }
    # End of the file: package length (8 bytes), then the KADRPKG1 signature
    $length = [BitConverter]::GetBytes([Int64](Get-Item $zip).Length)
    $magic = [Text.Encoding]::ASCII.GetBytes('KADRPKG1')
    $fs.Write($length, 0, 8)
    $fs.Write($magic, 0, 8)
} finally { $fs.Dispose() }

$size = (Get-Item $out).Length / 1MB
Write-Host ("Installateur prêt : {0} ({1:N1} Mo)" -f $out, $size)

if (-not $SkipTests) {
    Write-Host "Autotest de l'installateur (bac à sable, ~30 s)..."
    # Short folder: the 260-character Windows limit also applies to the sandbox
    $testDir = Join-Path ([IO.Path]::GetTempPath()) 'kadr-setup-autotest'
    $p = Start-Process -FilePath $out -ArgumentList '--selftest', "`"$testDir`"" -Wait -PassThru
    Get-Content (Join-Path $testDir 'rapport.txt') -Encoding UTF8
    if ($p.ExitCode -ne 0) { throw "L'autotest de l'installateur a échoué (voir $testDir\rapport.txt)." }
}
Write-Host ("Terminé en {0:N0} s." -f $clock.Elapsed.TotalSeconds)

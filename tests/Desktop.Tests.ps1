param([Parameter(Mandatory=$true)][string]$ExePath)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$exe=(Resolve-Path -LiteralPath $ExePath).Path
$dir=Split-Path -Parent $exe
$base=[IO.Path]::GetFullPath((Join-Path $root 'build')).TrimEnd('\')+'\'
if (!(Split-Path -Leaf $exe).Equals('Zapret.exe',[StringComparison]::OrdinalIgnoreCase) -or
    !$exe.StartsWith($base,[StringComparison]::OrdinalIgnoreCase)) {throw 'Use Zapret.exe in the local build directory'}
$framework=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$refs=@('PresentationCore.dll','PresentationFramework.dll','WindowsBase.dll') | ForEach-Object { '/reference:'+(Join-Path $framework ('WPF\'+$_)) }
$refs+='/reference:'+(Join-Path $framework 'System.Xaml.dll')
$refs+='/reference:'+(Join-Path $framework 'System.Drawing.dll')
$refs+='/reference:'+$exe
$test=Join-Path $dir 'DesktopFixture.exe'
& (Join-Path $framework 'csc.exe') /nologo /target:exe /platform:x64 /optimize+ /utf8output ('/out:'+$test) @refs (Join-Path $PSScriptRoot 'DesktopFixture.cs')
if ($LASTEXITCODE) {throw 'Desktop test compilation failed'}
& $test
if ($LASTEXITCODE) {throw 'Desktop interaction checks failed'}

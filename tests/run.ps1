# 핵심 로직 시험 (약 35초, CPU/RAM/GPU 부하를 잠깐 건다)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$src = Join-Path $root 'src\PCBlackBox.Standalone'
$out = Join-Path $root 'obj\tests'
New-Item -ItemType Directory -Force $out | Out-Null
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$sources = Get-ChildItem $src -Filter *.cs | ForEach-Object { $_.FullName }
& $csc -nologo -unsafe -optimize+ -codepage:65001 -main:PCBlackBox.Tests "-out:$out\Tests.exe" `
    -r:System.Management.dll -r:System.Windows.Forms.dll -r:System.Drawing.dll -r:System.Core.dll `
    "-r:$src\lib\x64\LibreHardwareMonitorLib.dll" $sources (Join-Path $PSScriptRoot 'Tests.cs')
if ($LASTEXITCODE -ne 0) { throw 'csc failed' }
& "$out\Tests.exe" @args
exit $LASTEXITCODE

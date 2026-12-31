# PC-BlackBox 단일 실행 파일 빌드
# - .NET Framework 4.x 내장 csc.exe 사용 (별도 SDK 불필요, 실행에는 .NET Framework 4.7.2+ 필요)
# - src\PCBlackBox.Standalone\lib 의 DLL 을 gzip 리소스로 EXE 에 내장
param([string]$Out = (Join-Path $PSScriptRoot 'PC-BlackBox.exe'))

$ErrorActionPreference = 'Stop'
$src = Join-Path $PSScriptRoot 'src\PCBlackBox.Standalone'
$lib = Join-Path $src 'lib'
$obj = Join-Path $PSScriptRoot 'obj\standalone'
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }

New-Item -ItemType Directory -Force $obj | Out-Null

# 리소스 이름: lib.<이름>.dll.gz (공통) / lib.<arch>.<이름>.dll.gz (아키텍처별)
$resArgs = @()
Get-ChildItem $lib -Recurse -Filter *.dll | ForEach-Object {
    $rel = $_.FullName.Substring($lib.Length + 1)
    $resName = 'lib.' + ($rel -replace '\\', '.') + '.gz'
    $gzPath = Join-Path $obj $resName
    $in = [IO.File]::OpenRead($_.FullName)
    $outStream = [IO.File]::Create($gzPath)
    $gz = New-Object IO.Compression.GZipStream($outStream, [IO.Compression.CompressionLevel]::Optimal)
    $in.CopyTo($gz); $gz.Dispose(); $outStream.Dispose(); $in.Dispose()
    $resArgs += "-resource:$gzPath,$resName"
}

$resArgs += "-resource:$(Join-Path $PSScriptRoot 'THIRD-PARTY-NOTICES.md'),notices.md"
$resArgs += "-resource:$lib\HidSharp.LICENSE.txt,license.0.txt"
Get-ChildItem (Join-Path $PSScriptRoot 'licenses') -Filter *.txt | Sort-Object Name | ForEach-Object { $resArgs += "-resource:$($_.FullName),license.$($_.Name)" }
$sources = Get-ChildItem $src -Filter *.cs | ForEach-Object { $_.FullName }

& $csc -nologo -target:winexe -optimize+ -unsafe -codepage:65001 "-win32manifest:$src\app.manifest" "-out:$Out" `
    -r:System.Management.dll -r:System.Windows.Forms.dll -r:System.Drawing.dll -r:System.Core.dll `
    "-r:$lib\x64\LibreHardwareMonitorLib.dll" `
    $resArgs `
    $sources
if ($LASTEXITCODE -ne 0) { throw "csc 빌드 실패 ($LASTEXITCODE)" }
Get-Item $Out | Select-Object Name, Length, LastWriteTime

# Build PasteImageToFolder.exe with the C# compiler that ships with Windows.
# No Visual Studio, no NuGet, no .NET SDK download required.
#
#   .\build.ps1                 # -> dist\PasteImageToFolder.exe
#   .\build.ps1 -OutDir out     # custom output folder
#   .\build.ps1 -NoTest         # skip the self-test run

param(
    [string]$OutDir = "dist",
    [switch]$NoTest
)

$ErrorActionPreference = "Stop"

$root = $PSScriptRoot
$source = Join-Path $root "src\PasteImageToFolder.cs"
if (-not (Test-Path -LiteralPath $source)) { throw "找不到源码: $source" }

$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path -LiteralPath $csc)) {
    $csc = "C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe"
}
if (-not (Test-Path -LiteralPath $csc)) {
    throw "找不到 .NET Framework 自带的 csc.exe，请确认这是 Windows 系统"
}

$outFull = [System.IO.Path]::GetFullPath((Join-Path $root $OutDir))
New-Item -ItemType Directory -Force -Path $outFull | Out-Null

$exe = Join-Path $outFull "PasteImageToFolder.exe"
Write-Host "编译中 -> $exe"

& $csc /nologo /target:winexe /codepage:65001 /optimize+ /platform:anycpu `
    /out:"$exe" `
    /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Core.dll `
    "$source"

if ($LASTEXITCODE -ne 0) { throw "编译失败 (exit $LASTEXITCODE)" }
Write-Host "编译成功: $([math]::Round((Get-Item -LiteralPath $exe).Length / 1KB, 1)) KB"

if (-not $NoTest) {
    Write-Host "运行自检（不触碰剪贴板）..."
    & $exe --selftest | Out-Null
    $report = Join-Path $outFull "自检报告.txt"
    if (Test-Path -LiteralPath $report) {
        Get-Content -LiteralPath $report
        if (-not (Select-String -LiteralPath $report -Pattern "SELFTEST OK" -SimpleMatch -Quiet)) {
            throw "自检未通过，见 $report"
        }
    }
}

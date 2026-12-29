$ErrorActionPreference = 'Stop'
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) {
    throw "未找到 .NET Framework C# 编译器: $csc"
}

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$src = Join-Path $root 'src\TouchpadDragFix.cs'
$out = Join-Path $root 'GpdTouchpadFix.exe'

& $csc /nologo /optimize+ /platform:x64 /target:winexe /out:$out /r:System.Windows.Forms.dll /r:System.Drawing.dll $src
if ($LASTEXITCODE -ne 0) {
    throw "编译失败 (exit code $LASTEXITCODE)"
}

Write-Host "编译成功: $out"

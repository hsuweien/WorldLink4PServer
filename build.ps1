$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$out = Join-Path $PSScriptRoot "WorldLink4PServer.exe"

& $csc /target:exe /optimize+ /nologo `
  /out:"$out" `
  /r:System.dll `
  /r:System.Core.dll `
  (Join-Path $PSScriptRoot "WorldLink4PServer.cs")

if ($LASTEXITCODE -eq 0) {
    Write-Host "Built: $out"
}

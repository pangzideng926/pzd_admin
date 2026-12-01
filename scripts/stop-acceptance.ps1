#requires -Version 7.0
<#
.SYNOPSIS
  停止 scripts/start-acceptance.ps1 启动的验收环境。
.EXAMPLE
  pwsh scripts/stop-acceptance.ps1
#>

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$pidFile = Join-Path $repo '.run/acceptance/pids.json'

if (-not (Test-Path $pidFile)) {
  Write-Host '没有运行中的验收环境（pids.json 不存在）'
  exit 0
}

$pids = Get-Content $pidFile -Raw | ConvertFrom-Json
foreach ($name in 'backend', 'web', 'pda') {
  $procId = $pids.$name
  if (-not $procId) { continue }
  $proc = Get-Process -Id $procId -ErrorAction SilentlyContinue
  if ($proc) {
    # vite dev server 的实际监听进程是启动进程的子进程，
    # 必须整树杀掉，否则父死子存、端口仍被孤儿占用。
    taskkill /PID $procId /T /F 2>&1 | Out-Null
    Write-Host "已停止 $name 进程树 (PID $procId)"
  } else {
    Write-Host "$name (PID $procId) 已不在运行"
  }
}

# 兜底：验收端口为本环境专用，任何残留监听者都是孤儿，直接清理
foreach ($port in 5100, 5273, 5274) {
  $orphan = Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction SilentlyContinue | Select-Object -First 1
  if ($orphan) {
    taskkill /PID $orphan.OwningProcess /T /F 2>&1 | Out-Null
    Write-Host "已清理端口 $port 的残留孤儿进程 (PID $($orphan.OwningProcess))"
  }
}
Remove-Item $pidFile -Force
Write-Host '验收环境已停止'

#requires -Version 7.0
<#
.SYNOPSIS
  启动隔离验收环境：后端 5100 / web 5273 / pda 5274。
.DESCRIPTION
  后端采用拷贝运行模式：Release 构建产物复制到 .run/acceptance/server/ 后启动，
  与构建输出目录解耦——Windows 会锁定运行中进程加载的 DLL，直接从 bin/Release
  启动会导致后续构建测试失败（MSB3027）。
  数据使用独立 SQLite 库 .ui-acceptance/ui-acceptance.db，不影响开发库。
.PARAMETER SkipBuild
  跳过后端 Release 构建，直接复制现有产物。
.EXAMPLE
  pwsh scripts/start-acceptance.ps1
  pwsh scripts/start-acceptance.ps1 -SkipBuild
#>
param(
  [switch]$SkipBuild
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$runDir = Join-Path $repo '.run/acceptance'
$serverRunDir = Join-Path $runDir 'server'
$logDir = Join-Path $runDir 'logs'
$pidFile = Join-Path $runDir 'pids.json'
$dbDir = Join-Path $repo '.ui-acceptance'
$dbPath = Join-Path $dbDir 'ui-acceptance.db'

# 构建与运行期临时目录统一指向仓库内可写位置，
# 规避系统 %TEMP% 被杀毒软件实时扫描锁定导致的 esbuild/dotnet 间歇性失败。
$repoTmp = Join-Path $repo '.tmp'
New-Item -ItemType Directory -Force $repoTmp | Out-Null
$env:TMP = $repoTmp
$env:TEMP = $repoTmp

# 1. 停掉上一次的验收实例（若存在）
if (Test-Path $pidFile) {
  Write-Host '发现上次验收实例，先停止...'
  & (Join-Path $PSScriptRoot 'stop-acceptance.ps1')
}

# 2. 端口占用检查（被本脚本以外的进程占用时直接报错，不误杀）
foreach ($port in 5100, 5273, 5274) {
  $occupied = Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction SilentlyContinue
  if ($occupied) {
    throw "端口 $port 已被 PID $($occupied[0].OwningProcess) 占用，请先释放或运行 scripts/stop-acceptance.ps1"
  }
}

# 3. 构建后端 Release
if (-not $SkipBuild) {
  Write-Host '构建后端 Release...'
  dotnet build (Join-Path $repo 'server/Admin.Server/Admin.Server.csproj') -c Release --nologo -v minimal
  if ($LASTEXITCODE -ne 0) { throw '后端构建失败' }
}

$publishDir = Join-Path $repo 'server/Admin.Server/bin/Release/net10.0'
if (-not (Test-Path (Join-Path $publishDir 'Admin.Server.dll'))) {
  throw "找不到构建产物 $publishDir/Admin.Server.dll，请先去掉 -SkipBuild 构建"
}

# 4. 拷贝产物到运行目录（拷贝运行，构建输出目录不被锁定）
New-Item -ItemType Directory -Force $serverRunDir | Out-Null
New-Item -ItemType Directory -Force $logDir | Out-Null
New-Item -ItemType Directory -Force $dbDir | Out-Null
Copy-Item (Join-Path $publishDir '*') $serverRunDir -Recurse -Force
Write-Host "产物已拷贝到 $serverRunDir"

# 5. 启动后端（dotnet 进程即应用本体，PID 可直接管理）
# 注意：必须重定向子进程 stdin。否则子进程继承调用方的 stdin 管道句柄，
# 在自动化场景（输出经管道捕获）下管道永不关闭，调用方永远等不到 EOF——
# 脚本其实已完成，假死的是输出通道。
$stdinFile = Join-Path $runDir 'stdin.empty'
New-Item -ItemType File -Force $stdinFile | Out-Null
$env:ASPNETCORE_URLS = 'http://localhost:5100'
$env:Database__ConnectionString = "Data Source=$dbPath"
$backend = Start-Process -FilePath 'dotnet' `
  -ArgumentList 'Admin.Server.dll' `
  -WorkingDirectory $serverRunDir `
  -RedirectStandardInput $stdinFile `
  -RedirectStandardOutput (Join-Path $logDir 'backend.out.log') `
  -RedirectStandardError (Join-Path $logDir 'backend.err.log') `
  -PassThru -WindowStyle Hidden

# 6. 启动 web / pda（直接以 node 启动 vite，绕过 npm.cmd 套壳，PID 干净可控）
$nodeWeb = Join-Path $repo 'web/node_modules/vite/bin/vite.js'
$nodePda = Join-Path $repo 'pda/node_modules/vite/bin/vite.js'
$web = Start-Process -FilePath 'node' `
  -ArgumentList "`"$nodeWeb`"", '--config', 'vite.acceptance.config.ts', '--host', '127.0.0.1' `
  -WorkingDirectory (Join-Path $repo 'web') `
  -RedirectStandardInput $stdinFile `
  -RedirectStandardOutput (Join-Path $logDir 'web.out.log') `
  -RedirectStandardError (Join-Path $logDir 'web.err.log') `
  -PassThru -WindowStyle Hidden
$pda = Start-Process -FilePath 'node' `
  -ArgumentList "`"$nodePda`"", '--config', 'vite.acceptance.config.ts', '--host', '127.0.0.1' `
  -WorkingDirectory (Join-Path $repo 'pda') `
  -RedirectStandardInput $stdinFile `
  -RedirectStandardOutput (Join-Path $logDir 'pda.out.log') `
  -RedirectStandardError (Join-Path $logDir 'pda.err.log') `
  -PassThru -WindowStyle Hidden

# 7. 就绪等待：后端要求 HTTP 有响应，前端仅要求端口可连
function Wait-Ready {
  param([int]$Port, [string]$Name, [bool]$Http, [int]$TimeoutSec = 90)
  $deadline = (Get-Date).AddSeconds($TimeoutSec)
  while ((Get-Date) -lt $deadline) {
    try {
      if ($Http) {
        $null = Invoke-WebRequest -Uri "http://127.0.0.1:$Port/swagger/index.html" -UseBasicParsing -TimeoutSec 2 -SkipHttpErrorCheck
        return
      }
      $client = New-Object System.Net.Sockets.TcpClient
      $client.Connect('127.0.0.1', $Port)
      $client.Close()
      return
    } catch {
      Start-Sleep -Milliseconds 500
    }
  }
  throw "$Name（端口 $Port）在 $TimeoutSec 秒内未就绪，日志见 $logDir"
}

Wait-Ready -Port 5100 -Name '后端' -Http $true
Write-Host '后端就绪  http://localhost:5100'
Wait-Ready -Port 5273 -Name 'web' -Http $false
Write-Host 'web 就绪   http://127.0.0.1:5273'
Wait-Ready -Port 5274 -Name 'pda' -Http $false
Write-Host 'pda 就绪   http://127.0.0.1:5274'

# 8. 记录 PID 供停止脚本使用
@{
  backend   = $backend.Id
  web       = $web.Id
  pda       = $pda.Id
  startedAt = (Get-Date).ToString('o')
} | ConvertTo-Json | Set-Content $pidFile -Encoding utf8

Write-Host ''
Write-Host '验收环境已启动（数据库：.ui-acceptance/ui-acceptance.db）'
Write-Host '登录：default / admin / Admin@123；停止：pwsh scripts/stop-acceptance.ps1'

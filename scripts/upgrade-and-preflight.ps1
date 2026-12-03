<#
.SYNOPSIS
  pzd-admin 存量 SQLite 数据库安全备份、编译/产物校验与升级预检脚本（兼容 Windows PowerShell 5.1 与 PowerShell 7+）。
.DESCRIPTION
  用于存量客户从一期（WMS 1-13 期）或中间版本平滑升级至 WMS+QMS+MES 全阶段版本前的备份与预检：
  1. 校验并备份目标 SQLite 数据库文件（含 -wal/-shm 侧车文件检测、时间戳命名与 SHA256 校验值）；
  2. 可选执行 SQLite PRAGMA integrity_check 完整性检查；
  3. 执行 Release 编译（-c Release）或校验 Release 发布产物；
  4. 输出结构化升级预检报告（含回滚命令指引、遗留未过账单据检查 API 指引与租户/参数开关核对清单）。
.PARAMETER DbPath
  目标 SQLite 数据库文件路径（默认：<repo>/server/Admin.Server/admin.db）。
.PARAMETER BackupDir
  备份文件输出目录（默认：<repo>/.run/backups）。
.PARAMETER SkipBuild
  跳过 dotnet build -c Release，直接校验 Release 构建产物是否存在。
.PARAMETER CheckIntegrity
  可选执行 SQLite PRAGMA integrity_check 完整性检查（自动探测 sqlite3 CLI 或 Python sqlite3）。
.PARAMETER DryRun
  演练模式：不修改或写入备份文件、不执行实际编译，仅校验环境并输出完整结构化预检报告。
.PARAMETER ApiBaseUrl
  预检报告中回显的服务基础地址（默认：http://127.0.0.1:5100）。
.PARAMETER ReportPath
  可选：将结构化预检报告（Markdown）额外写入指定文件路径（-DryRun 下不落盘）。
.EXAMPLE
  pwsh -NoProfile -File scripts/upgrade-and-preflight.ps1 -DryRun
.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File scripts/upgrade-and-preflight.ps1 -DbPath .\data\admin.db -CheckIntegrity
#>
param(
  [string]$DbPath = '',
  [string]$BackupDir = '',
  [switch]$SkipBuild,
  [switch]$CheckIntegrity,
  [switch]$DryRun,
  [string]$ApiBaseUrl = 'http://127.0.0.1:5100',
  [string]$ReportPath = ''
)

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path $PSScriptRoot -Parent
if ([string]::IsNullOrWhiteSpace($DbPath)) {
  $DbPath = Join-Path $repoRoot 'server/Admin.Server/admin.db'
}
if ([string]::IsNullOrWhiteSpace($BackupDir)) {
  $BackupDir = Join-Path $repoRoot '.run/backups'
}

# 统一将构建临时目录指向仓库内 .tmp，规避系统 %TEMP% 被安全软件锁定的 Access is denied
$repoTmp = Join-Path $repoRoot '.tmp'
if (-not $DryRun) {
  New-Item -ItemType Directory -Force -Path $repoTmp | Out-Null
}
$env:TMP = $repoTmp
$env:TEMP = $repoTmp

$timestamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$isoNow = (Get-Date).ToString('yyyy-MM-dd HH:mm:ss zzz')
$serverProj = Join-Path $repoRoot 'server/Admin.Server/Admin.Server.csproj'
$releaseOutDir = Join-Path $repoRoot 'server/Admin.Server/bin/Release/net10.0'
$serverDll = Join-Path $releaseOutDir 'Admin.Server.dll'
$frameworkDll = Join-Path $releaseOutDir 'Admin.Framework.dll'

function Get-FileSha256Safe {
  param([string]$FilePath)
  if (-not (Test-Path -LiteralPath $FilePath)) {
    return $null
  }
  $hashObj = Get-FileHash -LiteralPath $FilePath -Algorithm SHA256
  return $hashObj.Hash.ToLowerInvariant()
}

function Invoke-SqliteIntegrityCheck {
  param([string]$TargetDb)

  if (-not (Test-Path -LiteralPath $TargetDb)) {
    return [pscustomobject]@{
      Status = 'SKIPPED'
      Engine = 'none'
      Detail = "目标数据库文件不存在: $TargetDb"
    }
  }

  $sqlite3Cmd = Get-Command 'sqlite3' -ErrorAction SilentlyContinue
  if ($null -ne $sqlite3Cmd) {
    $out = & $sqlite3Cmd.Source $TargetDb 'PRAGMA integrity_check;' 2>&1
    $exitCode = $LASTEXITCODE
    $text = ($out | Out-String).Trim()
    if ($exitCode -eq 0 -and $text -eq 'ok') {
      return [pscustomobject]@{ Status = 'PASS'; Engine = 'sqlite3'; Detail = 'ok' }
    }
    return [pscustomobject]@{ Status = 'FAIL'; Engine = 'sqlite3'; Detail = "exit=$exitCode; output=$text" }
  }

  $pythonCmd = Get-Command 'python' -ErrorAction SilentlyContinue
  if ($null -ne $pythonCmd) {
    $pyCode = "import sqlite3, sys; c=sqlite3.connect(sys.argv[1]); r=c.execute('PRAGMA integrity_check;').fetchall(); c.close(); print('\n'.join(x[0] for x in r))"
    $out = & $pythonCmd.Source -c $pyCode $TargetDb 2>&1
    $exitCode = $LASTEXITCODE
    $text = ($out | Out-String).Trim()
    if ($exitCode -eq 0 -and $text -eq 'ok') {
      return [pscustomobject]@{ Status = 'PASS'; Engine = 'python-sqlite3'; Detail = 'ok' }
    }
    return [pscustomobject]@{ Status = 'FAIL'; Engine = 'python-sqlite3'; Detail = "exit=$exitCode; output=$text" }
  }

  return [pscustomobject]@{
    Status = 'SKIPPED'
    Engine = 'unavailable'
    Detail = '未检测到 sqlite3 CLI 或 python sqlite3 模块，跳过 PRAGMA integrity_check'
  }
}

Write-Host '============================================================'
Write-Host ' pzd-admin 安全升级备份与预检工具'
Write-Host '============================================================'
Write-Host ("执行时间   : {0}" -f $isoNow)
Write-Host ("运行模式   : {0}" -f $(if ($DryRun) { 'DRY-RUN（演练，不写磁盘/不编译）' } else { 'EXECUTE（正式执行）' }))
Write-Host ("PS 版本    : {0}" -f $PSVersionTable.PSVersion.ToString())
Write-Host ("仓库根目录 : {0}" -f $repoRoot)
Write-Host ("目标数据库 : {0}" -f $DbPath)
Write-Host ("备份目录   : {0}" -f $BackupDir)
Write-Host ''

# ------------------------------------------------------------------
# 步骤 1：检查目标 SQLite 数据库与侧车文件并执行备份
# ------------------------------------------------------------------
$dbExists = Test-Path -LiteralPath $DbPath
$dbSizeBytes = 0
$sourceSha256 = 'N/A'
$walExists = Test-Path -LiteralPath ($DbPath + '-wal')
$shmExists = Test-Path -LiteralPath ($DbPath + '-shm')

$dbLeaf = Split-Path $DbPath -Leaf
if ([string]::IsNullOrWhiteSpace($dbLeaf)) {
  $dbLeaf = 'admin.db'
}
$backupFileName = "{0}.{1}.bak" -f $dbLeaf, $timestamp
$backupFilePath = Join-Path $BackupDir $backupFileName
$backupHashPath = $backupFilePath + '.sha256'
$backupStatus = 'PENDING'
$backupSha256 = 'N/A'

if ($dbExists) {
  $dbInfo = Get-Item -LiteralPath $DbPath
  $dbSizeBytes = $dbInfo.Length
  $sourceSha256 = Get-FileSha256Safe -FilePath $DbPath

  if ($walExists -or $shmExists) {
    Write-Warning '检测到 SQLite -wal/-shm 侧车文件；正式备份前请确认旧服务已完全停止，避免热拷贝不一致。'
  }

  if ($DryRun) {
    $backupStatus = 'DRY-RUN (will copy & hash)'
    $backupSha256 = $sourceSha256
    Write-Host ("[1/4] 备份预检 (DryRun): 源库存在 ({0} bytes, sha256={1})" -f $dbSizeBytes, $sourceSha256)
    Write-Host ("      计划备份至: {0}" -f $backupFilePath)
  } else {
    New-Item -ItemType Directory -Force -Path $BackupDir | Out-Null
    Copy-Item -LiteralPath $DbPath -Destination $backupFilePath -Force
    if ($walExists) {
      Copy-Item -LiteralPath ($DbPath + '-wal') -Destination ($backupFilePath + '-wal') -Force
    }
    if ($shmExists) {
      Copy-Item -LiteralPath ($DbPath + '-shm') -Destination ($backupFilePath + '-shm') -Force
    }
    $backupSha256 = Get-FileSha256Safe -FilePath $backupFilePath
    if ($backupSha256 -ne $sourceSha256) {
      throw ("备份 SHA256 校验不一致！源={0}，备份={1}" -f $sourceSha256, $backupSha256)
    }
    $hashLine = "{0} *{1}" -f $backupSha256, $backupFileName
    $utf8NoBom = New-Object System.Text.UTF8Encoding($false)
    [System.IO.File]::WriteAllText($backupHashPath, $hashLine, $utf8NoBom)
    $backupStatus = 'SUCCESS'
    Write-Host ("[1/4] 备份完成: {0} (sha256={1})" -f $backupFilePath, $backupSha256)
  }
} else {
  if ($DryRun) {
    $backupStatus = 'DRY-RUN (source db not found)'
    Write-Warning ("[1/4] DryRun: 目标数据库不存在 ({0})，将以空库/演练模板生成预检报告。" -f $DbPath)
  } else {
    throw ("目标数据库不存在: {0}。若为全新部署请先启动服务或使用 -DryRun 查看预检清单。" -f $DbPath)
  }
}

# ------------------------------------------------------------------
# 步骤 2：可选执行 SQLite PRAGMA integrity_check
# ------------------------------------------------------------------
if ($CheckIntegrity) {
  if ($DryRun -and (-not $dbExists)) {
    $integrityResult = [pscustomobject]@{
      Status = 'DRY-RUN (skipped: db missing)'
      Engine = 'none'
      Detail = '目标库不存在，跳过演练检查'
    }
  } else {
    $integrityResult = Invoke-SqliteIntegrityCheck -TargetDb $DbPath
    if ($integrityResult.Status -eq 'FAIL' -and (-not $DryRun)) {
      throw ("SQLite PRAGMA integrity_check 失败 ({0}): {1}" -f $integrityResult.Engine, $integrityResult.Detail)
    }
  }
} else {
  $integrityResult = [pscustomobject]@{
    Status = 'NOT_REQUESTED'
    Engine = 'optional'
    Detail = '未传入 -CheckIntegrity（可选参数），跳过 PRAGMA integrity_check'
  }
}
Write-Host ("[2/4] 完整性检查: {0} ({1})" -f $integrityResult.Status, $integrityResult.Detail)

# ------------------------------------------------------------------
# 步骤 3：编译 Release 或校验发布产物
# ------------------------------------------------------------------
$buildStatus = 'UNKNOWN'
$dotnetCmd = Get-Command 'dotnet' -ErrorAction SilentlyContinue

if ($SkipBuild) {
  if (Test-Path -LiteralPath $serverDll) {
    $buildStatus = 'VERIFIED_EXISTING_ARTIFACT'
    Write-Host ("[3/4] 跳过编译，已校验发布产物存在: {0}" -f $serverDll)
  } else {
    if ($DryRun) {
      $buildStatus = 'DRY-RUN (artifact missing under -SkipBuild)'
      Write-Warning ("[3/4] DryRun: 跳过编译但未找到产物: {0}" -f $serverDll)
    } else {
      throw ("已指定 -SkipBuild，但找不到 Release 产物: {0}" -f $serverDll)
    }
  }
} else {
  if ($DryRun) {
    $dotnetVer = if ($null -ne $dotnetCmd) { (& $dotnetCmd.Source --version) } else { 'NOT_FOUND' }
    $artifactFlag = if (Test-Path -LiteralPath $serverDll) { '已存在现有产物' } else { '尚无现有产物' }
    $buildStatus = "DRY-RUN (would run dotnet build -c Release; dotnet=$dotnetVer; $artifactFlag)"
    Write-Host ("[3/4] 编译预检 (DryRun): dotnet={0}; 计划命令: dotnet build `"{1}`" -c Release --nologo -v minimal" -f $dotnetVer, $serverProj)
  } else {
    if ($null -eq $dotnetCmd) {
      throw '未找到 dotnet CLI，请确认已安装 .NET 10 SDK'
    }
    Write-Host '[3/4] 正在编译后端 Release...'
    & $dotnetCmd.Source build $serverProj -c Release --nologo -v minimal
    if ($LASTEXITCODE -ne 0) {
      throw ("后端 Release 编译失败，退出码 {0}" -f $LASTEXITCODE)
    }
    if (-not (Test-Path -LiteralPath $serverDll)) {
      throw ("编译完成但未找到产物: {0}" -f $serverDll)
    }
    $buildStatus = 'BUILD_SUCCESS'
    Write-Host ("[3/4] 编译成功: {0}" -f $serverDll)
  }
}

$serverDllSha256 = Get-FileSha256Safe -FilePath $serverDll
$frameworkDllSha256 = Get-FileSha256Safe -FilePath $frameworkDll

# ------------------------------------------------------------------
# 步骤 4：生成结构化升级预检报告
# ------------------------------------------------------------------
$apiTrimmed = $ApiBaseUrl.TrimEnd('/')
$rollbackLines = @(
  '# 1. 停止当前已启动的新版本后端服务（若使用验收脚本则为 pwsh scripts/stop-acceptance.ps1；生产按服务名停止）',
  '# 2. 校验备份文件 SHA256 与备份清单一致：',
  ("Get-FileHash -LiteralPath `"{0}`" -Algorithm SHA256" -f $backupFilePath),
  '# 3. 移除新版本可能生成的残留 -wal / -shm 侧车文件并恢复备份库：',
  ("Remove-Item -LiteralPath `"{0}-wal`", `"{0}-shm`" -Force -ErrorAction SilentlyContinue" -f $DbPath),
  ("Copy-Item -LiteralPath `"{0}`" -Destination `"{1}`" -Force" -f $backupFilePath, $DbPath),
  '# 4. 切回上一版本拷贝运行目录（非 bin/Release 直启）并重启后端，确认 /api/v1/health 返回 200'
)

$reportObj = [ordered]@{
  generatedAt        = $isoNow
  mode               = $(if ($DryRun) { 'DryRun' } else { 'Execute' })
  repoRoot           = $repoRoot
  database           = [ordered]@{
    path         = $DbPath
    exists       = $dbExists
    sizeBytes    = $dbSizeBytes
    sourceSha256 = $sourceSha256
    walSidecar   = $walExists
    shmSidecar   = $shmExists
  }
  backup             = [ordered]@{
    status         = $backupStatus
    backupPath     = $backupFilePath
    checksumFile   = $backupHashPath
    backupSha256   = $backupSha256
  }
  integrityCheck     = [ordered]@{
    status = $integrityResult.Status
    engine = $integrityResult.Engine
    detail = $integrityResult.Detail
  }
  releaseArtifacts   = [ordered]@{
    buildStatus        = $buildStatus
    releaseDir         = $releaseOutDir
    adminServerDll     = $serverDll
    adminServerSha256  = $(if ($null -ne $serverDllSha256) { $serverDllSha256 } else { 'N/A' })
    adminFrameworkDll  = $frameworkDll
    adminFrameworkSha256 = $(if ($null -ne $frameworkDllSha256) { $frameworkDllSha256 } else { 'N/A' })
    windowsDeployRule  = '禁止直接从 bin/Release 启动长驻服务（防止 MSB3027 DLL 锁死）；必须拷贝至独立运行目录后启动，并重定向 TMP/TEMP 至仓库 .tmp。'
  }
  legacyUnpostedCheck = [ordered]@{
    detectEndpoint    = ("GET {0}/api/v1/documents/legacy-unposted" -f $apiTrimmed)
    remediateEndpoint = ("POST {0}/api/v1/documents/legacy-unposted/remediate" -f $apiTrimmed)
    note              = '升级后需由管理员凭 JWT 访问 detectEndpoint；若存在历史“已审核未过账”单据，先核对明细后调用 remediateEndpoint 执行幂等补过账。'
  }
  tenantAndParamChecklist = @(
    [ordered]@{ key = 'sys_tenant.enable_mes'; expectedDefault = '0 (false)'; scope = '租户表列'; purpose = '纯 WMS 存量租户保持 0，菜单/权限/API/PDA 零影响；按试点租户灰度开启' },
    [ordered]@{ key = 'inv.enable_reservation'; expectedDefault = 'false'; scope = 'Warehouse > Global'; purpose = '关闭时保持一期直入直出；开启后可用 = 在库 - 锁定 - 预留' },
    [ordered]@{ key = 'doc.forbid_self_audit'; expectedDefault = 'false'; scope = 'Warehouse > Global'; purpose = '合规阶段建议按仓库或全局开启，禁止制单人自审' },
    [ordered]@{ key = 'qm.gate.iqc_enabled'; expectedDefault = 'true'; scope = 'Material > Partner > Category > Global'; purpose = 'IQC 来料质量门禁开关' },
    [ordered]@{ key = 'qm.gate.ipqc_enabled'; expectedDefault = 'true'; scope = 'Material > Partner > Category > Global'; purpose = 'IPQC 工序质量门禁开关（MES 开启后生效）' },
    [ordered]@{ key = 'qm.gate.fqc_enabled'; expectedDefault = 'true'; scope = 'Material > Partner > Category > Global'; purpose = 'FQC 完工入库质量门禁开关（MES 开启后生效）' },
    [ordered]@{ key = 'qm.gate.oqc_enabled'; expectedDefault = 'true'; scope = 'Material > Partner > Category > Global'; purpose = 'OQC 销售发货质量门禁开关' },
    [ordered]@{ key = 'mes.backflush.negative_policy'; expectedDefault = 'block'; scope = 'Material > Warehouse > Global'; purpose = '倒扣料缺料策略：block（拦截 422）或 shortage_to_stocktake（记差异并建盘点计划）' },
    [ordered]@{ key = 'inv.expiry_warn_days'; expectedDefault = '30'; scope = 'Warehouse > Global'; purpose = '工作台临期物料/条码预警天数阈值' },
    [ordered]@{ key = 'sales.return_inspect'; expectedDefault = 'false'; scope = 'Material > Partner > Global'; purpose = '销售退货审核与执行前是否强制完成退货检验' }
  )
  rollbackCommands   = $rollbackLines
}

Write-Host '[4/4] 结构化升级预检报告（JSON）：'
$reportJson = $reportObj | ConvertTo-Json -Depth 6
Write-Output $reportJson

Write-Host ''
Write-Host '--- 遗留未过账单据检查与补过账指引 ---'
Write-Host ("1. 巡检命令 (PowerShell): Invoke-RestMethod -Uri `"{0}/api/v1/documents/legacy-unposted`" -Headers @{{ Authorization = `"Bearer <ADMIN_JWT>`" }}" -f $apiTrimmed)
Write-Host ("2. 补过账命令 (PowerShell): Invoke-RestMethod -Method Post -Uri `"{0}/api/v1/documents/legacy-unposted/remediate`" -ContentType 'application/json' -Body '{{}}' -Headers @{{ Authorization = `"Bearer <ADMIN_JWT>`" }}" -f $apiTrimmed)
Write-Host ''
Write-Host '--- 回滚命令指引 ---'
foreach ($line in $rollbackLines) {
  Write-Host $line
}

if (-not [string]::IsNullOrWhiteSpace($ReportPath)) {
  if ($DryRun) {
    Write-Host ("[DryRun] 已跳过写入报告文件: {0}" -f $ReportPath)
  } else {
    $reportParent = Split-Path $ReportPath -Parent
    if (-not [string]::IsNullOrWhiteSpace($reportParent)) {
      New-Item -ItemType Directory -Force -Path $reportParent | Out-Null
    }
    $utf8NoBom = New-Object System.Text.UTF8Encoding($false)
    [System.IO.File]::WriteAllText($ReportPath, $reportJson, $utf8NoBom)
    Write-Host ("预检报告已保存至: {0}" -f $ReportPath)
  }
}

Write-Host ''
Write-Host '预检完成，退出码 0。'
exit 0

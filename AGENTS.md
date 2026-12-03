# AGENTS.md — pzd-admin 协作须知

## 项目结构

- `server/` — .NET 10 + SqlSugar + SQLite（`Admin.slnx`：Admin.Framework / Admin.Server / Admin.Tests，xUnit 2 + VSTest）
- `web/` — React 19 + Vite + shadcn/ui + Vitest
- `pda/` — Capacitor + React + Vitest
- `ui-tests/` — playwright-core + 本机 Chrome 的 UI 自动化验收套件，用法见 `ui-tests/HELPERS.md`
- `docs/specs/2026-11-30-admin-design.md` — 设计依据（基线 `c0aec6b` / 2026-12-03 已升版为 WMS+QMS+MES 正式路线图，见 §1.1 决策 #79 修订与 §16.1 S1–S9 规划）；不要擅自改动 Spec 已定的结构、命名和业务口径

## 产品范围与分阶段开发约定（基线 `c0aec6b`，2026-12-03）

- **阶段推进**：一期底座 + WMS（第 1–13 期）已交付验收；后续按 `docs/specs/2026-11-30-admin-design.md` §16.1 的 **S0 → S1–S2（WMS 增强）→ S3–S5/S7（MES 核心）→ S6/S8（QMS 完整化）→ 可选 S9（设备/点检/安灯/OEE）** 分阶段实施与验收。
- **决策 #79 修订（MES 租户可选裁剪）**：MES 已纳入正式产品范围，但作为**租户可选模块（默认关闭）**。由 `sys_tenant.enable_mes`（数据库列 `INTEGER NOT NULL DEFAULT 0`）统一裁剪菜单、权限码、MES/生产基础接口、PDA 工位入口与单据类型；所有 MES 相关改动必须保证对 `enable_mes = 0` 的纯 WMS 租户**零影响**。
- **WMS 预留与直入直出兼容**：S1 引入 `inv_reservation` 后可用量口径为 `可用 = 在库 − 锁定 − 预留`，且必须支持通过系统参数关闭预留，关闭时保持一期简化直入直出路径。
- **数据库迁移底线**：任何新增非空列或新表迁移必须兼容存量旧版 SQLite 数据库（使用 `DEFAULT` + `NULL` 值回填，并在 `CodeFirst.InitTables` 前/后保证幂等无报错）。

## 验证命令

```powershell
dotnet test server/Admin.Tests -c Release   # 后端（必须 Release，见下方规则 5）
cd web; npm run lint; npm run test; npm run build
cd pda; npm run lint; npm run test; npm run build
dotnet list package --vulnerable            # 依赖漏洞
cd ui-tests; node test-phase10.mjs          # UI 自动化（需先启动验收环境）
```

## 本机环境规则（Windows，每条都有教训）

1. **PowerShell 不写复杂内联脚本**。`node -e "..."` 之类的内联代码经 PowerShell 双引号插值与原生命令参数重组两层加工后必然变形。超过一行的脚本一律写入 `.tmp/*.mjs`（或 `.ps1`）文件再执行。
2. **构建/测试前设置临时目录**。系统 `%TEMP%` 被安全软件实时扫描，esbuild 等临时文件会被间歇性锁定报 `Access is denied`：
   ```powershell
   $env:TMP = "E:\pzd\pzd-admin\.tmp"; $env:TEMP = "E:\pzd\pzd-admin\.tmp"
   ```
   （本机已做用户级重定向到 `E:\tmp`，新开终端自动生效；若在其他机器复现同样报错，用上面的会话级覆盖。）
3. **长驻服务绝不从构建输出目录启动**。Windows 内存映射锁定运行中进程加载的 DLL，从 `bin/Release` 直接启动后端会导致后续构建/测试编译失败（MSB3027）。验收环境一律用脚本启动（拷贝运行模式）：
   ```powershell
   pwsh scripts/start-acceptance.ps1    # 构建+拷贝+启动（后端 5100 / web 5273 / pda 5274）
   pwsh scripts/stop-acceptance.ps1     # 停止
   ```
   验收库独立：`.ui-acceptance/ui-acceptance.db`；登录 `default / admin / Admin@123`。
4. **非交互运行设 CI 并不经管道加工输出**。npm 在 Windows 上是 cmd 套壳，多层管道下 node 会抛 EPIPE/流错误（假失败信号）。自动化场景：`$env:CI = 'true'`，输出重定向落盘后再读文件判断结果。更深的坑：PowerShell 的 `*>` 重定向是代理管道（父 shell 读管道再写文件），若脚本启动了长驻子进程，子进程继承的管道句柄永不关闭，调用方永远等不到 EOF——脚本其实早已完成，假死的是输出通道。**自动化启动长驻服务一律走 cmd 直传句柄**：
   ```powershell
   cmd /c "pwsh -NoProfile -File scripts\start-acceptance.ps1 < nul > .tmp\acc.log 2>&1"
   ```
   或启动后改为轮询 `.run/acceptance/pids.json`（脚本最后才写，可作完成标记）判断就绪，不要等进程退出。
5. **开发服务可能占用 Debug 输出目录**，不要结束它；构建和测试一律 `-c Release`。
6. `rg`（ripgrep）不在 PATH；用 `Select-String`（注意它没有 `-Recurse`，需先 `Get-ChildItem -Recurse`）或搜索工具。

## Git 约定

- 修复或改动通过对应验证后，按可独立验证的小步提交并自动快进推送至当前跟踪远端（提交信息用中文说明原因）。严禁 `--force`；推送前先 `git fetch` 检查，若远端存在新提交分叉则停止并向用户确认，不擅自 rebase 或强推。
- 不提交密钥、`.tmp/`、`.run/`、`.ui-acceptance/` 和构建产物（已在 .gitignore）。
- 涉及数量、库存、权限、幂等、状态流转的修复：先写按预期失败的测试，再修复，再确认通过；每个问题独立提交。

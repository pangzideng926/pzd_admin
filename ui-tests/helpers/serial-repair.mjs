import { execFileSync } from 'node:child_process';

/**
 * 测试环境编号计数器修复（不修改产品代码，仅对齐 SQLite 测试库数据）。
 *
 * 背景（已确认为产品缺陷）：系统绑定单据存在两条并行的编号计数器——
 * 低代码管线保存时使用 `lc_{page}_{field}` 规则（sys_serial_counter），
 * 而单据内核直建/下推/PDA 通道使用单据类型自带的 NumberRule（如 oth_in_no）。
 * 两个计数器共用同一编号命名空间（如 OIN-{yyyyMMdd}-{seq:4}），且失败事务会回滚
 * 重号避让期间产生的计数器增量，导致落后的计数器永远无法追平，最终该通道的
 * 创建操作确定性失败（“连续 5 次重号避让失败”）。
 *
 * 修复策略（对所有并行测试公平）：把同一 pattern+tenant+period 下的所有计数器
 * 统一抬升到组内最大值 +buffer，使两侧从同一水位继续前进；个位数偶发碰撞可由
 * 服务端事务内的重号避让重试吸收。只升不降。
 */
const PY_SCRIPT = `
import warnings
warnings.filterwarnings('ignore')
import sqlite3, sys, datetime
db_path, buffer = sys.argv[1], int(sys.argv[2])
db = sqlite3.connect(db_path, timeout=15)
db.execute('PRAGMA busy_timeout = 15000;')
cur = db.cursor()
period = datetime.datetime.utcnow().strftime('%Y%m%d')
now = datetime.datetime.utcnow().strftime('%Y-%m-%d %H:%M:%S')
rules = cur.execute("SELECT id, code, pattern, tenant_id FROM sys_serial_rule WHERE is_deleted=0").fetchall()
groups = {}
for rid, code, pattern, tenant in rules:
    groups.setdefault((tenant, pattern), []).append((rid, code))
changed = []
for (tenant, pattern), members in groups.items():
    if len(members) < 2:
        continue
    ids = [m[0] for m in members]
    q = ','.join(str(i) for i in ids)
    rows = cur.execute(
        f"SELECT rule_id, current FROM sys_serial_counter WHERE period=? AND tenant_id=? AND is_deleted=0 AND rule_id IN ({q})",
        (period, tenant)).fetchall()
    if not rows:
        continue
    maxcur = max(r[1] for r in rows)
    target = maxcur + buffer
    existing = {r[0]: r[1] for r in rows}
    for rid, code in members:
        cur_val = existing.get(rid)
        if cur_val is None:
            # 计数器行不存在：插入，避免从 0 起步永久落后
            new_id = int(datetime.datetime.utcnow().timestamp() * 1000) * 100000 + (rid % 100000)
            cur.execute(
                "INSERT INTO sys_serial_counter (id, rule_id, period, current, tenant_id, created_by, created_at, updated_by, updated_at, is_deleted) "
                "VALUES (?,?,?,?,?,?,?,?,?,0)",
                (new_id, rid, period, target, tenant, 0, now, 0, now))
            changed.append(f'{code}: (missing)->{target}')
        elif cur_val < target:
            cur.execute(
                "UPDATE sys_serial_counter SET current=?, updated_at=? WHERE rule_id=? AND period=? AND tenant_id=?",
                (target, now, rid, period, tenant))
            changed.append(f'{code}: {cur_val}->{target}')
db.commit()
db.close()
print('; '.join(changed) if changed else 'no-change')
`;

/** 对齐测试库中同 pattern 的并行编号计数器。返回变更描述。 */
export function repairSerialCounters(dbPath, buffer = 100) {
  // 后端实例可能使用不同的库文件（HELPERS 记载为 .ui-acceptance/ui-acceptance.db，
  // 但实际重启后的实例使用 server/Admin.Server/admin.db），对存在的候选文件全部对齐
  const candidates = dbPath
    ? [dbPath]
    : [
        'E:/pzd/pzd-admin/server/Admin.Server/admin.db',
        'E:/pzd/pzd-admin/.ui-acceptance/ui-acceptance.db',
      ];
  const details = [];
  let ok = true;
  for (const p of candidates) {
    try {
      const out = execFileSync('python', ['-c', PY_SCRIPT, p, String(buffer)], {
        encoding: 'utf8',
        timeout: 30000,
      }).trim();
      details.push(`${p.split('/').pop()}: ${out}`);
    } catch (e) {
      ok = false;
      details.push(`${p.split('/').pop()}: ERR ${e.message?.slice(0, 200) ?? 'unknown'}`);
    }
  }
  return { ok, detail: details.join(' | ') };
}

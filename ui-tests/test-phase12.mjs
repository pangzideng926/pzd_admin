import { launchBrowser, newPage } from './helpers/browser.mjs';
import { loginWeb, apiLogin, API_BASE } from './helpers/auth.mjs';
import {
  openList, clickNew, selectLookup, selectField, fillGridCell, selectGridLookup,
  saveAndCapture, confirmAndAudit, searchList, rowStatus, findRow,
} from './helpers/lc-ui.mjs';
import {
  createRecord, executeAction, queryPage, getRecord, inventoryBalance, inventoryLedger,
} from './helpers/lc-api.mjs';
import { loadFixtures } from './helpers/fixtures.mjs';

const fx = loadFixtures();
const MAT_CODE = 'UI-MEU01';
const MAT_NAME = '免检单品料';
const RUN_MARK = 'UI12';

const results = [];
function check(name, cond, extra = '') {
  results.push({ name, pass: Boolean(cond), extra });
  console.log(`${cond ? 'PASS' : 'FAIL'}: ${name}${extra ? ` (${extra})` : ''}`);
}
function note(name, extra = '') {
  results.push({ name, pass: true, extra });
  console.log(`PASS: ${name}${extra ? ` (${extra})` : ''}`);
}
function num(v) { return Number(v ?? 0); }
function sameId(a, b) { return String(a ?? '') === String(b ?? ''); }

async function shot(page, file) {
  await page.screenshot({ path: `shots/${file}` }).catch(() => {});
}

async function balances() {
  const r = await inventoryBalance({ keyword: MAT_CODE, pageSize: 100 });
  return r.data?.items ?? [];
}
function balAt(items, whCode, locCode) {
  return items.find((x) => x.warehouseCode === whCode && x.locationCode === locCode)
    ?? { onHand: 0, locked: 0, available: 0, inTransitQty: 0 };
}
async function ledgerItems(pageSize = 30) {
  const r = await inventoryLedger({ keyword: MAT_CODE, pageSize });
  return r.data?.items ?? [];
}

async function ensureSeedStock(minOnHand) {
  const beforeItems = await balances();
  const before = balAt(beforeItems, 'UI-WH01', 'UI-L0101');
  const missing = Math.ceil(Math.max(0, minOnHand - num(before.onHand)));
  if (missing > 0) {
    try {
      const rec = await createRecord('oth_in', {
        warehouse_id: String(fx.whMain.id),
        biz_reason: `${RUN_MARK} 专用物料库存准备`,
        lines: [{
          material_id: String(fx.matExemptUnit.id),
          uom_id: String(fx.uom.id),
          qty: missing,
          warehouse_id: String(fx.whMain.id),
          location_id: String(fx.locMain1.id),
          remark: `${RUN_MARK} seed`,
        }],
      });
      for (const action of ['confirm', 'audit']) {
        const r = await executeAction('oth_in', rec.id, action, {});
        if (r.status !== 200) throw new Error(`库存准备 ${action} 失败: ${r.text?.slice(0, 300)}`);
      }
    } catch (firstError) {
      // 当前共享环境曾出现 oth_in 单号规则重号避让失败。此时用反向仓间调拨把 UI-WH02 中
      // 前序测试积累的专用物料调回 UI-WH01/UI-L0101；仍是真实库存过账，不直接改库存表。
      const second = balAt(beforeItems, 'UI-WH02', 'UI-L0201');
      if (num(second.onHand) < missing) {
        throw new Error(`库存准备失败：oth_in 创建失败且二仓可回调库存不足（需 ${missing}，有 ${second.onHand}）。${firstError.message}`);
      }
      const back = await createRecord('inv_transfer', {
        warehouse_id: String(fx.whSecond.id),
        to_warehouse_id: String(fx.whMain.id),
        remark: `${RUN_MARK} 反向回调补足库存`,
        lines: [{
          material_id: String(fx.matExemptUnit.id),
          uom_id: String(fx.uom.id),
          qty: missing,
          warehouse_id: String(fx.whSecond.id),
          location_id: String(fx.locSecond.id),
          to_warehouse_id: String(fx.whMain.id),
          to_location_id: String(fx.locMain1.id),
          remark: `${RUN_MARK} reverse seed`,
        }],
      });
      for (const action of ['confirm', 'audit', 'execute']) {
        const r = await executeAction('inv_transfer', back.id, action, {});
        if (r.status !== 200) throw new Error(`反向回调库存准备 ${action} 失败: ${r.text?.slice(0, 300)}`);
      }
    }
  }
  return balAt(await balances(), 'UI-WH01', 'UI-L0101');
}

/** 尽力清理本测试之前运行遗留的冻结盘点计划（只识别 UI12 备注，避免碰其他并行测试）。 */
async function cleanupFrozenPlans() {
  try {
    const page = await queryPage('stk_plan', { pageSize: 100 });
    for (const item of page.items ?? []) {
      if (!String(item.remark ?? '').includes(RUN_MARK)) continue;
      const detail = await getRecord('stk_plan', item.id).catch(() => null);
      if (!detail?.is_frozen) continue;
      await executeAction('stk_plan', item.id, 'close', {
        reason: `${RUN_MARK} 清理遗留冻结`, opinion: `${RUN_MARK} 清理遗留冻结`,
      }).catch(() => null);
    }
  } catch {
    // 清理失败不阻断；后续盘点审核会把冻结冲突明确暴露出来
  }
}

async function closeBatchDialog(page) {
  const dlg = page.getByRole('dialog').filter({ hasText: '执行结果' });
  if (!(await dlg.count())) return { seen: false, failed: false, text: '' };
  const text = (await dlg.textContent()) ?? '';
  const failed = /失败 [1-9]/.test(text);
  await dlg.getByRole('button', { name: '知道了' }).click().catch(() => {});
  await page.waitForTimeout(300);
  return { seen: true, failed, text };
}

async function selectRow(page, docNo) {
  const row = findRow(page, docNo);
  await row.waitFor({ timeout: 10000 });
  const cb = row.getByRole('checkbox').first();
  if ((await cb.getAttribute('data-state').catch(() => null)) !== 'checked') await cb.click();
  await page.waitForTimeout(350);
  return row;
}

async function unselectRow(page, docNo) {
  const row = findRow(page, docNo);
  const cb = row.getByRole('checkbox').first();
  if ((await cb.getAttribute('data-state').catch(() => null)) === 'checked') {
    await cb.click().catch(() => {});
  }
}

/** 确认/审核/反审核/取消确认，返回批量执行结果；调用方决定成功或失败是否符合预期。 */
async function runFlowAction(page, docNo, actionName) {
  await selectRow(page, docNo);
  await page.getByRole('button', { name: /确认\/审核/ }).click();
  await page.waitForTimeout(400);
  await page.getByRole('menuitem', { name: actionName, exact: true }).first().click();
  await page.waitForTimeout(1800);
  const result = await closeBatchDialog(page);
  await unselectRow(page, docNo);
  return result;
}
function requireBatchSuccess(result, actionName) {
  if (result.failed) throw new Error(`${actionName} 执行失败: ${result.text.slice(0, 500)}`);
}

/** 执行业务操作（执行移库/调入确认/提交盘点/执行调整）。优先找直接按钮，否则走“业务操作”下拉。 */
async function runBusinessAction(page, docNo, actionName) {
  await selectRow(page, docNo);
  const direct = page.getByRole('button', { name: actionName, exact: true }).first();
  if ((await direct.count()) && await direct.isVisible().catch(() => false)) {
    await direct.click();
  } else {
    await page.getByRole('button', { name: '业务操作', exact: true }).click();
    await page.waitForTimeout(400);
    await page.getByRole('menuitem', { name: actionName, exact: true }).first().click();
  }
  // 调入确认会先弹出逐行录入对话框：数量默认填满剩余在途，直接点「确认调入」即全额调入。
  // 对话框异步渲染且明细加载前按钮禁用，必须先等按钮出现再等可用。
  const confirmInBtn = page.getByRole('button', { name: '确认调入', exact: true }).first();
  const entryShown = await confirmInBtn
    .waitFor({ state: 'visible', timeout: 6000 })
    .then(() => true)
    .catch(() => false);
  if (entryShown) {
    for (let i = 0; i < 20; i++) {
      if (await confirmInBtn.isEnabled().catch(() => false)) break;
      await page.waitForTimeout(300);
    }
    await confirmInBtn.click();
    await page.waitForTimeout(1000);
  }
  await page.waitForTimeout(2000);
  const result = await closeBatchDialog(page);
  await unselectRow(page, docNo);
  return result;
}

async function openEditDrawer(page, docNo) {
  const row = findRow(page, docNo);
  await row.waitFor({ timeout: 10000 });
  await row.getByRole('button', { name: '编辑', exact: true }).first().click();
  const drawer = page.locator('[role="dialog"]').last();
  await drawer.waitFor({ timeout: 10000 });
  await page.waitForTimeout(900);
  return drawer;
}

async function setSwitch(scope, label, checked) {
  const sw = scope.getByRole('switch', { name: label, exact: true }).first();
  const state = await sw.getAttribute('data-state');
  if ((checked && state !== 'checked') || (!checked && state !== 'unchecked')) await sw.click();
  await sw.page?.().waitForTimeout?.(150).catch(() => {});
}

async function executeActionAs(token, code, id, action, body = {}) {
  const res = await fetch(`${API_BASE}/api/v1/lc/${code}/${id}/actions/${action}`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', Authorization: `Bearer ${token}` },
    body: JSON.stringify(body),
  });
  const text = await res.text();
  let json = null;
  try { json = text ? JSON.parse(text) : null; } catch { /* ignore */ }
  return { status: res.status, json, text };
}

async function fillMoveOrTransferLine(page, drawer, qtyLabel, qty, sourceLocName, targetWhName, targetLocName) {
  await selectGridLookup(page, drawer, '单据明细', '物料', 1, MAT_NAME);
  await fillGridCell(drawer, '单据明细', qtyLabel, 1, qty);
  await selectGridLookup(page, drawer, '单据明细', '仓库', 1, 'UI主仓');
  await selectGridLookup(page, drawer, '单据明细', '库位', 1, sourceLocName);
  await selectGridLookup(page, drawer, '单据明细', '目标仓库', 1, targetWhName);
  await selectGridLookup(page, drawer, '单据明细', '目标库位', 1, targetLocName);
}

const browser = await launchBrowser();
const { context, page } = await newPage(browser);
let superContext = null;

try {
  await cleanupFrozenPlans();
  const seeded = await ensureSeedStock(50);
  check('P12-01 专用单品物料库存准备（API 真实过账补足）', num(seeded.onHand) >= 50, `主仓-01位 onHand=${seeded.onHand}`);

  await loginWeb(page);

  // ========== 1. 同仓移库 ==========
  const preMoveItems = await balances();
  const preMoveL1 = balAt(preMoveItems, 'UI-WH01', 'UI-L0101');
  const preMoveL2 = balAt(preMoveItems, 'UI-WH01', 'UI-L0102');
  const moveQty = 10;

  await openList(page, 'inv_move');
  let drawer = await clickNew(page);
  await selectLookup(page, drawer, '仓库', 'UI主仓');
  await selectLookup(page, drawer, '调入仓库', 'UI主仓');
  await fillMoveOrTransferLine(page, drawer, '移库数量', moveQty, '主仓-01位', 'UI主仓', '主仓-02位');
  await shot(page, 'p12-01-move-create-filled.png');
  const move = await saveAndCapture(page, drawer, 'inv_move');
  check('P12-02 同仓移库单 UI 创建', Boolean(move.docNo), move.docNo ?? '未取到单号');

  await searchList(page, move.docNo);
  await confirmAndAudit(page, move.docNo);
  const moveStatusAfterAudit = await rowStatus(page, move.docNo);
  check('P12-03 同仓移库单确认+审核', moveStatusAfterAudit?.includes('已审核'), moveStatusAfterAudit?.slice(0, 90));
  await shot(page, 'p12-02-move-audited.png');

  const moveExec = await runBusinessAction(page, move.docNo, '执行移库');
  requireBatchSuccess(moveExec, '执行移库');
  const moveStatusAfterExec = await rowStatus(page, move.docNo);
  check('P12-04 执行移库 UI 成功', moveStatusAfterExec?.includes('已执行'), moveStatusAfterExec?.slice(0, 100));
  await shot(page, 'p12-03-move-executed.png');

  await page.waitForTimeout(800);
  const postMoveItems = await balances();
  const postMoveL1 = balAt(postMoveItems, 'UI-WH01', 'UI-L0101');
  const postMoveL2 = balAt(postMoveItems, 'UI-WH01', 'UI-L0102');
  check(
    'P12-05 移库后来源/目标库位库存变化正确',
    num(postMoveL1.onHand) === num(preMoveL1.onHand) - moveQty
      && num(postMoveL2.onHand) === num(preMoveL2.onHand) + moveQty,
    `01位 ${preMoveL1.onHand}->${postMoveL1.onHand}; 02位 ${preMoveL2.onHand}->${postMoveL2.onHand}`,
  );

  // ========== 4. 跨仓移库拦截（先验证保存门禁） ==========
  await openList(page, 'inv_move');
  drawer = await clickNew(page);
  await selectLookup(page, drawer, '仓库', 'UI主仓');
  await selectLookup(page, drawer, '调入仓库', 'UI二仓');
  await fillMoveOrTransferLine(page, drawer, '移库数量', 1, '主仓-01位', 'UI二仓', '二仓-01位');
  let crossErr = '';
  try {
    await saveAndCapture(page, drawer, 'inv_move');
  } catch (e) {
    crossErr = e.message;
  }
  const bodyText = await page.locator('body').textContent().catch(() => '');
  const crossBlocked = crossErr.includes('同仓移库不允许跨仓库执行') || bodyText.includes('同仓移库不允许跨仓库执行');
  check('P12-06 inv_move 跨仓移动被拦截并提示', crossBlocked, crossErr.slice(0, 180));
  await shot(page, 'p12-04-cross-move-blocked.png');

  // ========== 2/3. 仓间调拨全链路 ==========
  const preTrItems = await balances();
  const preTrL1 = balAt(preTrItems, 'UI-WH01', 'UI-L0101');
  const preTrSecond = balAt(preTrItems, 'UI-WH02', 'UI-L0201');
  const transferQty = 15;

  await openList(page, 'inv_transfer');
  drawer = await clickNew(page);
  await selectLookup(page, drawer, '仓库', 'UI主仓');
  await selectLookup(page, drawer, '调入仓库', 'UI二仓');
  await selectLookup(page, drawer, '调入接收人', '平台超级管理员');
  await fillMoveOrTransferLine(page, drawer, '调拨数量', transferQty, '主仓-01位', 'UI二仓', '二仓-01位');
  await shot(page, 'p12-05-transfer-create-filled.png');
  const transfer = await saveAndCapture(page, drawer, 'inv_transfer');
  check('P12-07 仓间调拨单 UI 创建', Boolean(transfer.docNo), transfer.docNo ?? '未取到单号');

  await searchList(page, transfer.docNo);
  await confirmAndAudit(page, transfer.docNo);
  const trStatusAfterAudit = await rowStatus(page, transfer.docNo);
  check('P12-08 调拨单确认+审核（审核即调出）', trStatusAfterAudit?.includes('已审核') && trStatusAfterAudit?.includes('在途'), trStatusAfterAudit?.slice(0, 120));
  await shot(page, 'p12-06-transfer-in-transit.png');

  await page.waitForTimeout(700);
  const inTrItems = await balances();
  const inTrL1 = balAt(inTrItems, 'UI-WH01', 'UI-L0101');
  check(
    'P12-09 调出后来源库存减少且出现在途数量',
    num(inTrL1.onHand) === num(preTrL1.onHand) - transferQty
      && num(inTrL1.inTransitQty) === num(preTrL1.inTransitQty) + transferQty,
    `onHand ${preTrL1.onHand}->${inTrL1.onHand}; inTransit ${preTrL1.inTransitQty}->${inTrL1.inTransitQty}`,
  );

  const adminDenied = await runBusinessAction(page, transfer.docNo, '调入确认');
  check(
    'P12-10 非调入方执行调入确认被拦截',
    adminDenied.failed && adminDenied.text.includes('仅指定的调入方可执行调入确认'),
    adminDenied.text.slice(0, 180),
  );
  await shot(page, 'p12-07-transfer-admin-denied.png');

  // 超收拦截用 API 合同直接补充验证（UI 对话框数量默认填满剩余在途，不产生超收）。
  const superToken = await apiLogin({ tenantCode: 'default', account: 'superadmin', password: 'Admin@123' });
  const over = await executeActionAs(superToken, 'inv_transfer', transfer.id, 'execute', {
    payload: { qty: transferQty + 1 }, reason: '超收拦截测试原因',
  });
  const overMsg = `${over.json?.message ?? ''}${over.text ?? ''}`;
  check(
    'P12-11 调入数量不能超过调出数量（API 补充验证）',
    (over.status === 422 || over.json?.code === 422) && overMsg.includes('调入数量不能超过调出数量'),
    `status=${over.status}; ${overMsg.slice(0, 160)}`,
  );
  note('P12-11a 机制记录', '仓间调拨 Web 列表「调入确认」弹出逐行录入对话框：数量默认填满剩余在途、可改、填 0 跳过该行、部分调入强制少收原因；本套件按默认全额确认，部分调入路径由组件测试覆盖');

  const superPages = await newPage(browser);
  superContext = superPages.context;
  const superPage = superPages.page;
  await loginWeb(superPage, { tenantCode: 'default', account: 'superadmin', password: 'Admin@123' });
  await openList(superPage, 'inv_transfer');
  await searchList(superPage, transfer.docNo);
  const confirmIn = await runBusinessAction(superPage, transfer.docNo, '调入确认');
  requireBatchSuccess(confirmIn, '调入确认');
  const trFinalStatus = await rowStatus(superPage, transfer.docNo);
  check('P12-12 指定调入方 UI 调入确认成功', trFinalStatus?.includes('已完成') || trFinalStatus?.includes('已关闭'), trFinalStatus?.slice(0, 130));
  await shot(superPage, 'p12-08-transfer-confirmed.png');

  await page.waitForTimeout(800);
  const postTrItems = await balances();
  const postTrL1 = balAt(postTrItems, 'UI-WH01', 'UI-L0101');
  const postTrSecond = balAt(postTrItems, 'UI-WH02', 'UI-L0201');
  check(
    'P12-13 调入后二仓增加、主仓减少且在途清零',
    num(postTrSecond.onHand) === num(preTrSecond.onHand) + transferQty
      && num(postTrL1.onHand) === num(preTrL1.onHand) - transferQty
      && num(postTrL1.inTransitQty) === num(preTrL1.inTransitQty),
    `二仓 ${preTrSecond.onHand}->${postTrSecond.onHand}; 主仓01 ${preTrL1.onHand}->${postTrL1.onHand}; 在途=${postTrL1.inTransitQty}`,
  );

  // ========== 5/6. 盘点全流程 ==========
  const beforePlanItems = await balances();
  const beforePlanL2 = balAt(beforePlanItems, 'UI-WH01', 'UI-L0102');
  const bookQty = num(beforePlanL2.onHand);
  const countIsLoss = bookQty >= 3;
  const finalCount = countIsLoss ? bookQty - 2 : bookQty + 2;
  const diffAbs = Math.abs(finalCount - bookQty);
  if (bookQty <= 0) throw new Error(`主仓-02位无库存，无法盘点（bookQty=${bookQty}）`);

  await openList(page, 'stk_plan');
  drawer = await clickNew(page);
  await selectLookup(page, drawer, '仓库', 'UI主仓');
  await selectField(page, drawer, '盘点范围', '局部抽盘');
  await setSwitch(drawer, '启用盘点冻结', true);
  await drawer.getByRole('button', { name: '添加单据明细', exact: true }).click();
  await page.waitForTimeout(500);
  await selectGridLookup(page, drawer, '单据明细', '物料', 1, MAT_NAME);
  await fillGridCell(drawer, '单据明细', '账面数量', 1, bookQty); // 第一个“账面数量”为 base qty，只读快照列在其后
  await selectGridLookup(page, drawer, '单据明细', '仓库', 1, 'UI主仓');
  await selectGridLookup(page, drawer, '单据明细', '库位', 1, '主仓-02位');
  await shot(page, 'p12-09-plan-create-filled.png');
  const plan = await saveAndCapture(page, drawer, 'stk_plan');
  check('P12-14 盘点计划单 UI 创建（局部抽盘+冻结）', Boolean(plan.docNo), `${plan.docNo}; 账面=${bookQty}`);

  await searchList(page, plan.docNo);
  await confirmAndAudit(page, plan.docNo);
  const planStatus = await rowStatus(page, plan.docNo);
  check('P12-15 盘点计划单确认+审核下发', planStatus?.includes('已审核'), planStatus?.slice(0, 100));
  await shot(page, 'p12-10-plan-audited-frozen.png');

  const afterPlanAuditL2 = balAt(await balances(), 'UI-WH01', 'UI-L0102');
  check(
    'P12-16 盘点计划审核本身不写库存',
    num(afterPlanAuditL2.onHand) === bookQty && num(afterPlanAuditL2.inTransitQty) === num(beforePlanL2.inTransitQty),
    `02位 onHand ${bookQty}->${afterPlanAuditL2.onHand}`,
  );

  // 冻结期间普通出库“执行”应被库存过账层拦截。oth_out 设计上审核不过账，执行才过账；
  // 因此这里先确认+审核（应成功），再点业务操作“执行”（应失败）。
  await openList(page, 'oth_out');
  drawer = await clickNew(page);
  await selectLookup(page, drawer, '仓库', 'UI主仓');
  await selectGridLookup(page, drawer, '单据明细', '物料', 1, MAT_NAME);
  await fillGridCell(drawer, '单据明细', '出库数量', 1, 1);
  await selectGridLookup(page, drawer, '单据明细', '仓库', 1, 'UI主仓');
  await selectGridLookup(page, drawer, '单据明细', '库位', 1, '主仓-02位');
  const frozenOut = await saveAndCapture(page, drawer, 'oth_out');
  await searchList(page, frozenOut.docNo);
  const outConfirm = await runFlowAction(page, frozenOut.docNo, '确认');
  requireBatchSuccess(outConfirm, '冻结测试出库确认');
  const outAudit = await runFlowAction(page, frozenOut.docNo, '审核');
  requireBatchSuccess(outAudit, '冻结测试出库审核');
  const outExecute = await runBusinessAction(page, frozenOut.docNo, '执行');
  check(
    'P12-17 盘点冻结期间普通出库执行被拦截',
    outExecute.failed && (outExecute.text.includes('库位盘点中，不允许执行普通过账') || outExecute.text.includes('盘点冻结中')),
    outExecute.text.slice(0, 180),
  );
  await shot(page, 'p12-11-freeze-blocks-outbound.png');
  // 该出库单未执行过账，尽力反审核/取消确认，避免遗留锁定单据。
  await runFlowAction(page, frozenOut.docNo, '反审核').catch(() => null);
  await runFlowAction(page, frozenOut.docNo, '取消确认').catch(() => null);

  // 已审核计划允许编辑录入初盘数量
  await openList(page, 'stk_plan');
  await searchList(page, plan.docNo);
  drawer = await openEditDrawer(page, plan.docNo);
  await fillGridCell(drawer, '单据明细', '初盘数量', 1, finalCount);
  await shot(page, 'p12-12-plan-count-filled.png');
  await saveAndCapture(page, drawer, 'stk_plan', { edit: true });
  const planAfterCount = await getRecord('stk_plan', plan.id);
  const savedFirst = num(planAfterCount.lines?.[0]?.first_count_qty);
  check('P12-18 已审核计划可 UI 录入并保存初盘数量', savedFirst === finalCount, `first_count=${savedFirst}, finalExpected=${finalCount}`);

  await openList(page, 'stk_plan');
  await searchList(page, plan.docNo);
  const submitPlan = await runBusinessAction(page, plan.docNo, '提交盘点');
  requireBatchSuccess(submitPlan, '提交盘点');
  await page.waitForTimeout(1000);
  const planAfterSubmit = await getRecord('stk_plan', plan.id);
  const diffId = planAfterSubmit.diff_doc_id;
  check('P12-19 提交盘点后自动生成差异单', Boolean(diffId), `plan=${plan.docNo}, diffId=${diffId ?? '空'}`);
  await shot(page, 'p12-13-plan-submitted.png');
  if (!diffId) throw new Error('盘点计划未生成 diff_doc_id，无法继续');
  const diffDetail0 = await getRecord('stk_diff', diffId);
  const diffDocNo = diffDetail0.doc_no;

  // 差异原因必填：先确认，再审核应失败；随后取消确认以便编辑原因
  await openList(page, 'stk_diff');
  await searchList(page, diffDocNo);
  const diffConfirm = await runFlowAction(page, diffDocNo, '确认');
  requireBatchSuccess(diffConfirm, '差异单确认');
  const diffAuditNoReason = await runFlowAction(page, diffDocNo, '审核');
  check(
    'P12-20 有差异行未填原因时审核被拦截',
    diffAuditNoReason.failed && diffAuditNoReason.text.includes('盘点差异原因必填'),
    diffAuditNoReason.text.slice(0, 180),
  );
  await shot(page, 'p12-14-diff-no-reason-blocked.png');
  const unconfirmDiff = await runFlowAction(page, diffDocNo, '取消确认');
  requireBatchSuccess(unconfirmDiff, '差异单取消确认');

  drawer = await openEditDrawer(page, diffDocNo);
  await fillGridCell(drawer, '单据明细', '差异原因', 1, countIsLoss ? '盘亏原因：UI12实盘短少' : '盘盈原因：UI12实盘多出的');
  await shot(page, 'p12-15-diff-reason-filled.png');
  await saveAndCapture(page, drawer, 'stk_diff', { edit: true });

  await searchList(page, diffDocNo);
  await confirmAndAudit(page, diffDocNo);
  await page.waitForTimeout(1200);
  const diffAudited = await getRecord('stk_diff', diffId);
  const adjustId = diffAudited.adjust_doc_id;
  check('P12-21 差异单填写原因后审核并自动生成调整单', Boolean(adjustId), `diff=${diffDocNo}, adjustId=${adjustId ?? '空'}`);
  await shot(page, 'p12-16-diff-audited.png');
  if (!adjustId) throw new Error('差异单审核后未生成 adjust_doc_id，无法继续');
  const adjustDetail = await getRecord('stk_adjust', adjustId);
  const adjustDocNo = adjustDetail.doc_no;

  await openList(page, 'stk_adjust');
  await searchList(page, adjustDocNo);
  const adjustExec = await runBusinessAction(page, adjustDocNo, '执行调整');
  requireBatchSuccess(adjustExec, '执行调整');
  const adjustStatus = await rowStatus(page, adjustDocNo);
  check('P12-22 盘点调整单 UI 执行成功', adjustStatus?.includes('已执行'), adjustStatus?.slice(0, 110));
  await shot(page, 'p12-17-adjust-executed.png');

  await page.waitForTimeout(1000);
  const finalL2 = balAt(await balances(), 'UI-WH01', 'UI-L0102');
  const finalPlan = await getRecord('stk_plan', plan.id);
  const ledger = await ledgerItems(30);
  const adjustLedger = ledger.find((x) => x.sourceNo === adjustDocNo && ['stocktake_loss', 'stocktake_gain'].includes(x.changeType));
  check(
    'P12-23 库存按盘点结果调整且计划自动解冻关闭',
    num(finalL2.onHand) === finalCount && finalPlan.is_frozen === false && Number(finalPlan.docStatus) === 3,
    `02位 ${bookQty}->${finalL2.onHand} (终盘=${finalCount}); planStatus=${finalPlan.docStatus}, frozen=${finalPlan.is_frozen}`,
  );
  check(
    'P12-24 库存流水记录盘点调整方向与数量',
    Boolean(adjustLedger) && num(adjustLedger?.qty) === diffAbs,
    adjustLedger ? `${adjustLedger.changeType}/${adjustLedger.direction}/qty=${adjustLedger.qty}` : '未找到调整流水',
  );
  await shot(page, 'p12-18-final-inventory.png');
} catch (e) {
  console.error('ERROR:', e.message);
  await shot(page, 'p12-error.png');
  results.push({ name: '执行异常中断', pass: false, extra: e.message });
} finally {
  const passed = results.filter((r) => r.pass).length;
  console.log(`\nRESULT: ${passed}/${results.length} passed`);
  if (superContext) await superContext.close().catch(() => {});
  await context.close().catch(() => {});
  await browser.close().catch(() => {});
  process.exitCode = results.every((r) => r.pass) && results.length > 0 ? 0 : 1;
}

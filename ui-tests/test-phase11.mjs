import { launchBrowser, newPage } from './helpers/browser.mjs';
import { loginWeb } from './helpers/auth.mjs';
import {
  openList, clickNew, selectLookup, selectField, fillField, fillGridCell, selectGridLookup,
  saveAndCapture, confirmAndAudit, searchList, rowStatus, pullInDrawer, bizActionRow,
  ensureGridLookup, findRow,
} from './helpers/lc-ui.mjs';
import {
  inventoryBalance, inventoryLedger, queryPage, getRecord, createRecord, auditRecord,
} from './helpers/lc-api.mjs';
import { loadFixtures } from './helpers/fixtures.mjs';
import { repairSerialCounters } from './helpers/serial-repair.mjs';

const results = [];
function check(name, cond, extra = '') {
  results.push({ name, pass: Boolean(cond), extra });
  console.log(`${cond ? 'PASS' : 'FAIL'}: ${name}${extra ? ` (${extra})` : ''}`);
}

/** 保存重试：并行测试并发建单时编号规则偶发“重号避让失败”，抽屉仍在原地重试即可 */
async function saveDoc(page, drawer, code, times = 5) {
  let lastErr;
  for (let i = 0; i < times; i++) {
    try {
      return await saveAndCapture(page, drawer, code);
    } catch (e) {
      lastErr = e;
      if (!/重号避让|编号规则/.test(e.message)) throw e;
      console.log(`[retry] ${code} 保存遇编号冲突，第 ${i + 1} 次重试`);
      await page.waitForTimeout(1200);
    }
  }
  throw lastErr;
}

const fx = loadFixtures();
const MAT_CODE = 'UI-MEI01';
const MAT_NAME = '免检品号料';
const MAT_ID = String(fx.matExemptItem.id);
const UOM_ID = String(fx.uom.id);
const WH_MAIN = String(fx.whMain.id);
const LOC_MAIN1 = String(fx.locMain1.id);

/** 读取指定仓库/库位的库存维度（不存在返回 0） */
async function balAt(whCode, locCode) {
  const bal = await inventoryBalance({ keyword: MAT_CODE, pageSize: 50 });
  const items = bal.data?.items ?? [];
  const hit = items.find((it) => it.warehouseCode === whCode && it.locationCode === locCode);
  return {
    onHand: Number(hit?.onHand ?? 0),
    locked: Number(hit?.locked ?? 0),
    available: Number(hit?.available ?? 0),
    raw: hit ?? null,
  };
}

async function ledgerHas(changeType, qty) {
  const res = await inventoryLedger({ materialId: MAT_ID, pageSize: 100 });
  const items = res.data?.items ?? [];
  return items.some((it) => it.changeType === changeType && Number(it.qty) === qty);
}

/** API 快速补库存（oth_in auto_audit 一步入账） */
async function ensureStock(minAvailable) {
  const cur = await balAt('UI-WH01', 'UI-L0101');
  if (cur.available >= minAvailable) return cur;
  const qty = minAvailable - cur.available + 50;
  await createRecord('oth_in', {
    warehouse_id: WH_MAIN,
    auto_audit: true,
    biz_reason: 'UI phase11 库存补足',
    lines: [
      {
        material_id: MAT_ID,
        uom_id: UOM_ID,
        qty,
        warehouse_id: WH_MAIN,
        location_id: LOC_MAIN1,
      },
    ],
  });
  const after = await balAt('UI-WH01', 'UI-L0101');
  console.log(`[setup] 补库存 ${qty}，当前 onHand=${after.onHand} available=${after.available}`);
  return after;
}

const browser = await launchBrowser();
const { context, page } = await newPage(browser);
const shot = (name) => page.screenshot({ path: `shots/p11-${name}.png` }).catch(() => {});

try {
  await loginWeb(page);
  // 产品缺陷规避：lc_* 与内核双编号计数器共用命名空间会确定性死锁，测试前对齐水位（详见报告）
  const repair = repairSerialCounters();
  console.log(`[setup] 编号计数器对齐: ${repair.detail}`);
  await ensureStock(120);

  // ================================================================
  // 1. 销售发货主流程：订单 10 -> 发货拉单 -> 审核+执行 -> 库存-10 + 回写
  // ================================================================
  console.log('\n--- T1 销售发货主流程 ---');
  const base1 = await balAt('UI-WH01', 'UI-L0101');

  await openList(page, 'sal_order');
  let drawer = await clickNew(page);
  await selectLookup(page, drawer, '客户', 'UI测试客户');
  await selectLookup(page, drawer, '仓库', 'UI主仓');
  await selectGridLookup(page, drawer, '单据明细', '物料', 1, MAT_NAME);
  await fillGridCell(drawer, '单据明细', '订单数量', 1, 10);
  await selectGridLookup(page, drawer, '单据明细', '仓库', 1, 'UI主仓');
  await selectGridLookup(page, drawer, '单据明细', '库位', 1, '主仓-01位');
  const order1 = await saveDoc(page, drawer, 'sal_order');
  check('T1-01 销售订单 UI 创建', order1.docNo, order1.docNo ?? '无单号');

  await searchList(page, order1.docNo);
  await confirmAndAudit(page, order1.docNo);
  const order1Status = await rowStatus(page, order1.docNo);
  check('T1-02 销售订单确认+审核', order1Status?.includes('已审核'), order1Status?.slice(0, 80));

  await openList(page, 'sal_delivery');
  drawer = await clickNew(page);
  await pullInDrawer(page, drawer, {
    ruleName: '销售订单转销售发货单',
    sourceDocNo: order1.docNo,
  });
  await shot('t1-delivery-pulled');
  // 拉单应带上仓库/库位；若没带则补选
  await ensureGridLookup(page, drawer, '单据明细', '仓库', 1, 'UI主仓');
  await ensureGridLookup(page, drawer, '单据明细', '库位', 1, '主仓-01位');
  const delivery1 = await saveDoc(page, drawer, 'sal_delivery');
  check('T1-03 销售发货单拉单创建', delivery1.docNo, delivery1.docNo ?? '无单号');

  await searchList(page, delivery1.docNo);
  await confirmAndAudit(page, delivery1.docNo);
  const dlv1Status = await rowStatus(page, delivery1.docNo);
  check('T1-04 销售发货单确认+审核', dlv1Status?.includes('已审核'), dlv1Status?.slice(0, 80));
  await shot('t1-delivery-audited');

  // 执行过账（销售发货单审核不扣库存，执行过账才扣——与后端集成测试一致的设计）
  const exec1 = await bizActionRow(page, delivery1.docNo, '执行过账');
  check('T1-05 发货单执行过账', exec1.failed === 0, exec1.detail.slice(0, 120));
  await shot('t1-delivery-executed');

  await page.waitForTimeout(1000);
  const afterDlv = await balAt('UI-WH01', 'UI-L0101');
  check(
    'T1-06 主仓01位库存减少10',
    afterDlv.onHand === base1.onHand - 10 && afterDlv.available === base1.available - 10,
    `onHand ${base1.onHand}->${afterDlv.onHand} available ${base1.available}->${afterDlv.available}`,
  );

  const order1Detail = await getRecord('sal_order', order1.id);
  const order1Line = (order1Detail?.lines ?? [])[0] ?? {};
  check(
    'T1-07 订单行 executed_qty 回写10',
    Number(order1Line.executed_qty) === 10,
    `executed_qty=${order1Line.executed_qty} progress=${order1Detail?.progress}`,
  );
  check('T1-08 销售出库流水', await ledgerHas('sales_outbound', 10));

  // ================================================================
  // 2. 库存不足整单失败（可用量+1000 发货，执行阶段 422 整单失败）
  // ================================================================
  console.log('\n--- T2 库存不足整单失败 ---');
  const cur2 = await balAt('UI-WH01', 'UI-L0101');
  const bigQty = cur2.available + 1000;

  await openList(page, 'sal_order');
  drawer = await clickNew(page);
  await selectLookup(page, drawer, '客户', 'UI测试客户');
  await selectLookup(page, drawer, '仓库', 'UI主仓');
  await selectGridLookup(page, drawer, '单据明细', '物料', 1, MAT_NAME);
  await fillGridCell(drawer, '单据明细', '订单数量', 1, bigQty);
  await selectGridLookup(page, drawer, '单据明细', '仓库', 1, 'UI主仓');
  await selectGridLookup(page, drawer, '单据明细', '库位', 1, '主仓-01位');
  const order2 = await saveDoc(page, drawer, 'sal_order');
  check('T2-01 大额销售订单创建', order2.docNo, `qty=${bigQty} ${order2.docNo ?? ''}`);
  await searchList(page, order2.docNo);
  await confirmAndAudit(page, order2.docNo);

  await openList(page, 'sal_delivery');
  drawer = await clickNew(page);
  await pullInDrawer(page, drawer, {
    ruleName: '销售订单转销售发货单',
    sourceDocNo: order2.docNo,
  });
  await ensureGridLookup(page, drawer, '单据明细', '仓库', 1, 'UI主仓');
  await ensureGridLookup(page, drawer, '单据明细', '库位', 1, '主仓-01位');
  const delivery2 = await saveDoc(page, drawer, 'sal_delivery');
  check('T2-02 超额发货单创建', delivery2.docNo, delivery2.docNo ?? '无单号');

  await searchList(page, delivery2.docNo);
  await confirmAndAudit(page, delivery2.docNo);
  const dlv2Status = await rowStatus(page, delivery2.docNo);
  // 设计行为（与后端集成测试一致）：审核仅提示可用量警告，不拦截；执行阶段库存不足整单失败
  check('T2-03 超额发货单审核（设计：仅警告不拦截）', dlv2Status?.includes('已审核'), dlv2Status?.slice(0, 80));

  const beforeFail = await balAt('UI-WH01', 'UI-L0101');
  const exec2 = await bizActionRow(page, delivery2.docNo, '执行过账', { expectFailure: true });
  await shot('t2-execute-failed');
  check(
    'T2-04 库存不足执行整单失败并提示',
    exec2.failed >= 1 && /可用不足|库存不足/.test(exec2.detail),
    `failed=${exec2.failed} detail=${exec2.detail.slice(0, 200)}`,
  );
  const afterFail = await balAt('UI-WH01', 'UI-L0101');
  check(
    'T2-05 失败过账库存不变',
    afterFail.onHand === beforeFail.onHand,
    `onHand ${beforeFail.onHand}->${afterFail.onHand}`,
  );
  const dlv2Detail = await getRecord('sal_delivery', delivery2.id);
  const dlv2Line = (dlv2Detail?.lines ?? [])[0] ?? {};
  check('T2-06 失败发货单 executed_qty 保持0', Number(dlv2Line.executed_qty) === 0, `executed=${dlv2Line.executed_qty}`);

  // ================================================================
  // 3. 销售退货：从已执行发货单拉单 -> 审核+执行 -> 库存恢复 + 回写
  // ================================================================
  console.log('\n--- T3 销售退货 ---');
  // 先探查新建退货单抽屉是否有“无源”入口
  await openList(page, 'sal_return');
  drawer = await clickNew(page);
  const noSourceLabels = await drawer.evaluate((el) => {
    const out = [];
    el.querySelectorAll('[aria-label]').forEach((n) => {
      const v = n.getAttribute('aria-label') ?? '';
      if (v.includes('无源') || v.includes('来源')) out.push(v);
    });
    return out;
  });
  const hasNoSourceSwitch = noSourceLabels.some((v) => v.includes('无源'));
  console.log(`[info] 退货单抽屉无源入口: ${hasNoSourceSwitch ? '有' : '无'}，相关标签=${JSON.stringify(noSourceLabels)}`);
  check('T3-00 无源退货 UI 入口探查（报告用）', true, hasNoSourceSwitch ? 'UI 有无源开关' : 'UI 无无源开关入口');
  await shot('t3-return-drawer-probe');
  // 不关闭抽屉，直接在此抽屉拉单

  const beforeRet = await balAt('UI-WH01', 'UI-L0101');
  await pullInDrawer(page, drawer, {
    ruleName: '销售发货单转销售退货单',
    sourceDocNo: delivery1.docNo,
  });
  // 拉入整单 10，改为退货 4
  await fillGridCell(drawer, '单据明细', '退货数量', 1, 4);
  await ensureGridLookup(page, drawer, '单据明细', '仓库', 1, 'UI主仓');
  await ensureGridLookup(page, drawer, '单据明细', '库位', 1, '主仓-01位');
  await shot('t3-return-pulled');
  const return1 = await saveDoc(page, drawer, 'sal_return');
  check('T3-01 销售退货单拉单创建', return1.docNo, return1.docNo ?? '无单号');

  await searchList(page, return1.docNo);
  await confirmAndAudit(page, return1.docNo);
  const ret1Status = await rowStatus(page, return1.docNo);
  check('T3-02 退货单确认+审核', ret1Status?.includes('已审核'), ret1Status?.slice(0, 80));

  const execRet = await bizActionRow(page, return1.docNo, '执行过账');
  check('T3-03 退货单执行过账', execRet.failed === 0, execRet.detail.slice(0, 120));
  await shot('t3-return-executed');

  await page.waitForTimeout(1000);
  const afterRet = await balAt('UI-WH01', 'UI-L0101');
  check(
    'T3-04 退货后库存恢复4',
    afterRet.onHand === beforeRet.onHand + 4,
    `onHand ${beforeRet.onHand}->${afterRet.onHand}`,
  );
  const dlv1AfterRet = await getRecord('sal_delivery', delivery1.id);
  const dlv1LineRet = (dlv1AfterRet?.lines ?? [])[0] ?? {};
  check('T3-05 发货行 returned_qty 回写4', Number(dlv1LineRet.returned_qty) === 4, `returned=${dlv1LineRet.returned_qty}`);
  const order1AfterRet = await getRecord('sal_order', order1.id);
  const order1LineRet = (order1AfterRet?.lines ?? [])[0] ?? {};
  check('T3-06 订单行 returned_qty 回写4', Number(order1LineRet.returned_qty) === 4, `returned=${order1LineRet.returned_qty}`);
  check('T3-07 销售退货入库流水', await ledgerHas('sales_return_inbound', 4));

  // ---------- T3b 无源退货（UI 手工新建不拉单，系统自动标记无源） ----------
  console.log('\n--- T3b 无源退货（UI 手工新建） ---');
  const beforeNoSrc = await balAt('UI-WH01', 'UI-L0101');
  await openList(page, 'sal_return');
  drawer = await clickNew(page);
  await selectLookup(page, drawer, '客户', 'UI测试客户');
  await selectLookup(page, drawer, '仓库', 'UI主仓');
  await selectGridLookup(page, drawer, '单据明细', '物料', 1, MAT_NAME);
  await fillGridCell(drawer, '单据明细', '退货数量', 1, 2);
  await selectGridLookup(page, drawer, '单据明细', '仓库', 1, 'UI主仓');
  await selectGridLookup(page, drawer, '单据明细', '库位', 1, '主仓-01位');
  const noSrcRet = await saveDoc(page, drawer, 'sal_return');
  check('T3b-01 无源退货单 UI 手工创建', noSrcRet.docNo, noSrcRet.docNo ?? '无单号');
  const noSrcDetail0 = await getRecord('sal_return', noSrcRet.id);
  check(
    'T3b-02 系统自动标记 no_source',
    (noSrcDetail0?.noSource ?? noSrcDetail0?.no_source) === true,
    `noSource=${noSrcDetail0?.noSource ?? noSrcDetail0?.no_source}`,
  );

  await searchList(page, noSrcRet.docNo);
  const noSrcRowText = await rowStatus(page, noSrcRet.docNo);
  // 注意：列表 page 接口不返回 no_source 字段，UI“无源”徽标无法渲染（记录为产品缺陷，不作为通过条件）
  console.log(`[info] 无源退货列表行文本${noSrcRowText?.includes('无源') ? '含' : '不含'}“无源”徽标（列表接口不返回 no_source）`);
  check('T3b-03 无源退货单保存后可查询', noSrcRowText?.includes(noSrcRet.docNo), noSrcRowText?.slice(0, 60));
  // admin 为超管/全权限，无源审核应放行；独立权限对非特权用户的拦截由后端集成测试覆盖
  await confirmAndAudit(page, noSrcRet.docNo);
  const noSrcStatus = await rowStatus(page, noSrcRet.docNo);
  check('T3b-04 无源退货单审核放行（admin 特权）', noSrcStatus?.includes('已审核'), noSrcStatus?.slice(0, 80));
  const execNoSrc = await bizActionRow(page, noSrcRet.docNo, '执行过账');
  check('T3b-05 无源退货执行过账', execNoSrc.failed === 0, execNoSrc.detail.slice(0, 120));
  await page.waitForTimeout(1000);
  const afterNoSrc = await balAt('UI-WH01', 'UI-L0101');
  check('T3b-06 无源退货库存增加2', afterNoSrc.onHand === beforeNoSrc.onHand + 2, `onHand ${beforeNoSrc.onHand}->${afterNoSrc.onHand}`);
  await shot('t3b-nosource-return');

  // ================================================================
  // 4. 其他入库：直接创建（无申请单）-> 审核即入账 -> 库存增加
  // ================================================================
  console.log('\n--- T4 其他入库 ---');
  const beforeIn = await balAt('UI-WH01', 'UI-L0101');
  await openList(page, 'oth_in');
  drawer = await clickNew(page);
  await selectLookup(page, drawer, '仓库', 'UI主仓');
  await selectGridLookup(page, drawer, '单据明细', '物料', 1, MAT_NAME);
  await fillGridCell(drawer, '单据明细', '入库数量', 1, 20);
  await selectGridLookup(page, drawer, '单据明细', '仓库', 1, 'UI主仓');
  await selectGridLookup(page, drawer, '单据明细', '库位', 1, '主仓-01位');
  const othIn1 = await saveDoc(page, drawer, 'oth_in');
  check('T4-01 其他入库单 UI 创建', othIn1.docNo, othIn1.docNo ?? '无单号');

  await searchList(page, othIn1.docNo);
  await confirmAndAudit(page, othIn1.docNo);
  const in1Status = await rowStatus(page, othIn1.docNo);
  check('T4-02 其他入库单确认+审核', in1Status?.includes('已审核'), in1Status?.slice(0, 80));
  await shot('t4-othin-audited');

  await page.waitForTimeout(1000);
  const afterIn = await balAt('UI-WH01', 'UI-L0101');
  check(
    'T4-03 其他入库审核后库存增加20',
    afterIn.onHand === beforeIn.onHand + 20,
    `onHand ${beforeIn.onHand}->${afterIn.onHand}`,
  );
  const inDetail = await getRecord('oth_in', othIn1.id);
  const inLine = (inDetail?.lines ?? [])[0] ?? {};
  check('T4-04 入库行 executed_qty=20 且 progress=2', Number(inLine.executed_qty) === 20 && Number(inDetail?.progress) === 2, `executed=${inLine.executed_qty} progress=${inDetail?.progress}`);
  check('T4-05 其他入库流水', await ledgerHas('other_inbound', 20));

  // ================================================================
  // 5. 其他出库：申请单 -> 拉单执行 -> 库存减少 + 累计执行不得超申请量
  // ================================================================
  console.log('\n--- T5 其他出库 ---');
  await openList(page, 'oth_out_apply');
  drawer = await clickNew(page);
  await selectLookup(page, drawer, '仓库', 'UI主仓');
  await selectGridLookup(page, drawer, '单据明细', '物料', 1, MAT_NAME);
  await fillGridCell(drawer, '单据明细', '申请数量', 1, 8);
  await selectGridLookup(page, drawer, '单据明细', '仓库', 1, 'UI主仓');
  await selectGridLookup(page, drawer, '单据明细', '库位', 1, '主仓-01位');
  const outApply = await saveDoc(page, drawer, 'oth_out_apply');
  check('T5-01 其他出库申请单创建', outApply.docNo, outApply.docNo ?? '无单号');
  await searchList(page, outApply.docNo);
  await confirmAndAudit(page, outApply.docNo);
  const applyStatus = await rowStatus(page, outApply.docNo);
  check('T5-02 出库申请单确认+审核', applyStatus?.includes('已审核'), applyStatus?.slice(0, 80));

  // 拉单生成出库单（全额 8）
  await openList(page, 'oth_out');
  drawer = await clickNew(page);
  await pullInDrawer(page, drawer, {
    ruleName: '其他出库申请转其他出库单',
    sourceDocNo: outApply.docNo,
  });
  await ensureGridLookup(page, drawer, '单据明细', '仓库', 1, 'UI主仓');
  await ensureGridLookup(page, drawer, '单据明细', '库位', 1, '主仓-01位');
  const othOut1 = await saveDoc(page, drawer, 'oth_out');
  check('T5-03 其他出库单拉单创建', othOut1.docNo, othOut1.docNo ?? '无单号');

  // 在出库单尚未执行时，再开一张出库单尝试拉同一申请单：候选应为空（草稿已占满额度）
  drawer = await clickNew(page);
  await drawer.getByRole('button', { name: /选\s*单/ }).first().click();
  const pullDialog = page.getByRole('dialog', { name: '选单带入' });
  await pullDialog.waitFor({ timeout: 10000 });
  await page.waitForTimeout(1000);
  const ruleCombo = pullDialog.getByRole('combobox', { name: '拉单规则' });
  if (await ruleCombo.count()) {
    await ruleCombo.click();
    await page.getByRole('option', { name: /其他出库申请转其他出库单/ }).first().click();
    await page.waitForTimeout(800);
  }
  await pullDialog.getByLabel('来源单号或关键字').fill(outApply.docNo);
  await pullDialog.getByRole('button', { name: /查\s*询/ }).click();
  await page.waitForTimeout(1500);
  const candidateCount = await pullDialog.locator('[role="checkbox"][aria-label^="选择来源行"]').count();
  await shot('t5-overpull-no-candidates');
  check('T5-04 超申请量拉单无候选（累计执行不超申请量）', candidateCount === 0, `候选行=${candidateCount}`);
  // 关闭拉单对话框与第二张草稿抽屉
  await pullDialog.getByRole('button', { name: /取\s*消|关\s*闭/ }).first().click().catch(async () => {
    await page.keyboard.press('Escape');
  });
  await page.waitForTimeout(500);
  await drawer.getByRole('button', { name: /取\s*消/ }).first().click().catch(() => {});
  await page.waitForTimeout(600);

  // 审核 + 执行第一张出库单
  await searchList(page, othOut1.docNo);
  await confirmAndAudit(page, othOut1.docNo);
  const out1Status = await rowStatus(page, othOut1.docNo);
  check('T5-05 其他出库单确认+审核', out1Status?.includes('已审核'), out1Status?.slice(0, 80));

  const beforeOut = await balAt('UI-WH01', 'UI-L0101');
  const execOut = await bizActionRow(page, othOut1.docNo, '执行');
  check('T5-06 其他出库单执行', execOut.failed === 0, execOut.detail.slice(0, 120));
  await shot('t5-othout-executed');

  await page.waitForTimeout(1000);
  const afterOut = await balAt('UI-WH01', 'UI-L0101');
  check(
    'T5-07 出库执行后库存减少8',
    afterOut.onHand === beforeOut.onHand - 8,
    `onHand ${beforeOut.onHand}->${afterOut.onHand}`,
  );
  const applyAfter = await getRecord('oth_out_apply', outApply.id);
  const applyLine = (applyAfter?.lines ?? [])[0] ?? {};
  check(
    'T5-08 申请行 executed_qty=8 且自动关闭',
    Number(applyLine.executed_qty) === 8 && Number(applyAfter?.progress) === 2,
    `executed=${applyLine.executed_qty} progress=${applyAfter?.progress} docStatus=${applyAfter?.docStatus ?? applyAfter?.doc_status}`,
  );
  check('T5-09 其他出库流水', await ledgerHas('other_outbound', 8));

  // API 层负向验证：申请单已全额执行，再建超量出库单应 422（累计执行不超申请量）
  const applyLineId = String(applyLine.id ?? '');
  let overErr = '';
  try {
    await createRecord('oth_out', {
      warehouse_id: WH_MAIN,
      lines: [
        {
          material_id: MAT_ID,
          uom_id: UOM_ID,
          qty: 1,
          warehouse_id: WH_MAIN,
          location_id: LOC_MAIN1,
          source_page: 'oth_out_apply',
          source_id: String(outApply.id),
          source_line_id: applyLineId,
        },
      ],
    });
  } catch (e) {
    overErr = e.message;
  }
  check('T5-10 超申请量创建出库单被 422 拦截', /422/.test(overErr) && overErr.length > 0, overErr.slice(0, 150) || '未拦截！');

  // ================================================================
  // 6. 报废：转入报废仓模式 -> 保存锁定/审核不动/执行移仓
  // ================================================================
  console.log('\n--- T6 报废（转入报废仓） ---');
  const baseMain6 = await balAt('UI-WH01', 'UI-L0101');
  const baseScrap6 = await balAt('UI-WHSC', 'UI-LSC01');

  await openList(page, 'inv_scrap');
  drawer = await clickNew(page);
  await selectLookup(page, drawer, '仓库', 'UI主仓');
  await selectLookup(page, drawer, '目标仓库', 'UI报废仓');
  await selectField(page, drawer, '报废类型', '物理损坏');
  await selectField(page, drawer, '处置方式', '转入报废仓');
  await fillField(drawer, '报废原因', 'UI自动化-检验不合格转报废仓');
  await selectGridLookup(page, drawer, '单据明细', '物料', 1, MAT_NAME);
  await fillGridCell(drawer, '单据明细', '报废数量', 1, 5);
  await selectGridLookup(page, drawer, '单据明细', '仓库', 1, 'UI主仓');
  await selectGridLookup(page, drawer, '单据明细', '库位', 1, '主仓-01位');
  await selectGridLookup(page, drawer, '单据明细', '目标仓库', 1, 'UI报废仓');
  await selectGridLookup(page, drawer, '单据明细', '目标库位', 1, '报废仓-01位');
  await shot('t6-scrap-filled');
  const scrap1 = await saveDoc(page, drawer, 'inv_scrap');
  check('T6-01 报废单 UI 创建', scrap1.docNo, scrap1.docNo ?? '无单号');

  // 保存草稿即锁定：onHand 不变、locked+5、available-5
  await page.waitForTimeout(800);
  const afterSave6 = await balAt('UI-WH01', 'UI-L0101');
  check(
    'T6-02 报废草稿锁定库存',
    afterSave6.onHand === baseMain6.onHand
      && afterSave6.locked === baseMain6.locked + 5
      && afterSave6.available === baseMain6.available - 5,
    `locked ${baseMain6.locked}->${afterSave6.locked} available ${baseMain6.available}->${afterSave6.available}`,
  );

  await searchList(page, scrap1.docNo);
  await confirmAndAudit(page, scrap1.docNo);
  const scrapStatus = await rowStatus(page, scrap1.docNo);
  check('T6-03 报废单确认+审核', scrapStatus?.includes('已审核'), scrapStatus?.slice(0, 80));

  // 审核不动库存
  const afterAudit6 = await balAt('UI-WH01', 'UI-L0101');
  check(
    'T6-04 审核后库存未动（仍锁定）',
    afterAudit6.onHand === baseMain6.onHand && afterAudit6.locked === baseMain6.locked + 5,
    `onHand=${afterAudit6.onHand} locked=${afterAudit6.locked}`,
  );

  const execScrap = await bizActionRow(page, scrap1.docNo, '执行');
  check('T6-05 报废单执行', execScrap.failed === 0, execScrap.detail.slice(0, 120));
  await shot('t6-scrap-executed');

  await page.waitForTimeout(1000);
  const mainAfterExec = await balAt('UI-WH01', 'UI-L0101');
  const scrapAfterExec = await balAt('UI-WHSC', 'UI-LSC01');
  check(
    'T6-06 执行后原仓库存减少5且解锁',
    mainAfterExec.onHand === baseMain6.onHand - 5 && mainAfterExec.locked === baseMain6.locked,
    `onHand ${baseMain6.onHand}->${mainAfterExec.onHand} locked ${baseMain6.locked}->${mainAfterExec.locked}`,
  );
  check(
    'T6-07 报废仓库存增加5',
    scrapAfterExec.onHand === baseScrap6.onHand + 5,
    `报废仓 onHand ${baseScrap6.onHand}->${scrapAfterExec.onHand}`,
  );
  const scrapDetail = await getRecord('inv_scrap', scrap1.id);
  const scrapLine = (scrapDetail?.lines ?? [])[0] ?? {};
  check('T6-08 报废行 executed_qty=5 progress=2', Number(scrapLine.executed_qty) === 5 && Number(scrapDetail?.progress) === 2, `executed=${scrapLine.executed_qty} progress=${scrapDetail?.progress}`);
  check('T6-09 报废转仓流水', await ledgerHas('scrap_transfer_in', 5));

  await shot('final');
} catch (e) {
  console.error('ERROR:', e.message);
  await page.screenshot({ path: 'shots/p11-error.png' }).catch(() => {});
  results.push({ name: '执行异常', pass: false, extra: e.message });
} finally {
  const passed = results.filter((r) => r.pass).length;
  console.log(`\nRESULT: ${passed}/${results.length} passed`);
  await context.close();
  await browser.close();
  process.exitCode = results.every((r) => r.pass) && results.length > 0 ? 0 : 1;
}

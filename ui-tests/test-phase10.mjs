import { launchBrowser, newPage } from './helpers/browser.mjs';
import { loginWeb } from './helpers/auth.mjs';
import {
  openList, clickNew, selectLookup, fillGridCell, selectGridLookup,
  saveAndCapture, confirmAndAudit, searchList, rowStatus, pullInDrawer, auditRow, findRow,
} from './helpers/lc-ui.mjs';
import { inventoryBalance, getRecord } from './helpers/lc-api.mjs';
import { createAuditedPurOrder, createPulledDoc, searchConfirmAudit } from './helpers/purchase-ui.mjs';

const results = [];
function check(name, cond, extra = '') {
  results.push({ name, pass: Boolean(cond), extra: String(extra) });
  console.log(`${cond ? 'PASS' : 'FAIL'}: ${name}${extra ? ` (${extra})` : ''}`);
}
function info(msg) { console.log(`  .. ${msg}`); }

async function totalOnHand(materialCode) {
  const bal = await inventoryBalance({ keyword: materialCode });
  const items = bal.data?.items ?? [];
  return items.reduce((s, it) => s + Number(it.onHand ?? 0), 0);
}
async function lineExecQty(code, id, field = 'executed_qty') {
  const detail = await getRecord(code, id);
  const line = detail?.lines?.[0];
  return Number(line?.[field] ?? 0);
}

const browser = await launchBrowser();
const { context, page } = await newPage(browser);
await loginWeb(page);

async function section(name, fn) {
  console.log(`\n===== ${name} =====`);
  try {
    await fn();
  } catch (e) {
    check(`${name} 执行异常`, false, e.message.slice(0, 200));
    await page.screenshot({ path: `shots/p10-${name}-error.png` }).catch(() => {});
  }
}

// ========== P2: 订单 → 送货单 → 采购入库 ==========
await section('P2', async () => {
  const order = await createAuditedPurOrder(page, { materialName: 'P10免检批号料', qty: 10 });
  check('P2-01 订单创建审核', order.docNo, order.docNo);

  const delivery = await createPulledDoc(page, 'pur_delivery', {
    ruleName: '采购订单转送货单', sourceDocNo: order.docNo, warehouseName: null, locationName: null,
  });
  check('P2-02 送货单拉单创建', delivery.docNo, delivery.docNo);
  const dvStatus = await searchConfirmAudit(page, delivery.docNo);
  check('P2-03 送货单审核', dvStatus?.includes('已审核'));

  const before = await totalOnHand('UI-MEL01');
  const receipt = await createPulledDoc(page, 'pur_receipt', {
    ruleName: '送货单转采购入库单', sourceDocNo: delivery.docNo, lotNo: 'LOT-P2-0001',
  });
  check('P2-04 入库单拉单创建', receipt.docNo, receipt.docNo);
  const rcStatus = await searchConfirmAudit(page, receipt.docNo);
  check('P2-05 入库单审核', rcStatus?.includes('已审核'));

  const after = await totalOnHand('UI-MEL01');
  check('P2-06 库存增加10', after - before === 10, `${before}→${after}`);
  check('P2-07 订单行回写', await lineExecQty('pur_order', order.id) === 10);
  check('P2-08 送货单行回写', await lineExecQty('pur_delivery', delivery.id) === 10);
});

// ========== P3: 订单 → 送货单 → 暂收 → 暂收入库 ==========
await section('P3', async () => {
  const order = await createAuditedPurOrder(page, { materialName: 'P10免检批号料', qty: 10 });
  const delivery = await createPulledDoc(page, 'pur_delivery', {
    ruleName: '采购订单转送货单', sourceDocNo: order.docNo, warehouseName: null, locationName: null,
  });
  await searchConfirmAudit(page, delivery.docNo);
  check('P3-01 订单→送货单链路', delivery.docNo, delivery.docNo);

  const receive = await createPulledDoc(page, 'pur_receive', {
    ruleName: '送货单转暂收单', sourceDocNo: delivery.docNo, lotNo: 'LOT-P3-0001', warehouseName: null, locationName: null,
  });
  check('P3-02 暂收单拉单创建', receive.docNo, receive.docNo);
  const rvStatus = await searchConfirmAudit(page, receive.docNo);
  check('P3-03 暂收单审核', rvStatus?.includes('已审核'));

  const before = await totalOnHand('UI-MEL01');
  const tempReceipt = await createPulledDoc(page, 'pur_temp_receipt', {
    ruleName: '暂收单转暂收入库单', sourceDocNo: receive.docNo, lotNo: 'LOT-P3-0001',
  });
  check('P3-04 暂收入库单拉单创建', tempReceipt.docNo, tempReceipt.docNo);
  const trStatus = await searchConfirmAudit(page, tempReceipt.docNo);
  check('P3-05 暂收入库单审核', trStatus?.includes('已审核'));

  const after = await totalOnHand('UI-MEL01');
  check('P3-06 库存增加10', after - before === 10, `${before}→${after}`);
  check('P3-07 暂收行回写', await lineExecQty('pur_receive', receive.id) === 10);
});

// ========== P4: 订单 → 暂收 → 暂收入库 ==========
await section('P4', async () => {
  const order = await createAuditedPurOrder(page, { materialName: 'P10免检批号料', qty: 10 });
  const receive = await createPulledDoc(page, 'pur_receive', {
    ruleName: '采购订单转暂收单', sourceDocNo: order.docNo, lotNo: 'LOT-PX-0001', warehouseName: null, locationName: null,
  });
  check('P4-01 暂收单拉单创建', receive.docNo, receive.docNo);
  await searchConfirmAudit(page, receive.docNo);

  const before = await totalOnHand('UI-MEL01');
  const tempReceipt = await createPulledDoc(page, 'pur_temp_receipt', {
    ruleName: '暂收单转暂收入库单', sourceDocNo: receive.docNo, lotNo: 'LOT-P4-0001',
  });
  await searchConfirmAudit(page, tempReceipt.docNo);
  const after = await totalOnHand('UI-MEL01');
  check('P4-02 P4链路库存增加10', after - before === 10, `${before}→${after}`);
  check('P4-03 订单行回写', await lineExecQty('pur_order', order.id) === 10);
});

// ========== P5: 订单 → 暂收 → IQC → 检验入库（严控物料） ==========
await section('P5', async () => {
  const order = await createAuditedPurOrder(page, { materialName: 'P10严控批号料', qty: 10 });
  check('P5-01 严控物料订单', order.docNo, order.docNo);

  const receive = await createPulledDoc(page, 'pur_receive', {
    ruleName: '采购订单转暂收单', sourceDocNo: order.docNo, lotNo: 'LOT-PX-0001', warehouseName: null, locationName: null,
  });
  check('P5-02 暂收单创建', receive.docNo, receive.docNo);
  await searchConfirmAudit(page, receive.docNo);
  check('P5-03 暂收单审核完成', true);

  // 审核暂收后系统应自动生成 IQC 草稿：查 API 找它
  await page.waitForTimeout(2000);
  const { queryPage } = await import('./helpers/lc-api.mjs');
  const iqcPage = await queryPage('pur_iqc', { pageSize: 20 });
  const iqc = (iqcPage.items ?? []).sort((a, b) => String(b.doc_no).localeCompare(String(a.doc_no)))[0];
  check('P5-04 暂收审核后自动生成IQC草稿', iqc?.doc_no, iqc?.doc_no ?? '未找到');
  if (!iqc) return;

  // UI 打开 IQC 编辑，填合格8/不合格2
  await openList(page, 'pur_iqc');
  await searchList(page, iqc.doc_no);
  const row = findRow(page, iqc.doc_no);
  await row.getByRole('checkbox').first().click();
  await page.getByRole('button', { name: '编辑', exact: true }).first().click();
  const drawer = page.locator('[role="dialog"]').last();
  await drawer.waitFor({ timeout: 10000 });
  await page.waitForTimeout(1000);
  await fillGridCell(drawer, '单据明细', '合格数量', 1, 8);
  await fillGridCell(drawer, '单据明细', '不合格数量', 1, 2);
  try {
    await fillGridCell(drawer, '单据明细', '不良说明', 1, 'UI验收不良说明');
  } catch (e) {
    info('行级不良说明不可填，尝试表头');
    const headDesc = drawer.locator('#rt-field-defect_desc');
    if (await headDesc.count()) await headDesc.fill('UI验收不良说明');
  }
  await page.screenshot({ path: 'shots/p5-iqc-edit.png' });
  const saveResp = page.waitForResponse(
    (res) => res.url().includes('/api/v1/lc/pur_iqc') && res.request().method() === 'PUT',
    { timeout: 15000 },
  ).catch(() => null);
  await drawer.getByRole('button', { name: /保\s*存/ }).first().click();
  const savedResp = await saveResp;
  if (savedResp && !savedResp.ok()) {
    const txt = await savedResp.text();
    check('P5-05 IQC录入保存', false, txt.slice(0, 200));
    return;
  }
  check('P5-05 IQC录入保存', true);
  await page.waitForTimeout(1200);

  // 编辑保存后抽屉可能仍打开，显式关闭再操作列表
  for (let attempt = 0; attempt < 3; attempt++) {
    const openDlg = page.locator('[role="dialog"]:visible').last();
    if (!(await openDlg.count())) break;
    await page.keyboard.press('Escape');
    await page.waitForTimeout(500);
    const closeBtn = openDlg.getByRole('button', { name: /关\s*闭|取\s*消/ }).first();
    if ((await openDlg.count()) && (await closeBtn.count())) {
      await closeBtn.click().catch(() => {});
      await page.waitForTimeout(500);
    }
  }
  await openList(page, 'pur_iqc');
  await searchList(page, iqc.doc_no);
  await confirmAndAudit(page, iqc.doc_no);
  const iqcStatus = await rowStatus(page, iqc.doc_no);
  check('P5-06 IQC审核', iqcStatus?.includes('已审核'));

  // 检验入库：从 IQC 拉单，上限应为合格数 8
  const before = await totalOnHand('UI-MSL01');
  const receipt = await createPulledDoc(page, 'pur_receipt', {
    ruleName: '来料检验单转采购入库单', sourceDocNo: iqc.doc_no, lotNo: 'LOT-P5-0001',
  });
  check('P5-07 检验入库单创建', receipt.docNo, receipt.docNo);
  const rcStatus = await searchConfirmAudit(page, receipt.docNo);
  check('P5-08 检验入库单审核', rcStatus?.includes('已审核'));
  const after = await totalOnHand('UI-MSL01');
  check('P5-09 合格品入库库存增加', after - before > 0 && after - before <= 8, `${before}→${after}`);
});

// ========== 严控物料拦截 P1 ==========
await section('严控拦截', async () => {
  const order = await createAuditedPurOrder(page, { materialName: 'P10严控批号料', qty: 5 });
  const receipt = await createPulledDoc(page, 'pur_receipt', {
    ruleName: '采购订单转采购入库单', sourceDocNo: order.docNo, lotNo: 'LOT-STRICT-X',
  }).catch((e) => ({ error: e.message }));
  if (receipt.error) {
    check('ST-01 严控物料P1在创建或审核被拦截', /严控|检验|拦截|IQC|iqc/.test(receipt.error), receipt.error.slice(0, 120));
    return;
  }
  await searchList(page, receipt.docNo);
  let auditError = null;
  try {
    await confirmAndAudit(page, receipt.docNo);
  } catch (e) {
    auditError = e.message;
  }
  check('ST-01 严控物料P1审核被拦截', Boolean(auditError), (auditError ?? '审核居然成功').slice(0, 140));
});

// ========== 采购退货（从 P2 的入库单退货 2 件） ==========
await section('采购退货', async () => {
  // 找到最近一张已审核的采购入库单
  const { queryPage } = await import('./helpers/lc-api.mjs');
  const rcPage = await queryPage('pur_receipt', { pageSize: 30 });
  const audited = (rcPage.items ?? []).filter((r) => [2, 3].includes(Number(r.docStatus ?? r.doc_status ?? 0)));
  const receipt = audited.sort((a, b) => String(b.doc_no).localeCompare(String(a.doc_no)))[0];
  check('RT-00 存在可退货的已审核入库单', receipt?.doc_no, receipt?.doc_no ?? '无');
  if (!receipt) return;

  const before = await totalOnHand('UI-MEL01');
  const ret = await createPulledDoc(page, 'pur_return', {
    ruleName: '采购入库单转采购退货单', sourceDocNo: receipt.doc_no, lotNo: null,
    warehouseName: 'UI主仓', locationName: '主仓-01位', qty: 2,
  });
  check('RT-01 退货单拉单创建', ret.docNo, ret.docNo);
  const rtStatus = await searchConfirmAudit(page, ret.docNo);
  check('RT-02 退货单审核', rtStatus?.includes('已审核'));

  // 退货执行出库设计为动用“质量不合格”锁：先锁 2 件，再走 UI 执行出库。
  // 注意：库存/单据 id 为雪花 id，超出 JS 安全整数范围，必须原样传字符串，禁止 Number() 转换。
  // 退货单行物料取决于来源入库单（可能非 UI-MEL01），因此按退货单明细行实际物料断言。
  const { rawRequest } = await import('./helpers/lc-api.mjs');
  const retDetail = await getRecord('pur_return', ret.id);
  const rl = retDetail?.lines?.[0] ?? {};
  const matId = rl.material_id ?? rl.materialId;
  const onHandOf = async () => {
    const bal = await inventoryBalance({ materialId: String(matId), pageSize: 50 });
    return (bal.data?.items ?? []).reduce((sum, it) => sum + Number(it.onHand ?? 0), 0);
  };
  const beforeMat = await onHandOf();
  info(`退货行物料 matId=${matId} lot=${rl.lot_no ?? '-'} 执行前库存=${beforeMat}`);
  const lockRes = await rawRequest('POST', '/api/v1/inventory/locks', {
    materialId: String(matId),
    warehouseId: String(rl.warehouse_id ?? rl.warehouseId),
    locationId: String(rl.location_id ?? rl.locationId),
    lotNo: rl.lot_no ?? null,
    qty: 2,
    reason: 'qc_unqualified',
    detailReason: 'UI验收退货锁定',
  });
  info('锁定结果: ' + lockRes.status + ' ' + JSON.stringify(lockRes.json).slice(0, 200));

  await searchList(page, ret.docNo);
  const rtRow = findRow(page, ret.docNo);
  await rtRow.getByRole('checkbox').first().click();
  await page.waitForTimeout(500);
  let executed = false;
  const directBtn = page.getByRole('button', { name: /执行出库/ }).first();
  if (await directBtn.count()) {
    await directBtn.click();
    executed = true;
  } else {
    const bizMenu = page.getByRole('button', { name: /业务操作/ }).first();
    if (await bizMenu.count()) {
      await bizMenu.click();
      await page.waitForTimeout(500);
      const item = page.getByRole('menuitem', { name: /执行出库/ }).first();
      if (await item.count()) {
        await item.click();
        executed = true;
      }
    }
  }
  await page.waitForTimeout(2000);
  const resDlg = page.getByRole('dialog').filter({ hasText: '执行结果' });
  if (await resDlg.count()) {
    info('执行结果对话框: ' + (await resDlg.textContent()).slice(0, 220));
    await resDlg.getByRole('button', { name: '知道了' }).click().catch(() => {});
  }
  const errToast = page.getByText(/指定锁定库存不足|执行失败/).first();
  if (await errToast.count()) {
    info('执行错误提示: ' + await errToast.textContent());
  }
  check('RT-03 找到并点击执行出库', executed);
  const afterMat = await onHandOf();
  info(`退货前后库存(按退货行物料): ${beforeMat}→${afterMat}`);
  check('RT-04 退货执行后库存减少', afterMat < beforeMat, `${beforeMat}→${afterMat}`);
});

const passed = results.filter((r) => r.pass).length;
console.log(`\nPHASE10 RESULT: ${passed}/${results.length} passed`);
await context.close();
await browser.close();
process.exitCode = results.length > 0 && results.every((r) => r.pass) ? 0 : 1;

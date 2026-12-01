// 采购退货执行出库单段快速验证（复用库中已审核入库单）
import { launchBrowser } from './helpers/browser.mjs';
import { loginWeb } from './helpers/auth.mjs';
import {
  openList, searchList, findRow, confirmAndAudit, rowStatus,
} from './helpers/lc-ui.mjs';
import { inventoryBalance, getRecord, rawRequest, queryPage } from './helpers/lc-api.mjs';
import { createPulledDoc, searchConfirmAudit } from './helpers/purchase-ui.mjs';

const browser = await launchBrowser();
const context = await browser.newContext();
const page = await context.newPage();
page.setDefaultTimeout(15000);
await loginWeb(page);

function info(msg) { console.log('  .. ' + msg); }
let failed = false;

// 1. 找一张最近已审核的采购入库单
const receipts = await queryPage('pur_receipt', { pageSize: 20 });
const audited = (receipts.items ?? []).filter((r) => String(r.doc_status ?? r.docStatus ?? '').includes('已审核') || (r.doc_status === 30));
info('候选入库单: ' + (receipts.items ?? []).slice(0, 5).map((r) => `${r.doc_no}(${r.doc_status})`).join(' '));
const receipt = (receipts.items ?? []).find((r) => Number(r.doc_status) === 30) ?? (receipts.items ?? [])[0];
if (!receipt) {
  console.log('NO RECEIPT AVAILABLE');
  process.exit(1);
}
info('使用入库单: ' + receipt.doc_no);

// 2. 拉单创建退货单
const ret = await createPulledDoc(page, 'pur_return', {
  ruleName: '采购入库单转采购退货单', sourceDocNo: receipt.doc_no, lotNo: null,
  warehouseName: 'UI主仓', locationName: '主仓-01位', qty: 2,
});
console.log('RT-01 退货单创建:', ret.docNo);
const rtStatus = await searchConfirmAudit(page, ret.docNo);
console.log('RT-02 退货单审核:', rtStatus);

// 3. 明细行维度 + 锁定
const retDetail = await getRecord('pur_return', ret.id);
const rl = retDetail?.lines?.[0] ?? {};
info('退货行: ' + JSON.stringify({ material_id: rl.material_id, warehouse_id: rl.warehouse_id, location_id: rl.location_id, lot_no: rl.lot_no, qty: rl.qty }));
const matId = String(rl.material_id ?? '');
const onHandOf = async () => {
  const bal = await inventoryBalance({ materialId: matId, pageSize: 50 });
  return (bal.data?.items ?? []).reduce((sum, it) => sum + Number(it.onHand ?? 0), 0);
};
const beforeMat = await onHandOf();
const lockRes = await rawRequest('POST', '/api/v1/inventory/locks', {
  materialId: matId,
  warehouseId: String(rl.warehouse_id ?? ''),
  locationId: String(rl.location_id ?? ''),
  lotNo: rl.lot_no ?? null,
  qty: 2,
  reason: 'qc_unqualified',
  detailReason: 'UI验收退货锁定',
});
info('锁定结果: ' + lockRes.status + ' ' + JSON.stringify(lockRes.json ?? lockRes.text).slice(0, 250));

// 4. UI 执行出库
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
  info('执行结果对话框: ' + (await resDlg.textContent()).slice(0, 250));
  const failBadge = resDlg.getByText(/失败 [1-9]/);
  if (await failBadge.count()) failed = true;
  await resDlg.getByRole('button', { name: '知道了' }).click().catch(() => {});
}
console.log('RT-03 执行出库点击:', executed);
const afterMat = await onHandOf();
console.log(`RT-04 库存变化: ${beforeMat} → ${afterMat}`, afterMat < beforeMat ? 'PASS' : 'FAIL');
if (!(afterMat < beforeMat)) failed = true;

await context.close();
await browser.close();
process.exitCode = failed ? 1 : 0;

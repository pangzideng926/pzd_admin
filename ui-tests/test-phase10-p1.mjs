import { launchBrowser, newPage } from './helpers/browser.mjs';
import { loginWeb } from './helpers/auth.mjs';
import {
  openList, clickNew, selectLookup, fillGridCell, selectGridLookup,
  saveAndCapture, confirmAndAudit, searchList, rowStatus, pullInDrawer, auditRow,
} from './helpers/lc-ui.mjs';
import { inventoryBalance, queryPage, getRecord } from './helpers/lc-api.mjs';

const results = [];
function check(name, cond, extra = '') {
  results.push({ name, pass: Boolean(cond), extra });
  console.log(`${cond ? 'PASS' : 'FAIL'}: ${name}${extra ? ` (${extra})` : ''}`);
}

const browser = await launchBrowser();
const { context, page } = await newPage(browser);

try {
  await loginWeb(page);

  // ========== 1. UI 创建采购订单（免检批号料 10 件） ==========
  await openList(page, 'pur_order');
  let drawer = await clickNew(page);
  await selectLookup(page, drawer, '供应商', 'UI测试供应商');
  await selectLookup(page, drawer, '仓库', 'UI主仓');
  await selectGridLookup(page, drawer, '单据明细', '物料', 1, '免检批号料');
  await fillGridCell(drawer, '单据明细', '订单数量', 1, 10);
  const order = await saveAndCapture(page, drawer, 'pur_order');
  check('P1-01 采购订单 UI 创建', order.docNo, order.docNo);

  await searchList(page, order.docNo);
  await confirmAndAudit(page, order.docNo);
  const orderStatus = await rowStatus(page, order.docNo);
  check('P1-02 采购订单确认+审核', orderStatus?.includes('已审核'));

  // ========== 2. UI 创建采购入库单，从订单拉单 ==========
  await openList(page, 'pur_receipt');
  drawer = await clickNew(page);
  await pullInDrawer(page, drawer, {
    ruleName: '采购订单转采购入库单',
    sourceDocNo: order.docNo,
  });
  // 批号管控物料必须填写批次号；入库执行需要仓库与库位
  await fillGridCell(drawer, '单据明细', '批次号', 1, 'LOT-P1-0001');
  await selectGridLookup(page, drawer, '单据明细', '仓库', 1, 'UI主仓');
  await selectGridLookup(page, drawer, '单据明细', '库位', 1, '主仓-01位');
  await page.screenshot({ path: 'shots/p1-after-pull.png' });
  const receipt = await saveAndCapture(page, drawer, 'pur_receipt');
  check('P1-03 采购入库单拉单创建', receipt.docNo, receipt.docNo);

  await searchList(page, receipt.docNo);
  await confirmAndAudit(page, receipt.docNo);
  const receiptStatus = await rowStatus(page, receipt.docNo);
  check('P1-04 采购入库单审核', receiptStatus?.includes('已审核'));

  // ========== 3. 验证库存与回写 ==========
  await page.waitForTimeout(1500);
  const bal = await inventoryBalance({ keyword: 'UI-MEL01' });
  const balText = JSON.stringify(bal.data ?? bal.json ?? bal).slice(0, 600);
  console.log('inventory balances:', balText);
  const items = bal.data?.items ?? bal.data?.rows ?? [];
  const total = items.reduce((s, it) => s + Number(it.on_hand ?? it.onHand ?? 0), 0);
  check('P1-05 入库后库存增加', total >= 10, `onHand合计=${total}`);

  // 订单执行进度回写（分页查询不含明细，需读详情）
  const orderDetail = await getRecord('pur_order', order.id);
  const detailKeys = Object.keys(orderDetail ?? {});
  console.log('order detail keys:', detailKeys.join(','));
  const lines = orderDetail?.lines ?? orderDetail?.details?.lines ?? [];
  const line0 = Array.isArray(lines) ? lines[0] : null;
  console.log('order line0:', JSON.stringify(line0).slice(0, 400));
  const execQty = Number(line0?.executed_qty ?? line0?.received_qty ?? 0);
  check('P1-06 订单行已入库数量回写', execQty >= 10, `executed=${execQty} progress=${orderDetail?.progress}`);

  // ========== 4. 反审核冲回 ==========
  await openList(page, 'pur_receipt');
  await searchList(page, receipt.docNo);
  await auditRow(page, receipt.docNo, '反审核');
  await page.waitForTimeout(1500);
  const bal2 = await inventoryBalance({ keyword: 'UI-MEL01' });
  const items2 = bal2.data?.items ?? bal2.data?.rows ?? [];
  const total2 = items2.reduce((s, it) => s + Number(it.on_hand ?? it.onHand ?? 0), 0);
  check('P1-07 反审核后库存冲回', total2 <= total - 10, `冲回后=${total2}`);

  // 重新审核恢复（供后续测试使用库存）
  await auditRow(page, receipt.docNo, '审核');
  await page.waitForTimeout(1200);
  const bal3 = await inventoryBalance({ keyword: 'UI-MEL01' });
  const items3 = bal3.data?.items ?? bal3.data?.rows ?? [];
  const total3 = items3.reduce((s, it) => s + Number(it.on_hand ?? it.onHand ?? 0), 0);
  check('P1-08 重新审核库存恢复', total3 >= 10, `恢复后=${total3}`);

  await page.screenshot({ path: 'shots/p1-final.png' });
} catch (e) {
  console.error('ERROR:', e.message);
  await page.screenshot({ path: 'shots/p1-error.png' }).catch(() => {});
  results.push({ name: '执行异常', pass: false, extra: e.message });
} finally {
  const passed = results.filter((r) => r.pass).length;
  console.log(`\nP1 RESULT: ${passed}/${results.length} passed`);
  await context.close();
  await browser.close();
  process.exitCode = results.every((r) => r.pass) && results.length > 0 ? 0 : 1;
}

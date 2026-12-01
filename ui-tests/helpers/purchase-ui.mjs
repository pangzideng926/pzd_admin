import {
  openList, clickNew, selectLookup, fillGridCell, selectGridLookup,
  saveAndCapture, confirmAndAudit, searchList, rowStatus, pullInDrawer,
} from './lc-ui.mjs';

/** UI 创建采购订单并审核，返回 {id, docNo} */
export async function createAuditedPurOrder(page, { materialName, qty, lotCtrl = true }) {
  await openList(page, 'pur_order');
  const drawer = await clickNew(page);
  await selectLookup(page, drawer, '供应商', 'UI测试供应商');
  await selectLookup(page, drawer, '仓库', 'UI主仓');
  await selectGridLookup(page, drawer, '单据明细', '物料', 1, materialName);
  await fillGridCell(drawer, '单据明细', '订单数量', 1, qty);
  const order = await saveAndCapture(page, drawer, 'pur_order');
  await searchList(page, order.docNo);
  await confirmAndAudit(page, order.docNo);
  return order;
}

/** UI 创建目标单据并从来源拉单，填批次/仓库/库位后保存（不审核），返回 {id, docNo} */
export async function createPulledDoc(page, targetCode, {
  ruleName, sourceDocNo, lotNo, warehouseName = 'UI主仓', locationName = '主仓-01位', qty,
}) {
  await openList(page, targetCode);
  const drawer = await clickNew(page);
  await pullInDrawer(page, drawer, { ruleName, sourceDocNo, quantities: qty ? [qty] : undefined });
  if (lotNo) await fillGridCell(drawer, '单据明细', '批次号', 1, lotNo);
  if (warehouseName) await selectGridLookup(page, drawer, '单据明细', '仓库', 1, warehouseName);
  if (locationName) await selectGridLookup(page, drawer, '单据明细', '库位', 1, locationName);
  const doc = await saveAndCapture(page, drawer, targetCode);
  return doc;
}

/** 列表搜索并确认+审核 */
export async function searchConfirmAudit(page, docNo) {
  await searchList(page, docNo);
  await confirmAndAudit(page, docNo);
  return rowStatus(page, docNo);
}

export { openList, clickNew, selectLookup, fillGridCell, selectGridLookup, saveAndCapture, searchList, rowStatus, pullInDrawer };

import fs from 'node:fs';
import { launchBrowser, newPage } from './helpers/browser.mjs';
import { API_BASE, PDA_BASE, ADMIN, apiLogin, apiGet, apiPost } from './helpers/auth.mjs';
import {
  createRecord,
  queryPage,
  getRecord,
  executeAction,
  inventoryBalance,
  rawRequest,
  token as apiToken,
} from './helpers/lc-api.mjs';
import fx from './fixtures.json' with { type: 'json' };

fs.mkdirSync('shots', { recursive: true });

const results = [];
const defectNotes = new Set();
const RUN = Date.now().toString().slice(-8);
const MAT_CODE = 'UI-PDL01';
const WH_CODE = 'UI-PDWH1';
const LOC1_CODE = 'UI-PD-BIN1';
const LOC2_CODE = 'UI-PD-BIN2';

function checkPass(name, extra = '') {
  results.push({ name, pass: true, extra });
  console.log(`PASS: ${name}${extra ? ` (${extra})` : ''}`);
}

function checkFail(name, extra = '') {
  results.push({ name, pass: false, extra });
  console.log(`FAIL: ${name}${extra ? ` (${extra})` : ''}`);
}

function assert(cond, message) {
  if (!cond) throw new Error(message);
}

function unique(prefix) {
  return `${prefix}-${RUN}-${Math.random().toString(36).slice(2, 6).toUpperCase()}`;
}

async function findByCode(pageCode, code) {
  const data = await queryPage(pageCode, { keyword: code, pageSize: 50 });
  return (data.items ?? []).find((it) => it.code === code) ?? null;
}

async function ensureRecord(pageCode, code, payload) {
  const existing = await findByCode(pageCode, code);
  if (existing) return existing;
  return createRecord(pageCode, payload);
}

async function pdaPost(path, body, key = crypto.randomUUID()) {
  const t = await apiToken();
  const res = await fetch(`${API_BASE}${path}`, {
    method: 'POST',
    headers: {
      'Content-Type': 'application/json',
      Authorization: `Bearer ${t}`,
      'Idempotency-Key': key,
    },
    body: JSON.stringify(body),
  });
  const text = await res.text();
  let json = null;
  try { json = text ? JSON.parse(text) : null; } catch { json = null; }
  return { status: res.status, json, text, data: json?.data ?? null };
}

function commandPayload(resp) {
  if (resp.status !== 200 || resp.json?.code !== 0) {
    throw new Error(`PDA API 失败 (${resp.status}): ${resp.text.slice(0, 500)}`);
  }
  return resp.json.data?.data ?? resp.json.data;
}

async function generateLotBarcode(mat, qty, lotNo = unique('PDLOT')) {
  const resp = await pdaPost('/api/v1/pda/barcodes/generate', {
    kind: 'lot',
    materialId: mat.id,
    lotNo,
    totalQty: qty,
    perPackQty: qty,
    remark: 'phase13 ui test setup',
  });
  const data = commandPayload(resp);
  const barcode = data?.barcodes?.[0];
  assert(barcode?.code, `条码生成响应缺少 barcode: ${JSON.stringify(data).slice(0, 500)}`);
  return { ...barcode, lotNo };
}

async function inboundBarcodeToStock({ mat, wh, loc, barcode, qty, lotNo }) {
  const resp = await pdaPost('/api/v1/pda/documents/oth_in/submit', {
    warehouseId: wh.id,
    noSource: false,
    submitAndExecute: true,
    extraFields: { biz_reason: 'phase13 ui test stock setup' },
    lines: [{
      sort: 1,
      materialId: mat.id,
      uomId: fx.uom.id,
      qty,
      warehouseId: wh.id,
      locationId: loc.id,
      lotNo,
    }],
    barcodes: [{
      lineSort: 1,
      barcodeCode: barcode.code,
      materialId: mat.id,
      lotNo,
      qty,
      warehouseId: wh.id,
      locationId: loc.id,
    }],
  });
  return commandPayload(resp);
}

async function createBarcodeStock({ mat, wh, loc, qty, lotNo = unique('PDSTK') }) {
  const barcode = await generateLotBarcode(mat, qty, lotNo);
  await inboundBarcodeToStock({ mat, wh, loc, barcode, qty, lotNo });
  return { barcode, lotNo, qty };
}

async function createAuditedDocument(pageCode, payload) {
  const rec = await createRecord(pageCode, payload);
  for (const action of ['confirm', 'audit']) {
    const r = await executeAction(pageCode, rec.id, action, {});
    if (r.status !== 200) {
      throw new Error(`${pageCode} ${action} 失败 (${r.status}): ${r.text.slice(0, 500)}`);
    }
  }
  return getRecord(pageCode, rec.id);
}

async function updateRecord(pageCode, id, payload) {
  const r = await rawRequest('PUT', `/api/v1/lc/${pageCode}/${id}`, payload, {
    'Idempotency-Key': crypto.randomUUID(),
  });
  if (r.status !== 200) {
    throw new Error(`更新 ${pageCode}/${id} 失败 (${r.status}): ${r.text.slice(0, 500)}`);
  }
  return r.data;
}

async function executeActionOrThrow(pageCode, id, action, payload = {}) {
  const r = await executeAction(pageCode, id, action, payload);
  if (r.status !== 200) {
    throw new Error(`${pageCode}/${id} ${action} 失败 (${r.status}): ${r.text.slice(0, 500)}`);
  }
  return r.data;
}

async function createPurchaseOrder({ mat, wh, loc, qty }) {
  return createAuditedDocument('pur_order', {
    partner_id: fx.supplier.id,
    warehouse_id: wh.id,
    remark: `phase13 pda ui ${RUN}`,
    lines: [{
      sort: 1,
      material_id: mat.id,
      uom_id: fx.uom.id,
      qty,
      warehouse_id: wh.id,
      location_id: loc.id,
    }],
  });
}

async function createSalesOrder({ mat, wh, loc, qty }) {
  return createAuditedDocument('sal_order', {
    partner_id: fx.customer.id,
    warehouse_id: wh.id,
    remark: `phase13 pda ui ${RUN}`,
    lines: [{
      sort: 1,
      material_id: mat.id,
      uom_id: fx.uom.id,
      qty,
      warehouse_id: wh.id,
      location_id: loc.id,
    }],
  });
}

async function createStocktakePlan(wh) {
  return createAuditedDocument('stk_plan', {
    warehouse_id: wh.id,
    scope: 'full',
    freeze_enabled: false,
    remark: `phase13 pda ui ${RUN}`,
    lines: [],
  });
}

async function createIsolatedWarehouseWithLocation(prefix) {
  const whCode = unique(prefix).replaceAll('-', '').slice(0, 24);
  const warehouse = await createRecord('md_warehouse', {
    code: whCode,
    name: `UI-PDA盘点仓-${whCode}`,
    type: 'normal',
    location_required: true,
    status: 1,
    remark: 'phase13 isolated stocktake warehouse',
  });
  const location = await createRecord('md_location', {
    code: `${whCode}A`,
    name: '盘点-01位',
    warehouse_id: warehouse.id,
    is_default: true,
    is_frozen: false,
    status: 1,
    remark: 'phase13 isolated stocktake location',
  });
  return { warehouse, location };
}

async function ensureContainerType() {
  return ensureRecord('md_container_type', 'UI-PDCT', {
    code: 'UI-PDCT',
    name: 'UI-PDA周转箱',
    kind: 'tote',
    capacity_mode: 'barcode_count',
    capacity: 20,
    allow_nested: false,
    status: 1,
    remark: 'phase13 pda ui test',
  });
}

async function generateContainer(containerType) {
  const t = await apiToken();
  const r = await apiPost(t, '/api/v1/containers/generate', {
    containerTypeId: containerType.id,
    count: 1,
    remark: `phase13 pda ui ${RUN}`,
  });
  if (r.status !== 200) throw new Error(`生成容器失败 (${r.status}): ${JSON.stringify(r.raw).slice(0, 500)}`);
  const row = Array.isArray(r.data) ? r.data[0] : r.data?.[0];
  assert(row?.code, `生成容器响应异常: ${JSON.stringify(r.data).slice(0, 500)}`);
  return row;
}

async function getBarcodeRows(keyword) {
  const t = await apiToken();
  const data = await apiGet(t, `/api/v1/barcodes?keyword=${encodeURIComponent(keyword)}`);
  return data.items ?? [];
}

async function getPdaContainer(code) {
  const t = await apiToken();
  return apiGet(t, `/api/v1/pda/containers/${encodeURIComponent(code)}`);
}

async function getPdaBarcode(code) {
  const t = await apiToken();
  return apiGet(t, `/api/v1/pda/barcodes/${encodeURIComponent(code)}`);
}

function normalizeBalance(item) {
  return {
    lotNo: item.lotNo ?? item.lot_no,
    warehouseCode: item.warehouseCode ?? item.warehouse_code,
    locationCode: item.locationCode ?? item.location_code,
    onHand: Number(item.onHand ?? item.on_hand ?? 0),
    materialCode: item.materialCode ?? item.material_code,
  };
}

async function balanceRows(keyword) {
  const bal = await inventoryBalance({ keyword, pageSize: 100 });
  return (bal.data?.items ?? []).map(normalizeBalance);
}

async function qtyAt(lotNo, locCode) {
  const rows = await balanceRows(lotNo);
  return rows
    .filter((r) => r.lotNo === lotNo && r.locationCode === locCode)
    .reduce((sum, r) => sum + r.onHand, 0);
}

async function prepareBaseData() {
  const material = await ensureRecord('md_material', MAT_CODE, {
    code: MAT_CODE,
    name: 'UI-PDA免检批号料',
    spec: 'UI-PDA',
    status: 1,
    source: 'purchase',
    control_type: 'lot',
    stock_uom_id: fx.uom.id,
    purchase_uom_id: fx.uom.id,
    sales_uom_id: fx.uom.id,
    default_warehouse_id: fx.whMain.id,
    default_location_id: fx.locMain1.id,
    inspect_mode: 'exempt',
    is_backflush: false,
    safety_stock: 0,
    remark: 'phase13 pda ui test material',
  });
  const warehouse = await ensureRecord('md_warehouse', WH_CODE, {
    code: WH_CODE,
    name: 'UI-PDA专用仓',
    type: 'normal',
    location_required: true,
    status: 1,
    remark: 'phase13 pda isolated warehouse',
  });
  const loc1 = await ensureRecord('md_location', LOC1_CODE, {
    code: LOC1_CODE,
    name: 'PDA-01位',
    warehouse_id: warehouse.id,
    is_default: true,
    is_frozen: false,
    status: 1,
    remark: 'phase13 pda isolated location',
  });
  const loc2 = await ensureRecord('md_location', LOC2_CODE, {
    code: LOC2_CODE,
    name: 'PDA-02位',
    warehouse_id: warehouse.id,
    is_default: false,
    is_frozen: false,
    status: 1,
    remark: 'phase13 pda isolated location',
  });
  const containerType = await ensureContainerType();
  return { material, warehouse, loc1, loc2, containerType };
}

async function loginPda(page) {
  await page.goto(`${PDA_BASE}/login`);
  await page.getByLabel('账号').fill(ADMIN.account);
  await page.getByLabel('密码').fill(ADMIN.password);
  await page.getByRole('button', { name: '登录 PDA 终端' }).click();
  await page.waitForURL(/\/$/, { timeout: 15000 });
  await page.getByText('移动菜单入口', { exact: false }).waitFor({ timeout: 10000 });
}

async function scan(page, code) {
  await page.evaluate((c) => window.__pdaTriggerScan?.(c), code);
}

async function waitScanFeedback(page, text, timeout = 9000) {
  await page.locator('[data-testid="pda-scan-feedback"]').filter({ hasText: text }).first().waitFor({ timeout });
}

async function waitSubmitSuccess(page, timeout = 12000) {
  await page.getByRole('status').filter({ hasText: '作业提交成功' }).first().waitFor({ timeout });
}

async function selectByValueRetry(page, label, value) {
  const sel = page.getByLabel(label, { exact: true });
  await sel.waitFor({ timeout: 8000 });
  await page.waitForFunction(
    ({ labelText, val }) => {
      const el = Array.from(document.querySelectorAll('select')).find((s) => s.getAttribute('aria-label') === labelText);
      return Boolean(el && Array.from(el.options).some((o) => o.value === val));
    },
    { labelText: label, val: String(value) },
    { timeout: 8000 },
  );
  await sel.selectOption(String(value));
}

async function shot(page, name) {
  await page.screenshot({ path: `shots/${name}.png`, fullPage: true }).catch(() => {});
}

const base = await prepareBaseData();
console.log(`DATA: material=${base.material.code} warehouse=${base.warehouse.code} locations=${base.loc1.code},${base.loc2.code}`);

const browser = await launchBrowser();

async function runTest(name, fn) {
  const { context, page } = await newPage(browser, { width: 430, height: 900 });
  const shotName = `p13-${String(results.length + 1).padStart(2, '0')}`;
  try {
    await loginPda(page);
    await fn(page, context);
    await shot(page, `${shotName}-final`);
    checkPass(name);
  } catch (err) {
    const message = err instanceof Error ? err.message : String(err);
    await shot(page, `${shotName}-fail`);
    checkFail(name, message.replace(/\s+/g, ' ').slice(0, 800));
    if (/待办列表未显示|暂无待处理单据/.test(message)) {
      defectNotes.add('PDA 待办列表为空：/pda/documents/{docType}/todos 返回分页对象 data.items，而前端按数组解析，导致采购/销售/其他/盘点待办均无法显示。');
    }
    if (/audit_no_source|无源单据终审或执行/.test(message)) {
      defectNotes.add('PDA 无源其他入库提交被 403 拦截：默认租户管理员缺少 lc:oth_in:action:audit_no_source，且该权限未随 oth_in 菜单种子授权。');
    }
  } finally {
    await context.close().catch(() => {});
  }
}

// 1. PDA 登录、菜单入口与退出
await runTest('01 登录/菜单入口/退出登录', async (page) => {
  const expected = ['采购暂收/入库', '销售发货/退货', '移库与调拨', '其他出入/报废', '盘点扫码录入', '条码现场作业', '容器装拆转箱', '万能扫码解析', '现存量与履历'];
  for (const label of expected) {
    assert(await page.getByRole('button', { name: new RegExp(label) }).count() >= 1, `首页缺少菜单入口「${label}」`);
  }
  assert((await page.locator('[data-testid="pda-online-indicator"]').innerText()).includes('在线'), '在线状态指示未显示“在线”');
  await shot(page, 'p13-01-home-menu');
  await page.getByRole('button', { name: '退出登录' }).click();
  await page.waitForURL(/\/login$/, { timeout: 10000 });
  await page.getByRole('button', { name: '登录 PDA 终端' }).waitFor({ timeout: 8000 });
});

// 2. PDA 现场生成批号码
let uiGeneratedBarcode = null;
await runTest('02 条码生成（选择 UI-PD 物料并生成批号码）', async (page) => {
  const lotNo = unique('PDGEN');
  await page.goto(`${PDA_BASE}/work/barcode`);
  await selectByValueRetry(page, '选择物料', base.material.id);
  await page.locator('input[placeholder="LOT-01"]').fill(lotNo);
  const nums = page.locator('input[type="number"]');
  await nums.nth(0).fill('4');
  await nums.nth(1).fill('4');
  await page.getByRole('button', { name: '确认生成条码' }).click();
  await waitSubmitSuccess(page);
  const rows = await getBarcodeRows(lotNo);
  assert(rows.length === 1, `按批次 ${lotNo} 未查询到唯一生成条码，实际 ${rows.length} 条`);
  uiGeneratedBarcode = rows[0];
  assert(rows[0].materialCode === MAT_CODE && rows[0].lotNo === lotNo, `生成条码内容不符: ${JSON.stringify(rows[0]).slice(0, 400)}`);
  assert(['created', 'Created'].includes(rows[0].flowStatus), `生成条码初始状态异常: ${rows[0].flowStatus}`);
  await shot(page, 'p13-02-barcode-generated');
});

// 3. 万能扫码解析
await runTest('03 万能扫码解析（条码/库位/物料）', async (page) => {
  if (!uiGeneratedBarcode) {
    const generated = await generateLotBarcode(base.material, 2, unique('PDSCAN'));
    uiGeneratedBarcode = { code: generated.code, lotNo: generated.lotNo };
  }
  await page.goto(`${PDA_BASE}/scan`);
  await scan(page, uiGeneratedBarcode.code);
  await waitScanFeedback(page, '识别成功：批号码');
  await page.getByText('条码信息', { exact: true }).waitFor({ timeout: 6000 });
  await page.getByText(MAT_CODE, { exact: false }).first().waitFor({ timeout: 6000 });

  await scan(page, LOC1_CODE);
  await waitScanFeedback(page, '识别成功：库位编码');
  await page.getByText('库位信息', { exact: true }).waitFor({ timeout: 6000 });

  await scan(page, MAT_CODE);
  await waitScanFeedback(page, '识别成功：物料编码');
  await page.getByText('物料档案', { exact: true }).waitFor({ timeout: 6000 });
  await shot(page, 'p13-03-scan-resolve');
});

// 4. 采购入库 PDA 扫码
await runTest('04 采购入库扫码（采购订单 -> 采购入库）', async (page) => {
  const qty = 3;
  const po = await createPurchaseOrder({ mat: base.material, wh: base.warehouse, loc: base.loc1, qty });
  const generated = await generateLotBarcode(base.material, qty, unique('PDPUR'));
  const before = await qtyAt(generated.lotNo, LOC1_CODE);

  await page.goto(`${PDA_BASE}/work/purchase`);
  await page.getByRole('button', { name: 'pur_order' }).click();
  await page.getByRole('button', { name: '刷新' }).click();
  const docButton = page.locator('button').filter({ hasText: po.doc_no }).first();
  try {
    await docButton.waitFor({ timeout: 5000 });
  } catch {
    throw new Error(`待办列表未显示采购订单 ${po.doc_no}（页面显示“暂无待处理单据”；接口实际返回 data.items 分页对象，前端按数组解析）`);
  }
  await docButton.click();
  await selectByValueRetry(page, '入库/收货仓库', base.warehouse.id);
  await selectByValueRetry(page, '目标库位', base.loc1.id);
  await scan(page, generated.code);
  await waitScanFeedback(page, '已加入 1 条明细');
  await page.getByRole('button', { name: '一次性提交作业' }).click();
  await waitSubmitSuccess(page);
  const after = await qtyAt(generated.lotNo, LOC1_CODE);
  assert(after - before === qty, `采购入库库存增量应为 ${qty}，实际 before=${before}, after=${after}`);
  const bc = await getPdaBarcode(generated.code);
  assert(bc.barcode.flowStatus === 'in_stock', `入库后条码状态应为 in_stock，实际 ${bc.barcode.flowStatus}`);
  await shot(page, 'p13-04-purchase-submit');
});

// 5. 销售订单直发扫码出库
await runTest('05 销售出库扫码（销售订单直发）', async (page) => {
  const qty = 2;
  const stock = await createBarcodeStock({ mat: base.material, wh: base.warehouse, loc: base.loc1, qty, lotNo: unique('PDSAL') });
  const so = await createSalesOrder({ mat: base.material, wh: base.warehouse, loc: base.loc1, qty });
  const before = await qtyAt(stock.lotNo, LOC1_CODE);

  await page.goto(`${PDA_BASE}/work/sales`);
  const docButton = page.locator('button').filter({ hasText: so.doc_no }).first();
  try {
    await docButton.waitFor({ timeout: 5000 });
  } catch {
    throw new Error(`待办列表未显示销售订单 ${so.doc_no}（页面显示“暂无待处理单据”；接口实际返回 data.items 分页对象，前端按数组解析）`);
  }
  await docButton.click();
  await selectByValueRetry(page, '发货仓库', base.warehouse.id);
  await selectByValueRetry(page, '发货库位', base.loc1.id);
  await scan(page, stock.barcode.code);
  await waitScanFeedback(page, '已加入 1 条明细');
  await page.getByRole('button', { name: '一次性提交发货' }).click();
  await waitSubmitSuccess(page);
  const after = await qtyAt(stock.lotNo, LOC1_CODE);
  assert(before - after === qty, `销售出库库存减少应为 ${qty}，实际 before=${before}, after=${after}`);
  const bc = await getPdaBarcode(stock.barcode.code);
  assert(['issued', 'shipped', 'out_of_stock'].includes(bc.barcode.flowStatus), `出库后条码状态异常: ${bc.barcode.flowStatus}`);
  await shot(page, 'p13-05-sales-submit');
});

// 6. 同仓移库扫码
await runTest('06 同仓移库扫码（库位1 -> 库位2）', async (page) => {
  const qty = 2;
  const stock = await createBarcodeStock({ mat: base.material, wh: base.warehouse, loc: base.loc1, qty, lotNo: unique('PDMOV') });
  const before1 = await qtyAt(stock.lotNo, LOC1_CODE);
  const before2 = await qtyAt(stock.lotNo, LOC2_CODE);

  await page.goto(`${PDA_BASE}/work/move`);
  await scan(page, stock.barcode.code);
  await waitScanFeedback(page, '已加入 1 条明细');
  await scan(page, LOC2_CODE);
  await waitScanFeedback(page, '已设置目标库位');
  await page.getByRole('button', { name: '确认同仓移库' }).click();
  await waitSubmitSuccess(page);
  const after1 = await qtyAt(stock.lotNo, LOC1_CODE);
  const after2 = await qtyAt(stock.lotNo, LOC2_CODE);
  assert(before1 - after1 === qty && after2 - before2 === qty, `移库库存变化异常: bin1 ${before1}->${after1}, bin2 ${before2}->${after2}`);
  const bc = await getPdaBarcode(stock.barcode.code);
  assert(bc.barcode.locationCode === LOC2_CODE, `移库后条码库位应为 ${LOC2_CODE}，实际 ${bc.barcode.locationCode}`);
  await shot(page, 'p13-06-move-submit');
});

// 7. 无源其他入库扫码
await runTest('07 无源其他入库扫码（生成态条码入库）', async (page) => {
  const qty = 2;
  const generated = await generateLotBarcode(base.material, qty, unique('PDOIN'));
  const before = await qtyAt(generated.lotNo, LOC1_CODE);

  await page.goto(`${PDA_BASE}/work/other`);
  await selectByValueRetry(page, '入库仓库', base.warehouse.id);
  await selectByValueRetry(page, '入库库位', base.loc1.id);
  await scan(page, generated.code);
  await waitScanFeedback(page, '已加入 1 条明细');
  await page.getByRole('button', { name: '提交其他入库' }).click();
  try {
    await waitSubmitSuccess(page, 9000);
  } catch (err) {
    const errText = await page.locator('[role="alert"]').allInnerTexts().catch(() => []);
    throw new Error(`无源其他入库未提交成功；页面错误=${errText.join(' | ') || '无'}；原始等待错误=${err.message}`);
  }
  const after = await qtyAt(generated.lotNo, LOC1_CODE);
  assert(after - before === qty, `其他入库库存增量应为 ${qty}，实际 before=${before}, after=${after}`);
  const bc = await getPdaBarcode(generated.code);
  assert(bc.barcode.flowStatus === 'in_stock' && bc.barcode.locationCode === LOC1_CODE, `其他入库后条码状态/库位异常: ${bc.barcode.flowStatus}/${bc.barcode.locationCode}`);
  await shot(page, 'p13-07-other-in-submit');
});

// 8. 盘点扫码录入并生成差异单
await runTest('08 盘点作业（实盘差异生成差异单）', async (page) => {
  const qty = 5;
  const countedQty = qty - 1;
  // 盘点计划按仓库快照全量行；使用每次运行专属的隔离仓，避免受其他 PDA 测试库存行影响。
  const stkArea = await createIsolatedWarehouseWithLocation('PDSTKWH');
  const stock = await createBarcodeStock({ mat: base.material, wh: stkArea.warehouse, loc: stkArea.location, qty, lotNo: unique('PDSTK') });
  const plan = await createStocktakePlan(stkArea.warehouse);
  const planLine = (plan.lines ?? []).find((line) => line.material_id === base.material.id && line.lot_no === stock.lotNo);
  assert(planLine, `盘点计划 ${plan.doc_no} 未生成 UI-PD 快照行`);

  await page.goto(`${PDA_BASE}/work/stocktake`);
  const docButton = page.locator('button').filter({ hasText: plan.doc_no }).first();
  try {
    await docButton.waitFor({ timeout: 5000 });
  } catch {
    throw new Error(`待办列表未显示盘点计划 ${plan.doc_no}（页面显示“暂无待处理单据”；接口实际返回 data.items 分页对象，前端按数组解析）`);
  }
  await docButton.click();
  const input = page.getByLabel(`行 ${planLine.sort} 初盘数`, { exact: true });
  await input.waitFor({ timeout: 8000 });
  await scan(page, stock.barcode.code);
  await waitScanFeedback(page, `已定位行 #${planLine.sort}`);
  await input.fill(String(countedQty));
  await page.getByRole('button', { name: '提交盘点并生成差异单' }).click();
  await waitSubmitSuccess(page);

  // PDA 提交盘点只生成差异单草稿；按既有盘点业务流程，差异单填原因/审核后生成调整单，执行调整单才改变库存。
  const diffs = await queryPage('stk_diff', { keyword: plan.doc_no, pageSize: 20 }).catch(() => ({ items: [] }));
  const diffHead = (diffs.items ?? []).find((it) => it.source_doc_no === plan.doc_no) ?? (diffs.items ?? [])[0];
  assert(diffHead, `未查询到盘点差异单（计划 ${plan.doc_no}）`);
  const diffDetail = await getRecord('stk_diff', diffHead.id);
  const diffLine = (diffDetail.lines ?? []).find((line) => line.material_id === base.material.id && line.lot_no === stock.lotNo);
  assert(diffLine, `差异单 ${diffDetail.doc_no} 缺少 UI-PD 盘点行`);
  assert(Number(diffLine.diff_qty) === countedQty - qty, `差异数量应为 ${countedQty - qty}，实际 ${diffLine.diff_qty}`);

  for (const line of diffDetail.lines ?? []) {
    if ((line.diff_type === 'loss' || line.diff_type === 'gain') && !line.diff_reason) {
      line.diff_reason = 'PDA实盘差异';
    }
  }
  await updateRecord('stk_diff', diffDetail.id, diffDetail);
  await executeActionOrThrow('stk_diff', diffDetail.id, 'confirm');
  await executeActionOrThrow('stk_diff', diffDetail.id, 'audit');
  const auditedDiff = await getRecord('stk_diff', diffDetail.id);
  assert(auditedDiff.adjust_doc_id, `差异单 ${diffDetail.doc_no} 审核后未生成盘点调整单`);
  await executeActionOrThrow('stk_adjust', auditedDiff.adjust_doc_id, 'execute');
  const adjustDetail = await getRecord('stk_adjust', auditedDiff.adjust_doc_id);
  assert(Number(adjustDetail.progress) === 2, `盘点调整单未执行完成，progress=${adjustDetail.progress}`);

  const after = await qtyAt(stock.lotNo, stkArea.location.code);
  assert(after === countedQty, `盘点调整后库存应为 ${countedQty}，实际 ${after}`);
  await shot(page, 'p13-08-stocktake-submit');
});

// 9. 容器装箱扫码
await runTest('09 容器装箱扫码', async (page) => {
  const qty = 2;
  const stock = await createBarcodeStock({ mat: base.material, wh: base.warehouse, loc: base.loc1, qty, lotNo: unique('PDBOX') });
  const container = await generateContainer(base.containerType);

  await page.goto(`${PDA_BASE}/work/container`);
  await scan(page, container.code);
  await waitScanFeedback(page, `已锁定容器 ${container.code}`);
  await scan(page, stock.barcode.code);
  await waitScanFeedback(page, `已加入对象 ${stock.barcode.code}`);
  await page.getByRole('button', { name: '确认装箱' }).click();
  await waitSubmitSuccess(page);
  const detail = await getPdaContainer(container.code);
  assert(detail.container.totalBarcodeCount === 1 && detail.items.some((it) => it.code === stock.barcode.code), `容器内容物异常: ${JSON.stringify(detail.container).slice(0, 500)}`);
  const bc = await getPdaBarcode(stock.barcode.code);
  assert(bc.barcode.containerCode === container.code, `条码未绑定容器 ${container.code}，实际 ${bc.barcode.containerCode}`);
  await shot(page, 'p13-09-container-pack');
});

// 10. 幂等/弱网：服务端已成功但客户端断网，查询结果恢复且不重复提交
await runTest('10 幂等与弱网恢复（pack 请求已执行但客户端断连）', async (page, context) => {
  const qty = 1;
  const stock = await createBarcodeStock({ mat: base.material, wh: base.warehouse, loc: base.loc1, qty, lotNo: unique('PDIDM') });
  const container = await generateContainer(base.containerType);
  let postCount = 0;
  let intercepted = false;
  await context.route('**/api/v1/pda/containers/*/pack', async (route) => {
    if (!intercepted && route.request().method() === 'POST') {
      intercepted = true;
      postCount += 1;
      await route.fetch(); // 让服务端完整执行成功
      await route.abort(); // 再对浏览器表现为网络中断，制造“结果未知”
      return;
    }
    if (route.request().method() === 'POST') postCount += 1;
    await route.continue();
  });

  await page.goto(`${PDA_BASE}/work/container`);
  await scan(page, container.code);
  await waitScanFeedback(page, `已锁定容器 ${container.code}`);
  await scan(page, stock.barcode.code);
  await waitScanFeedback(page, `已加入对象 ${stock.barcode.code}`);
  await page.getByRole('button', { name: '确认装箱' }).click();
  await page.getByText('请求超时或网络中断', { exact: false }).waitFor({ timeout: 10000 });
  assert(await page.getByRole('button', { name: '待确认（已锁定）' }).isDisabled(), '弱网待确认时提交按钮未锁定');
  // 点击顶部全局横幅中的查询按钮，验证全局查询成功也会同步恢复作业页 footer 状态。
  await page.getByRole('button', { name: '查询提交结果' }).first().click();
  await page.getByText('作业提交成功（来自超时结果查询）', { exact: false }).waitFor({ timeout: 10000 });
  const detail = await getPdaContainer(container.code);
  assert(detail.container.totalBarcodeCount === 1, `恢复查询后容器应只有 1 条内容物，实际 ${detail.container.totalBarcodeCount}`);
  assert(postCount === 1, `客户端不得自动重发，POST 次数应为 1，实际 ${postCount}`);
  await shot(page, 'p13-10-idempotency-recovered');
});

// 11. 现存量查询与条码履历
await runTest('11 现存量查询/扫码追溯履历', async (page) => {
  const qty = 3;
  const stock = await createBarcodeStock({ mat: base.material, wh: base.warehouse, loc: base.loc1, qty, lotNo: unique('PDQRY') });

  await page.goto(`${PDA_BASE}/query/inventory`);
  await scan(page, stock.lotNo);
  await page.getByText(MAT_CODE, { exact: false }).first().waitFor({ timeout: 9000 });
  await page.getByText(`批次 ${stock.lotNo}`, { exact: false }).first().waitFor({ timeout: 9000 });
  await page.getByText(`现存 ${qty}`, { exact: false }).first().waitFor({ timeout: 9000 });
  await shot(page, 'p13-11-inventory-balance');

  await page.getByRole('button', { name: '条码履历追溯' }).click();
  await scan(page, stock.barcode.code);
  await page.getByText(`已查询条码 ${stock.barcode.code}`, { exact: false }).waitFor({ timeout: 9000 });
  await page.getByText('操作履历明细', { exact: false }).waitFor({ timeout: 9000 });
  await page.getByText('in_stock', { exact: false }).first().waitFor({ timeout: 9000 });
  await shot(page, 'p13-11-barcode-trace');
});

// 12. 离线禁止提交/截图证据
await runTest('12 离线提示与禁止提交', async (page, context) => {
  await page.goto(`${PDA_BASE}/work/container`);
  await page.getByRole('button', { name: '确认装箱' }).waitFor({ timeout: 8000 });
  await context.setOffline(true);
  await page.locator('[data-testid="pda-offline-banner"]').waitFor({ timeout: 8000 });
  const offlineText = await page.locator('[data-testid="pda-offline-banner"]').innerText();
  assert(offlineText.includes('当前处于离线状态，不能提交作业'), `离线提示不正确: ${offlineText}`);
  const indicator = await page.locator('[data-testid="pda-online-indicator"]').innerText();
  assert(indicator.includes('离线'), `在线指示未切换离线: ${indicator}`);
  const btn = page.getByRole('button', { name: '离线状态禁止提交' });
  await btn.waitFor({ timeout: 8000 });
  assert(await btn.isDisabled(), '离线状态下提交按钮未禁用');
  await page.getByLabel('扫码输入（支持扫码枪回车 / DataWedge / 手输）').fill('OFFLINE-NOT-SUBMIT');
  assert((await page.getByLabel('扫码输入（支持扫码枪回车 / DataWedge / 手输）').inputValue()) === 'OFFLINE-NOT-SUBMIT', '离线输入内容未保留在输入框');
  await shot(page, 'p13-12-offline-blocked');
  await context.setOffline(false);
  await page.locator('[data-testid="pda-online-indicator"]').filter({ hasText: '在线' }).waitFor({ timeout: 8000 });
});

const passed = results.filter((r) => r.pass).length;
const failed = results.length - passed;
console.log(`\nRESULT: ${passed}/${results.length} passed`);
if (failed > 0) {
  console.log('\nFAILED ITEMS:');
  for (const r of results.filter((x) => !x.pass)) {
    console.log(`- ${r.name}: ${r.extra}`);
  }
}
if (defectNotes.size > 0) {
  console.log('\nCONFIRMED PRODUCT DEFECTS / BLOCKERS:');
  for (const note of defectNotes) console.log(`- ${note}`);
}
console.log('\nSCREENSHOTS: shots/p13-*.png');

await browser.close();
process.exitCode = failed > 0 ? 1 : 0;

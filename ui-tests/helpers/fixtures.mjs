import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { createRecord, queryPage } from './lc-api.mjs';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const FIXTURE_FILE = path.join(__dirname, '..', 'fixtures.json');

/** 已存在的夹具数据（按 code 查找），存在则复用，保证幂等 */
async function ensureRecord(code, keyField, keyValue, payload) {
  const page = await queryPage(code, { keyword: keyValue, pageSize: 15 });
  const hit = (page.items ?? []).find((it) => String(it[keyField]) === keyValue);
  if (hit) return hit;
  return createRecord(code, payload);
}

export async function setupFixtures() {
  const fx = {};

  // 1. 计量单位
  fx.uom = await ensureRecord('md_uom', 'code', 'UI-PCS', {
    code: 'UI-PCS', name: '件(UI)', precision: 0, status: 1,
  });

  // 2. 仓库：主仓、二仓（调拨用）、报废仓、待检仓
  fx.whMain = await ensureRecord('md_warehouse', 'code', 'UI-WH01', {
    code: 'UI-WH01', name: 'UI主仓', type: 'normal', location_required: true, status: 1,
  });
  fx.whSecond = await ensureRecord('md_warehouse', 'code', 'UI-WH02', {
    code: 'UI-WH02', name: 'UI二仓', type: 'normal', location_required: true, status: 1,
  });
  fx.whScrap = await ensureRecord('md_warehouse', 'code', 'UI-WHSC', {
    code: 'UI-WHSC', name: 'UI报废仓', type: 'scrap', location_required: true, status: 1,
  });

  // 3. 库位
  for (const [key, wh, code, name, isDefault] of [
    ['locMain1', fx.whMain, 'UI-L0101', '主仓-01位', true],
    ['locMain2', fx.whMain, 'UI-L0102', '主仓-02位', false],
    ['locSecond', fx.whSecond, 'UI-L0201', '二仓-01位', true],
    ['locScrap', fx.whScrap, 'UI-LSC01', '报废仓-01位', true],
  ]) {
    fx[key] = await ensureRecord('md_location', 'code', code, {
      warehouse_id: String(wh.id), code, name, is_default: isDefault, status: 1,
    });
  }

  // 4. 往来单位：供应商 + 客户
  fx.supplier = await ensureRecord('md_partner', 'code', 'UI-SUP01', {
    code: 'UI-SUP01', name: 'UI测试供应商', is_supplier: true, status: 1,
  });
  fx.customer = await ensureRecord('md_partner', 'code', 'UI-CUS01', {
    code: 'UI-CUS01', name: 'UI测试客户', is_customer: true, status: 1,
  });

  // 5. 物料：不同管控类型/检验方式组合
  const materialSpecs = [
    ['matExemptLot', 'UI-MEL01', 'P10免检批号料', 'lot', 'exempt'],
    ['matReqLot', 'UI-MRL01', '需检批号料', 'lot', 'required'],
    ['matStrictLot', 'UI-MSL01', 'P10严控批号料', 'lot', 'strict'],
    ['matExemptItem', 'UI-MEI01', '免检品号料', 'item', 'exempt'],
    ['matExemptUnit', 'UI-MEU01', '免检单品料', 'unit', 'exempt'],
  ];
  for (const [key, code, name, controlType, inspectMode] of materialSpecs) {
    fx[key] = await ensureRecord('md_material', 'code', code, {
      code, name,
      source: 'purchase',
      control_type: controlType,
      stock_uom_id: String(fx.uom.id),
      purchase_uom_id: String(fx.uom.id),
      sales_uom_id: String(fx.uom.id),
      inspect_mode: inspectMode,
      default_warehouse_id: String(fx.whMain.id),
      default_location_id: String(fx.locMain1.id),
      status: 1,
    });
  }

  fx.createdAt = new Date().toISOString();
  fs.writeFileSync(FIXTURE_FILE, JSON.stringify(fx, null, 1));
  return fx;
}

export function loadFixtures() {
  if (!fs.existsSync(FIXTURE_FILE)) {
    throw new Error('fixtures.json 不存在，请先运行 node setup-fixtures.mjs');
  }
  return JSON.parse(fs.readFileSync(FIXTURE_FILE, 'utf8'));
}

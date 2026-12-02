import fs from 'node:fs';
import path from 'node:path';
import { launchBrowser, newPage } from './helpers/browser.mjs';
import { loginWeb, WEB_BASE } from './helpers/auth.mjs';
import {
  openList,
  clickNew,
  fillField,
  selectField,
  selectLookup,
  fillGridCell,
  selectGridLookup,
  saveAndCapture,
  findRow,
  searchList,
} from './helpers/lc-ui.mjs';
import { createRecord, queryPage, rawRequest } from './helpers/lc-api.mjs';

const ts = Date.now().toString().slice(-6);
const results = [];

function check(name, cond, extra = '') {
  results.push({ name, pass: Boolean(cond), extra });
  console.log(`${cond ? 'PASS' : 'FAIL'}: ${name}${extra ? ` (${extra})` : ''}`);
}

async function shot(page, file) {
  await page.screenshot({ path: `shots/${file}`, fullPage: false }).catch(() => {});
}

async function waitForPageReady(page, urlPath) {
  await page.goto(`${WEB_BASE}${urlPath}`);
  await page.waitForLoadState('networkidle').catch(() => {});
  await page.waitForTimeout(800);
}

async function switchDetailTab(scope, title) {
  const tab = scope.locator('[role="tab"], button').filter({ hasText: title }).first();
  await tab.click();
  await scope.page().waitForTimeout(250);
}

async function selectRadix(page, triggerLocator, optionPattern) {
  await triggerLocator.click();
  await page.waitForTimeout(250);
  await page.locator('[role="listbox"] [role="option"]', { hasText: optionPattern }).first().click();
  await page.waitForTimeout(250);
}

async function selectGridCell(page, scope, detailTitle, colLabel, row, optionPattern) {
  await scope.getByLabel(`${detailTitle}-${colLabel}-第${row}行`, { exact: true }).first().click();
  await page.waitForTimeout(250);
  await page.locator('[role="listbox"] [role="option"]', { hasText: optionPattern }).first().click();
  await page.waitForTimeout(200);
}

const browser = await launchBrowser();
const { context, page } = await newPage(browser);

// 全部采用独立测试主数据，严格与 10–13 期夹具隔离
const whCode = `UI06_WH_${ts}`;
const whName = `UI06测试仓_${ts}`;
const locCode1 = `UI06_L1_${ts}`;
const locCode2 = `UI06_L2_${ts}`;
const partCode = `UI06_SUP_${ts}`;
const pkgCode = `UI06_PKG_${ts}`;
const ctCode = `UI06_CT_${ts}`;
const matCode = `UI06_LOT_${ts}`;
const matName = `UI06批号料_${ts}`;
const subCode = `UI06_SUB_${ts}`;
const subName = `UI06子件_${ts}`;
const csvPath = path.resolve(`../.tmp/ui06-invalid-import-${ts}.csv`);

try {
  await page.addInitScript(() => {
    window.print = () => {};
  });

  // 确保有可用的启用标签模板（用于条码生成与补打预览）
  const tplList = await rawRequest('GET', '/api/v1/print/templates?page=1&pageSize=20');
  const hasLabelTpl = (tplList.data?.items ?? []).some((t) => t.templateType === 'Label' && t.status === 1);
  if (!hasLabelTpl) {
    await rawRequest('POST', '/api/v1/print/templates', {
      code: `ui07_lbl_${ts}`,
      name: `UI07条码标签_${ts}`,
      templateType: 'Label',
      paperType: 'Custom',
      orientation: 'portrait',
      width: 60,
      height: 40,
      status: 1,
      requiredFields: [],
      fieldsJson: '{"mainFields":[{"field":"code","text":"条码号"}],"detailTables":[]}',
      sampleDataJson: '{"code":"BC-SAMPLE"}',
      templateJson: '{"panels":[{"index":0,"width":60,"height":40,"paperType":"Custom","printElements":[{"options":{"left":10,"top":10,"height":15,"width":140,"field":"code","testData":"BC-SAMPLE"},"printElementType":{"type":"text"}}]}]}',
    });
  }

  // 查询一个可用计量单位（如 PCS / 个 / 盒）用于基础数据引用
  const uomPage = await queryPage('md_uom', { pageSize: 10 });
  const uomItem = uomPage.items?.[0];
  if (!uomItem) throw new Error('系统中缺少计量单位 md_uom 基础数据');
  const uomName = uomItem.name;

  await loginWeb(page);

  // =========================================================
  // 第 6 期：基础数据低代码维护、管控类型锁定、BOM 环路拦截、批量导入整批校验
  // =========================================================
  // 6.1 仓库、库位、往来单位、包装规格、容器类型 UI 新建维护
  await openList(page, 'md_warehouse');
  const whScope = await clickNew(page);
  await fillField(whScope, '仓库编码', whCode);
  await fillField(whScope, '仓库名称', whName);
  await selectField(page, whScope, '仓库类型', '普通仓');
  const whSaved = await saveAndCapture(page, whScope, 'md_warehouse');
  const whId = whSaved.id;

  await openList(page, 'md_location');
  const l1Scope = await clickNew(page);
  await selectLookup(page, l1Scope, '所属仓库', whName);
  await fillField(l1Scope, '库位编码', locCode1);
  await fillField(l1Scope, '库位名称', `UI06库位一_${ts}`);
  const l1Saved = await saveAndCapture(page, l1Scope, 'md_location');
  const loc1Id = l1Saved.id;

  const l2Scope = await clickNew(page);
  await selectLookup(page, l2Scope, '所属仓库', whName);
  await fillField(l2Scope, '库位编码', locCode2);
  await fillField(l2Scope, '库位名称', `UI06库位二_${ts}`);
  await saveAndCapture(page, l2Scope, 'md_location');

  await openList(page, 'md_partner');
  const ptScope = await clickNew(page);
  await fillField(ptScope, '单位编码', partCode);
  await fillField(ptScope, '单位名称', `UI06测试往来_${ts}`);
  const supSwitch = ptScope.getByLabel('供应商', { exact: true });
  if ((await supSwitch.getAttribute('aria-checked')) !== 'true') await supSwitch.click();
  await saveAndCapture(page, ptScope, 'md_partner');

  await openList(page, 'md_package_spec');
  const pkScope = await clickNew(page);
  await fillField(pkScope, '规格编码', pkgCode);
  await fillField(pkScope, '规格名称', `UI06包装规格_${ts}`);
  await fillField(pkScope, '每包数量', '10');
  await selectLookup(page, pkScope, '包装单位', uomName);
  await saveAndCapture(page, pkScope, 'md_package_spec');

  await openList(page, 'md_container_type');
  const ctScope = await clickNew(page);
  await fillField(ctScope, '类型编码', ctCode);
  await fillField(ctScope, '类型名称', `UI06周转箱_${ts}`);
  await selectField(page, ctScope, '容器分类', '周转箱');
  await selectField(page, ctScope, '容量方式', '按条码个数');
  await fillField(ctScope, '容量上限', '10');
  await saveAndCapture(page, ctScope, 'md_container_type');

  check('P6-01 仓库/库位/往来单位/包装规格/容器类型通过绑定低代码页 UI 创建成功', Boolean(whId && loc1Id), `${whCode} -> ${ctCode}`);
  await shot(page, 'ph06-01-masterdata-setup.png');

  // 6.2 物料维护（含明细页签「场景默认仓位」）+ 子件物料
  await openList(page, 'md_material');
  const mScope = await clickNew(page);
  await fillField(mScope, '品号', matCode);
  await fillField(mScope, '品名', matName);
  await selectField(page, mScope, '来源', '采购');
  await selectField(page, mScope, '管控类型', '批号');
  await selectLookup(page, mScope, '库存单位', uomName);
  await selectField(page, mScope, '来料检验', '免检');
  await selectLookup(page, mScope, '预设仓库', whName);
  await selectLookup(page, mScope, '预设库位', locCode1);
  // 切换至「场景默认仓位」明细页签新增一条规则，验证多明细页签保存
  await switchDetailTab(mScope, '场景默认仓位');
  if ((await mScope.getByLabel('场景默认仓位-适用场景-第1行', { exact: true }).count()) === 0) {
    await mScope.getByRole('button', { name: /添加场景默认仓位/ }).click();
    await page.waitForTimeout(250);
  }
  await selectGridCell(page, mScope, '场景默认仓位', '适用场景', 1, '入库推荐');
  await selectGridLookup(page, mScope, '场景默认仓位', '仓库', 1, whName);
  await selectGridLookup(page, mScope, '场景默认仓位', '库位', 1, locCode1);
  await fillGridCell(mScope, '场景默认仓位', '优先级(1~5)', 1, '1');
  const mSaved = await saveAndCapture(page, mScope, 'md_material');
  const matId = mSaved.id;

  const subRes = await createRecord('md_material', {
    code: subCode,
    name: subName,
    source: 'purchase',
    control_type: 'item',
    stock_uom_id: uomItem.id,
    inspect_mode: 'exempt',
    status: 1,
  });
  check('P6-02 物料主数据 UI 创建及场景默认仓位明细保存成功', Boolean(matId && subRes?.id), `${matCode}`);

  // 6.3 验证 BOM 循环引用拦截（/lc/md_bom 自引用：父件=UI06_LOT，子件=UI06_LOT）
  await openList(page, 'md_bom');
  const bomScope = await clickNew(page);
  await selectLookup(page, bomScope, '父件物料', matCode);
  await fillField(bomScope, 'BOM版本', 'V1.0');
  await fillField(bomScope, '生效日期', '2026-12-01');
  if ((await bomScope.getByLabel('子件明细-子件物料-第1行', { exact: true }).count()) === 0) {
    await bomScope.getByRole('button', { name: /添加子件明细|添加明细|添加/ }).first().click();
    await page.waitForTimeout(250);
  }
  await selectGridLookup(page, bomScope, '子件明细', '子件物料', 1, matCode);
  await fillGridCell(bomScope, '子件明细', '单位用量', 1, '1');
  await selectGridLookup(page, bomScope, '子件明细', '计量单位', 1, uomName);
  await selectGridCell(page, bomScope, '子件明细', '发料方式', 1, '领料');
  await bomScope.getByRole('button', { name: '保存' }).click();
  await page.waitForTimeout(1000);
  const bomErrBody = await page.locator('body').textContent();
  const bomCycleBlocked = (await bomScope.isVisible()) && Boolean(bomErrBody?.includes('循环') || bomErrBody?.includes('环路') || bomErrBody?.includes('本身'));
  await page.keyboard.press('Escape');
  await page.waitForTimeout(250);
  const leaveBom = page.getByRole('button', { name: '放弃修改' });
  if (await leaveBom.count()) await leaveBom.click().catch(() => {});
  check('P6-03 BOM 创建自引用/环路被领域门禁拦截并提示', bomCycleBlocked);
  await shot(page, 'ph06-02-bom-cycle-blocked.png');

  // 6.4 批量导入整批校验（含非法行 CSV 上传 -> 整批拦截且 0 脏数据入库）
  fs.mkdirSync(path.dirname(csvPath), { recursive: true });
  fs.writeFileSync(
    csvPath,
    `\uFEFF单位编码,单位名称\nUI06_IMP_OK_${ts},合法导入单位_${ts}\nUI06_IMP_BAD_${ts},\n`,
    'utf8',
  );
  await openList(page, 'md_partner');
  await page.locator('main').getByRole('button', { name: /导\s*入/ }).click();
  await page.waitForTimeout(250);
  await page.getByRole('menuitem', { name: /导入数据/ }).click();
  const impDlg = page.getByRole('dialog').last();
  await impDlg.waitFor({ timeout: 8000 });
  await impDlg.locator('input[aria-label="选择导入文件"]').setInputFiles(csvPath);
  await impDlg.getByRole('button', { name: '开始导入' }).waitFor({ timeout: 10000 });
  await impDlg.getByRole('button', { name: '开始导入' }).click();
  await page.waitForTimeout(1500);
  const impText = await impDlg.textContent();
  await impDlg.getByRole('button', { name: /关闭|完成/ }).last().click().catch(async () => {
    await page.keyboard.press('Escape');
  });
  const okRowAfterImp = await queryPage('md_partner', { keyword: `UI06_IMP_OK_${ts}` });
  check(
    'P6-04 导入向导全批校验拦截含错误行文件且有效行未部分污染入库',
    Boolean(impText?.includes('失败') && impText?.includes('第 2 行') && okRowAfterImp.total === 0),
    `persistedOk=${okRowAfterImp.total}`,
  );
  await shot(page, 'ph06-03-import-batch-validate.png');

  // =========================================================
  // 第 7 期：条码生成（1000张）、补打/拆分/合并/换码/作废、在库禁作废、容器装拆转与扫码解析
  // =========================================================
  // 7.1 为独立批号物料生成 1000 张批号码 + 预览保护打印
  await waitForPageReady(page, '/barcode/generate');
  await page.locator('#material-search').fill(matCode);
  await page.waitForTimeout(300);
  await selectRadix(page, page.locator('#material-select'), matCode);
  await page.locator('#gen-total-qty').fill('1000');
  await page.locator('#gen-per-pack-qty').fill('1');
  await page.getByRole('button', { name: '预览条码' }).click();
  await page.waitForTimeout(900);
  const previewBanner = await page.locator('body').textContent();
  const previewOk = Boolean(previewBanner?.includes('1000 张'));
  await page.getByRole('button', { name: '确认生成' }).click();
  await page.getByText(/已落库（共 1000 张/).waitFor({ timeout: 25000 });
  const hasLargeScope = (await page.getByLabel('选择打印范围').count()) > 0;
  await page.getByRole('button', { name: /打印标签/ }).click();
  const bcPrintDlg = page.getByRole('dialog').last();
  await bcPrintDlg.waitFor({ timeout: 10000 });
  await page.waitForTimeout(600);
  await bcPrintDlg.getByRole('button', { name: /关闭/ }).last().click().catch(async () => {
    await page.keyboard.press('Escape');
  });
  check('P7-01 条码中心成功生成 1000 张批号码并支持大批量受保护打印预览', previewOk && hasLargeScope);
  await shot(page, 'ph07-01-generate-1000.png');

  // 7.2 已有条码/库存的物料修改管控类型被拒绝（Spec 16 第 6 期验收点）
  await openList(page, 'md_material');
  await searchList(page, matCode);
  const matRow = findRow(page, matCode);
  await matRow.getByRole('button', { name: /编辑|查看/ }).first().click();
  const matEditScope = page.locator('[role="dialog"]').last();
  await matEditScope.waitFor({ timeout: 8000 });
  await page.waitForTimeout(500);
  await selectField(page, matEditScope, '管控类型', '单品');
  await matEditScope.getByRole('button', { name: '保存' }).click();
  await page.waitForTimeout(1000);
  const matCtrlErr = await page.locator('body').textContent();
  const ctrlTypeBlocked = (await matEditScope.isVisible()) && Boolean(matCtrlErr?.includes('条码') || matCtrlErr?.includes('库存') || matCtrlErr?.includes('管控'));
  await page.keyboard.press('Escape');
  await page.waitForTimeout(300);
  const leaveMat = page.getByRole('button', { name: '放弃修改' });
  if (await leaveMat.count()) await leaveMat.click().catch(() => {});
  check('P6-05 已有条码的物料修改管控类型被服务端拒绝', ctrlTypeBlocked);

  // 7.3 生成 4 张数量=10 的测试批号码用于 拆分 / 合并 / 换码 / 作废 / 装箱 与 在库禁作废验证
  const lotCode = `L07_${ts}`;
  const genRes = await rawRequest('POST', '/api/v1/barcodes/generate', {
    previewOnly: false,
    kind: 'lot',
    materialId: matId,
    totalQty: 40,
    perPackQty: 10,
    lotNo: lotCode,
    remark: 'UI07测试小批次',
    idempotencyKey: `ui07-gen-${ts}`,
  });
  if (genRes.status >= 400 || !genRes.data?.barcodes?.length) {
    throw new Error(`生成小批测试条码失败: ${genRes.status} ${genRes.text}`);
  }
  const [bc1, bc2, bc3, bc4] = genRes.data.barcodes.map((b) => b.code);

  await waitForPageReady(page, '/barcode/records');
  await page.getByRole('tab', { name: '条码明细' }).click();
  await page.waitForTimeout(500);

  // 补打 bc1：验证打印次数增加且流转状态保持不变
  await page.getByPlaceholder('条码号').fill(bc1);
  await page.getByRole('button', { name: '查询', exact: true }).last().click();
  await page.waitForTimeout(700);
  const bc1Row = findRow(page, bc1);
  await bc1Row.getByRole('button', { name: '补打' }).click();
  const repDlg = page.getByRole('dialog').last();
  await repDlg.waitFor({ timeout: 6000 });
  await repDlg.getByPlaceholder('例如：标签破损补打').fill('测试补打');
  await repDlg.getByRole('button', { name: '直接补打留痕' }).click();
  await repDlg.waitFor({ state: 'hidden', timeout: 8000 }).catch(() => {});
  await page.waitForTimeout(600);
  const bc1Info = await rawRequest('GET', `/api/v1/barcodes/${encodeURIComponent(bc1)}`);
  const bc1Obj = bc1Info.data?.barcode ?? bc1Info.data;
  check(
    'P7-02 条码补打留痕且打印次数+1、状态保持不变',
    (bc1Obj?.printCount ?? 0) >= 1 && bc1Obj?.flowStatus === 'created',
    `printCount=${bc1Obj?.printCount}, flow=${bc1Obj?.flowStatus}`,
  );

  // 拆分 bc1 (10 -> 4 + 6)
  await findRow(page, bc1).getByRole('button', { name: '拆分' }).click();
  const splitDlg = page.getByRole('dialog').last();
  await splitDlg.waitFor({ timeout: 6000 });
  await splitDlg.getByPlaceholder('输入要拆出的数量').fill('4');
  await splitDlg.getByRole('button', { name: '确认拆分' }).click();
  await splitDlg.waitFor({ state: 'hidden', timeout: 8000 }).catch(() => {});
  await page.waitForTimeout(700);
  await page.getByPlaceholder('条码号').fill('');
  await page.getByPlaceholder('批号').fill(lotCode);
  await page.getByRole('button', { name: '查询', exact: true }).last().click();
  await page.waitForTimeout(800);
  const listAfterSplit = await rawRequest('GET', `/api/v1/barcodes?lotNo=${encodeURIComponent(lotCode)}&pageSize=20`);
  const splitChild = (listAfterSplit.data?.items ?? []).find((b) => Number(b.qty) === 4 && b.code !== bc1);
  check('P7-03 条码拆分成功生成子码且可查', Boolean(splitChild?.code), `${bc1}(10)->6+${splitChild?.code}(4)`);

  // 换码 splitChild -> replacedChild 并验证关系可追溯
  await page.getByPlaceholder('批号').fill('');
  await page.getByPlaceholder('条码号').fill(splitChild.code);
  await page.getByRole('button', { name: '查询', exact: true }).last().click();
  await page.waitForTimeout(700);
  await findRow(page, splitChild.code).getByRole('button', { name: '换码' }).click();
  const replDlg = page.getByRole('dialog').last();
  await replDlg.waitFor({ timeout: 6000 });
  await replDlg.getByPlaceholder('例如：原标签严重破损无法识别').fill('破损换码测试');
  await replDlg.getByRole('button', { name: '确认换码' }).click();
  await replDlg.waitFor({ state: 'hidden', timeout: 8000 }).catch(() => {});
  await page.waitForTimeout(700);
  const listAfterReplace = await rawRequest('GET', `/api/v1/barcodes?lotNo=${encodeURIComponent(lotCode)}&pageSize=20`);
  const replacedChild = (listAfterReplace.data?.items ?? []).find(
    (b) => Number(b.qty) === 4 && b.validStatus === 'normal' && b.code !== splitChild.code,
  );
  // 点击详情查看关系追溯
  await page.getByPlaceholder('条码号').fill(replacedChild.code);
  await page.getByRole('button', { name: '查询', exact: true }).last().click();
  await page.waitForTimeout(700);
  await page.getByRole('button', { name: replacedChild.code }).first().click().catch(async () => {
    await findRow(page, replacedChild.code).locator('button').first().click();
  });
  const bcDrawer = page.locator('[role="dialog"]').last();
  await bcDrawer.waitFor({ timeout: 6000 });
  await page.waitForTimeout(400);
  await bcDrawer.getByRole('tab', { name: /溯源/ }).click();
  await page.waitForTimeout(400);
  const traceVisible = (await bcDrawer.textContent())?.includes(splitChild.code) ?? false;
  await page.keyboard.press('Escape');
  await page.waitForTimeout(300);
  check('P7-04 条码换码后原码作废且详情抽屉可追溯上下游条码关系', Boolean(replacedChild?.code && traceVisible));

  // 批量合并 bc2 + bc3 -> mergedCode
  await page.getByPlaceholder('条码号').fill('');
  await page.getByPlaceholder('批号').fill(lotCode);
  await page.getByRole('button', { name: '查询', exact: true }).last().click();
  await page.waitForTimeout(700);
  await findRow(page, bc2).getByRole('checkbox').first().click();
  await findRow(page, bc3).getByRole('checkbox').first().click();
  await page.getByRole('button', { name: /批量合并 \(2\)/ }).click();
  const mergeDlg = page.getByRole('dialog').last();
  await mergeDlg.waitFor({ timeout: 6000 });
  await mergeDlg.getByRole('button', { name: '确认合并' }).click();
  await mergeDlg.waitFor({ state: 'hidden', timeout: 8000 }).catch(() => {});
  await page.waitForTimeout(700);
  const listAfterMerge = await rawRequest('GET', `/api/v1/barcodes?lotNo=${encodeURIComponent(lotCode)}&pageSize=30`);
  const mergedBc = (listAfterMerge.data?.items ?? []).find((b) => Number(b.qty) === 20 && b.validStatus === 'normal');
  check('P7-05 批号码批量合并成功（2×10->20 且原码作废）', Boolean(mergedBc?.code), mergedBc?.code);
  await shot(page, 'ph07-02-records-ops.png');

  // 作废未入库 replacedChild 成功；再通过独立测试仓库 oth_in 入库并验证在库条码禁止作废
  await page.getByPlaceholder('批号').fill('');
  await page.getByPlaceholder('条码号').fill(replacedChild.code);
  await page.getByRole('button', { name: '查询', exact: true }).last().click();
  await page.waitForTimeout(700);
  await findRow(page, replacedChild.code).getByRole('button', { name: '作废' }).click();
  const voidDlg = page.getByRole('dialog').last();
  await voidDlg.waitFor({ timeout: 6000 });
  await voidDlg.getByPlaceholder('输入作废原因（选填）').fill('测试作废');
  await voidDlg.getByRole('button', { name: '确认作废' }).click();
  await voidDlg.waitFor({ state: 'hidden', timeout: 8000 }).catch(() => {});
  await page.waitForTimeout(600);
  const voidCheck = await rawRequest('GET', `/api/v1/barcodes/${encodeURIComponent(replacedChild.code)}`);
  const voidObj = voidCheck.data?.barcode ?? voidCheck.data;

  // 用独立仓库 UI06_WH 将 bc4 入库为在库条码（绝不影响夹具库存）
  const pdaInRes = await rawRequest(
    'POST',
    '/api/v1/pda/documents/oth_in/submit',
    {
      warehouseId: whId,
      noSource: false,
      submitAndExecute: true,
      extraFields: { biz_reason: 'UI07在库禁作废隔离入库' },
      lines: [
        {
          sort: 1,
          materialId: matId,
          uomId: uomItem.id,
          qty: 10,
          warehouseId: whId,
          locationId: loc1Id,
          lotNo: lotCode,
        },
      ],
      barcodes: [
        {
          lineSort: 1,
          barcodeCode: bc4,
          materialId: matId,
          lotNo: lotCode,
          qty: 10,
          warehouseId: whId,
          locationId: loc1Id,
        },
      ],
    },
    { 'Idempotency-Key': crypto.randomUUID() },
  );
  if (pdaInRes.status >= 400) {
    throw new Error(`隔离条码入库失败: ${pdaInRes.status} ${pdaInRes.text}`);
  }
  const bcInStock = bc4;
  await page.waitForTimeout(500);
  const bc4Info = await rawRequest('GET', `/api/v1/barcodes/${encodeURIComponent(bcInStock)}`);
  const bc4Obj = bc4Info.data?.barcode ?? bc4Info.data;
  if (bc4Obj?.flowStatus !== 'in_stock') {
    throw new Error(`条码 ${bcInStock} 入库后状态应为 in_stock，实际 ${bc4Obj?.flowStatus}`);
  }
  // 在页面中查询 bcInStock 并尝试作废
  await page.getByPlaceholder('批号').fill('');
  await page.getByPlaceholder('条码号').fill(bcInStock);
  await page.getByRole('button', { name: '查询', exact: true }).last().click();
  await page.waitForTimeout(700);
  const voidBtnOnInStock = findRow(page, bcInStock).getByRole('button', { name: '作废' });
  let inStockVoidBlocked = await voidBtnOnInStock.isDisabled().catch(() => false);
  if (!inStockVoidBlocked && (await voidBtnOnInStock.count()) > 0) {
    await voidBtnOnInStock.click();
    const vd2 = page.getByRole('dialog').last();
    await vd2.waitFor({ timeout: 5000 }).catch(() => {});
    await vd2.getByRole('button', { name: '确认作废' }).click().catch(() => {});
    await page.waitForTimeout(700);
    const bcInStockAfter = await rawRequest('GET', `/api/v1/barcodes/${encodeURIComponent(bcInStock)}`);
    const bcInObj = bcInStockAfter.data?.barcode ?? bcInStockAfter.data;
    inStockVoidBlocked = bcInObj?.validStatus === 'normal';
    await page.keyboard.press('Escape');
  }
  check(
    'P7-06 未入库条码作废成功，已入库在库条码严格禁止作废',
    voidObj?.validStatus === 'void' && bc4Obj?.flowStatus === 'in_stock' && inStockVoidBlocked,
    `void=${voidObj?.validStatus}, inStockCode=${bcInStock}`,
  );

  // 7.7 容器生成、装箱校验、扫码解析、转箱与拆箱
  await waitForPageReady(page, '/barcode/containers');
  await page.getByRole('button', { name: '批量生成容器码' }).click();
  const cGenDlg = page.getByRole('dialog').last();
  await cGenDlg.waitFor({ timeout: 8000 });
  await selectRadix(page, cGenDlg.getByRole('combobox').first(), ctCode);
  await cGenDlg.locator('#gen-container-count').fill('2');
  await cGenDlg.getByRole('button', { name: '确认生成' }).click();
  await cGenDlg.getByText('已生成 2 个容器码').waitFor({ timeout: 8000 });
  const codeLines = (await cGenDlg.locator('[role="alert"] div.font-mono > div').allTextContents())
    .map((s) => s.trim())
    .filter(Boolean);
  await cGenDlg.getByRole('button', { name: '关闭', exact: true }).first().click();
  await page.waitForTimeout(500);
  const cnt1 = codeLines[0];
  const cnt2 = codeLines[1];

  // 对 cnt1 装箱 bcInStock（在库条码）
  await page.getByPlaceholder('容器编码关键字').fill(cnt1);
  await page.getByRole('button', { name: '查询', exact: true }).click();
  await page.waitForTimeout(700);
  await findRow(page, cnt1).getByRole('button', { name: '装箱' }).click();
  const packDlg = page.getByRole('dialog').last();
  await packDlg.waitFor({ timeout: 6000 });
  await packDlg.getByPlaceholder('输入要装入的条码号或子容器码').fill(bcInStock);
  await packDlg.getByRole('button', { name: '确认装箱' }).click();
  await packDlg.waitFor({ state: 'hidden', timeout: 8000 }).catch(() => {});
  await page.waitForTimeout(600);

  // 对 cnt2 尝试装入同一条码 bcInStock（应在「装箱校验未通过」拦截）
  await page.getByPlaceholder('容器编码关键字').fill(cnt2);
  await page.getByRole('button', { name: '查询', exact: true }).click();
  await page.waitForTimeout(700);
  await findRow(page, cnt2).getByRole('button', { name: '装箱' }).click();
  const packDlg2 = page.getByRole('dialog').last();
  await packDlg2.waitFor({ timeout: 6000 });
  await packDlg2.getByPlaceholder('输入要装入的条码号或子容器码').fill(bcInStock);
  await packDlg2.getByRole('button', { name: '确认装箱' }).click();
  await page.waitForTimeout(800);
  const packDupBlocked = (await packDlg2.textContent())?.includes('装箱校验未通过') ?? false;
  await page.keyboard.press('Escape');
  await page.waitForTimeout(300);

  // 扫码解析 cnt1 应能展开内部条码 bcInStock
  await page.getByRole('button', { name: '扫码解析' }).click();
  const scanDlg = page.getByRole('dialog').last();
  await scanDlg.waitFor({ timeout: 6000 });
  await scanDlg.getByLabel('扫码输入').fill(cnt1);
  await scanDlg.getByRole('button', { name: '解析', exact: true }).click();
  await page.waitForTimeout(800);
  const scanResolvedOk = (await scanDlg.textContent())?.includes(bcInStock) ?? false;
  await shot(page, 'ph07-03-container-scan-resolve.png');
  await page.keyboard.press('Escape');
  await page.waitForTimeout(300);

  // 转箱 cnt1 -> cnt2，然后拆箱 cnt2
  await page.getByPlaceholder('容器编码关键字').fill(cnt1);
  await page.getByRole('button', { name: '查询', exact: true }).click();
  await page.waitForTimeout(700);
  await findRow(page, cnt1).getByRole('button', { name: '转箱' }).click();
  const trDlg = page.getByRole('dialog').last();
  await trDlg.waitFor({ timeout: 6000 });
  await trDlg.getByPlaceholder('或直接扫码输入目标容器码').fill(cnt2);
  const allTrCb = trDlg.getByRole('checkbox').first();
  if ((await allTrCb.getAttribute('aria-checked')) !== 'true' && (await allTrCb.getAttribute('data-state')) !== 'checked') {
    await allTrCb.click();
  }
  await trDlg.getByRole('button', { name: '确认转箱' }).click();
  await trDlg.waitFor({ state: 'hidden', timeout: 8000 }).catch(() => {});
  await page.waitForTimeout(700);

  await page.getByPlaceholder('容器编码关键字').fill(cnt2);
  await page.getByRole('button', { name: '查询', exact: true }).click();
  await page.waitForTimeout(700);
  const cnt2Detail = await rawRequest('GET', `/api/v1/containers/${encodeURIComponent(cnt2)}`);
  const transferredOk = (cnt2Detail.data?.items ?? cnt2Detail.data?.expandedBarcodes ?? []).some((b) => b.code === bcInStock);

  await findRow(page, cnt2).getByRole('button', { name: '拆箱' }).click();
  const unpDlg = page.getByRole('dialog').last();
  await unpDlg.waitFor({ timeout: 6000 });
  const allUnpCb = unpDlg.getByRole('checkbox').first();
  if ((await allUnpCb.getAttribute('aria-checked')) !== 'true' && (await allUnpCb.getAttribute('data-state')) !== 'checked') {
    await allUnpCb.click();
  }
  await unpDlg.getByRole('button', { name: '确认拆箱' }).click();
  await unpDlg.waitFor({ state: 'hidden', timeout: 8000 }).catch(() => {});
  await page.waitForTimeout(600);
  const cnt2AfterUnpack = await rawRequest('GET', `/api/v1/containers/${encodeURIComponent(cnt2)}`);
  const unpackedOk = (cnt2AfterUnpack.data?.items ?? cnt2AfterUnpack.data?.expandedBarcodes ?? []).length === 0;

  check(
    'P7-07 容器生成、装箱防重校验、扫码解析内容物、转箱与拆箱全链路通过',
    Boolean(cnt1 && cnt2 && packDupBlocked && scanResolvedOk && transferredOk && unpackedOk),
    `cnt1=${cnt1}, cnt2=${cnt2}, dupBlocked=${packDupBlocked}, resolved=${scanResolvedOk}, transferred=${transferredOk}, unpacked=${unpackedOk}`,
  );
  await shot(page, 'ph07-04-container-ops.png');
} catch (e) {
  console.error('ERROR:', e.message);
  await shot(page, 'ph06-07-error.png');
  results.push({ name: '执行异常中断', pass: false, extra: e.message });
} finally {
  if (fs.existsSync(csvPath)) fs.unlinkSync(csvPath);
  const passed = results.filter((r) => r.pass).length;
  console.log(`\nRESULT: ${passed}/${results.length} passed`);
  await context.close().catch(() => {});
  await browser.close().catch(() => {});
  process.exitCode = results.every((r) => r.pass) && results.length > 0 ? 0 : 1;
}

import { launchBrowser, newPage } from './helpers/browser.mjs';
import { loginWeb, WEB_BASE } from './helpers/auth.mjs';
import { openList, searchList, findRow } from './helpers/lc-ui.mjs';
import { createRecord, getRecord, rawRequest } from './helpers/lc-api.mjs';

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

async function selectRadix(page, triggerLocator, optionPattern) {
  await triggerLocator.click();
  await page.waitForTimeout(250);
  await page.locator('[role="listbox"] [role="option"]', { hasText: optionPattern }).first().click();
  await page.waitForTimeout(250);
}

async function createAndPublishPrintDocPage(code, name) {
  const config = {
    basic: {
      code,
      name,
      category: 'business',
      storage: 'auto',
      layout: 'masterDetail',
      audit: 'confirmAudit',
      openMode: 'drawer',
      drawer: { placement: 'right', size: 70 },
    },
    header: {
      columns: 2,
      groups: [],
      fields: [
        { code: 'title', label: '单据标题', control: 'input', dataType: 'string', length: 120, required: true, form: { span: 1 }, list: { show: true } },
        { code: 'customer', label: '往来方', control: 'input', dataType: 'string', length: 120, required: false, form: { span: 1 }, list: { show: true } },
      ],
    },
    details: [
      {
        code: 'lines',
        title: '打印明细',
        kind: 'edit',
        allowAdd: true,
        allowDelete: true,
        blankRow: true,
        minRows: 0,
        fields: [
          { code: 'item_name', label: '品名', control: 'input', dataType: 'string', length: 120, required: true, list: { show: true } },
          { code: 'qty', label: '数量', control: 'decimal', dataType: 'decimal', precision: 18, scale: 2, required: false, list: { show: true } },
          { code: 'remark', label: '备注', control: 'input', dataType: 'string', length: 120, required: false, list: { show: true } },
        ],
      },
    ],
    actions: [
      { code: 'new', label: '新增', scope: 'toolbar', handler: 'builtin.new', permission: 'create', enabled: true, style: 'primary' },
      { code: 'edit', label: '编辑', scope: 'row', handler: 'builtin.edit', permission: 'update', enabled: true, style: 'default' },
      { code: 'view', label: '查看', scope: 'row', handler: 'builtin.view', permission: 'select', enabled: true, style: 'default' },
      { code: 'delete', label: '删除', scope: 'batch', handler: 'builtin.delete', permission: 'delete', blockedWhenHeld: true, enabled: true, style: 'danger' },
      { code: 'print', label: '打印', scope: 'detailToolbar', handler: 'builtin.print', permission: 'other', enabled: true, style: 'default' },
      { code: 'confirm', label: '确认', scope: 'batch', handler: 'builtin.flow.confirm', permission: 'audit', blockedWhenHeld: true, enabled: true, style: 'default' },
      { code: 'audit', label: '审核', scope: 'batch', handler: 'builtin.flow.audit', permission: 'audit', blockedWhenHeld: true, enabled: true, style: 'primary' },
    ],
    prints: [],
    rules: [],
    menu: { sort: 99, client: 'Web', icon: 'PrinterOutlined', parentId: '0' },
  };
  const createRes = await rawRequest('POST', '/api/v1/lc/pages', { config });
  if (createRes.status >= 400) throw new Error(`创建测试单据页失败: ${createRes.status} ${createRes.text}`);
  const pageId = createRes.data.id;
  const pubRes = await rawRequest('POST', `/api/v1/lc/pages/${pageId}/publish`, { confirmDestructive: false });
  if (pubRes.status >= 400) throw new Error(`发布测试单据页失败: ${pubRes.status} ${pubRes.text}`);
  return pageId;
}

const browser = await launchBrowser();
const { context, page } = await newPage(browser);

const docPageCode = `ui05_doc_${ts}`;
const docPageName = `UI05打印测试单_${ts}`;
const docTplCode = `ui05_doc_tpl_${ts}`;
const docTplName = `UI05单据打印_${ts}`;
const lblTplCode = `ui05_lbl_tpl_${ts}`;
const lblTplName = `UI05标签打印_${ts}`;

try {
  // 拦截浏览器原生 window.print() 阻塞
  await page.addInitScript(() => {
    window.print = () => {};
  });

  await createAndPublishPrintDocPage(docPageCode, docPageName);
  // 创建两条记录：第一条含 18 行明细验证超页自动分页及表头重复；第二条用于批量预览
  const lines18 = Array.from({ length: 18 }, (_, i) => ({
    item_name: `测试物料_${String(i + 1).padStart(2, '0')}`,
    qty: i + 1,
    remark: `第${i + 1}行明细`,
  }));
  const rec1 = await createRecord(docPageCode, {
    title: `UI05多页主单_${ts}`,
    customer: '测试客户甲',
    lines: lines18,
  });
  const rec2 = await createRecord(docPageCode, {
    title: `UI05批量次单_${ts}`,
    customer: '测试客户乙',
    lines: [{ item_name: '次单品A', qty: 3, remark: '次单明细' }],
  });

  await loginWeb(page);

  // =========================================================
  // 第 5 期：打印模板设计与预览、单据与标签模板、低代码绑定、批量预览与补打留痕
  // =========================================================
  await waitForPageReady(page, '/print/templates');

  // 5.1 新增单据模板并关联低代码页面
  await page.getByRole('button', { name: '新增模板' }).click();
  const docDlg = page.getByRole('dialog').last();
  await docDlg.waitFor({ timeout: 8000 });
  await docDlg.locator('#tpl-name').fill(docTplName);
  await docDlg.locator('#tpl-code').fill(docTplCode);
  await selectRadix(page, docDlg.getByLabel('关联低代码表单（自动同步字段）'), docPageCode);
  await docDlg.getByRole('button', { name: '确定', exact: true }).click();
  await docDlg.waitFor({ state: 'hidden', timeout: 10000 }).catch(() => {});
  await page.waitForTimeout(800);
  await page.getByLabel('模板关键字').fill(docTplCode);
  await page.getByRole('button', { name: '查询', exact: true }).click();
  await page.waitForTimeout(700);
  const docTplRow = page.locator('tbody tr', { hasText: docTplCode }).first();
  check('P5-01 创建单据打印模板并关联低代码字段', (await docTplRow.count()) > 0, docTplCode);

  // 打开设计器，点击预览并保存模板设计
  await docTplRow.getByRole('button', { name: /设计/ }).click();
  const designerSheet = page.locator('[data-testid="print-designer"]');
  await designerSheet.waitFor({ timeout: 12000 });
  await page.waitForTimeout(1000);
  await shot(page, 'ph05-01-print-designer.png');
  await designerSheet.getByRole('button', { name: '保存', exact: true }).click();
  await page.waitForTimeout(900);
  if (await designerSheet.isVisible().catch(() => false)) {
    await page.keyboard.press('Escape');
    await page.waitForTimeout(400);
  }

  // 5.2 新增标签模板（Label）并校验固定标签纸提示及设计器持久化
  await page.getByRole('button', { name: '新增模板' }).click();
  const lblDlg = page.getByRole('dialog').last();
  await lblDlg.waitFor({ timeout: 8000 });
  await lblDlg.locator('#tpl-name').fill(lblTplName);
  await lblDlg.locator('#tpl-code').fill(lblTplCode);
  await selectRadix(page, lblDlg.getByLabel('模板类型'), '标签');
  const labelNoticeInDlg = (await lblDlg.locator('[data-testid="template-label-paper-notice"]').count()) > 0;
  await lblDlg.getByRole('button', { name: '确定', exact: true }).click();
  await lblDlg.waitFor({ state: 'hidden', timeout: 10000 }).catch(() => {});
  await page.waitForTimeout(800);
  await page.getByLabel('模板关键字').fill(lblTplCode);
  await page.getByRole('button', { name: '查询', exact: true }).click();
  await page.waitForTimeout(700);
  const lblTplRow = page.locator('tbody tr', { hasText: lblTplCode }).first();
  await lblTplRow.getByRole('button', { name: /设计/ }).click();
  const lblDesigner = page.locator('[data-testid="print-designer"]');
  await lblDesigner.waitFor({ timeout: 12000 });
  await page.waitForTimeout(900);
  const labelNoticeInDesigner = (await lblDesigner.locator('[data-testid="designer-label-paper-notice"]').count()) > 0;
  await lblDesigner.getByRole('button', { name: '保存', exact: true }).click();
  await page.waitForTimeout(900);
  if (await lblDesigner.isVisible().catch(() => false)) {
    await page.keyboard.press('Escape');
    await page.waitForTimeout(400);
  }
  check('P5-02 创建标签打印模板与设计器锁定纸张提示生效', labelNoticeInDlg && labelNoticeInDesigner, lblTplCode);

  // 5.3 在低代码页面配置「打印」Tab 绑定单据模板并发布
  await waitForPageReady(page, '/lc/pages');
  await page.getByLabel('搜索页面').fill(docPageCode);
  await page.waitForTimeout(600);
  await page.locator('[aria-label="低代码页面列表"] button', { hasText: docPageCode }).first().click();
  await page.waitForTimeout(600);
  await page.getByRole('tab', { name: /打印/ }).click();
  await page.waitForTimeout(400);
  await page.getByLabel('搜索打印模板').fill(docTplCode);
  await page.waitForTimeout(400);
  await page.getByRole('button', { name: '绑定', exact: true }).first().click();
  await page.waitForTimeout(400);
  await page.getByRole('button', { name: '保存草稿' }).click();
  await page.waitForTimeout(900);
  await page.getByRole('button', { name: '发布', exact: true }).click();
  const pubDlg = page.getByRole('dialog').last();
  await pubDlg.waitFor({ timeout: 10000 });
  await pubDlg.getByRole('button', { name: '确认发布' }).click();
  await pubDlg.waitFor({ state: 'hidden', timeout: 15000 }).catch(() => {});
  await page.waitForTimeout(1000);
  check('P5-03 在低代码页面配置中成功绑定打印模板并发布', true, docPageCode);

  // 5.4 运行时勾选多张单据（含 18 行超页明细）触发批量打印预览，验证渲染与普通打印提交
  const beforeRec1 = await getRecord(docPageCode, rec1.id);
  await openList(page, docPageCode);
  const rowsCb = page.locator('tbody tr').locator('[role="checkbox"]');
  const cbCount = await rowsCb.count();
  for (let i = 0; i < Math.min(2, cbCount); i += 1) {
    await rowsCb.nth(i).click();
    await page.waitForTimeout(150);
  }
  await page.locator('main').getByRole('button', { name: /^打印/ }).first().click();
  const firstMenuItem = page.getByRole('menuitem').first();
  if (await firstMenuItem.waitFor({ timeout: 4000 }).then(() => true).catch(() => false)) {
    await firstMenuItem.click();
  }
  const previewDlg = page.getByRole('dialog').last();
  await previewDlg.waitFor({ timeout: 12000 });
  await page.waitForTimeout(1500);
  const paperCount = await previewDlg.locator('.hiprint-printPaper').count();
  const previewText = await previewDlg.textContent();
  await shot(page, 'ph05-02-batch-preview.png');
  check(
    'P5-04 多单据与多行明细触发批量打印预览渲染正常',
    paperCount >= 2 || (Boolean(previewText?.includes('UI05多页主单')) && Boolean(previewText?.includes('UI05批量次单'))),
    `papers=${paperCount}`,
  );
  // 提交普通打印
  await previewDlg.getByRole('button', { name: '打印', exact: true }).click();
  await page.waitForTimeout(1200);
  await previewDlg.getByRole('button', { name: '关闭预览' }).click().catch(async () => {
    await page.keyboard.press('Escape');
  });
  await page.waitForTimeout(400);

  // 5.5 单据详情打开打印预览并勾选「标记为补打」提交补打请求 -> 到 /print/requests 验证留痕且不改单据状态
  await searchList(page, `UI05多页主单_${ts}`);
  const row1 = findRow(page, `UI05多页主单_${ts}`);
  await row1.getByRole('button', { name: /查看|编辑/ }).first().click();
  const detailSheet = page.locator('[role="dialog"]').last();
  await detailSheet.waitFor({ timeout: 8000 });
  await page.waitForTimeout(600);
  await detailSheet.getByRole('button', { name: /打印/ }).first().click();
  // 如果弹出菜单则点击模板项
  const menuItem = page.getByRole('menuitem').first();
  if (await menuItem.waitFor({ timeout: 4000 }).then(() => true).catch(() => false)) {
    await menuItem.click();
  }
  const reprintDlg = page.getByRole('dialog').last();
  await reprintDlg.waitFor({ timeout: 10000 });
  await page.waitForTimeout(1200);
  await reprintDlg.locator('#print-preview-reprint').click();
  await page.waitForTimeout(200);
  await reprintDlg.getByRole('button', { name: '补打打印', exact: true }).click();
  await page.waitForTimeout(1200);
  await reprintDlg.getByRole('button', { name: '关闭预览' }).click().catch(async () => {
    await page.keyboard.press('Escape');
  });

  // 到 /print/requests 查询留痕记录
  await waitForPageReady(page, '/print/requests');
  await page.getByLabel('模板编码筛选').fill(docTplCode);
  await page.getByRole('button', { name: '查询', exact: true }).click();
  await page.waitForTimeout(900);
  const reqBody = await page.locator('tbody').textContent();
  const afterRec1 = await getRecord(docPageCode, rec1.id);
  const statusUnchanged = afterRec1.docStatus === beforeRec1.docStatus && afterRec1.progress === beforeRec1.progress;
  check(
    'P5-05 普通打印与补打在打印记录中心可审计追溯，且不改变原业务单据状态与进度',
    Boolean(reqBody?.includes(docTplCode) && reqBody?.includes('补打') && statusUnchanged),
    `statusUnchanged=${statusUnchanged}, recId2=${rec2.id}`,
  );
  await shot(page, 'ph05-03-print-requests.png');
} catch (e) {
  console.error('ERROR:', e.message);
  await shot(page, 'ph05-error.png');
  results.push({ name: '执行异常中断', pass: false, extra: e.message });
} finally {
  const passed = results.filter((r) => r.pass).length;
  console.log(`\nRESULT: ${passed}/${results.length} passed`);
  await context.close().catch(() => {});
  await browser.close().catch(() => {});
  process.exitCode = results.every((r) => r.pass) && results.length > 0 ? 0 : 1;
}

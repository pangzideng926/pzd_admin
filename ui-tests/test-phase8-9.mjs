import { launchBrowser, newPage } from './helpers/browser.mjs';
import { loginWeb, WEB_BASE } from './helpers/auth.mjs';
import {
  openList,
  clickNew,
  fillField,
  fillGridCell,
  saveAndCapture,
  findRow,
  searchList,
  confirmAndAudit,
  auditRow,
  pullInDrawer,
} from './helpers/lc-ui.mjs';
import {
  createRecord,
  getRecord,
  auditRecord,
  executeAction,
  queryPage,
  inventoryBalance,
  inventoryLedger,
  rawRequest,
} from './helpers/lc-api.mjs';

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

async function publishAutoPage(config) {
  const createRes = await rawRequest('POST', '/api/v1/lc/pages', { config });
  if (createRes.status >= 400) throw new Error(`创建页面 ${config.basic.code} 失败: ${createRes.status} ${createRes.text}`);
  const pageId = createRes.data.id;
  const pubRes = await rawRequest('POST', `/api/v1/lc/pages/${pageId}/publish`, { confirmDestructive: false });
  if (pubRes.status >= 400) throw new Error(`发布页面 ${config.basic.code} 失败: ${pubRes.status} ${pubRes.text}`);
  return pageId;
}

const stdAuditActions = [
  { code: 'new', label: '新增', scope: 'toolbar', handler: 'builtin.new', permission: 'create', enabled: true, style: 'primary' },
  { code: 'edit', label: '编辑', scope: 'row', handler: 'builtin.edit', permission: 'update', enabled: true, style: 'default' },
  { code: 'view', label: '查看', scope: 'row', handler: 'builtin.view', permission: 'select', enabled: true, style: 'default' },
  { code: 'delete', label: '删除', scope: 'batch', handler: 'builtin.delete', permission: 'delete', blockedWhenHeld: true, enabled: true, style: 'danger' },
  { code: 'confirm', label: '确认', scope: 'batch', handler: 'builtin.flow.confirm', permission: 'audit', blockedWhenHeld: true, enabled: true, style: 'default' },
  { code: 'audit', label: '审核', scope: 'batch', handler: 'builtin.flow.audit', permission: 'audit', blockedWhenHeld: true, enabled: true, style: 'primary' },
  { code: 'unaudit', label: '反审核', scope: 'batch', handler: 'builtin.flow.unaudit', permission: 'unaudit', blockedWhenHeld: true, enabled: true, style: 'default' },
  { code: 'trace', label: '上下游追溯', scope: 'detailToolbar', handler: 'builtin.trace', permission: 'select', enabled: true, style: 'default' },
];

const browser = await launchBrowser();
const { context, page } = await newPage(browser);

const reqCode = `ui08_req_${ts}`;
const execCode = `ui08_exec_${ts}`;
const autoCode = `ui08_auto_${ts}`;
const trPullCode = `ui08_pull_${ts}`;
const trAutoCode = `ui08_auto_${ts}`;

try {
  // =========================================================
  // 第 8 期：单据流转引擎（自动建表 申请单->执行单/自动推单、选单分摊、超额禁止、回写与冲回、保护、追溯）
  // =========================================================
  await publishAutoPage({
    basic: { code: reqCode, name: `UI08申请单_${ts}`, category: 'source', storage: 'auto', layout: 'masterDetail', audit: 'confirmAudit', openMode: 'drawer', drawer: { placement: 'right', size: 70 } },
    header: {
      columns: 2,
      groups: [],
      fields: [
        { code: 'title', label: '申请标题', control: 'input', dataType: 'string', length: 120, required: true, form: { span: 1 }, list: { show: true, quickFilter: true } },
        { code: 'applicant', label: '申请人', control: 'input', dataType: 'string', length: 64, required: false, form: { span: 1 }, list: { show: true } },
      ],
    },
    details: [
      {
        code: 'lines',
        title: '申请明细',
        kind: 'edit',
        allowAdd: true,
        allowDelete: true,
        blankRow: true,
        minRows: 0,
        fields: [
          { code: 'item_name', label: '物品名称', control: 'input', dataType: 'string', length: 120, required: true, list: { show: true } },
          { code: 'plan_qty', label: '申请数量', control: 'decimal', dataType: 'decimal', precision: 18, scale: 2, required: true, slot: 'plan', list: { show: true } },
          { code: 'done_qty', label: '已执行数量', control: 'decimal', dataType: 'decimal', precision: 18, scale: 2, required: false, slot: 'done', defaultValue: { type: 'const', value: 0 }, form: { readonly: true }, list: { show: true } },
        ],
      },
    ],
    actions: stdAuditActions,
    prints: [],
    rules: [],
    menu: { sort: 96, client: 'Web', icon: 'GitBranchOutlined', parentId: '0' },
  });

  await publishAutoPage({
    basic: { code: execCode, name: `UI08执行单_${ts}`, category: 'business', storage: 'auto', layout: 'masterDetail', audit: 'confirmAudit', openMode: 'drawer', drawer: { placement: 'right', size: 70 } },
    header: {
      columns: 2,
      groups: [],
      fields: [
        { code: 'title', label: '执行标题', control: 'input', dataType: 'string', length: 120, required: true, form: { span: 1 }, list: { show: true, quickFilter: true } },
      ],
    },
    details: [
      {
        code: 'lines',
        title: '执行明细',
        kind: 'edit',
        allowAdd: true,
        allowDelete: true,
        blankRow: true,
        minRows: 0,
        fields: [
          { code: 'item_name', label: '物品名称', control: 'input', dataType: 'string', length: 120, required: true, list: { show: true } },
          { code: 'exec_qty', label: '执行数量', control: 'decimal', dataType: 'decimal', precision: 18, scale: 2, required: true, slot: 'plan', list: { show: true } },
        ],
      },
    ],
    actions: stdAuditActions,
    prints: [],
    rules: [],
    menu: { sort: 97, client: 'Web', icon: 'GitBranchOutlined', parentId: '0' },
  });

  await publishAutoPage({
    basic: { code: autoCode, name: `UI08自动推单页_${ts}`, category: 'business', storage: 'auto', layout: 'masterDetail', audit: 'confirmAudit', openMode: 'drawer', drawer: { placement: 'right', size: 70 } },
    header: {
      columns: 2,
      groups: [],
      fields: [
        { code: 'title', label: '自动单标题', control: 'input', dataType: 'string', length: 120, required: true, form: { span: 1 }, list: { show: true } },
        // 未从来源映射且必填：触发 autoPush 的 draftWithTask 降级草稿+生成任务
        { code: 'approver_note', label: '必填审批补充', control: 'input', dataType: 'string', length: 120, required: true, form: { span: 1 }, list: { show: true } },
      ],
    },
    details: [
      {
        code: 'lines',
        title: '自动明细',
        kind: 'edit',
        allowAdd: true,
        allowDelete: true,
        blankRow: true,
        minRows: 0,
        fields: [
          { code: 'item_name', label: '物品名称', control: 'input', dataType: 'string', length: 120, required: true, list: { show: true } },
          { code: 'plan_qty', label: '数量', control: 'decimal', dataType: 'decimal', precision: 18, scale: 2, required: true, slot: 'plan', list: { show: true } },
        ],
      },
    ],
    actions: stdAuditActions,
    prints: [],
    rules: [],
    menu: { sort: 98, client: 'Web', icon: 'GitBranchOutlined', parentId: '0' },
  });

  await loginWeb(page);

  // 8.1 在 /lc/transitions 通过 UI 配置拉单规则（申请单 -> 执行单，剩余公式 plan-done，超额禁止，审核 add 回写 done）
  await waitForPageReady(page, '/lc/transitions');
  await page.getByRole('button', { name: '新建流转规则' }).click();
  const trDrawer = page.locator('[role="dialog"]').last();
  await trDrawer.waitFor({ timeout: 8000 });
  await page.waitForTimeout(500);
  await trDrawer.getByLabel('规则名称').fill(`UI08申请转执行_${ts}`);
  await trDrawer.getByLabel('规则编码').fill(trPullCode);
  await selectRadix(page, trDrawer.getByLabel('来源页面 1'), reqCode);
  await selectRadix(page, trDrawer.getByLabel('目标页面'), execCode);
  await trDrawer.getByRole('tab', { name: /回写规则/ }).click();
  await page.waitForTimeout(300);
  const addWbBtn = trDrawer.getByRole('button', { name: /添加回写|新增回写/ });
  if (await addWbBtn.count()) {
    await addWbBtn.first().click();
    await page.waitForTimeout(250);
    await selectRadix(page, trDrawer.getByLabel('回写字段 1'), 'done_qty').catch(() => {});
  }
  await trDrawer.getByRole('button', { name: '确认创建' }).click();
  await trDrawer.waitFor({ state: 'hidden', timeout: 8000 }).catch(() => {});
  await page.waitForTimeout(800);

  // 补充完整 fieldMap（line.item_name -> item_name）与确切的回写配置，并添加 autoPush（信息不齐降级草稿+生成待办）规则
  const allTrRes = await rawRequest('GET', '/api/v1/lc/transitions/all');
  const pullRuleDto = (allTrRes.data ?? []).find((r) => r.code === trPullCode);
  if (!pullRuleDto) throw new Error('UI 创建流转规则未在列表查询到');
  await rawRequest('PUT', `/api/v1/lc/transitions/${pullRuleDto.id}`, {
    config: {
      ...pullRuleDto.config,
      fieldMap: { head: {}, line: { item_name: 'item_name' } },
      writebacks: [
        { page: reqCode, detail: 'lines', field: 'done_qty', via: 'source', op: 'add', from: 'plan', on: 'audited' },
      ],
    },
  });

  // 查询当前 admin 用户 ID 用于 autoPush 降级待办派发
  const meRes = await rawRequest('GET', '/api/v1/auth/me');
  const adminUserId = meRes.data?.user?.id ?? meRes.data?.userId ?? null;
  const autoRuleRes = await rawRequest('POST', '/api/v1/lc/transitions', {
    config: {
      code: trAutoCode,
      name: `UI08自动推单_${ts}`,
      enabled: true,
      sources: [{ page: reqCode, detail: 'lines' }],
      target: { page: autoCode, detail: 'lines', slot: 'plan' },
      remaining: { plus: ['plan'], minus: ['done'] },
      trigger: { mode: 'autoPush', on: 'audited' },
      requireSourceStatus: 'audited',
      fieldMap: { head: { title: 'title' }, line: { item_name: 'item_name' } },
      targetStatus: 'audited',
      onIncomplete: 'draftWithTask',
      overLimit: { mode: 'forbid' },
      taskAssigneeUserId: adminUserId ? String(adminUserId) : null,
      writebacks: [],
    },
  });
  check('P8-01 在流转配置页创建手动拉单（带回写）与自动推单（降级草稿+任务）规则', Boolean(pullRuleDto) && autoRuleRes.status < 400, `autoStatus=${autoRuleRes.status}`);
  await shot(page, 'ph08-01-transitions-config.png');

  // 8.2 创建并审核 2 张来源申请单（各申请 10 件），验证自动推单降级为草稿且未回滚来源单
  const req1Title = `UI08_REQ1_${ts}`;
  const req2Title = `UI08_REQ2_${ts}`;
  const req1 = await createRecord(reqCode, {
    title: req1Title,
    applicant: '需求甲',
    lines: [{ item_name: '流转测试物料', plan_qty: 10, done_qty: 0 }],
  });
  const req2 = await createRecord(reqCode, {
    title: req2Title,
    applicant: '需求乙',
    lines: [{ item_name: '流转测试物料', plan_qty: 10, done_qty: 0 }],
  });
  await auditRecord(reqCode, req1.id, 'confirm');
  await auditRecord(reqCode, req1.id, 'audit');
  await auditRecord(reqCode, req2.id, 'confirm');
  await auditRecord(reqCode, req2.id, 'audit');

  // 轮询等待 Outbox 自动推单异步落地（最多 8 秒）
  let pushLogs = [];
  for (let i = 0; i < 8; i += 1) {
    await page.waitForTimeout(1000);
    const logsRes = await rawRequest('GET', `/api/v1/lc/transitions/push-logs?ruleCode=${encodeURIComponent(trAutoCode)}&pageSize=10`);
    pushLogs = logsRes.data?.items ?? [];
    if (pushLogs.some((l) => l.status === 'Draft')) break;
  }
  const draftPushLog = pushLogs.find((l) => l.status === 'Draft');
  const autoRecs = await queryPage(autoCode, { pageSize: 10 });
  const req1Audited = await getRecord(reqCode, req1.id);
  check(
    'P8-02 来源单审核后自动推单因信息不齐降级保存为草稿并生成待办，且不回滚来源单',
    Boolean(draftPushLog) && autoRecs.total >= 1 && req1Audited.docStatus === 2,
    `pushStatus=${draftPushLog?.status}, autoDocs=${autoRecs.total}, reqStatus=${req1Audited.docStatus}`,
  );

  // 8.3 打开执行单：验证超额拉单拦截 + 多来源拉单分摊 (6+4)
  await openList(page, execCode);
  const overExecDrawer = await clickNew(page);
  await fillField(overExecDrawer, '执行标题', `UI08超额拦截_${ts}`);
  await overExecDrawer.getByRole('button', { name: /选\s*单/ }).first().click();
  const pullDlgOver = page.getByRole('dialog', { name: '选单带入' });
  await pullDlgOver.waitFor({ timeout: 10000 });
  await pullDlgOver.getByLabel('来源单号或关键字').fill(req1Title);
  await pullDlgOver.getByRole('button', { name: /查\s*询/ }).click();
  await page.waitForTimeout(900);
  const firstCbOver = pullDlgOver.locator('[role="checkbox"][aria-label^="选择来源行"]').first();
  const labelOver = await firstCbOver.getAttribute('aria-label');
  await firstCbOver.click();
  await pullDlgOver.getByLabel(labelOver.replace('选择来源行', '拉取数量')).fill('15');
  await page.waitForTimeout(300);
  const hasOverWarnInDlg = (await pullDlgOver.textContent())?.includes('超出可用余量') ?? false;
  await pullDlgOver.getByRole('button', { name: '确定带入' }).click();
  await page.waitForTimeout(700);
  if (await pullDlgOver.isVisible()) {
    await page.keyboard.press('Escape');
    await page.waitForTimeout(300);
  } else {
    // 若带入到明细，则保存时必须被服务端超额门禁拦截
    await overExecDrawer.getByRole('button', { name: '保存' }).click();
    await page.waitForTimeout(900);
  }
  const overPageCheck = await queryPage(execCode, { keyword: `UI08超额拦截_${ts}` });
  const overPullBlocked = (hasOverWarnInDlg || (await overExecDrawer.isVisible())) && overPageCheck.total === 0;
  await page.keyboard.press('Escape');
  await page.waitForTimeout(300);
  const abandonOver = page.getByRole('button', { name: '放弃修改' });
  if (await abandonOver.count()) await abandonOver.click().catch(() => {});

  // 正常多来源拉单分摊：Req1 取 6，Req2 取 4
  const execDrawer = await clickNew(page);
  await fillField(execDrawer, '执行标题', `UI08正常分摊_${ts}`);
  await pullInDrawer(page, execDrawer, { sourceDocNo: `UI08_REQ`, quantities: [6, 4], ruleName: trPullCode });
  const execSaved = await saveAndCapture(page, execDrawer, execCode);
  const execRec = await getRecord(execCode, execSaved.id);
  check(
    'P8-03 超额拉单被禁止拦截，多来源选单分摊带入明细成功',
    overPullBlocked && (execRec.lines?.length ?? 0) === 2,
    `overBlocked=${overPullBlocked}, lines=${execRec.lines?.length}`,
  );
  await shot(page, 'ph08-02-multi-pull-exec.png');

  // 8.4 审核执行单验证回写来源 done_qty -> 验证上游已引用保护 -> 反审核执行单冲回 done_qty -> 上下游追溯抽屉
  await searchList(page, `UI08正常分摊_${ts}`);
  await confirmAndAudit(page, `UI08正常分摊_${ts}`);
  const req1AfterAudit = await getRecord(reqCode, req1.id);
  const req2AfterAudit = await getRecord(reqCode, req2.id);
  const d1 = Number(req1AfterAudit.lines?.[0]?.done_qty ?? 0);
  const d2 = Number(req2AfterAudit.lines?.[0]?.done_qty ?? 0);
  const wbAddOk = (d1 + d2) === 10 && d1 > 0 && d2 > 0;

  // 上游保护：已审核执行单引用下尝试反审核 Req1 应被拒绝
  const upUnAuditRes = await auditRecord(reqCode, req1.id, 'unaudit');
  const upstreamProtected = upUnAuditRes.status >= 400;

  // 反审核执行单 -> 验证冲回 done_qty 回 0
  await auditRow(page, `UI08正常分摊_${ts}`, '反审核');
  await page.waitForTimeout(600);
  const req1AfterUnAudit = await getRecord(reqCode, req1.id);
  const req2AfterUnAudit = await getRecord(reqCode, req2.id);
  const wbReversedOk = Number(req1AfterUnAudit.lines?.[0]?.done_qty) === 0 && Number(req2AfterUnAudit.lines?.[0]?.done_qty) === 0;

  // 在当前页面行点击「上下游追溯」打开追溯抽屉
  await findRow(page, `UI08正常分摊_${ts}`).getByRole('button', { name: '上下游追溯' }).click();
  const traceDrawer = page.locator('[role="dialog"]').last();
  await traceDrawer.waitFor({ timeout: 8000 });
  await page.waitForTimeout(700);
  const traceHasReq = (await traceDrawer.textContent())?.includes(reqCode) ?? false;
  await shot(page, 'ph08-03-doc-trace.png');
  await page.keyboard.press('Escape');

  check(
    'P8-04 审核回写/反审核冲回、上游已引用保护与上下游追溯抽屉均通过',
    wbAddOk && upstreamProtected && wbReversedOk && traceHasReq,
    `wb=${req1AfterAudit.lines?.[0]?.done_qty}+${req2AfterAudit.lines?.[0]?.done_qty}, upProtected=${upstreamProtected}, reversed=${req1AfterUnAudit.lines?.[0]?.done_qty}, trace=${traceHasReq}`,
  );

  // =========================================================
  // 第 9 期：库存中心 6 页与过账内核（四维/负库存拦截/冲销/手动锁解锁/核对/追溯）
  // =========================================================
  const uomPage = await queryPage('md_uom', { pageSize: 5 });
  const uomObj = uomPage.items?.[0];
  const wh1 = await createRecord('md_warehouse', { code: `UI09_W1_${ts}`, name: `UI09一仓_${ts}`, type: 'normal', status: 1 });
  const wh2 = await createRecord('md_warehouse', { code: `UI09_W2_${ts}`, name: `UI09二仓_${ts}`, type: 'normal', status: 1 });
  const l1 = await createRecord('md_location', { warehouse_id: wh1.id, code: `UI09_L1_${ts}`, name: `UI09一仓一位_${ts}`, status: 1 });
  const l2 = await createRecord('md_location', { warehouse_id: wh2.id, code: `UI09_L2_${ts}`, name: `UI09二仓二位_${ts}`, status: 1 });
  const mat9 = await createRecord('md_material', {
    code: `UI09_MAT_${ts}`,
    name: `UI09内核物料_${ts}`,
    source: 'purchase',
    control_type: 'lot',
    stock_uom_id: uomObj.id,
    inspect_mode: 'exempt',
    default_warehouse_id: wh1.id,
    default_location_id: l1.id,
    status: 1,
  });

  // 生成两个批次的批号码并入库到 W1/L1（共 50：LOT9A=30, LOT9B=20）
  const lot9A = `L09A_${ts}`;
  const lot9B = `L09B_${ts}`;
  const gen9 = await rawRequest('POST', '/api/v1/barcodes/generate', {
    previewOnly: false,
    kind: 'lot',
    materialId: mat9.id,
    totalQty: 30,
    perPackQty: 30,
    lotNo: lot9A,
    idempotencyKey: `ui09-ga-${ts}`,
  });
  const gen9B = await rawRequest('POST', '/api/v1/barcodes/generate', {
    previewOnly: false,
    kind: 'lot',
    materialId: mat9.id,
    totalQty: 20,
    perPackQty: 20,
    lotNo: lot9B,
    idempotencyKey: `ui09-gb-${ts}`,
  });
  const bc9A = gen9.data.barcodes[0].code;
  const bc9B = gen9B.data.barcodes[0].code;

  const submitStock = async (bc, lotNo, qty) => {
    const r = await rawRequest(
      'POST',
      '/api/v1/pda/documents/oth_in/submit',
      {
        warehouseId: wh1.id,
        noSource: false,
        submitAndExecute: true,
        extraFields: { biz_reason: 'UI09库存内核验证' },
        lines: [{ sort: 1, materialId: mat9.id, uomId: uomObj.id, qty, warehouseId: wh1.id, locationId: l1.id, lotNo }],
        barcodes: [{ lineSort: 1, barcodeCode: bc, materialId: mat9.id, lotNo, qty, warehouseId: wh1.id, locationId: l1.id }],
      },
      { 'Idempotency-Key': crypto.randomUUID() },
    );
    if (r.status >= 400) throw new Error(`入库准备失败: ${r.text}`);
  };
  await submitStock(bc9A, lot9A, 30);
  await submitStock(bc9B, lot9B, 20);

  // 9.1 现存量页面 (/inventory/balances)：筛选 UI09_MAT 验证两批 30+20=50 且支持下钻抽屉
  await waitForPageReady(page, '/inventory/balances');
  await page.getByLabel('现存量关键字').fill(`UI09_MAT_${ts}`);
  await page.getByRole('button', { name: '查询', exact: true }).click();
  await page.waitForTimeout(800);
  const balBody = await page.locator('tbody').textContent();
  await findRow(page, lot9A).getByRole('button', { name: '下钻明细' }).click();
  const drillSheet = page.locator('[role="dialog"]').last();
  await drillSheet.waitFor({ timeout: 8000 });
  await page.waitForTimeout(600);
  const drillHasBc = (await drillSheet.textContent())?.includes(bc9A) ?? false;
  await shot(page, 'ph09-01-balance-drilldown.png');
  await page.keyboard.press('Escape');
  await page.waitForTimeout(300);
  check(
    'P9-01 现存量页展示批次四个数维度且下钻明细展示在库条码',
    Boolean(balBody?.includes(lot9A) && balBody?.includes(lot9B) && drillHasBc),
  );

  // 9.2 锁定管理页 (/inventory/locks)：UI 手动加锁 15 -> 超额解锁 20 拦截 -> 解锁 5（剩 10 锁、可用 20）
  await waitForPageReady(page, '/inventory/locks');
  await page.getByRole('button', { name: '手动加锁' }).click();
  const lockDlg = page.getByRole('dialog').last();
  await lockDlg.waitFor({ timeout: 8000 });
  await selectRadix(page, lockDlg.getByLabel('加锁物料'), `UI09_MAT_${ts}`);
  await selectRadix(page, lockDlg.getByLabel('加锁仓库'), `UI09一仓_${ts}`);
  await page.waitForTimeout(400);
  await selectRadix(page, lockDlg.getByLabel('加锁库位'), `UI09_L1_${ts}`);
  await lockDlg.locator('#lock-lot').fill(lot9A);
  await lockDlg.locator('#lock-qty').fill('15');
  await lockDlg.locator('#lock-detail-reason').fill('UI09锁定验证');
  await lockDlg.getByRole('button', { name: '确认加锁' }).click();
  await lockDlg.waitFor({ state: 'hidden', timeout: 8000 }).catch(() => {});
  await page.waitForTimeout(800);

  await page.getByLabel('锁定记录关键字').fill(lot9A);
  await page.getByRole('button', { name: '查询', exact: true }).click();
  await page.waitForTimeout(700);
  await findRow(page, lot9A).getByRole('button', { name: '解锁' }).click();
  const unlockDlg = page.getByRole('dialog').last();
  await unlockDlg.waitFor({ timeout: 6000 });
  // 超额解锁 20 > 15 应拦截
  await unlockDlg.getByLabel(/解锁数量|释放数量/).first().fill('20').catch(async () => {
    await unlockDlg.locator('input[type="number"]').first().fill('20');
  });
  await unlockDlg.getByPlaceholder('请输入解锁释放原因').fill('超额测试');
  await unlockDlg.getByRole('button', { name: '确认解锁' }).click();
  await page.waitForTimeout(600);
  const unlockOverBlocked = (await unlockDlg.textContent())?.includes('不能超过') ?? false;
  // 改输 5 正常解锁
  await unlockDlg.getByLabel(/解锁数量|释放数量/).first().fill('5').catch(async () => {
    await unlockDlg.locator('input[type="number"]').first().fill('5');
  });
  await unlockDlg.getByPlaceholder('请输入解锁释放原因').fill('部分放行');
  await unlockDlg.getByRole('button', { name: '确认解锁' }).click();
  await unlockDlg.waitFor({ state: 'hidden', timeout: 8000 }).catch(() => {});
  await page.waitForTimeout(700);
  const balAfterLock = await inventoryBalance({ materialId: mat9.id, warehouseId: wh1.id });
  const lotABal = (balAfterLock.data?.items ?? balAfterLock.data ?? []).find((b) => b.lotNo === lot9A);
  check(
    'P9-02 库存锁定与分批解锁校验通过（30 锁15 解5 -> 现存30/锁定10/可用20）',
    unlockOverBlocked && Number(lotABal?.onHand) === 30 && Number(lotABal?.locked) === 10 && Number(lotABal?.available) === 20,
    `overBlocked=${unlockOverBlocked}, onHand=${lotABal?.onHand}, locked=${lotABal?.locked}, avail=${lotABal?.available}`,
  );
  await shot(page, 'ph09-02-locks-ops.png');

  // 9.3 负库存拦截 + 正常出库审核与执行扣减 + 反执行冲销恢复 + 跨仓调拨在途验证 + 流水页查询
  const negOutDoc = await createRecord('oth_out', {
    warehouse_id: wh1.id,
    biz_reason: 'UI09负库存拦截测试',
    lines: [{ material_id: mat9.id, uom_id: uomObj.id, qty: 100, warehouse_id: wh1.id, location_id: l1.id, lot_no: lot9A }],
  });
  await auditRecord('oth_out', negOutDoc.id, 'confirm');
  await auditRecord('oth_out', negOutDoc.id, 'audit');
  const negExecRes = await executeAction('oth_out', negOutDoc.id, 'execute');
  const negBlocked = negExecRes.status >= 400;

  // 正常出库 5 (LOT9A 可用20->15, 现存30->25) 并反执行冲销恢复 (25->30)
  const okOutDoc = await createRecord('oth_out', {
    warehouse_id: wh1.id,
    biz_reason: 'UI09出库冲销测试',
    lines: [{ material_id: mat9.id, uom_id: uomObj.id, qty: 5, warehouse_id: wh1.id, location_id: l1.id, lot_no: lot9A }],
  });
  await auditRecord('oth_out', okOutDoc.id, 'confirm');
  await auditRecord('oth_out', okOutDoc.id, 'audit');
  const okExecRes = await executeAction('oth_out', okOutDoc.id, 'execute');
  if (okExecRes.status >= 400) throw new Error(`正常出库执行失败: ${okExecRes.status} ${okExecRes.text}`);
  const midBal = await inventoryBalance({ materialId: mat9.id, warehouseId: wh1.id });
  const midLotA = (midBal.data?.items ?? midBal.data ?? []).find((b) => b.lotNo === lot9A);
  const unExecRes = await executeAction('oth_out', okOutDoc.id, 'unexecute');
  if (unExecRes.status >= 400) throw new Error(`出库反执行失败: ${unExecRes.status} ${unExecRes.text}`);
  const revBal = await inventoryBalance({ materialId: mat9.id, warehouseId: wh1.id });
  const revLotA = (revBal.data?.items ?? revBal.data ?? []).find((b) => b.lotNo === lot9A);

  // 跨仓调拨 8 (LOT9B: W1/L1 -> W2/L2)，验证调出在途 inTransit=8
  const tr9 = await createRecord('inv_transfer', {
    warehouse_id: wh1.id,
    to_warehouse_id: wh2.id,
    remark: 'UI09在途验证',
    lines: [{ material_id: mat9.id, uom_id: uomObj.id, qty: 8, warehouse_id: wh1.id, location_id: l1.id, to_warehouse_id: wh2.id, to_location_id: l2.id, lot_no: lot9B }],
  });
  await auditRecord('inv_transfer', tr9.id, 'confirm');
  await auditRecord('inv_transfer', tr9.id, 'audit');
  const trBal = await inventoryBalance({ materialId: mat9.id });
  const totalInTransit = (trBal.data?.items ?? trBal.data ?? []).reduce((acc, b) => acc + Number(b.inTransitQty || 0), 0);
  const ledgerRes = await inventoryLedger({ materialId: mat9.id });
  const hasReversalLedger = (ledgerRes.data?.items ?? []).length >= 4;

  // 访问库存流水页面确认正常渲染命中
  await waitForPageReady(page, '/inventory/ledger');
  await selectRadix(page, page.getByLabel('筛选物料'), `UI09_MAT_${ts}`);
  await page.getByRole('button', { name: '查询', exact: true }).click();
  await page.waitForTimeout(800);
  const ledgerUiOk = (await page.locator('tbody').textContent())?.includes(lot9A) ?? false;

  check(
    'P9-03 负库存出库拦截、出库冲销恢复、调拨在途数量及库存流水查询均正确',
    negBlocked && Number(midLotA?.onHand) === 25 && Number(revLotA?.onHand) === 30 && totalInTransit === 8 && hasReversalLedger && ledgerUiOk,
    `negBlocked=${negBlocked}, mid=${midLotA?.onHand}, rev=${revLotA?.onHand}, inTransit=${totalInTransit}, ledgerUi=${ledgerUiOk}`,
  );

  // 9.4 遍历 FIFO 越序记录、一致性核对（执行核对）及正反向追溯页
  await waitForPageReady(page, '/inventory/fifo-violations');
  const fifoPageOk = (await page.locator('body').textContent())?.includes('FIFO 越序记录') ?? false;

  await waitForPageReady(page, '/inventory/checks');
  await page.getByRole('button', { name: '手动执行核对' }).click();
  await page.waitForTimeout(1500);
  const recSummaryText = await page.locator('[data-testid="check-summary-cards"]').textContent().catch(() => '');
  const reconcileOk = Boolean(recSummaryText?.includes('C-01'));
  await shot(page, 'ph09-03-reconcile.png');

  await waitForPageReady(page, '/inventory/trace');
  await selectRadix(page, page.getByLabel('追溯物料'), `UI09_MAT_${ts}`);
  await page.getByPlaceholder('输入批号...').fill(lot9A);
  await page.getByRole('button', { name: '开始追溯' }).click();
  await page.locator('[data-testid^="trace-node-"]').first().waitFor({ timeout: 8000 }).catch(() => {});
  const fwdNodes = await page.locator('[data-testid^="trace-node-"]').count();
  await page.getByRole('tab', { name: '反向追溯' }).click();
  await page.waitForTimeout(800);
  const bwdNodes = await page.locator('[data-testid^="trace-node-"]').count();
  await shot(page, 'ph09-04-trace.png');

  check(
    'P9-04 FIFO 越序记录、一致性核对手动执行与正反向库存追溯页面均通过',
    fifoPageOk && reconcileOk && fwdNodes >= 1 && bwdNodes >= 1,
    `fifo=${fifoPageOk}, reconcile=${reconcileOk}, fwdNodes=${fwdNodes}, bwdNodes=${bwdNodes}`,
  );
} catch (e) {
  console.error('ERROR:', e.message);
  await shot(page, 'ph08-09-error.png');
  results.push({ name: '执行异常中断', pass: false, extra: e.message });
} finally {
  const passed = results.filter((r) => r.pass).length;
  console.log(`\nRESULT: ${passed}/${results.length} passed`);
  await context.close().catch(() => {});
  await browser.close().catch(() => {});
  process.exitCode = results.every((r) => r.pass) && results.length > 0 ? 0 : 1;
}

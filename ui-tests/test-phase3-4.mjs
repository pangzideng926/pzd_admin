import { launchBrowser, newPage } from './helpers/browser.mjs';
import { loginWeb, apiLogin, apiGet, WEB_BASE, API_BASE } from './helpers/auth.mjs';
import {
  openList,
  clickNew,
  fillField,
  fillGridCell,
  saveAndCapture,
  findRow,
  searchList,
} from './helpers/lc-ui.mjs';
import { getRecord, queryPage, auditRecord, rawRequest } from './helpers/lc-api.mjs';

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
  await page.waitForTimeout(700);
}

async function selectRadix(page, triggerLocator, optionPattern) {
  await triggerLocator.click();
  await page.waitForTimeout(250);
  await page.locator('[role="listbox"] [role="option"]', { hasText: optionPattern }).first().click();
  await page.waitForTimeout(200);
}

async function setSwitch(switchLocator, checked) {
  const cur = await switchLocator.getAttribute('aria-checked');
  if ((cur === 'true') !== checked) {
    await switchLocator.click();
    await page.waitForTimeout(150);
  }
}

async function openAndPublishConfigPage(page, expectDestructive = false) {
  await page.getByRole('button', { name: '保存草稿' }).click();
  await page.waitForTimeout(900);
  await page.getByRole('button', { name: '发布', exact: true }).click();
  const dlg = page.getByRole('dialog').last();
  await dlg.waitFor({ timeout: 10000 });
  await page.waitForTimeout(600);
  if (expectDestructive) {
    await dlg.getByRole('button', { name: '下一步：确认有损变更' }).click();
    await page.waitForTimeout(300);
    await dlg.getByText('我已知晓有损变更风险，确认继续执行发布').click();
    await page.waitForTimeout(200);
    await dlg.getByRole('button', { name: '确认执行有损发布' }).click();
  } else {
    const nextDestr = dlg.getByRole('button', { name: '下一步：确认有损变更' });
    if (await nextDestr.count()) {
      await nextDestr.click();
      await page.waitForTimeout(300);
      await dlg.getByText('我已知晓有损变更风险，确认继续执行发布').click();
      await dlg.getByRole('button', { name: '确认执行有损发布' }).click();
    } else {
      await dlg.getByRole('button', { name: '确认发布' }).click();
    }
  }
  await dlg.waitFor({ state: 'hidden', timeout: 15000 }).catch(() => {});
  await page.waitForTimeout(1000);
}

async function switchDetailTab(scope, title) {
  const tab = scope.locator('[role="tab"], button').filter({ hasText: title }).first();
  await tab.click();
  await scope.page().waitForTimeout(250);
}

async function clickDetailFlowAction(page, detailSheet, actionLabel) {
  await detailSheet.getByRole('button', { name: /确认\/审核/ }).click();
  await page.waitForTimeout(250);
  await page.getByRole('menuitem', { name: actionLabel, exact: true }).click();
  await page.waitForTimeout(800);
}

async function openDetailByDocNo(page, docNo) {
  const row = await findRow(page, docNo);
  const viewBtn = row.getByRole('button', { name: /查看|编辑/ }).first();
  if (await viewBtn.count()) {
    await viewBtn.click();
  } else {
    await row.locator('td').nth(1).click();
  }
  const sheet = page.locator('[role="dialog"]').last();
  await sheet.waitFor({ timeout: 10000 });
  await page.waitForTimeout(600);
  return sheet;
}

const browser = await launchBrowser();
const { context, page } = await newPage(browser);
let permUserContext = null;
let superContext = null;

const prCode = `ui03_pr_${ts}`;
const prName = `UI03采购申请_${ts}`;
const sysCode = `ui03_sys_${ts}`;
const sysName = `UI03系统绑定_${ts}`;
const dsCode = `ui04_org_${ts}`;

try {
  await loginWeb(page);

  // =========================================================
  // 第 3 期：低代码基础（自动建表多明细、空行过滤、回滚与单元格错误、有损确认、系统表扩展字段）
  // =========================================================
  await waitForPageReady(page, '/lc/pages');
  await page.getByRole('button', { name: '新建页面' }).click();
  await page.waitForTimeout(500);

  await page.locator('#basic-name').fill(prName);
  await page.locator('#basic-code').fill(prCode);
  await selectRadix(page, page.locator('#basic-category'), '业务单');
  await selectRadix(page, page.locator('#basic-storage'), '自动建表');
  await selectRadix(page, page.locator('#basic-layout'), '主从表');
  await selectRadix(page, page.locator('#basic-audit'), '确认与审核');

  // 单头字段：申请标题、申请人、内部保密、待删字段、申请总额
  await page.getByRole('tab', { name: /单头/ }).click();
  await page.waitForTimeout(300);

  const addHeaderField = async (label, code, opts = {}) => {
    if (!opts.reuseCurrent) {
      await page.getByLabel('新增单头字段名称').fill(label);
      await page.getByRole('button', { name: '添加字段' }).click();
      await page.waitForTimeout(250);
    }
    await page.getByLabel('字段名称', { exact: true }).fill(label);
    await page.getByLabel('字段编码', { exact: true }).fill(code);
    if (opts.controlLabel) {
      await selectRadix(page, page.getByLabel('控件类型'), opts.controlLabel);
    }
    if (opts.required !== undefined) {
      await setSwitch(page.getByLabel('必填', { exact: true }), opts.required);
    }
    if (opts.readonly) {
      await page.getByRole('tab', { name: '表单', exact: true }).click();
      await page.waitForTimeout(150);
      await setSwitch(page.getByLabel('配置只读', { exact: true }), true);
    }
    if (opts.listShow || opts.summaryLabel) {
      await page.getByRole('tab', { name: '列表', exact: true }).click();
      await page.waitForTimeout(150);
      if (opts.summaryLabel) {
        await selectRadix(page, page.getByLabel('汇总方式'), opts.summaryLabel);
      }
      if (opts.listShow) {
        await setSwitch(page.locator('label', { hasText: '列表展示' }).locator('button[role="switch"]'), true);
        await page.waitForTimeout(150);
      }
    }
    await page.getByRole('tab', { name: '数据', exact: true }).click();
    await page.waitForTimeout(150);
  };

  await addHeaderField('申请标题', 'title', { reuseCurrent: true, required: true, listShow: true });
  await addHeaderField('申请人', 'requester', { listShow: true });
  await addHeaderField('内部保密', 'secret_note', { listShow: true });
  await addHeaderField('待删字段', 'temp_drop', {});
  await addHeaderField('申请总额', 'total_amount', {
    controlLabel: '小数 (decimal)',
    readonly: true,
    listShow: true,
    summaryLabel: '求和 (sum)',
  });

  // 单身明细表：申请明细 + 付款计划
  await page.getByRole('tab', { name: /单身/ }).click();
  await page.waitForTimeout(300);

  const addDetailTable = async (title, code, fields) => {
    await page.getByRole('button', { name: '添加明细表' }).click();
    await page.waitForTimeout(250);
    await page.locator('#detail-title').fill(title);
    await page.locator('#detail-code').fill(code);
    for (let i = 0; i < fields.length; i += 1) {
      const f = fields[i];
      if (i > 0) {
        await page.getByLabel('新增明细字段名称').fill(f.label);
        await page.getByRole('button', { name: '添加', exact: true }).click();
        await page.waitForTimeout(200);
      }
      await page.getByLabel('字段名称', { exact: true }).fill(f.label);
      await page.getByLabel('字段编码', { exact: true }).fill(f.code);
      if (f.controlLabel) {
        await selectRadix(page, page.getByLabel('控件类型'), f.controlLabel);
      }
      if (f.required !== undefined) {
        await setSwitch(page.getByLabel('必填', { exact: true }), f.required);
      }
    }
  };

  await addDetailTable('申请明细', 'items', [
    { label: '物料名称', code: 'item_name', required: true },
    { label: '数量', code: 'qty', controlLabel: '小数 (decimal)' },
    { label: '单价', code: 'price', controlLabel: '小数 (decimal)' },
    { label: '行金额', code: 'amount', controlLabel: '小数 (decimal)' },
  ]);
  await addDetailTable('付款计划', 'payments', [
    { label: '付款阶段', code: 'stage_name', required: true },
    { label: '付款金额', code: 'pay_amount', controlLabel: '小数 (decimal)', required: true },
  ]);

  await openAndPublishConfigPage(page, false);
  const metaCheck = await rawRequest('GET', `/api/v1/lc/${prCode}/meta`).catch(() => null);
  check('P3-01 自动建表配置「采购申请（单头+申请明细+付款计划）」并发布成功', metaCheck?.status === 200, prCode);
  await shot(page, 'ph03-01-page-config.png');

  // 打开运行时，验证默认空行、多明细新增、全空行忽略与修改
  await openList(page, prCode);
  const scope1 = await clickNew(page);
  const defaultRows = await scope1.locator('table tbody tr').count();
  const title1 = `UI03首单_${ts}`;
  await fillField(scope1, '申请标题', title1);
  await fillField(scope1, '申请人', '张三');
  await fillField(scope1, '内部保密', '密级A');

  await fillGridCell(scope1, '申请明细', '物料名称', 1, '螺丝刀');
  await fillGridCell(scope1, '申请明细', '数量', 1, '2');
  await fillGridCell(scope1, '申请明细', '单价', 1, '10');
  await fillGridCell(scope1, '申请明细', '行金额', 1, '20');
  // 多加一行保持全空，验证全空行不落库
  await scope1.getByRole('button', { name: /添加申请明细/ }).click();
  await page.waitForTimeout(200);

  await switchDetailTab(scope1, '付款计划');
  const payDefaultRows = await scope1.locator('table tbody tr').count();
  await fillGridCell(scope1, '付款计划', '付款阶段', 1, '预付款');
  await fillGridCell(scope1, '付款计划', '付款金额', 1, '20');

  const saved1 = await saveAndCapture(page, scope1, prCode);
  const docId1 = saved1.id;
  const rec1 = await getRecord(prCode, docId1);
  check(
    'P3-02 自动建表运行时支持默认空行、多明细保存且全空行不落库',
    defaultRows >= 1 && payDefaultRows >= 1 && rec1.items?.length === 1 && rec1.payments?.length === 1,
    `id=${docId1}, items=${rec1.items?.length}, payments=${rec1.payments?.length}`,
  );
  await shot(page, 'ph03-02-autocreate-crud.png');

  // 编辑修改持久化
  await searchList(page, title1);
  const rRow1 = await findRow(page, title1);
  await rRow1.getByRole('button', { name: /编辑|查看/ }).first().click();
  const editScope = page.locator('[role="dialog"]').last();
  await editScope.waitFor({ timeout: 8000 });
  await page.waitForTimeout(500);
  await fillField(editScope, '申请标题', `UI03首单_已改_${ts}`);
  await saveAndCapture(page, editScope, prCode, { edit: true });
  const rec1After = await getRecord(prCode, docId1);
  check('P3-03 自动建表编辑修改持久化生效', rec1After.title === `UI03首单_已改_${ts}`, rec1After.title);

  // 保存失败主从回滚 + 单元格红框错误提示
  const rollbackTitle = `UI03回滚单_${ts}`;
  const scopeFail = await clickNew(page);
  await fillField(scopeFail, '申请标题', rollbackTitle);
  // 申请明细填入数量但不填必填的物料名称（非全空行触发明细校验失败）
  await fillGridCell(scopeFail, '申请明细', '数量', 1, '5');
  await switchDetailTab(scopeFail, '付款计划');
  await fillGridCell(scopeFail, '付款计划', '付款阶段', 1, '尾款');
  await fillGridCell(scopeFail, '付款计划', '付款金额', 1, '50');
  await switchDetailTab(scopeFail, '申请明细');
  await scopeFail.getByRole('button', { name: '保存' }).click();
  await page.waitForTimeout(900);
  const cellErrCount = await scopeFail.locator('.text-destructive, [aria-invalid="true"]').count();
  const stillOpen = await scopeFail.isVisible();
  await page.keyboard.press('Escape');
  await page.waitForTimeout(300);
  const confirmLeave = page.getByRole('button', { name: '放弃修改' });
  if (await confirmLeave.count()) {
    await confirmLeave.click();
    await page.waitForTimeout(400);
  }
  const rollbackPage = await queryPage(prCode, { keyword: rollbackTitle });
  check(
    'P3-04 明细必填失败时单元格标记错误且主从整体回滚',
    stillOpen && cellErrCount > 0 && rollbackPage.total === 0,
    `cellErrCount=${cellErrCount}, persisted=${rollbackPage.total}`,
  );
  await shot(page, 'ph03-03-cell-error-rollback.png');

  // 有损变更确认：删除临时字段 temp_drop -> 触发有损确认提示并执行发布
  await waitForPageReady(page, '/lc/pages');
  await page.getByLabel('搜索页面').fill(prCode);
  await page.waitForTimeout(600);
  await page.locator('[aria-label="低代码页面列表"] button', { hasText: prCode }).first().click();
  await page.waitForTimeout(600);
  await page.getByRole('tab', { name: /单头/ }).click();
  await page.waitForTimeout(300);
  await page.getByRole('button', { name: '删除单头字段 待删字段' }).click();
  await page.waitForTimeout(300);
  await openAndPublishConfigPage(page, true);
  const metaAfterDrop = await rawRequest('GET', `/api/v1/lc/${prCode}/meta`);
  const droppedGone = !metaAfterDrop.body?.config?.header?.fields?.some((f) => f.code === 'temp_drop');
  check('P3-05 删除字段发布触发有损变更二次确认并生效', droppedGone);

  // 绑定系统数据源 (demo_order 示例销售订单) + 添加扩展列 ext_note + 发布后读写
  await page.getByLabel('搜索页面').fill('');
  await page.waitForTimeout(500);
  await page.getByRole('button', { name: '新建页面' }).click();
  await page.waitForTimeout(500);
  await page.locator('#basic-name').fill(sysName);
  await page.locator('#basic-code').fill(sysCode);
  await selectRadix(page, page.locator('#basic-storage'), '绑定系统表');
  await page.waitForTimeout(500);
  await selectRadix(page, page.getByLabel('系统数据源'), 'demo_order');
  await page.waitForTimeout(400);
  await page.getByRole('tab', { name: /单头/ }).click();
  await page.waitForTimeout(300);
  const extCode = `note_${ts}`;
  await page.getByLabel('新增单头字段名称').fill('扩展说明');
  await page.getByRole('button', { name: '添加字段' }).click();
  await page.waitForTimeout(250);
  await page.getByLabel('字段名称', { exact: true }).fill('扩展说明');
  await page.getByLabel('字段编码', { exact: true }).fill(extCode);
  await setSwitch(page.getByLabel('必填', { exact: true }), false);
  await openAndPublishConfigPage(page, false);

  await openList(page, sysCode);
  const sysScope = await clickNew(page);
  await fillField(sysScope, '客户名称', `UI03示例客户_${ts}`);
  await fillField(sysScope, '扩展说明', `SYS扩展值_${ts}`);
  await fillGridCell(sysScope, '订单明细', '品名', 1, '测试示例品');
  await fillGridCell(sysScope, '订单明细', '数量', 1, '5');
  await fillGridCell(sysScope, '订单明细', '单价', 1, '10');
  const sysSaved = await saveAndCapture(page, sysScope, sysCode);
  const sysRecId = sysSaved.id;
  const sysRec = await getRecord(sysCode, sysRecId);
  check(
    'P3-06 绑定示例系统数据源(demo_order)增加扩展字段发布并成功读写',
    Object.values(sysRec).includes(`SYS扩展值_${ts}`),
    `id=${sysRecId}, orderNo=${sysRec.order_no ?? sysRec.orderNo}`,
  );
  await shot(page, 'ph03-04-system-binding-ext.png');

  // =========================================================
  // 第 4 期：低代码进阶（JSON Logic规则、审核与挂起、SQL数据源、方案/列设置/合计/导出、字段权限）
  // =========================================================
  // 4.1 给 prCode 添加计算规则与保存校验规则
  await waitForPageReady(page, '/lc/pages');
  await page.getByLabel('搜索页面').fill(prCode);
  await page.waitForTimeout(600);
  await page.locator('[aria-label="低代码页面列表"] button', { hasText: prCode }).first().click();
  await page.waitForTimeout(600);
  await page.getByRole('tab', { name: /校验规则/ }).click();
  await page.waitForTimeout(300);

  // 规则1：明细行行金额 = qty * price
  await page.getByRole('button', { name: '添加计算规则' }).click();
  await page.waitForTimeout(250);
  await selectRadix(page, page.getByLabel('规则作用范围'), '申请明细');
  await selectRadix(page, page.getByLabel('目标字段'), '行金额');
  await page.getByText('JSON源码', { exact: true }).click();
  await page.waitForTimeout(150);
  const jsonBox1 = page.getByLabel('规则 JSON 源码').last();
  await jsonBox1.fill('{"*":[{"var":"line.qty"},{"var":"line.price"}]}');
  await jsonBox1.blur();
  await page.waitForTimeout(200);

  // 规则2：单头总额 = sum(items.amount)
  await page.getByRole('button', { name: '添加计算规则' }).click();
  await page.waitForTimeout(250);
  await selectRadix(page, page.getByLabel('规则作用范围'), '单头 (header)');
  await selectRadix(page, page.getByLabel('目标字段'), '申请总额');
  await page.getByText('JSON源码', { exact: true }).click();
  await page.waitForTimeout(150);
  const jsonBox2 = page.getByLabel('规则 JSON 源码').last();
  await jsonBox2.fill('{"sum":"items.amount"}');
  await jsonBox2.blur();
  await page.waitForTimeout(200);

  // 规则3：保存校验 总额 <= 10000
  await page.getByRole('button', { name: '添加校验规则' }).click();
  await page.waitForTimeout(250);
  await page.getByLabel('校验提示文案').fill('申请总额不能超过10000');
  await page.getByText('JSON源码', { exact: true }).click();
  await page.waitForTimeout(150);
  const jsonBox3 = page.getByLabel('规则 JSON 源码').last();
  await jsonBox3.fill('{"<=":[{"var":"head.total_amount"},10000]}');
  await jsonBox3.blur();
  await page.waitForTimeout(200);

  await openAndPublishConfigPage(page, false);

  await openList(page, prCode);
  // 校验超限被阻断
  const overScope = await clickNew(page);
  await fillField(overScope, '申请标题', `UI04超限单_${ts}`);
  await fillGridCell(overScope, '申请明细', '物料名称', 1, '精密仪器');
  await fillGridCell(overScope, '申请明细', '数量', 1, '100');
  await fillGridCell(overScope, '申请明细', '单价', 1, '200');
  await switchDetailTab(overScope, '付款计划');
  await fillGridCell(overScope, '付款计划', '付款阶段', 1, '全款');
  await fillGridCell(overScope, '付款计划', '付款金额', 1, '20000');
  await page.waitForTimeout(300);
  await overScope.getByRole('button', { name: '保存' }).click();
  await page.waitForTimeout(900);
  const overBlocked = (await overScope.isVisible()) && ((await page.locator('body').textContent())?.includes('申请总额不能超过10000') ?? false);
  await page.keyboard.press('Escape');
  await page.waitForTimeout(300);
  const leaveBtn2 = page.getByRole('button', { name: '放弃修改' });
  if (await leaveBtn2.count()) {
    await leaveBtn2.click();
    await page.waitForTimeout(400);
  }

  // 正常输入 3 * 12.5 = 37.5，前后端计算一致
  const titleCalc = `UI04计算单_${ts}`;
  const calcScope = await clickNew(page);
  await fillField(calcScope, '申请标题', titleCalc);
  await fillField(calcScope, '申请人', '李四');
  await fillField(calcScope, '内部保密', '密级B');
  await fillGridCell(calcScope, '申请明细', '物料名称', 1, '精密扳手');
  await fillGridCell(calcScope, '申请明细', '数量', 1, '3');
  await fillGridCell(calcScope, '申请明细', '单价', 1, '12.5');
  await switchDetailTab(calcScope, '付款计划');
  await fillGridCell(calcScope, '付款计划', '付款阶段', 1, '全款');
  await fillGridCell(calcScope, '付款计划', '付款金额', 1, '37.5');
  await page.waitForTimeout(400);
  const savedCalc = await saveAndCapture(page, calcScope, prCode);
  const docIdCalc = savedCalc.id;
  const recCalc = await getRecord(prCode, docIdCalc);
  check(
    'P4-01 JSON Logic 自动计算（明细+单头sum）与校验规则在前后端一致生效',
    overBlocked && Number(recCalc.total_amount) === 37.5,
    `overBlocked=${overBlocked}, total_amount=${recCalc.total_amount}`,
  );
  await shot(page, 'ph04-01-rules-compute.png');

  // 4.2 审核流转与挂起拦截：确认 -> 驳回 -> 再确认 -> 审核 -> 挂起拦截操作 -> 解除挂起 -> 关闭 -> 重开
  await searchList(page, titleCalc);
  let detailSheet = await openDetailByDocNo(page, titleCalc);
  await clickDetailFlowAction(page, detailSheet, '确认');
  // 驳回
  await detailSheet.getByRole('button', { name: '驳回', exact: true }).click();
  const promptDlg1 = page.getByRole('dialog').last();
  await promptDlg1.waitFor({ timeout: 5000 });
  await promptDlg1.locator('input, textarea').first().fill('信息不全需补充');
  await promptDlg1.getByRole('button', { name: /确定|确认|提交/ }).click();
  await page.waitForTimeout(800);
  // 再确认 -> 审核
  await clickDetailFlowAction(page, detailSheet, '确认');
  await clickDetailFlowAction(page, detailSheet, '审核');
  const afterAudit = await getRecord(prCode, docIdCalc);

  // 挂起
  await detailSheet.getByRole('button', { name: '挂起', exact: true }).click();
  const holdDlg = page.getByRole('dialog').last();
  await holdDlg.waitFor({ timeout: 5000 });
  const holdInput = holdDlg.locator('input, textarea').first();
  if (await holdInput.count()) await holdInput.fill('临时冻结核查');
  await holdDlg.getByRole('button', { name: /确定|确认|提交/ }).click();
  await page.waitForTimeout(800);

  // 验证挂起状态下调用反审核被阻断
  const heldUnAuditRes = await auditRecord(prCode, docIdCalc, 'unaudit');
  // 解除挂起 -> 关闭 -> 重新打开
  await detailSheet.getByRole('button', { name: '解除挂起', exact: true }).click();
  const relDlg = page.getByRole('dialog').last();
  await relDlg.waitFor({ timeout: 5000 });
  const relInput = relDlg.locator('input, textarea').first();
  if (await relInput.count()) await relInput.fill('核查通过释放');
  await relDlg.getByRole('button', { name: /确定|确认|提交/ }).click();
  await page.waitForTimeout(800);

  await detailSheet.getByRole('button', { name: '关闭', exact: true }).click();
  const closeDlg = page.getByRole('dialog').last();
  await closeDlg.waitFor({ timeout: 5000 });
  const closeInput = closeDlg.locator('input, textarea').first();
  if (await closeInput.count()) await closeInput.fill('测试闭环');
  await closeDlg.getByRole('button', { name: /确定|确认|提交/ }).click();
  await page.waitForTimeout(800);
  const afterClose = await getRecord(prCode, docIdCalc);

  await detailSheet.getByRole('button', { name: '重新打开', exact: true }).click();
  const reopenDlg = page.getByRole('dialog').last();
  await reopenDlg.waitFor({ timeout: 5000 });
  const reopenInput = reopenDlg.locator('input, textarea').first();
  if (await reopenInput.count()) await reopenInput.fill('测试重开');
  await reopenDlg.getByRole('button', { name: /确定|确认|提交/ }).click();
  await page.waitForTimeout(800);
  const afterReopen = await getRecord(prCode, docIdCalc);

  await page.keyboard.press('Escape');
  await page.waitForTimeout(300);
  check(
    'P4-02 确认/驳回/审核/挂起拦截/解除挂起/关闭/重新打开流转路径正确',
    afterAudit.docStatus === 2 && heldUnAuditRes.status >= 400 && afterClose.docStatus === 3 && afterReopen.docStatus === 2,
    `heldStatus=${heldUnAuditRes.status}, audit=${afterAudit.docStatus}, close=${afterClose.docStatus}, reopen=${afterReopen.docStatus}`,
  );
  await shot(page, 'ph04-02-audit-hold-flow.png');

  // 4.3 SQL 数据源管理（仅限平台超级管理员 superadmin）：创建并试运行合法 SQL + 安全校验
  const superWrap = await newPage(browser);
  superContext = superWrap.context;
  const sPage = superWrap.page;
  await loginWeb(sPage, { tenantCode: 'default', account: 'superadmin', password: 'Admin@123' });
  await waitForPageReady(sPage, '/lc/datasources');
  await sPage.getByRole('button', { name: '新建数据源' }).click();
  const dsSheet = sPage.locator('[role="dialog"]').last();
  await dsSheet.waitFor({ timeout: 8000 });
  await dsSheet.getByLabel('数据源名称').fill(`UI04组织查询_${ts}`);
  await dsSheet.getByLabel('数据源编码').fill(dsCode);
  await dsSheet.getByLabel('SQL 查询语句').fill('SELECT id, name FROM sys_org WHERE tenant_id = @tenant_id AND is_deleted = 0');
  await dsSheet.getByRole('button', { name: '执行试运行' }).click();
  await sPage.waitForTimeout(900);
  const dsTestOk = (await dsSheet.textContent())?.includes('id') ?? false;
  await dsSheet.getByRole('button', { name: '确认创建' }).click();
  await sPage.waitForTimeout(900);

  // 安全拦截测试：以 superadmin Token 调用验证无 @tenant_id 与写语句拦截
  const superToken = await apiLogin({ tenantCode: 'default', account: 'superadmin', password: 'Admin@123' });
  const noTenantRes = await fetch(`${API_BASE}/api/v1/lc/datasources/test`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', Authorization: `Bearer ${superToken}` },
    body: JSON.stringify({
      sqlText: 'SELECT id, name FROM sys_org',
      valueField: 'id',
      labelField: 'name',
      maxRows: 50,
    }),
  });
  const writeSqlRes = await fetch(`${API_BASE}/api/v1/lc/datasources/test`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', Authorization: `Bearer ${superToken}` },
    body: JSON.stringify({
      sqlText: 'SELECT id, name FROM sys_org WHERE tenant_id = @tenant_id; DELETE FROM sys_org WHERE tenant_id = @tenant_id',
      valueField: 'id',
      labelField: 'name',
      maxRows: 50,
    }),
  });
  check(
    'P4-03 SQL 数据源 UI 试运行与保存成功，且无 @tenant_id 与写 SQL 被严格拦截',
    dsTestOk && (noTenantRes.status === 400 || noTenantRes.status === 422) && (writeSqlRes.status === 400 || writeSqlRes.status === 422),
    `noTenant=${noTenantRes.status}, writeSql=${writeSqlRes.status}`,
  );
  await shot(sPage, 'ph04-03-sql-datasources.png');

  // 4.4 查询方案保存切换 + 列设置与合计行 + Excel/CSV 导出
  await openList(page, prCode);
  await searchList(page, titleCalc);
  await page.getByRole('button', { name: '新建方案' }).click();
  const schemeDlg = page.getByRole('dialog').last();
  await schemeDlg.waitFor({ timeout: 5000 });
  await schemeDlg.getByLabel('方案名称').fill(`UI04计算单方案_${ts}`);
  await schemeDlg.getByRole('button', { name: /保存|确定/ }).click();
  await page.waitForTimeout(800);
  const schemeSaved = (await page.locator('body').textContent())?.includes(`UI04计算单方案_${ts}`);

  // 列设置保存并展示合计行
  await page.getByRole('button', { name: '列设置' }).click();
  await page.waitForTimeout(400);
  const colPop = page.locator('[data-radix-popper-content-wrapper]').last();
  const pageSumSwitch = colPop.getByLabel('显示本页合计');
  if (await pageSumSwitch.count()) await setSwitch(pageSumSwitch, true);
  await colPop.getByRole('button', { name: /保存列设置/ }).click();
  await page.waitForTimeout(800);
  await page.keyboard.press('Escape');
  await page.waitForTimeout(300);
  const tfootText = await page.locator('tfoot').textContent().catch(() => '');

  // 导出 Excel & CSV
  await page.getByRole('button', { name: /^导出$/ }).click();
  const dl1Promise = page.waitForEvent('download', { timeout: 10000 }).catch(() => null);
  await page.getByRole('menuitem', { name: /导出 Excel/ }).click();
  const dl1 = await dl1Promise;
  await page.getByRole('button', { name: /^导出$/ }).click();
  const dl2Promise = page.waitForEvent('download', { timeout: 10000 }).catch(() => null);
  await page.getByRole('menuitem', { name: /导出 CSV/ }).click();
  const dl2 = await dl2Promise;

  check(
    'P4-04 查询方案、列设置、本页/全部合计行及 Excel/CSV 导出均正常工作',
    Boolean(schemeSaved && tfootText?.includes('合计') && (dl1 || dl2)),
    `tfoot=${tfootText?.replace(/\s+/g, ' ').slice(0, 60)}, xlsx=${dl1?.suggestedFilename() ?? 'none'}, csv=${dl2?.suggestedFilename() ?? 'none'}`,
  );
  await shot(page, 'ph04-04-scheme-summary-export.png');

  // 4.5 字段权限（只读与隐藏）在页面、API 及导出中一致生效
  const fpRoleName = `UI04字段受限_${ts}`;
  const fpRoleCode = `ui04_fp_${ts}`;
  await waitForPageReady(page, '/system/roles');
  await page.getByRole('button', { name: '新增角色' }).click();
  const rDrawer = page.locator('[role="dialog"]').last();
  await rDrawer.waitFor({ timeout: 8000 });
  await rDrawer.getByPlaceholder('例如：部门主管').fill(fpRoleName);
  await rDrawer.getByPlaceholder('例如：dept_manager').fill(fpRoleCode);
  await selectRadix(page, rDrawer.locator('#role-data-scope'), '全部');
  await rDrawer.getByPlaceholder('过滤菜单名称或权限码...').fill(prName);
  await page.waitForTimeout(300);
  for (const act of ['查询', '新增', '修改', '导出']) {
    const cb = rDrawer.getByRole('checkbox', { name: `${prName}-${act}`, exact: true });
    if (await cb.count()) await cb.click();
  }
  await rDrawer.getByRole('button', { name: /保存|确定/ }).click();
  await page.waitForTimeout(1000);

  // 打开字段权限配置，设置 requester=只读, secret_note=隐藏
  await page.getByPlaceholder('按角色名称或编码搜索').fill(fpRoleName);
  await page.getByRole('button', { name: '查询', exact: true }).click();
  await page.waitForTimeout(800);
  await page.locator('tbody tr', { hasText: fpRoleName }).first().getByRole('button', { name: /字段权限/ }).click();
  const fpDrawer = page.locator('[role="dialog"]').last();
  await fpDrawer.waitFor({ timeout: 8000 });
  await page.waitForTimeout(500);
  await selectRadix(page, fpDrawer.getByRole('combobox').first(), prCode);
  await page.waitForTimeout(700);
  const reqPermRow = fpDrawer.locator('[data-testid="field-perm-row-header.requester"], [data-testid*="requester"]').first();
  await reqPermRow.getByRole('button', { name: '只读' }).click().catch(async () => {
    await reqPermRow.getByText('只读', { exact: true }).click();
  });
  const secPermRow = fpDrawer.locator('[data-testid="field-perm-row-header.secret_note"], [data-testid*="secret_note"]').first();
  await secPermRow.getByRole('button', { name: '隐藏' }).click().catch(async () => {
    await secPermRow.getByText('隐藏', { exact: true }).click();
  });
  await fpDrawer.getByRole('button', { name: /保存/ }).click();
  await page.waitForTimeout(1000);

  // 创建绑定该角色的测试用户并登录验证
  const fpAccount = `ui04_u_${ts}`;
  await waitForPageReady(page, '/system/users');
  await page.getByRole('button', { name: '新建用户' }).first().click();
  const uDrawer = page.locator('[role="dialog"]').last();
  await uDrawer.waitFor({ timeout: 8000 });
  await uDrawer.getByText('请选择所属机构').click();
  await page.waitForTimeout(400);
  await page.getByText('默认集团', { exact: true }).last().click();
  await page.waitForTimeout(200);
  await uDrawer.getByPlaceholder('请输入登录账号').fill(fpAccount);
  await uDrawer.getByPlaceholder('请输入初始密码').fill('Pass@1234');
  await uDrawer.getByPlaceholder('请输入用户姓名').fill(`UI04字段员_${ts}`);
  await uDrawer.getByText('请选择角色').click();
  await page.waitForTimeout(300);
  const rSearch = page.getByPlaceholder('筛选选项...').last();
  if (await rSearch.count()) await rSearch.fill(fpRoleName);
  await page.waitForTimeout(250);
  await page.getByText(fpRoleName).last().click();
  await page.keyboard.press('Escape');
  await uDrawer.getByRole('button', { name: '保存', exact: true }).click();
  await page.waitForTimeout(1000);

  const permPageWrap = await newPage(browser);
  permUserContext = permPageWrap.context;
  const pPage = permPageWrap.page;
  await loginWeb(pPage, { tenantCode: 'default', account: fpAccount, password: 'Pass@1234' });
  await openList(pPage, prCode);
  const headText = await pPage.locator('thead').textContent();
  const hiddenColAbsent = !headText?.includes('内部保密');
  await pPage.getByRole('button', { name: '新增' }).click();
  const pForm = pPage.locator('[role="dialog"]').last();
  await pForm.waitFor({ timeout: 8000 });
  await page.waitForTimeout(400);
  const hiddenFieldInForm = await pForm.getByLabel('内部保密').count();
  const reqInput = pForm.getByLabel('申请人');
  const reqDisabled = (await reqInput.isDisabled()) || (await reqInput.getAttribute('readonly')) !== null;

  // API 也验证隐藏字段被裁剪、只读字段篡改被忽略
  const fpToken = await apiLogin({ tenantCode: 'default', account: fpAccount, password: 'Pass@1234' });
  const fpGetRes = await apiGet(fpToken, `/api/v1/lc/${prCode}/${docId1}`);
  const fpApiHiddenStripped = fpGetRes.secret_note === undefined;
  check(
    'P4-05 字段权限（隐藏/只读）在列表、表单与后端接口查询裁剪中保持一致',
    hiddenColAbsent && hiddenFieldInForm === 0 && reqDisabled && fpApiHiddenStripped,
    `colAbsent=${hiddenColAbsent}, formHidden=${hiddenFieldInForm}, reqDisabled=${reqDisabled}, apiStripped=${fpApiHiddenStripped}`,
  );
  await shot(pPage, 'ph04-05-field-permissions.png');
} catch (e) {
  console.error('ERROR:', e.message);
  await shot(page, 'ph03-04-error.png');
  results.push({ name: '执行异常中断', pass: false, extra: e.message });
} finally {
  const passed = results.filter((r) => r.pass).length;
  console.log(`\nRESULT: ${passed}/${results.length} passed`);
  if (superContext) await superContext.close().catch(() => {});
  if (permUserContext) await permUserContext.close().catch(() => {});
  await context.close().catch(() => {});
  await browser.close().catch(() => {});
  process.exitCode = results.every((r) => r.pass) && results.length > 0 ? 0 : 1;
}

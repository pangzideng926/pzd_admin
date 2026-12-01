import { WEB_BASE } from './auth.mjs';

/** 打开低代码列表页并等待工具栏就绪 */
export async function openList(page, code) {
  await page.goto(`${WEB_BASE}/lc/${code}`);
  await page.getByRole('button', { name: /新\s*增/ }).first().waitFor({ timeout: 20000 });
  await page.waitForTimeout(600);
}

/** 点击“新增”，返回抽屉（role=dialog 中标题含“新增”的那个） */
export async function clickNew(page) {
  await page.getByRole('button', { name: /新\s*增/ }).first().click();
  const drawer = page.locator('[role="dialog"]').last();
  await drawer.waitFor({ timeout: 10000 });
  await page.waitForTimeout(800);
  return drawer;
}

/** 填写单头文本/数字/日期字段（按 label 精确匹配 aria-label） */
export async function fillField(scope, label, value) {
  const input = scope.getByLabel(label, { exact: true }).first();
  await input.fill(String(value));
}

/** 单头 select（Radix）：点击 combobox 后在 Portal 中选 option */
export async function selectField(page, scope, label, optionName) {
  await scope.getByRole('combobox', { name: label, exact: true }).first().click();
  const option = page.getByRole('option', { name: optionName }).first();
  await option.waitFor({ timeout: 8000 });
  await option.click();
  await page.waitForTimeout(200);
}

/**
 * 在 Portal 的 option 列表中挑选最佳匹配项：
 * 优先“名称精确匹配”（选项文本 = 名称 + 数字ID，故精确 = 以名称开头且剩余部分全为数字），
 * 其次退化为第一个包含片段的选项。
 */
async function pickBestOption(page, nameFragment) {
  const all = page.getByRole('option');
  const count = await all.count();
  if (nameFragment) {
    const exactRe = new RegExp(`^${escapeRegExp(String(nameFragment))}\\d*$`);
    for (let i = 0; i < count; i++) {
      const text = ((await all.nth(i).textContent()) ?? '').trim();
      if (exactRe.test(text)) return all.nth(i);
    }
  }
  if (nameFragment) {
    const fuzzy = page.getByRole('option', { name: new RegExp(escapeRegExp(String(nameFragment))) }).first();
    if (await fuzzy.count()) return fuzzy;
  }
  return all.first();
}

/**
 * 单头 lookup 引用选择：打开 popover，按名称片段搜索并选择匹配项。
 * 注意：服务端 lookup 关键字仅匹配名称与ID，不匹配业务编码，因此必须传名称片段。
 * 多个选项含相同片段时优先选择名称精确匹配项（避免误选“UI-PDA免检品号料”之类的前缀重名）。
 */
export async function selectLookup(page, scope, label, nameFragment) {
  await scope.getByRole('combobox', { name: label, exact: true }).first().click();
  const search = page.getByLabel(`搜索${label}`, { exact: true });
  await search.waitFor({ timeout: 8000 });
  if (nameFragment) {
    await search.fill(String(nameFragment));
    await page.waitForTimeout(900);
  }
  let option = await pickBestOption(page, nameFragment);
  // 名称搜索不到时清空关键字从全量里选
  if (!(await option.count())) {
    await search.fill('');
    await page.waitForTimeout(800);
    option = await pickBestOption(page, nameFragment);
  }
  await option.waitFor({ timeout: 8000 });
  const text = await option.textContent();
  await option.click();
  await page.waitForTimeout(300);
  return text?.trim();
}

/** 明细网格文本/数字单元格（detailTitle=明细表名，如“单据明细”） */
export async function fillGridCell(scope, detailTitle, colLabel, row, value) {
  // 盘点类单据的 base qty 与扩展 book/diff qty 可能使用相同中文 label（如“账面数量/差异数量”），
  // 因此取第一个匹配控件；无重复标签的既有页面行为不变。
  const input = scope.getByLabel(`${detailTitle}-${colLabel}-第${row}行`, { exact: true }).first();
  await input.fill(String(value));
}

/** 明细网格 lookup 单元格（nameFragment 为名称片段，服务端不匹配编码；多选项时优先精确名称） */
export async function selectGridLookup(page, scope, detailTitle, colLabel, row, nameFragment) {
  const name = `${detailTitle}-${colLabel}-第${row}行`;
  await scope.getByRole('combobox', { name }).first().click();
  const search = page.getByLabel(`搜索${colLabel}`, { exact: true }).last();
  if ((await search.count()) && nameFragment) {
    await search.fill(String(nameFragment));
    await page.waitForTimeout(900);
  }
  let option = await pickBestOption(page, nameFragment);
  if (!(await option.count())) {
    if (await search.count()) {
      await search.fill('');
      await page.waitForTimeout(800);
    }
    option = await pickBestOption(page, nameFragment);
  }
  await option.waitFor({ timeout: 8000 });
  const text = await option.textContent();
  await option.click();
  await page.waitForTimeout(300);
  return text?.trim();
}

function escapeRegExp(s) {
  return s.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
}

/** 点击保存并等待成功（捕获创建/更新响应以提取 id 与单号） */
export async function saveAndCapture(page, scope, code, { edit = false } = {}) {
  const responsePromise = page.waitForResponse(
    (res) => res.url().includes(`/api/v1/lc/${code}`) && ['POST', 'PUT'].includes(res.request().method()),
    { timeout: 20000 },
  );
  await scope.getByRole('button', { name: /保\s*存/ }).first().click();
  const response = await responsePromise;
  const json = await response.json().catch(() => null);
  if (!response.ok()) {
    throw new Error(`保存 ${code} 失败 (${response.status()}): ${JSON.stringify(json).slice(0, 500)}`);
  }
  // 等抽屉关闭或成功 toast
  await page.waitForTimeout(1200);
  const data = json?.data ?? json;
  return {
    id: data?.id ? String(data.id) : null,
    docNo: data?.doc_no ?? data?.docNo ?? null,
    raw: data,
  };
}

/** 在列表中按单号找到行 */
export function findRow(page, docNo) {
  return page.locator('tbody tr', { hasText: docNo }).first();
}

/** 列表关键字搜索 */
export async function searchList(page, keyword) {
  await page.getByLabel('关键字', { exact: true }).fill(keyword);
  await page.getByRole('button', { name: /查\s*询/ }).first().click();
  await page.waitForTimeout(1200);
}

/** 勾选行后通过“确认/审核”下拉执行状态流转；自动关闭结果对话框 */
export async function auditRow(page, docNo, actionName) {
  const row = findRow(page, docNo);
  await row.waitFor({ timeout: 10000 });
  await row.getByRole('checkbox').first().click();
  await page.waitForTimeout(300);
  await page.getByRole('button', { name: /确认\/审核/ }).click();
  await page.waitForTimeout(400);
  await page.getByRole('menuitem', { name: actionName }).first().click();
  // 可能出现批量执行结果对话框
  await page.waitForTimeout(1500);
  const resultDialog = page.getByRole('dialog').filter({ hasText: '执行结果' });
  if (await resultDialog.count()) {
    const failBadge = resultDialog.getByText(/失败 [1-9]/);
    if (await failBadge.count()) {
      const detail = await resultDialog.textContent();
      throw new Error(`${actionName} 执行失败: ${detail.slice(0, 400)}`);
    }
    await resultDialog.getByRole('button', { name: '知道了' }).click();
    await page.waitForTimeout(400);
  }
  // 取消勾选，避免影响后续操作
  const stillChecked = await row.getByRole('checkbox').first().getAttribute('data-state').catch(() => null);
  if (stillChecked === 'checked') {
    await row.getByRole('checkbox').first().click();
  }
}

/** 完整审核链路：确认 → 审核（confirmAudit 流程） */
export async function confirmAndAudit(page, docNo) {
  await auditRow(page, docNo, '确认');
  await page.waitForTimeout(600);
  await auditRow(page, docNo, '审核');
  await page.waitForTimeout(600);
}

/** 在详情抽屉中执行“选单”拉单：勾选来源行并确定带入 */
export async function pullInDrawer(page, drawer, { sourceDocNo, quantities, ruleName } = {}) {
  await drawer.getByRole('button', { name: /选\s*单/ }).first().click();
  const dialog = page.getByRole('dialog', { name: '选单带入' });
  await dialog.waitFor({ timeout: 10000 });
  await page.waitForTimeout(1000);
  if (ruleName) {
    const ruleCombo = dialog.getByRole('combobox', { name: '拉单规则' });
    if (await ruleCombo.count()) {
      await ruleCombo.click();
      await page.getByRole('option', { name: new RegExp(escapeRegExp(ruleName)) }).first().click();
      await page.waitForTimeout(800);
    }
  }
  if (sourceDocNo) {
    await dialog.getByLabel('来源单号或关键字').fill(sourceDocNo);
    await dialog.getByRole('button', { name: /查\s*询/ }).click();
    await page.waitForTimeout(1500);
  }
  // 勾选全部候选行（或指定数量）
  const checkboxes = dialog.locator('[role="checkbox"][aria-label^="选择来源行"]');
  const count = await checkboxes.count();
  if (count === 0) throw new Error(`选单无候选行（来源 ${sourceDocNo}）`);
  for (let i = 0; i < count; i++) {
    const cb = checkboxes.nth(i);
    const label = await cb.getAttribute('aria-label');
    await cb.click();
    await page.waitForTimeout(200);
    if (quantities && label) {
      const qtyInput = dialog.getByLabel(label.replace('选择来源行', '拉取数量'));
      if (await qtyInput.count()) {
        await qtyInput.fill(String(quantities[i] ?? quantities[0]));
      }
    }
  }
  await dialog.getByRole('button', { name: '确定带入' }).click();
  await page.waitForTimeout(1200);
}

/** 读取列表行的状态徽标文本 */
export async function rowStatus(page, docNo) {
  const row = findRow(page, docNo);
  return row.textContent();
}

/**
 * 勾选行后通过“业务操作”下拉执行批量业务操作（如 执行过账/执行/反执行）。
 * 返回 { succeeded, failed, detail }；expectFailure=false 时若失败会抛错。
 */
export async function bizActionRow(page, docNo, actionName, { expectFailure = false } = {}) {
  const row = findRow(page, docNo);
  await row.waitFor({ timeout: 10000 });
  const checkbox = row.getByRole('checkbox').first();
  if ((await checkbox.getAttribute('data-state')) !== 'checked') {
    await checkbox.click();
    await page.waitForTimeout(300);
  }
  await page.getByRole('button', { name: '业务操作' }).click();
  await page.waitForTimeout(500);
  await page.getByRole('menuitem', { name: actionName, exact: true }).first().click();
  await page.waitForTimeout(2000);
  let detail = '';
  let succeeded = 0;
  let failed = 0;
  const resultDialog = page.getByRole('dialog').filter({ hasText: '执行结果' });
  if (await resultDialog.count()) {
    detail = (await resultDialog.textContent()) ?? '';
    const m = detail.match(/成功\s*(\d+)\s*条\s*\/\s*失败\s*(\d+)\s*条/);
    if (m) {
      succeeded = Number(m[1]);
      failed = Number(m[2]);
    } else {
      failed = /失败 [1-9]/.test(detail) ? 1 : 0;
      succeeded = failed ? 0 : 1;
    }
    await resultDialog.getByRole('button', { name: '知道了' }).click();
    await page.waitForTimeout(400);
  } else {
    // 单条或 toast 反馈：无对话框视为成功
    succeeded = 1;
  }
  // 取消勾选，避免影响后续操作
  const stillChecked = await row.getByRole('checkbox').first().getAttribute('data-state').catch(() => null);
  if (stillChecked === 'checked') {
    await row.getByRole('checkbox').first().click();
  }
  if (!expectFailure && failed > 0) {
    throw new Error(`${actionName} 执行失败: ${detail.slice(0, 400)}`);
  }
  return { succeeded, failed, detail };
}

/** 明细网格 lookup 单元格若当前为空则选择；已有值则跳过 */
export async function ensureGridLookup(page, scope, detailTitle, colLabel, row, nameFragment) {
  const name = `${detailTitle}-${colLabel}-第${row}行`;
  const combo = scope.getByRole('combobox', { name }).first();
  const text = ((await combo.textContent()) ?? '').trim();
  if (text && !text.startsWith('请选择')) {
    return text;
  }
  return selectGridLookup(page, scope, detailTitle, colLabel, row, nameFragment);
}

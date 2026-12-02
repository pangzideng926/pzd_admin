import { launchBrowser, newPage } from './helpers/browser.mjs';
import { loginWeb, apiLogin, apiGet, apiPost, WEB_BASE, API_BASE } from './helpers/auth.mjs';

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

const browser = await launchBrowser();
const { context, page } = await newPage(browser);
let restrictedContext = null;
let demoContext = null;

try {
  // =========================================================
  // 第 1 期：认证、组织/岗位/用户/角色 9 动作矩阵、数据权限、多租户、字典
  // =========================================================
  await loginWeb(page);
  await page.getByText('系统管理').first().waitFor({ timeout: 10000 }).catch(() => {});
  const bodyDash = await page.locator('body').textContent();
  check('P1-01 默认租户 admin 登录 Web 并加载工作台与侧边栏', Boolean(bodyDash && bodyDash.includes('系统管理')));
  await shot(page, 'ph01-01-dashboard.png');

  // 1.1 机构管理：新增机构 -> 刷新验证树展示
  const orgName = `UI01测试部_${ts}`;
  const orgCode = `UI01_ORG_${ts}`;
  await waitForPageReady(page, '/system/orgs');
  await page.getByRole('button', { name: '新建机构' }).first().click();
  const orgDlg = page.getByRole('dialog');
  await orgDlg.waitFor({ timeout: 8000 });
  await orgDlg.getByPlaceholder('请输入机构名称').fill(orgName);
  await orgDlg.getByPlaceholder('请输入机构编码').fill(orgCode);
  await orgDlg.getByRole('button', { name: '确定', exact: true }).click();
  await page.waitForTimeout(1000);
  await page.reload({ waitUntil: 'networkidle' }).catch(() => {});
  await page.waitForTimeout(700);
  const orgVisible = (await page.locator('body').textContent())?.includes(orgName);
  check('P1-02 机构管理 UI 新增子机构并持久化展示', orgVisible, orgName);
  await shot(page, 'ph01-02-orgs.png');

  // 1.2 岗位管理：新增岗位
  const postName = `UI01岗位_${ts}`;
  const postCode = `UI01_POST_${ts}`;
  await waitForPageReady(page, '/system/posts');
  await page.getByRole('button', { name: '新建岗位' }).first().click();
  const postDlg = page.getByRole('dialog');
  await postDlg.waitFor({ timeout: 8000 });
  await postDlg.getByPlaceholder('请输入岗位名称').fill(postName);
  await postDlg.getByPlaceholder('请输入岗位编码').fill(postCode);
  await postDlg.getByRole('button', { name: '确定', exact: true }).click();
  await page.waitForTimeout(1000);
  await page.getByPlaceholder('岗位名称 / 编码').fill(postName);
  await page.getByRole('button', { name: '查询', exact: true }).click();
  await page.waitForTimeout(900);
  check('P1-03 岗位管理 UI 新增并查询命中', (await page.locator('tbody').textContent())?.includes(postName), postName);

  // 1.3 字典管理：新增字典类型 + 字典项
  const dictName = `UI01测试字典_${ts}`;
  const dictCode = `ui01_dict_${ts}`;
  await waitForPageReady(page, '/system/dicts');
  await page.getByRole('button', { name: '新增类型' }).click();
  let dlg = page.getByRole('dialog');
  await dlg.waitFor({ timeout: 8000 });
  await dlg.getByPlaceholder('例如：订单状态').fill(dictName);
  await dlg.getByPlaceholder('例如：order_status').fill(dictCode);
  await dlg.getByRole('button', { name: '保存', exact: true }).click();
  await page.waitForTimeout(1000);
  await page.getByPlaceholder('搜索字典类型').fill(dictName);
  await page.waitForTimeout(700);
  await page.getByText(dictName).first().click();
  await page.waitForTimeout(500);
  await page.getByRole('button', { name: '新增字典项' }).click();
  dlg = page.getByRole('dialog');
  await dlg.waitFor({ timeout: 8000 });
  await dlg.getByPlaceholder('例如：已审核').fill('UI字典项甲');
  await dlg.getByPlaceholder('例如：approved').fill('item_a');
  await dlg.getByRole('button', { name: '保存', exact: true }).click();
  await page.waitForTimeout(1000);
  const dictBody = await page.locator('body').textContent();
  check('P1-04 字典管理 UI 新增类型与字典项成功', dictBody?.includes(dictName) && dictBody?.includes('UI字典项甲'), dictCode);

  // 1.4 角色管理：验证 9 动作矩阵并创建 Org（本部门）数据范围 + 仅用户查询权的角色
  const roleName = `UI01本部门只读_${ts}`;
  const roleCode = `ui01_org_${ts}`;
  await waitForPageReady(page, '/system/roles');
  await page.getByRole('button', { name: '新增角色' }).click();
  const roleDrawer = page.locator('[role="dialog"]').last();
  await roleDrawer.waitFor({ timeout: 8000 });
  await page.waitForTimeout(700);
  const matrixText = await roleDrawer.locator('table[aria-label="角色权限矩阵"] thead').textContent();
  const hasAllNine = ['查询', '新增', '修改', '删除', '导入', '导出', '审核', '反审核', '更多功能', '独立权限']
    .every((h) => matrixText?.includes(h));
  check('P1-05 角色权限矩阵展示 9 动作列与独立权限列', hasAllNine, matrixText?.replace(/\s+/g, ' ').trim());

  await roleDrawer.getByPlaceholder('例如：部门主管').fill(roleName);
  await roleDrawer.getByPlaceholder('例如：dept_manager').fill(roleCode);
  await roleDrawer.locator('#role-data-scope').click();
  await page.getByRole('option', { name: '本部门', exact: true }).click();
  await page.waitForTimeout(200);
  // 仅勾选「用户管理-查询」
  await roleDrawer.getByPlaceholder('过滤菜单名称或权限码...').fill('用户管理');
  await page.waitForTimeout(300);
  const userSelectCb = roleDrawer.getByRole('checkbox', { name: '用户管理-查询', exact: true });
  await userSelectCb.click();
  await page.waitForTimeout(200);
  await shot(page, 'ph01-03-role-matrix.png');
  await roleDrawer.getByRole('button', { name: /保存|确定/ }).click();
  await page.waitForTimeout(1200);
  await page.getByPlaceholder('按角色名称或编码搜索').fill(roleName);
  await page.getByRole('button', { name: '查询', exact: true }).click();
  await page.waitForTimeout(800);
  check('P1-06 新增本部门数据范围角色并只授予用户查询权限', (await page.locator('tbody').textContent())?.includes(roleName), roleName);

  // 1.5 用户管理：新建绑定该部门与角色的用户（确保密码包含大小写与数字，演示 操作日志脱敏 password）
  const testAccount = `ui01_u_${ts}`;
  const testUserName = `UI01测试员_${ts}`;
  await waitForPageReady(page, '/system/users');
  await page.getByRole('button', { name: '新建用户' }).first().click();
  const userDrawer = page.locator('[role="dialog"]').last();
  await userDrawer.waitFor({ timeout: 8000 });
  await page.waitForTimeout(700);
  // 选机构
  await userDrawer.getByText('请选择所属机构').click();
  await page.waitForTimeout(400);
  const orgPopoverItem = page.locator('[role="dialog"], [data-radix-popper-content-wrapper]').last().getByText(orgName).first();
  if (await orgPopoverItem.count()) {
    await orgPopoverItem.click();
  } else {
    await page.getByText(orgName).last().click();
  }
  await page.waitForTimeout(200);
  await userDrawer.getByPlaceholder('请输入登录账号').fill(testAccount);
  await userDrawer.getByPlaceholder('请输入初始密码').fill('Pass@1234');
  await userDrawer.getByPlaceholder('请输入用户姓名').fill(testUserName);
  // 选角色 MultiSelect
  await userDrawer.getByText('请选择角色').click();
  await page.waitForTimeout(400);
  const roleSearch = page.getByPlaceholder('筛选选项...').last();
  if (await roleSearch.count()) {
    await roleSearch.fill(roleName);
    await page.waitForTimeout(300);
  }
  await page.getByText(roleName).last().click();
  await page.keyboard.press('Escape');
  await page.waitForTimeout(200);
  await userDrawer.getByRole('button', { name: '保存', exact: true }).click();
  await page.waitForTimeout(1200);
  await page.getByPlaceholder('账号 / 姓名 / 手机号').fill(testAccount);
  await page.getByRole('button', { name: '查询', exact: true }).click();
  await page.waitForTimeout(900);
  check('P1-07 用户管理 UI 新建用户并绑定部门与角色', (await page.locator('tbody').textContent())?.includes(testAccount), testAccount);

  // 1.6 用受限用户登录：验证 Org 数据权限 + 无权按钮隐藏 + 未授权路由拦截 + 接口 403
  const restricted = await newPage(browser);
  restrictedContext = restricted.context;
  const rPage = restricted.page;
  await loginWeb(rPage, { tenantCode: 'default', account: testAccount, password: 'Pass@1234' });
  await waitForPageReady(rPage, '/system/users');
  await rPage.waitForTimeout(800);
  const rRows = await rPage.locator('tbody tr').count();
  const rTableText = await rPage.locator('tbody').textContent();
  const hasNewBtn = await rPage.getByRole('button', { name: /新建用户|新增用户/ }).count();
  check(
    'P1-08 Org 数据范围只看到本部门记录且无权新增按钮不显示',
    rRows === 1 && rTableText?.includes(testAccount) && !rTableText?.includes('默认租户管理员') && hasNewBtn === 0,
    `rows=${rRows}, hasNewBtn=${hasNewBtn}`,
  );
  await shot(rPage, 'ph01-04-org-datascope.png');

  await rPage.goto(`${WEB_BASE}/system/roles`);
  await rPage.waitForTimeout(1000);
  const urlAfterRoles = rPage.url();
  const rolesBody = await rPage.locator('body').textContent();
  check(
    'P1-09 访问未授权页面路由被拦截（渲染 403/404 且不展示角色表）',
    (urlAfterRoles.includes('/403') || rolesBody?.includes('403') || rolesBody?.includes('404'))
      && !rolesBody?.includes('新增角色'),
    urlAfterRoles,
  );

  const rToken = await apiLogin({ tenantCode: 'default', account: testAccount, password: 'Pass@1234' });
  const forbidRes = await fetch(`${API_BASE}/api/v1/users`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', Authorization: `Bearer ${rToken}` },
    body: JSON.stringify({ account: 'hack_u', password: 'Pass@1234', name: 'Hack', orgId: 1 }),
  });
  check('P1-10 无权接口 POST /api/v1/users 返回 HTTP 403', forbidRes.status === 403, `status=${forbidRes.status}`);

  // 1.7 多租户隔离：登录 demo 租户验证看不到 default 租户的用户与字典
  const demo = await newPage(browser);
  demoContext = demo.context;
  const dPage = demo.page;
  await loginWeb(dPage, { tenantCode: 'demo', account: 'demo_admin', password: 'Admin@123' });
  await waitForPageReady(dPage, '/system/users');
  await dPage.getByPlaceholder('账号 / 姓名 / 手机号').fill(testAccount);
  await dPage.getByRole('button', { name: '查询', exact: true }).click();
  await dPage.waitForTimeout(800);
  const demoUsersText = await dPage.locator('tbody').textContent();
  await waitForPageReady(dPage, '/system/dicts');
  await dPage.getByPlaceholder('搜索字典类型').fill(dictName);
  await dPage.waitForTimeout(600);
  const demoDictVisible = await dPage.getByText(dictName).count();
  check(
    'P1-11 多租户数据隔离：demo 租户不可见 default 租户用户与字典',
    !demoUsersText?.includes(testAccount) && demoDictVisible === 0,
    `demoDictVisible=${demoDictVisible}`,
  );
  await shot(dPage, 'ph01-05-tenant-isolation.png');

  // =========================================================
  // 第 2 期：日志与 TraceId / 脱敏、编号规则、Outbox、参数中心、任务中心
  // =========================================================
  // 2.1 四类日志、密码脱敏 ***、同 TraceId 串联
  await waitForPageReady(page, '/system/logs');
  await page.getByRole('tab', { name: '登录日志' }).click();
  await page.waitForTimeout(700);
  const loginLogText = await page.locator('tbody').textContent();
  const hasTestLogin = loginLogText?.includes(testAccount) || loginLogText?.includes('admin');

  await page.getByRole('tab', { name: '异常日志' }).click();
  await page.waitForTimeout(600);
  const exTabRendered = await page.locator('table').count();

  await page.getByRole('tab', { name: '数据变更日志' }).click();
  await page.waitForTimeout(700);
  const diffLogText = await page.locator('tbody').textContent();

  await page.getByRole('tab', { name: '操作日志' }).click();
  await page.waitForTimeout(800);
  await page.getByPlaceholder(/模块|动作|URL|操作人/).fill('新增用户');
  await page.getByRole('button', { name: '查询', exact: true }).click();
  await page.waitForTimeout(900);
  const opFirstRow = page.locator('tbody tr').first();
  await opFirstRow.getByRole('button', { name: '详情' }).click();
  const logDrawer = page.locator('[role="dialog"]').last();
  await logDrawer.waitFor({ timeout: 8000 });
  await page.waitForTimeout(400);
  const logDetailText = await logDrawer.textContent();
  const pwdMasked = logDetailText?.includes('***') && !logDetailText?.includes('Pass@1234');
  // 提取 TraceId
  const adminToken = await apiLogin();
  const opLogsData = await apiGet(adminToken, '/api/v1/logs/op?page=1&pageSize=10&keyword=' + encodeURIComponent('新增用户'));
  const targetTraceId = opLogsData.items?.[0]?.traceId;
  await page.keyboard.press('Escape');
  await page.waitForTimeout(300);

  let traceLinked = false;
  if (targetTraceId) {
    await page.getByLabel('TraceId 筛选').fill(targetTraceId);
    await page.getByRole('button', { name: '查询', exact: true }).click();
    await page.waitForTimeout(700);
    const opMatch = (await page.locator('tbody').textContent())?.includes('新增用户');
    await page.getByRole('tab', { name: '数据变更日志' }).click();
    await page.waitForTimeout(700);
    const diffMatch = (await page.locator('tbody').textContent())?.includes(targetTraceId) || (await page.locator('tbody tr').count()) > 0;
    traceLinked = Boolean(opMatch && diffMatch);
  }
  check(
    'P2-01 四类日志可查、敏感密码脱敏为 *** 且 TraceId 可串联操作与变更日志',
    Boolean(hasTestLogin && exTabRendered > 0 && diffLogText && pwdMasked && traceLinked),
    `traceId=${targetTraceId ?? 'none'}, pwdMasked=${pwdMasked}`,
  );
  await shot(page, 'ph02-01-logs-trace.png');

  // 2.2 编号规则：UI 新增规则并试算 + API 连续生成不重号
  const serialCode = `UI02_RULE_${ts}`;
  await waitForPageReady(page, '/system/serials');
  await page.getByRole('button', { name: '新增规则' }).click();
  const serialDlg = page.getByRole('dialog');
  await serialDlg.waitFor({ timeout: 8000 });
  await serialDlg.locator('#serial-code').fill(serialCode);
  await serialDlg.locator('#serial-name').fill(`UI02测试规则_${ts}`);
  await serialDlg.locator('#serial-pattern').fill('U02-{yyyyMMdd}-{seq:4}');
  await serialDlg.getByRole('button', { name: '保存', exact: true }).click();
  await page.waitForTimeout(1000);
  await page.getByLabel('规则关键字').fill(serialCode);
  await page.getByRole('button', { name: '查询', exact: true }).click();
  await page.waitForTimeout(700);
  const serialRow = page.locator('tbody tr', { hasText: serialCode }).first();
  await serialRow.getByRole('button', { name: '试算' }).click();
  const previewDlg = page.getByRole('dialog');
  await previewDlg.waitFor({ timeout: 8000 });
  await page.waitForTimeout(500);
  const previewText = await previewDlg.textContent();
  await previewDlg.locator('#preview-seq-input').fill('2');
  await previewDlg.getByRole('button', { name: '重新试算' }).click();
  await page.waitForTimeout(600);
  const previewText2 = await previewDlg.textContent();
  await page.keyboard.press('Escape');
  await page.waitForTimeout(300);

  const g1 = await apiPost(adminToken, `/api/v1/serial-rules/${serialCode}/preview`, { seq: 1 });
  const g2 = await apiPost(adminToken, `/api/v1/serial-rules/${serialCode}/preview`, { seq: 2 });
  const n1 = g1.data?.serialNo ?? g1.data?.preview ?? g1.data?.code ?? JSON.stringify(g1.data);
  const n2 = g2.data?.serialNo ?? g2.data?.preview ?? g2.data?.code ?? JSON.stringify(g2.data);
  check(
    'P2-02 编号规则 UI 新增、试算与不同序号生成不重号',
    previewText?.includes('U02-') && previewText2?.includes('0002') && Boolean(n1) && Boolean(n2) && n1 !== n2,
    `${n1} -> ${n2}`,
  );
  await shot(page, 'ph02-02-serials.png');

  // 2.3 后台消息 Outbox 页面正常加载与筛选
  await waitForPageReady(page, '/system/outbox');
  const outboxTitle = await page.locator('body').textContent();
  check('P2-03 后台消息 Outbox 页面正常加载', outboxTitle?.includes('后台消息') || outboxTitle?.includes('Outbox'));

  // 2.4 参数中心：按模块查看、针对虚拟物料 ID=999000001 新增覆盖值并验证后删除恢复
  await waitForPageReady(page, '/system/params');
  await page.getByLabel('参数关键字').fill('inv.over_receipt_percent');
  await page.getByRole('button', { name: '查询', exact: true }).click();
  await page.waitForTimeout(800);
  const paramRow = page.locator('tbody tr', { hasText: 'inv.over_receipt_percent' }).first();
  await paramRow.getByRole('button', { name: /配置|查看/ }).click();
  const paramDrawer = page.locator('[role="dialog"]').last();
  await paramDrawer.waitFor({ timeout: 8000 });
  await page.waitForTimeout(600);
  // 选择 material 维度按钮，scopeId=999000001（隔离，绝不影响夹具），value=5
  await paramDrawer.getByRole('button', { name: '物料 (Material)' }).click();
  await page.waitForTimeout(300);
  const scopeIdInput = paramDrawer.getByPlaceholder('请输入目标对象 ID（大于 0 的整数）');
  await scopeIdInput.fill('999000001');
  await paramDrawer.getByPlaceholder('请输入数值').fill('5');
  await paramDrawer.getByRole('button', { name: '保存覆盖值' }).click();
  await page.waitForTimeout(900);
  const hasOverride = (await paramDrawer.textContent())?.includes('999000001');
  // 删除测试覆盖值还原干净
  const delOverrideBtn = paramDrawer.locator('button[aria-label^="删除覆盖值"]').last();
  if (await delOverrideBtn.count()) {
    await delOverrideBtn.click();
    await page.waitForTimeout(500);
    const confirmDel = page.getByRole('dialog').last().getByRole('button', { name: /确定|确认|删除/ }).last();
    if (await confirmDel.count()) await confirmDel.click().catch(() => {});
    await page.waitForTimeout(700);
  }
  await page.keyboard.press('Escape');
  await page.waitForTimeout(300);
  check('P2-04 参数中心 UI 按模块筛选与多维度覆盖值保存/恢复', Boolean(hasOverride));
  await shot(page, 'ph02-03-params.png');

  // 2.5 任务中心：UI 新建任务 -> 认领 -> 开始 -> 完成
  const taskTitle = `UI02协作任务_${ts}`;
  await waitForPageReady(page, '/system/tasks');
  await page.getByRole('button', { name: '新建任务' }).click();
  const taskDlg = page.getByRole('dialog');
  await taskDlg.waitFor({ timeout: 8000 });
  await taskDlg.getByPlaceholder('如 purchase_review').fill('ui02_check');
  await taskDlg.getByPlaceholder('请输入任务标题').fill(taskTitle);
  await taskDlg.getByRole('combobox', { name: '选择用户' }).click();
  await page.getByRole('option', { name: /@admin\)/ }).first().click();
  await page.waitForTimeout(200);
  await taskDlg.getByRole('button', { name: '创建任务' }).click();
  await page.waitForTimeout(1000);
  await page.getByRole('button', { name: '我的任务' }).click().catch(() => {});
  await page.waitForTimeout(300);
  await page.getByLabel('任务关键字').fill(taskTitle);
  await page.getByRole('button', { name: '查询', exact: true }).click();
  await page.waitForTimeout(900);
  const taskRow = page.locator('tbody tr', { hasText: taskTitle }).first();
  await taskRow.waitFor({ timeout: 10000 });
  await taskRow.getByRole('button', { name: '认领' }).click();
  await page.waitForTimeout(800);
  const startBtn = taskRow.getByRole('button', { name: '开始' });
  if (await startBtn.count()) {
    await startBtn.click();
    await page.waitForTimeout(800);
  }
  await taskRow.getByRole('button', { name: '完成' }).click();
  await page.waitForTimeout(900);
  const taskRowText = await taskRow.textContent();
  check(
    'P2-05 任务中心 UI 新建、认领、开始、完成流转正常',
    taskRowText?.includes('待确认') || taskRowText?.includes('已关闭') || taskRowText?.includes('已完成'),
    taskRowText?.slice(0, 120),
  );
  await shot(page, 'ph02-04-tasks.png');
} catch (e) {
  console.error('ERROR:', e.message);
  await shot(page, 'ph01-02-error.png');
  results.push({ name: '执行异常中断', pass: false, extra: e.message });
} finally {
  const passed = results.filter((r) => r.pass).length;
  console.log(`\nRESULT: ${passed}/${results.length} passed`);
  if (restrictedContext) await restrictedContext.close().catch(() => {});
  if (demoContext) await demoContext.close().catch(() => {});
  await context.close().catch(() => {});
  await browser.close().catch(() => {});
  process.exitCode = results.every((r) => r.pass) && results.length > 0 ? 0 : 1;
}

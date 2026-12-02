import { launchBrowser, newPage } from './helpers/browser.mjs';
import { loginWeb, WEB_BASE } from './helpers/auth.mjs';
import {
  clickNew,
  confirmAndAudit,
  fillGridCell,
  openList,
  pullInDrawer,
  saveAndCapture,
  searchList,
  selectGridLookup,
  selectLookup,
} from './helpers/lc-ui.mjs';

const results = [];
function check(name, cond, extra = '') {
  results.push({ name, pass: Boolean(cond), extra });
  console.log(`${cond ? 'PASS' : 'FAIL'}: ${name}${extra ? ` (${extra})` : ''}`);
}

async function shot(page, file) {
  await page.screenshot({ path: `shots/${file}`, fullPage: false }).catch(() => {});
}

const browser = await launchBrowser();
const { context, page } = await newPage(browser);

try {
  await loginWeb(page);

  // ========== 场景 1：运行时级联过滤清空 + 批量选择品号 + fill + 中文回显 ==========
  await openList(page, 'pur_receipt');
  const drawer = await clickNew(page);

  // 1.1 明细选库位前先验证：选 UI主仓 后库位下拉只出现主仓库位、不出现二仓/报废仓
  await selectGridLookup(page, drawer, '单据明细', '仓库', 1, 'UI主仓');
  await drawer.getByRole('combobox', { name: '单据明细-库位-第1行' }).click();
  await page.waitForTimeout(450);
  const mainLocVisible = await page
    .getByRole('option', { name: /主仓-01位/ })
    .first()
    .isVisible()
    .catch(() => false);
  const secondLocVisible = await page
    .getByRole('option', { name: /二仓-01位/ })
    .first()
    .isVisible()
    .catch(() => false);
  check(
    'ENH-01-1 仓库级联过滤库位（仅显主仓）',
    mainLocVisible && !secondLocVisible,
    `主仓=${mainLocVisible}, 二仓=${secondLocVisible}`,
  );
  if (mainLocVisible) {
    await page.getByRole('option', { name: /主仓-01位/ }).first().click();
    await page.waitForTimeout(200);
  }

  // 1.2 切换仓库为 UI二仓 -> 下游库位自动清空
  await selectGridLookup(page, drawer, '单据明细', '仓库', 1, 'UI二仓');
  const locTextAfterSwitch = await drawer
    .getByRole('combobox', { name: '单据明细-库位-第1行' })
    .innerText()
    .catch(() => '');
  check(
    'ENH-01-2 切换上级仓库自动清空下游库位',
    locTextAfterSwitch.includes('请选择库位'),
    `库位文本=${locTextAfterSwitch}`,
  );

  // 1.3 删除演示级联的半成品第 1 行后，点击「批量选择物料」多选 2 个物料，一次生成 2 行并自动回填单位
  await drawer.getByRole('checkbox', { name: '选择单据明细第 1 行' }).click();
  await drawer.getByRole('button', { name: '删除选中' }).click();
  await page.waitForTimeout(200);

  const batchBtn = drawer.getByRole('button', { name: /批量选择/ });
  await batchBtn.click();
  const modal = page.getByRole('dialog').last();
  await modal.getByPlaceholder('输入编码或名称快速过滤...').waitFor({ timeout: 5000 });
  await page.waitForTimeout(350);

  await modal.getByRole('checkbox', { name: /P10免检批号料/ }).click();
  await modal.getByRole('checkbox', { name: /免检单品料/ }).click();
  await modal.getByRole('button', { name: /确认选择（2）/ }).click();
  await page.waitForTimeout(450);

  const row2MatText = await drawer
    .getByRole('combobox', { name: '单据明细-物料-第2行' })
    .innerText()
    .catch(() => '');
  const row1UomText = await drawer
    .getByRole('combobox', { name: '单据明细-单位-第1行' })
    .innerText()
    .catch(() => '');
  check(
    'ENH-01-3 批量选品号一次生成2行并fill单位',
    row2MatText.includes('免检单品料') && row1UomText.includes('件'),
    `第2行品号=${row2MatText}, 第1行单位=${row1UomText}`,
  );

  // 补齐 2 行仓库/库位/入库数量/批次号 与单头供应商并保存
  await selectLookup(page, drawer, '供应商', 'UI测试供应商');
  await selectLookup(page, drawer, '仓库', 'UI主仓');
  await fillGridCell(drawer, '单据明细', '批次号', 1, 'LOT-ENH-01');
  await selectGridLookup(page, drawer, '单据明细', '仓库', 1, 'UI主仓');
  await selectGridLookup(page, drawer, '单据明细', '库位', 1, '主仓-01位');
  await fillGridCell(drawer, '单据明细', '入库数量', 1, 6);

  await selectGridLookup(page, drawer, '单据明细', '仓库', 2, 'UI主仓');
  await selectGridLookup(page, drawer, '单据明细', '库位', 2, '主仓-01位');
  await fillGridCell(drawer, '单据明细', '入库数量', 2, 4);

  const savedReceipt = await saveAndCapture(page, drawer, 'pur_receipt');
  check('ENH-01-4 批量加行采购入库单保存成功', Boolean(savedReceipt.docNo), savedReceipt.docNo);

  // 刷新列表验证列表与重新打开抽屉均为中文名称而非裸雪花 ID
  await openList(page, 'pur_receipt');
  await searchList(page, savedReceipt.docNo);
  const listRowText = await page
    .locator('tbody tr', { hasText: savedReceipt.docNo })
    .first()
    .innerText();
  const hasRawSnowflake = /\b\d{16,22}\b/.test(listRowText);
  check(
    'ENH-01-5 列表外键回显中文名且无裸露雪花ID',
    listRowText.includes('UI测试供应商') && !hasRawSnowflake,
    listRowText.replace(/\s+/g, ' ').slice(0, 120),
  );

  await page
    .locator('tbody tr', { hasText: savedReceipt.docNo })
    .first()
    .getByRole('button', { name: /查看|编辑/ })
    .first()
    .click();
  const reopenedDrawer = page.getByRole('dialog').last();
  await page.waitForTimeout(500);
  const supComboText = await reopenedDrawer
    .getByRole('combobox', { name: '供应商' })
    .innerText()
    .catch(() => '');
  check(
    'ENH-01-6 编辑详情外键回显中文名',
    supComboText.includes('UI测试供应商'),
    supComboText,
  );
  await shot(page, 'enh-01-batch-cascade.png');
  await page.keyboard.press('Escape');
  await page.waitForTimeout(300);

  // ========== 场景 2：配置器全下拉数据源、ref.*/param.* 与 Tab 7 拓扑 ==========
  await page.goto(`${WEB_BASE}/lc/pages`);
  await page.waitForLoadState('networkidle').catch(() => {});
  await page.waitForTimeout(700);

  // 搜索并选中采购入库单配置
  await page.getByLabel('搜索页面').fill('pur_receipt');
  await page.waitForTimeout(450);
  await page.getByRole('list', { name: '低代码页面列表' }).getByText('pur_receipt', { exact: false }).first().click();
  await page.waitForTimeout(500);

  // 切换到「单身（明细表）」Tab，选中物料(material_id) 验证全下拉光源属性
  await page.getByRole('tab', { name: /单身/ }).click();
  await page.waitForTimeout(350);
  await page.getByRole('button', { name: /物料|material_id/ }).first().click();
  await page.waitForTimeout(400);

  const hasTargetPageSelect = await page
    .getByRole('combobox', { name: '目标页面编码' })
    .isVisible()
    .catch(() => false);
  const hasPickerModeSelect = await page
    .getByRole('combobox', { name: '选择交互方式' })
    .isVisible()
    .catch(() => false);
  check(
    'ENH-02-1 字段配置器展示 page 目标页面与交互模式全下拉',
    hasTargetPageSelect && hasPickerModeSelect,
  );

  // 切到「规则」Tab，验证新增校验规则后 JsonLogicEditor 自动带出 ref.* 与 param.* 下拉
  await page.getByRole('tab', { name: /规则/ }).click();
  await page.waitForTimeout(350);
  await page.getByRole('button', { name: '添加校验规则' }).click();
  await page.waitForTimeout(450);
  const hasRefAutocomplete = await page
    .getByRole('combobox', { name: '选择引用字段 ref.*' })
    .isVisible()
    .catch(() => false);
  const hasParamAutocomplete = await page
    .getByRole('combobox', { name: '选择系统参数 param.*' })
    .isVisible()
    .catch(() => false);
  check(
    'ENH-02-2 规则编辑器自动提供 ref.* 与 param.* 变量下拉',
    hasRefAutocomplete && hasParamAutocomplete,
    `ref=${hasRefAutocomplete}, param=${hasParamAutocomplete}`,
  );

  // 切到「流转」Tab，验证局部只读拓扑图渲染
  await page.getByRole('tab', { name: /流转/ }).click();
  await page.waitForTimeout(600);
  const hasConfigGraph = await page
    .locator('[data-graph-node="pur_receipt"]')
    .isVisible()
    .catch(() => false);
  check('ENH-02-3 配置面板流转页签渲染紧凑拓扑图', hasConfigGraph);
  await shot(page, 'enh-02-config-source-graph.png');

  // ========== 场景 3：/lc/transitions 画线流程图与拖拽连线新建 ==========
  await page.goto(`${WEB_BASE}/lc/transitions`);
  await page.waitForLoadState('networkidle').catch(() => {});
  await page.waitForTimeout(700);

  await page.getByRole('button', { name: '流程图视图' }).click();
  await page.waitForTimeout(600);

  const poNodeVisible = await page
    .locator('[data-graph-node="pur_order"]')
    .isVisible()
    .catch(() => false);
  const edgeVisible = (await page.locator('[data-graph-edge]').count()) > 0;
  check(
    'ENH-03-1 流转中心流程图视图渲染单据节点与流转连线',
    poNodeVisible && edgeVisible,
    `poNode=${poNodeVisible}, edges=${await page.locator('[data-graph-edge]').count()}`,
  );
  await shot(page, 'enh-03-transitions-graph.png');

  // 点击一条边打开编辑抽屉
  await page.locator('[data-graph-edge]').first().click();
  const trEditDialog = page.getByRole('dialog').last();
  const editOpened = await trEditDialog.isVisible().catch(() => false);
  check('ENH-03-2 点击流程图连线打开编辑流转规则抽屉', editOpened);
  if (editOpened) {
    await trEditDialog.getByRole('button', { name: '取消' }).click();
    await page.waitForTimeout(250);
  }

  // 开启未连线单据并从端口拖线到目标节点 -> 自动预填来源与目标打开新建抽屉
  await page.getByRole('checkbox', { name: '显示未连线单据' }).click();
  await page.waitForTimeout(350);
  await page.getByRole('button', { name: '适应画布' }).click();
  await page.waitForTimeout(300);

  const outPort = page.locator('[data-port-out="pur_order"]').first();
  const dropTarget = page.locator('[data-graph-node="sal_order"]').first();
  await outPort.scrollIntoViewIfNeeded().catch(() => {});
  await dropTarget.scrollIntoViewIfNeeded().catch(() => {});
  const outBox = await outPort.boundingBox();
  const targetBox = await dropTarget.boundingBox();
  let dragPrefillOk = false;
  if (outBox && targetBox) {
    await page.mouse.move(outBox.x + outBox.width / 2, outBox.y + outBox.height / 2);
    await page.mouse.down();
    await page.mouse.move(
      targetBox.x + targetBox.width / 2,
      targetBox.y + targetBox.height / 2,
      { steps: 10 },
    );
    await page.mouse.up();
    await page.waitForTimeout(400);

    const newTrDialog = page.getByRole('dialog').last();
    if (await newTrDialog.isVisible().catch(() => false)) {
      const codeVal = await newTrDialog.getByLabel('规则编码').inputValue().catch(() => '');
      dragPrefillOk = codeVal === 'pur_order_to_sal_order';
      await newTrDialog.getByRole('button', { name: '取消' }).click();
    }
  }
  check('ENH-03-3 节点端口拖线自动打开并预填新建流转规则抽屉', dragPrefillOk);

  // ========== 场景 4：带上下游的单据打开追溯抽屉切换拓扑图并点击跳转 ==========
  await openList(page, 'pur_order');
  let traceDrawer = await clickNew(page);
  await selectLookup(page, traceDrawer, '供应商', 'UI测试供应商');
  await selectLookup(page, traceDrawer, '仓库', 'UI主仓');
  await selectGridLookup(page, traceDrawer, '单据明细', '物料', 1, '免检单品料');
  await fillGridCell(traceDrawer, '单据明细', '订单数量', 1, 3);
  const srcOrder = await saveAndCapture(page, traceDrawer, 'pur_order');
  await searchList(page, srcOrder.docNo);
  await confirmAndAudit(page, srcOrder.docNo);

  await openList(page, 'pur_receipt');
  traceDrawer = await clickNew(page);
  await pullInDrawer(page, traceDrawer, {
    ruleName: '采购订单转采购入库单',
    sourceDocNo: srcOrder.docNo,
  });
  await selectGridLookup(page, traceDrawer, '单据明细', '仓库', 1, 'UI主仓');
  await selectGridLookup(page, traceDrawer, '单据明细', '库位', 1, '主仓-01位');
  const linkedReceipt = await saveAndCapture(page, traceDrawer, 'pur_receipt');

  await openList(page, 'pur_receipt');
  await searchList(page, linkedReceipt.docNo);
  await page
    .locator('tbody tr', { hasText: linkedReceipt.docNo })
    .first()
    .getByRole('button', { name: '上下游追溯' })
    .click();
  await page.waitForTimeout(500);

  await page.getByRole('button', { name: '拓扑图' }).click();
  await page.waitForTimeout(500);
  const rootNode = page.locator('[data-graph-node^="pur_receipt:"]').first();
  const upNode = page.locator('[data-graph-node^="pur_order:"]').first();
  const traceGraphVisible =
    (await rootNode.isVisible().catch(() => false)) &&
    (await upNode.isVisible().catch(() => false));
  check('ENH-04-1 单据追溯抽屉拓扑图渲染当前单与上游节点', traceGraphVisible);
  await shot(page, 'enh-04-trace-graph.png');

  if (traceGraphVisible) {
    await upNode.click();
    await page.waitForTimeout(600);
    const jumped = page.url().includes('/lc/pur_order/');
    check('ENH-04-2 点击追溯拓扑图上游节点跳转详情页', jumped, page.url());
  } else {
    check('ENH-04-2 点击追溯拓扑图上游节点跳转详情页', false, '拓扑节点未出现');
  }
} catch (err) {
  console.error('TEST ERROR:', err);
  check('未捕获异常', false, String(err));
  await shot(page, 'enh-error.png');
} finally {
  await context.close();
  await browser.close();
}

const passed = results.filter((r) => r.pass).length;
console.log(`\nRESULT: ${passed}/${results.length} passed`);
process.exit(passed === results.length ? 0 : 1);

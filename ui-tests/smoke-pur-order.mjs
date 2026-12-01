import { launchBrowser, newPage } from './helpers/browser.mjs';
import { loginWeb } from './helpers/auth.mjs';
import {
  openList, clickNew, selectLookup, fillGridCell, selectGridLookup,
  saveAndCapture, confirmAndAudit, searchList, rowStatus,
} from './helpers/lc-ui.mjs';

const browser = await launchBrowser();
const { context, page } = await newPage(browser);
page.on('console', (msg) => {
  if (msg.type() === 'error') console.log('[console.error]', msg.text().slice(0, 160));
});

try {
  await loginWeb(page);
  await openList(page, 'pur_order');
  const drawer = await clickNew(page);

  console.log('step: select supplier');
  await selectLookup(page, drawer, '供应商', 'UI测试供应商');
  console.log('step: select warehouse');
  await selectLookup(page, drawer, '仓库', 'UI主仓');

  console.log('step: grid material');
  await selectGridLookup(page, drawer, '单据明细', '物料', 1, '免检批号料');
  console.log('step: grid qty');
  await fillGridCell(drawer, '单据明细', '订单数量', 1, 10);

  console.log('step: save');
  const saved = await saveAndCapture(page, drawer, 'pur_order');
  console.log('saved:', JSON.stringify({ id: saved.id, docNo: saved.docNo }));
  if (!saved.docNo) {
    await page.screenshot({ path: 'shots/smoke-after-save.png' });
    console.log('raw:', JSON.stringify(saved.raw).slice(0, 500));
  }

  console.log('step: search & audit');
  await searchList(page, saved.docNo ?? '');
  console.log('status(before):', (await rowStatus(page, saved.docNo ?? ''))?.slice(0, 120));
  await confirmAndAudit(page, saved.docNo);
  await page.waitForTimeout(800);
  const statusText = await rowStatus(page, saved.docNo);
  console.log('status(after):', statusText?.slice(0, 160));
  await page.screenshot({ path: 'shots/smoke-final.png' });
  console.log(statusText?.includes('已审核') ? 'SMOKE_PASS' : 'SMOKE_FAIL: not audited');
} catch (e) {
  console.error('SMOKE_ERROR:', e.message);
  await page.screenshot({ path: 'shots/smoke-error.png' }).catch(() => {});
  process.exitCode = 1;
} finally {
  await context.close();
  await browser.close();
}

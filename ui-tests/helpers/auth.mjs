export const WEB_BASE = process.env.UI_WEB_BASE || 'http://127.0.0.1:5273';
export const PDA_BASE = process.env.UI_PDA_BASE || 'http://127.0.0.1:5274';
export const API_BASE = process.env.UI_API_BASE || 'http://127.0.0.1:5100';

export const ADMIN = {
  tenantCode: 'default',
  account: 'admin',
  password: 'Admin@123',
};

export async function loginWeb(page, { tenantCode, account, password } = ADMIN) {
  await page.goto(`${WEB_BASE}/login`);
  await page.getByPlaceholder('请输入租户编码').fill(tenantCode);
  await page.getByPlaceholder('请输入账号').fill(account);
  await page.getByPlaceholder('请输入密码').fill(password);
  await page.locator('button[type="submit"]').click();
  await page.waitForURL(/\/dashboard/, { timeout: 15000 });
}

export async function apiLogin({ tenantCode, account, password } = ADMIN) {
  const res = await fetch(`${API_BASE}/api/v1/auth/login`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ tenantCode, account, password }),
  });
  if (!res.ok) throw new Error(`API 登录失败: ${res.status}`);
  const json = await res.json();
  return json.data.accessToken;
}

export async function apiGet(token, path) {
  const res = await fetch(`${API_BASE}${path}`, {
    headers: { Authorization: `Bearer ${token}` },
  });
  const json = await res.json().catch(() => null);
  if (!res.ok) throw new Error(`GET ${path} -> ${res.status}: ${JSON.stringify(json)}`);
  return json?.data ?? json;
}

export async function apiPost(token, path, body) {
  const res = await fetch(`${API_BASE}${path}`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', Authorization: `Bearer ${token}` },
    body: JSON.stringify(body ?? {}),
  });
  const json = await res.json().catch(() => null);
  return { status: res.status, data: json?.data ?? json, raw: json };
}

import { API_BASE, apiLogin } from './auth.mjs';

let tokenCache = null;

export async function token() {
  if (!tokenCache) tokenCache = await apiLogin();
  return tokenCache;
}

async function request(method, path, body, extraHeaders = {}) {
  const t = await token();
  const res = await fetch(`${API_BASE}${path}`, {
    method,
    headers: {
      'Content-Type': 'application/json',
      Authorization: `Bearer ${t}`,
      ...extraHeaders,
    },
    body: body === undefined ? undefined : JSON.stringify(body),
  });
  const text = await res.text();
  let json = null;
  try { json = text ? JSON.parse(text) : null; } catch { json = null; }
  return { status: res.status, json, data: json?.data ?? null, text };
}

export async function createRecord(code, payload) {
  const r = await request('POST', `/api/v1/lc/${code}`, payload, {
    'Idempotency-Key': crypto.randomUUID(),
  });
  if (r.status !== 200) {
    throw new Error(`创建 ${code} 失败 (${r.status}): ${r.text.slice(0, 500)}`);
  }
  return r.data;
}

export async function queryPage(code, { page = 1, pageSize = 50, keyword, filters } = {}) {
  const r = await request('POST', `/api/v1/lc/${code}/page`, { page, pageSize, keyword, filters });
  if (r.status !== 200) throw new Error(`查询 ${code} 失败: ${r.text.slice(0, 300)}`);
  return r.data;
}

export async function findRecord(code, keyword) {
  const data = await queryPage(code, { keyword, pageSize: 15 });
  const items = data.items ?? [];
  return items.find((it) => JSON.stringify(it).includes(keyword)) ?? items[0] ?? null;
}

export async function getRecord(code, id) {
  const r = await request('GET', `/api/v1/lc/${code}/${id}`);
  if (r.status !== 200) throw new Error(`读取 ${code}/${id} 失败: ${r.text.slice(0, 300)}`);
  return r.data;
}

export async function executeAction(code, id, actionCode, payload = {}) {
  const r = await request('POST', `/api/v1/lc/${code}/${id}/actions/${actionCode}`, payload, {
    'Idempotency-Key': crypto.randomUUID(),
  });
  return r;
}

/** 单据状态流转（确认/审核/反审核等）走 actions 管线 */
export async function auditRecord(code, id, action = 'audit') {
  return executeAction(code, id, action);
}

export async function getMeta(code) {
  const r = await request('GET', `/api/v1/lc/${code}/meta`);
  if (r.status !== 200) throw new Error(`读取 ${code} meta 失败`);
  return r.data;
}

export async function inventoryBalance(params = {}) {
  const qs = new URLSearchParams(params).toString();
  const r = await request('GET', `/api/v1/inventory/balances${qs ? `?${qs}` : ''}`);
  return r;
}

export async function inventoryLedger(params = {}) {
  const qs = new URLSearchParams(params).toString();
  const r = await request('GET', `/api/v1/inventory/ledger${qs ? `?${qs}` : ''}`);
  return r;
}

export { request as rawRequest };

/** 行剩余量只采用服务端给出的 remainingQty（含 0）。缺失时不在客户端用 qty-executedQty 回推。 */
export function serverRemainingQty(line: { remainingQty?: number | null } | null | undefined): number | null {
  const value = line?.remainingQty;
  return typeof value === 'number' && Number.isFinite(value) ? value : null;
}

export function formatServerRemaining(line: { remainingQty?: number | null } | null | undefined): string {
  const value = serverRemainingQty(line);
  return value === null ? '—' : String(value);
}

const BARE_DATETIME_RE = /^\d{4}-\d{2}-\d{2}[T ]\d{2}:\d{2}(?::\d{2}(?:\.\d+)?)?$/;

function pad2(n: number): string {
  return String(n).padStart(2, '0');
}

/**
 * 解析服务端时间戳并格式化为本地可读时间 `YYYY-MM-DD HH:mm:ss`。
 * 不带时区后缀的裸时间戳按 UTC 解析，避免 8 小时偏移。
 */
export function formatDateTime(value?: string | null): string {
  if (!value) {
    return '-';
  }
  const trimmed = value.trim();
  if (!trimmed) {
    return '-';
  }
  const iso = BARE_DATETIME_RE.test(trimmed) ? `${trimmed.replace(' ', 'T')}Z` : trimmed;
  const date = new Date(iso);
  if (Number.isNaN(date.getTime())) {
    return value;
  }
  return `${date.getFullYear()}-${pad2(date.getMonth() + 1)}-${pad2(date.getDate())} ${pad2(date.getHours())}:${pad2(date.getMinutes())}:${pad2(date.getSeconds())}`;
}

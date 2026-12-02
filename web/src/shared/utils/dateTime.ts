import dayjs from 'dayjs';

const BARE_DATETIME_RE = /^\d{4}-\d{2}-\d{2}[T ]\d{2}:\d{2}(?::\d{2}(?:\.\d+)?)?$/;
const DATE_ONLY_RE = /^\d{4}-\d{2}-\d{2}$/;

/**
 * 解析后端返回的日期时间字符串：
 * 若为不带时区后缀的裸日期时间串（如旧数据或 Unspecified ISO），兜底按 UTC 解析，避免显示时偏少 8 小时；
 * 纯日期 `YYYY-MM-DD` 保持本地日期不发生跨日偏移。
 */
export function parseApiDateTime(value: string): dayjs.Dayjs {
  const trimmed = value.trim();
  if (BARE_DATETIME_RE.test(trimmed)) {
    return dayjs(`${trimmed.replace(' ', 'T')}Z`);
  }
  return dayjs(trimmed);
}

/** 格式化为本地时间文本 `YYYY-MM-DD HH:mm:ss` */
export function formatDateTime(value?: string | null): string {
  if (!value) {
    return '-';
  }
  const parsed = parseApiDateTime(value);
  return parsed.isValid() ? parsed.format('YYYY-MM-DD HH:mm:ss') : value;
}

/** 格式化为纯日期文本 `YYYY-MM-DD` */
export function formatDate(value?: string | null): string {
  if (!value) {
    return '-';
  }
  const trimmed = value.trim();
  if (DATE_ONLY_RE.test(trimmed)) {
    return trimmed;
  }
  const parsed = parseApiDateTime(trimmed);
  return parsed.isValid() ? parsed.format('YYYY-MM-DD') : value;
}

/** 将后端 UTC 时间值转为 `<input type="datetime-local">` 所需的本地 `YYYY-MM-DDTHH:mm` */
export function toDateTimeLocalInput(value?: string | null): string {
  if (!value || !value.trim()) {
    return '';
  }
  const parsed = parseApiDateTime(value);
  return parsed.isValid() ? parsed.format('YYYY-MM-DDTHH:mm') : value;
}

/** 将 `<input type="datetime-local">` 本地输入值转为 UTC ISO-8601 字符串提交后端 */
export function fromDateTimeLocalInput(value?: string | null): string {
  if (!value || !value.trim()) {
    return '';
  }
  const parsed = dayjs(value.trim());
  return parsed.isValid() ? parsed.toISOString() : value;
}

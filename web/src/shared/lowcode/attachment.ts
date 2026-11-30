/**
 * 低代码附件字段值解析与序列化辅助函数
 * 纯 TypeScript 工具，禁止引入 UI 框架或浏览器全局对象
 */

export interface AttachmentItem {
  id: string;
  name: string;
  size?: number;
}

function normalizeObjectItem(raw: Record<string, unknown>): AttachmentItem | null {
  const rawId = raw.id ?? raw.fileId;
  if (rawId === undefined || rawId === null) {
    return null;
  }
  const id = String(rawId).trim();
  if (!id) {
    return null;
  }
  const rawName = raw.name ?? raw.fileName;
  const name =
    typeof rawName === 'string' && rawName.trim()
      ? rawName.trim()
      : `附件 #${id}`;
  const rawSize = raw.size;
  const parsedSize =
    rawSize !== undefined && rawSize !== null && rawSize !== ''
      ? Number(rawSize)
      : Number.NaN;
  return {
    id,
    name,
    ...(Number.isFinite(parsedSize) && parsedSize >= 0 ? { size: parsedSize } : {}),
  };
}

/** 解析附件字段值（兼容 JSON 数组/对象、逗号分隔 ID、单个 ID 或数组） */
export function parseAttachmentValue(value: unknown): AttachmentItem[] {
  if (value === null || value === undefined || value === '') {
    return [];
  }

  if (Array.isArray(value)) {
    const items: AttachmentItem[] = [];
    for (const entry of value) {
      if (entry === null || entry === undefined || entry === '') {
        continue;
      }
      if (typeof entry === 'string' || typeof entry === 'number') {
        const id = String(entry).trim();
        if (id) {
          items.push({ id, name: `附件 #${id}` });
        }
      } else if (typeof entry === 'object') {
        const normalized = normalizeObjectItem(entry as Record<string, unknown>);
        if (normalized) {
          items.push(normalized);
        }
      }
    }
    return items;
  }

  if (typeof value === 'number') {
    return [{ id: String(value), name: `附件 #${value}` }];
  }

  if (typeof value === 'object') {
    const normalized = normalizeObjectItem(value as Record<string, unknown>);
    return normalized ? [normalized] : [];
  }

  if (typeof value === 'string') {
    const trimmed = value.trim();
    if (!trimmed) {
      return [];
    }
    if (trimmed.startsWith('[') || trimmed.startsWith('{')) {
      try {
        const parsed: unknown = JSON.parse(trimmed);
        return parseAttachmentValue(parsed);
      } catch {
        // 非法 JSON 时回退到逗号分隔解析
      }
    }
    return trimmed
      .split(',')
      .map((part) => part.trim())
      .filter(Boolean)
      .map((id) => ({ id, name: `附件 #${id}` }));
  }

  return [];
}

/** 序列化附件列表为字段存储字符串（空列表返回 null；超出 maxLength 时自动降级精简） */
export function serializeAttachmentValue(
  items: readonly AttachmentItem[],
  maxLength?: number,
): string | null {
  if (items.length === 0) {
    return null;
  }

  const fullJson = JSON.stringify(
    items.map((item) => ({
      id: item.id,
      name: item.name,
      ...(item.size !== undefined ? { size: item.size } : {}),
    })),
  );
  if (!maxLength || fullJson.length <= maxLength) {
    return fullJson;
  }

  const compactJson = JSON.stringify(
    items.map((item) => ({
      id: item.id,
      name: item.name,
    })),
  );
  if (compactJson.length <= maxLength) {
    return compactJson;
  }

  return items.map((item) => item.id).join(',');
}

/** 格式化附件大小显示 */
export function formatAttachmentSize(size?: number | string | null): string {
  if (size === undefined || size === null || size === '') {
    return '';
  }
  const bytes = Number(size);
  if (!Number.isFinite(bytes) || bytes < 0) {
    return '';
  }
  if (bytes < 1024) {
    return `${bytes} B`;
  }
  if (bytes < 1024 * 1024) {
    return `${(bytes / 1024).toFixed(1)} KB`;
  }
  if (bytes < 1024 * 1024 * 1024) {
    return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
  }
  return `${(bytes / (1024 * 1024 * 1024)).toFixed(1)} GB`;
}

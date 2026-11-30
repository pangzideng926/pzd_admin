import type { ApiClientError } from '@/shared/api/client';
import type {
  Field,
  PageConfig,
  PageDto,
  TransitionRuleConfig,
  TransitionRuleDto,
} from '@/shared/lowcode';

/** 解析 PageDto 为 PageConfig（兼容 config 对象与 draftJson 字符串） */
export function extractPageConfig(page?: PageDto | null): PageConfig | null {
  if (!page) return null;
  if (page.config) return page.config;
  if (!page.draftJson) return null;
  try {
    return JSON.parse(page.draftJson) as PageConfig;
  } catch {
    return null;
  }
}

/** 获取页面的可选端点列表（header + 明细表） */
export function getPageEndpointOptions(
  pageConfig: PageConfig | null | undefined,
): Array<{ label: string; value: string }> {
  if (!pageConfig) {
    return [{ label: '单头 (header)', value: 'header' }];
  }
  const options: Array<{ label: string; value: string }> = [
    { label: '单头 (header)', value: 'header' },
  ];
  for (const detail of pageConfig.details ?? []) {
    options.push({
      label: `${detail.title || detail.code} (${detail.code})`,
      value: detail.code,
    });
  }
  return options;
}

/** 获取指定页面端点下的字段列表 */
export function getEndpointFields(
  pageConfig: PageConfig | null | undefined,
  detailCode: string,
): Field[] {
  if (!pageConfig || !detailCode) return [];
  if (detailCode === 'header') {
    return pageConfig.header?.fields ?? [];
  }
  const detail = (pageConfig.details ?? []).find((d) => d.code === detailCode);
  return detail?.fields ?? [];
}

/** 获取指定页面端点下的数量槽（slot）选项 */
export function getEndpointSlotOptions(
  pageConfig: PageConfig | null | undefined,
  detailCode: string,
): Array<{ label: string; value: string; fieldCode: string }> {
  const fields = getEndpointFields(pageConfig, detailCode);
  const seen = new Set<string>();
  const result: Array<{ label: string; value: string; fieldCode: string }> = [];
  for (const field of fields) {
    const slot = field.slot?.trim();
    if (!slot || seen.has(slot)) continue;
    seen.add(slot);
    result.push({
      label: `${slot}（字段：${field.label || field.code}）`,
      value: slot,
      fieldCode: field.code,
    });
  }
  return result;
}

/** 获取指定页面端点下可用于余量公式加减的槽位/数值字段标签列表 */
export function getEndpointNumericTokenOptions(
  pageConfig: PageConfig | null | undefined,
  detailCode: string,
): Array<{ label: string; value: string }> {
  const fields = getEndpointFields(pageConfig, detailCode);
  const options: Array<{ label: string; value: string }> = [];
  const seen = new Set<string>();

  for (const field of fields) {
    const slot = field.slot?.trim();
    if (slot && !seen.has(slot)) {
      seen.add(slot);
      options.push({
        label: `槽位 ${slot} (${field.label || field.code})`,
        value: slot,
      });
    }
  }
  for (const field of fields) {
    if (
      (field.dataType === 'decimal' || field.dataType === 'int') &&
      !seen.has(field.code)
    ) {
      seen.add(field.code);
      options.push({
        label: `字段 ${field.code} (${field.label || field.code})`,
        value: field.code,
      });
    }
  }
  return options;
}

/** 从 TransitionRuleDto 中安全解析 TransitionRuleConfig */
export function parseRuleConfig(dto: TransitionRuleDto): TransitionRuleConfig | null {
  if (dto.config) {
    return dto.config;
  }
  if (!dto.configJson) {
    return null;
  }
  try {
    return JSON.parse(dto.configJson) as TransitionRuleConfig;
  } catch {
    return null;
  }
}

/** 构建默认空白流转规则配置 */
export function createDefaultTransitionRuleConfig(): TransitionRuleConfig {
  return {
    code: '',
    name: '',
    enabled: true,
    sources: [{ page: '', detail: 'items' }],
    target: { page: '', detail: 'items', slot: 'plan' },
    remaining: { plus: ['plan'], minus: [] },
    limits: [],
    pool: null,
    trigger: { mode: 'manualPull' },
    requireSourceStatus: 'audited',
    condition: null,
    fieldMap: { head: {}, line: {} },
    fill: null,
    targetStatus: 'draft',
    onIncomplete: 'fail',
    overLimit: { mode: 'forbid', percent: null, toPage: null },
    overrideWithReason: false,
    sourceRequired: true,
    maxTimes: null,
    supersede: false,
    taskAssigneeRoleId: null,
    taskAssigneeUserId: null,
    writebacks: [],
  };
}

/** 格式化保存失败错误（突出 422 环路/唯一写入方冲突与 400 字段校验详情） */
export function formatTransitionSaveError(err: unknown): {
  title: string;
  details: string[];
  isConflict422: boolean;
} {
  if (err && typeof err === 'object') {
    const apiErr = err as Partial<ApiClientError> & { message?: string };
    const status = apiErr.httpStatus ?? apiErr.code;
    const isConflict422 = status === 422;
    const rawDetails = Array.isArray(apiErr.errors)
      ? apiErr.errors
          .map((item) => (item.field ? `${item.field}: ${item.message}` : item.message))
          .filter(Boolean)
      : [];
    const baseMsg =
      typeof apiErr.message === 'string' && apiErr.message.trim().length > 0
        ? apiErr.message.trim()
        : '保存流转规则失败，请检查配置';

    if (isConflict422) {
      return {
        title: `规则冲突校验未通过 (422)：${baseMsg}`,
        details: rawDetails,
        isConflict422: true,
      };
    }

    return {
      title: baseMsg,
      details: rawDetails,
      isConflict422: false,
    };
  }

  return {
    title: err instanceof Error ? err.message : '保存流转规则失败',
    details: [],
    isConflict422: false,
  };
}

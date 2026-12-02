import { useMemo } from 'react';
import { useQuery } from '@tanstack/react-query';
import { dictApi } from '@/app/http';
import { paramsApi } from '@/features/system/params/api';
import {
  PageStatus,
  type Field,
  type PageConfig,
  type PageDto,
  type RuleScope,
} from '@/shared/lowcode';
import { lowcodePagesApi } from '../api';
import { parseDraftConfig } from './defaults';

export interface TargetPageFieldMeta {
  code: string;
  label: string;
  isSystem?: boolean;
}

export interface ConfigRefSelectOption {
  label: string;
  value: string;
}

/**
 * 从 PageDto 中提取目标页面单头可用字段列表（始终包含系统 id 与标准业务列）。
 */
export function extractTargetPageFields(
  page: PageDto | undefined,
): TargetPageFieldMeta[] {
  if (!page) {
    return [];
  }
  const fields: TargetPageFieldMeta[] = [
    { code: 'id', label: '主键 ID (id)', isSystem: true },
  ];
  const seen = new Set<string>(['id']);

  let cfg: PageConfig | null = page.config ?? null;
  if (!cfg && page.draftJson) {
    try {
      cfg = parseDraftConfig(page);
    } catch {
      cfg = null;
    }
  }

  for (const f of cfg?.header?.fields ?? []) {
    if (!f.code || seen.has(f.code)) {
      continue;
    }
    seen.add(f.code);
    fields.push({
      code: f.code,
      label: f.label ? `${f.label} (${f.code})` : f.code,
    });
  }

  return fields;
}

/**
 * 查询已发布低代码页面列表（安全降级：API 未 mock 或失败时返回空数组）
 */
export function usePublishedPagesForConfig(enabled = true) {
  return useQuery({
    queryKey: ['lowcode-pages', 'published-all'],
    enabled,
    staleTime: 60 * 1000,
    retry: false,
    queryFn: async () => {
      try {
        if (typeof lowcodePagesApi?.all !== 'function') {
          return [] as PageDto[];
        }
        return (await lowcodePagesApi.all(PageStatus.Published)) ?? [];
      } catch {
        return [] as PageDto[];
      }
    },
  });
}

/**
 * 查询启用的数据字典类型列表（安全降级：API 未 mock 或失败时返回空数组）
 */
export function useDictTypesForConfig(enabled: boolean) {
  return useQuery({
    queryKey: ['dicts', 'types', 'lc-config'],
    enabled,
    staleTime: 60 * 1000,
    retry: false,
    queryFn: async () => {
      try {
        if (typeof dictApi?.pageTypes !== 'function') {
          return [];
        }
        const res = await dictApi.pageTypes({ page: 1, pageSize: 200 });
        return (res?.items ?? []).filter((d) => d.status === 1);
      } catch {
        return [];
      }
    },
  });
}

/**
 * 查询系统参数中心定义（安全降级：API 未 mock 或失败时返回空数组）
 */
export function useSystemParamsForConfig(enabled = true) {
  return useQuery({
    queryKey: ['params', 'grouped', 'lc-config'],
    enabled,
    staleTime: 60 * 1000,
    retry: false,
    queryFn: async () => {
      try {
        if (typeof paramsApi?.getGrouped !== 'function') {
          return [] as Array<{ key: string; name: string; module: string }>;
        }
        const groups = await paramsApi.getGrouped();
        const items: Array<{ key: string; name: string; module: string }> = [];
        for (const group of groups ?? []) {
          for (const item of group.items ?? []) {
            if (item.key) {
              items.push({
                key: item.key,
                name: item.name || item.key,
                module: group.module || '',
              });
            }
          }
        }
        return items;
      } catch {
        return [] as Array<{ key: string; name: string; module: string }>;
      }
    },
  });
}

/**
 * 根据当前页面引用字段与参数中心定义构建 ref.* 与 param.* 自动补全候选项
 */
export function useRuleRefAndParamOptions({
  headerFields,
  details = [],
  scope,
  enabled = true,
}: {
  headerFields: readonly Field[];
  details?: ReadonlyArray<{ code: string; fields: readonly Field[] }>;
  scope?: RuleScope;
  enabled?: boolean;
}) {
  const pagesQuery = usePublishedPagesForConfig(enabled);
  const paramsQuery = useSystemParamsForConfig(enabled);

  return useMemo(() => {
    const publishedPages = pagesQuery.data ?? [];
    const paramItems = paramsQuery.data ?? [];

    const scopedDetailCode =
      scope && typeof scope === 'object' && typeof scope.detail === 'string'
        ? scope.detail
        : null;
    const scopedDetailFields = scopedDetailCode
      ? (details.find((d) => d.code === scopedDetailCode)?.fields ?? [])
      : [];

    const candidateFields: Field[] = [...headerFields, ...scopedDetailFields];
    const refOptions: ConfigRefSelectOption[] = [];
    const seenRefs = new Set<string>();

    for (const f of candidateFields) {
      if (f.source?.type !== 'page' || !f.source.pageCode) {
        continue;
      }
      const targetPage = publishedPages.find(
        (p) => p.code === f.source?.type && false,
      );
      const matchedPage =
        targetPage ??
        publishedPages.find(
          (p) => p.code === (f.source as { pageCode: string }).pageCode,
        );
      const targetFields = extractTargetPageFields(matchedPage);
      for (const tf of targetFields) {
        if (tf.code === 'id') continue;
        const path = `ref.${f.code}.${tf.code}`;
        if (seenRefs.has(path)) continue;
        seenRefs.add(path);
        refOptions.push({
          label: `引用 · ${f.label || f.code} → ${tf.label} (${path})`,
          value: path,
        });
      }
    }

    const paramOptions: ConfigRefSelectOption[] = paramItems.map((p) => ({
      label: `参数 · ${p.name} (param.${p.key})`,
      value: `param.${p.key}`,
    }));

    return {
      refOptions,
      paramOptions,
      publishedPages,
    };
  }, [pagesQuery.data, paramsQuery.data, headerFields, details, scope]);
}

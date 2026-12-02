import { useCallback, useMemo, useState } from 'react';
import { useQueries, useQuery } from '@tanstack/react-query';
import { useAuthStore } from '@/app/stores/authStore';
import {
  extractReferencedFields,
  extractReferencedParamKeys,
  type DataSourceRef,
  type Field,
  type PageConfig,
  type RuleEvalContextOptions,
} from '@/shared/lowcode';
import { lowcodeRuntimeApi, type RuntimeRecord } from '../api';
import { resolveDataSourceParams } from './runtimeUtils';

function normalizeIdScalar(value: unknown): string {
  if (value === null || value === undefined) return '';
  const str = String(value).trim();
  return str;
}

function buildFieldSourceLookup(config: PageConfig): Map<string, Field> {
  const map = new Map<string, Field>();
  for (const field of config.header?.fields ?? []) {
    if (field.source && !map.has(field.code)) {
      map.set(field.code, field);
    }
  }
  for (const detail of config.details ?? []) {
    for (const field of detail.fields ?? []) {
      if (field.source && !map.has(field.code)) {
        map.set(field.code, field);
      }
    }
  }
  return map;
}

function resolveDimensionParamValue(
  headerValues: Record<string, unknown>,
  detailsMap: Record<string, RuntimeRecord[]>,
  candidates: readonly string[],
): string | undefined {
  for (const key of candidates) {
    const hv = normalizeIdScalar(headerValues[key]);
    if (/^\d+$/.test(hv)) return hv;
  }
  for (const rows of Object.values(detailsMap)) {
    for (const row of rows) {
      for (const key of candidates) {
        const rv = normalizeIdScalar(row[key]);
        if (/^\d+$/.test(rv)) return rv;
      }
    }
  }
  return undefined;
}

/**
 * 为低代码运行时详情表单构造实时 JSON Logic 求值上下文（ref.* / param.* / user.*）：
 * - ref.*：即时缓存选中的 matchedOption.raw，并按 values 批量回补既有引用记录字段；
 * - param.*：仅当页面规则引用 param.* 时调用 /lc/{code}/resolve-params 解析。
 */
export function useRuntimeRuleContext({
  code,
  config,
  open,
  headerValues,
  detailsMap,
}: {
  code: string;
  config: PageConfig;
  open: boolean;
  headerValues: Record<string, unknown>;
  detailsMap: Record<string, RuntimeRecord[]>;
}) {
  const authUser = useAuthStore((s) => s.user);
  const [liveRefCache, setLiveRefCache] = useState<
    Record<string, Record<string, unknown>>
  >({});

  const referencedFieldCodes = useMemo(
    () => Array.from(extractReferencedFields(config)),
    [config],
  );
  const referencedParamKeys = useMemo(
    () => Array.from(extractReferencedParamKeys(config)),
    [config],
  );

  const fieldLookup = useMemo(() => buildFieldSourceLookup(config), [config]);

  const missingValuesByField = useMemo(() => {
    const result: Array<{ fieldCode: string; source: DataSourceRef; values: string[] }> =
      [];
    if (!open || referencedFieldCodes.length === 0) {
      return result;
    }

    for (const fieldCode of referencedFieldCodes) {
      const fieldDef = fieldLookup.get(fieldCode);
      if (!fieldDef?.source) continue;

      const valuesSet = new Set<string>();
      const hv = normalizeIdScalar(headerValues[fieldCode]);
      if (hv && !liveRefCache[`${fieldCode}:${hv}`]) {
        valuesSet.add(hv);
      }

      for (const rows of Object.values(detailsMap)) {
        for (const row of rows) {
          const rv = normalizeIdScalar(row[fieldCode]);
          if (rv && !liveRefCache[`${fieldCode}:${rv}`]) {
            valuesSet.add(rv);
          }
        }
      }

      if (valuesSet.size > 0) {
        result.push({
          fieldCode,
          source: resolveDataSourceParams(fieldDef.source, undefined).sanitizedSource ?? fieldDef.source,
          values: Array.from(valuesSet).sort(),
        });
      }
    }

    return result;
  }, [open, referencedFieldCodes, fieldLookup, headerValues, detailsMap, liveRefCache]);

  const fetchedRefQueries = useQueries({
    queries: missingValuesByField.map((entry) => ({
      queryKey: [
        'lowcode-runtime',
        'rule-ref',
        entry.fieldCode,
        JSON.stringify(entry.source),
        entry.values.join(','),
      ],
      enabled: open && entry.values.length > 0,
      staleTime: 60 * 1000,
      queryFn: async () => {
        try {
          const res = await lowcodeRuntimeApi.queryOptions({
            source: entry.source,
            values: entry.values,
            page: 1,
            pageSize: Math.min(200, Math.max(20, entry.values.length)),
          });
          return res?.items ?? [];
        } catch {
          return [];
        }
      },
    })),
  });

  const combinedRefCache = useMemo(() => {
    const merged: Record<string, Record<string, unknown>> = { ...liveRefCache };
    missingValuesByField.forEach((entry, idx) => {
      const items = fetchedRefQueries[idx]?.data ?? [];
      for (const item of items) {
        const valKey = normalizeIdScalar(item.value);
        if (!valKey) continue;
        const payload = item.raw ?? {
          value: item.value,
          label: item.label,
        };
        merged[`${entry.fieldCode}:${valKey}`] = payload;
      }
    });
    return merged;
  }, [liveRefCache, missingValuesByField, fetchedRefQueries]);

  const materialId = resolveDimensionParamValue(headerValues, detailsMap, [
    'material_id',
  ]);
  const partnerId = resolveDimensionParamValue(headerValues, detailsMap, [
    'partner_id',
    'supplier_id',
    'customer_id',
  ]);
  const categoryId = resolveDimensionParamValue(headerValues, detailsMap, [
    'category_id',
  ]);
  const warehouseId = resolveDimensionParamValue(headerValues, detailsMap, [
    'warehouse_id',
  ]);

  const paramQuery = useQuery({
    queryKey: [
      'lowcode-runtime',
      'resolve-params',
      code,
      materialId ?? '',
      partnerId ?? '',
      categoryId ?? '',
      warehouseId ?? '',
      referencedParamKeys.join(','),
    ],
    enabled: open && Boolean(code) && referencedParamKeys.length > 0 && typeof lowcodeRuntimeApi.resolveParams === 'function',
    staleTime: 30 * 1000,
    queryFn: async () => {
      try {
        return await lowcodeRuntimeApi.resolveParams(code, {
          ...(materialId ? { materialId } : {}),
          ...(partnerId ? { partnerId } : {}),
          ...(categoryId ? { categoryId } : {}),
          ...(warehouseId ? { warehouseId } : {}),
          keys: referencedParamKeys,
        });
      } catch {
        return {};
      }
    },
  });

  const userContext = useMemo<Record<string, unknown>>(
    () =>
      authUser
        ? {
            id: authUser.id,
            account: authUser.account,
            name: authUser.name,
            orgId: authUser.orgId,
            tenantId: authUser.tenantId,
            isSuperAdmin: Boolean(authUser.isSuperAdmin),
            isTenantAdmin: Boolean(authUser.isTenantAdmin),
          }
        : {},
    [authUser],
  );

  const headerRefMap = useMemo(() => {
    const out: Record<string, Record<string, unknown>> = {};
    for (const fieldCode of referencedFieldCodes) {
      const hv = normalizeIdScalar(headerValues[fieldCode]);
      if (hv && combinedRefCache[`${fieldCode}:${hv}`]) {
        out[fieldCode] = combinedRefCache[`${fieldCode}:${hv}`];
      }
    }
    return out;
  }, [referencedFieldCodes, headerValues, combinedRefCache]);

  const paramValues = useMemo(
    () => paramQuery.data ?? {},
    [paramQuery.data],
  );

  const baseHeaderEvalContext = useMemo<RuleEvalContextOptions>(
    () => ({
      ref: headerRefMap,
      param: paramValues,
      user: userContext,
    }),
    [headerRefMap, paramValues, userContext],
  );

  const getRowEvalContext = useCallback(
    (row: RuntimeRecord | undefined): RuleEvalContextOptions => {
      if (!row || referencedFieldCodes.length === 0) {
        return baseHeaderEvalContext;
      }
      const rowRefMap: Record<string, Record<string, unknown>> = { ...headerRefMap };
      let hasRowOverride = false;
      for (const fieldCode of referencedFieldCodes) {
        const rv = normalizeIdScalar(row[fieldCode]);
        if (rv && combinedRefCache[`${fieldCode}:${rv}`]) {
          rowRefMap[fieldCode] = combinedRefCache[`${fieldCode}:${rv}`];
          hasRowOverride = true;
        }
      }
      if (!hasRowOverride) {
        return baseHeaderEvalContext;
      }
      return {
        ref: rowRefMap,
        param: paramValues,
        user: userContext,
      };
    },
    [baseHeaderEvalContext, referencedFieldCodes, headerRefMap, combinedRefCache, paramValues, userContext],
  );

  const headerEvalContext = useMemo<RuleEvalContextOptions>(
    () => ({
      ...baseHeaderEvalContext,
      resolveDetailRowContext: (_detailCode, row) => getRowEvalContext(row),
    }),
    [baseHeaderEvalContext, getRowEvalContext],
  );

  const registerOptionRaw = useCallback(
    (
      fieldCode: string,
      value: unknown,
      raw: Record<string, unknown> | undefined,
    ) => {
      const valKey = normalizeIdScalar(value);
      if (!fieldCode || !valKey || !raw) {
        return;
      }
      setLiveRefCache((prev) => ({
        ...prev,
        [`${fieldCode}:${valKey}`]: raw,
      }));
    },
    [],
  );

  const registerBatchOptionRaws = useCallback(
    (
      entries: Array<{
        fieldCode: string;
        value: unknown;
        raw?: Record<string, unknown>;
      }>,
    ) => {
      const updates: Record<string, Record<string, unknown>> = {};
      for (const entry of entries) {
        const valKey = normalizeIdScalar(entry.value);
        if (entry.fieldCode && valKey && entry.raw) {
          updates[`${entry.fieldCode}:${valKey}`] = entry.raw;
        }
      }
      if (Object.keys(updates).length > 0) {
        setLiveRefCache((prev) => ({ ...prev, ...updates }));
      }
    },
    [],
  );

  return {
    headerEvalContext,
    getRowEvalContext,
    registerOptionRaw,
    registerBatchOptionRaws,
  };
}

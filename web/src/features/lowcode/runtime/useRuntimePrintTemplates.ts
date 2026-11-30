import { useMemo } from 'react';
import { useQuery } from '@tanstack/react-query';
import { printTemplatesApi } from '@/features/print/api';
import type { PrintTemplateDto } from '@/features/print/types';
import type { PageConfig } from '@/shared/lowcode';

export interface ResolvedPrintOption {
  templateCode: string;
  label: string;
  isDefault: boolean;
  template: PrintTemplateDto | null;
}

/** 加载运行时打印模板列表：优先读取 config.prints 绑定模板，仅当为空时回退 printTemplatesApi.byForm */
export function useRuntimePrintTemplates(
  pageId: string | undefined,
  config: PageConfig | undefined,
  enabled: boolean,
) {
  const bindings = config?.prints ?? [];
  const bindingKey = JSON.stringify(bindings);

  const query = useQuery({
    queryKey: ['lowcode-runtime', 'print-templates', pageId ?? '', bindingKey],
    enabled: Boolean(enabled && config),
    staleTime: 60 * 1000,
    queryFn: async (): Promise<ResolvedPrintOption[]> => {
      if (bindings.length > 0) {
        const resolved = await Promise.all(
          bindings.map(async (binding) => {
            try {
              const tpl = await printTemplatesApi.getByCode(
                binding.templateCode,
              );
              return {
                templateCode: binding.templateCode,
                label: tpl.name || binding.templateCode,
                isDefault: binding.isDefault,
                template: tpl,
              };
            } catch {
              return {
                templateCode: binding.templateCode,
                label: binding.templateCode,
                isDefault: binding.isDefault,
                template: null,
              };
            }
          }),
        );
        return resolved;
      }

      if (!pageId) {
        return [];
      }

      const list = await printTemplatesApi.byForm(pageId);
      const active = list.filter((t) => t.status !== 0);
      const effective = active.length > 0 ? active : list;
      return effective.map((tpl, idx) => ({
        templateCode: tpl.code,
        label: tpl.name || tpl.code,
        isDefault: idx === 0,
        template: tpl,
      }));
    },
  });

  const options = useMemo(() => query.data ?? [], [query.data]);
  const defaultOption = useMemo(
    () => options.find((o) => o.isDefault) ?? options[0] ?? null,
    [options],
  );

  return {
    options,
    defaultOption,
    isLoading: query.isLoading,
  };
}

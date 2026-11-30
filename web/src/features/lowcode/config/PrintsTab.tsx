import { useMemo, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Check, Link2, Printer, Search, Star, Unlink } from 'lucide-react';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { printTemplatesApi } from '@/features/print/api';
import type { PrintTemplateDto } from '@/features/print/types';
import type { PageConfig, PrintBinding } from '@/shared/lowcode';

export interface PrintsTabProps {
  selectedPageId: string | null;
  config: PageConfig;
  onChange: (updater: (prev: PageConfig) => PageConfig) => void;
}

/**
 * Tab 5: 打印模板绑定（加载可用套打模板，绑定/解绑并维护唯一默认模板）
 */
export function PrintsTab({ selectedPageId, config, onChange }: PrintsTabProps) {
  const [templateKeyword, setTemplateKeyword] = useState('');

  const templatesQuery = useQuery({
    queryKey: ['print-templates', 'lowcode-binding'],
    queryFn: () => printTemplatesApi.page({ page: 1, pageSize: 200 }),
    staleTime: 60 * 1000,
  });

  const allTemplates = useMemo(
    () => templatesQuery.data?.items ?? [],
    [templatesQuery.data],
  );

  const templateMap = useMemo(() => {
    const map = new Map<string, PrintTemplateDto>();
    for (const tpl of allTemplates) {
      map.set(tpl.code, tpl);
    }
    return map;
  }, [allTemplates]);

  const boundCodes = useMemo(
    () => new Set(config.prints.map((p) => p.templateCode)),
    [config.prints],
  );

  const filteredTemplates = useMemo(() => {
    const kw = templateKeyword.trim().toLowerCase();
    return allTemplates.filter((tpl) => {
      if (!kw) return true;
      return (
        tpl.code.toLowerCase().includes(kw) ||
        tpl.name.toLowerCase().includes(kw)
      );
    });
  }, [allTemplates, templateKeyword]);

  const handleBind = (tpl: PrintTemplateDto) => {
    if (boundCodes.has(tpl.code)) return;
    onChange((prev) => {
      const hasDefault = prev.prints.some((p) => p.isDefault);
      const next: PrintBinding = {
        templateCode: tpl.code,
        isDefault: !hasDefault,
      };
      return {
        ...prev,
        prints: [...prev.prints, next],
      };
    });
  };

  const handleUnbind = (templateCode: string) => {
    onChange((prev) => {
      const remaining = prev.prints.filter((p) => p.templateCode !== templateCode);
      if (remaining.length > 0 && !remaining.some((p) => p.isDefault)) {
        remaining[0] = { ...remaining[0], isDefault: true };
      }
      return {
        ...prev,
        prints: remaining,
      };
    });
  };

  const handleSetDefault = (templateCode: string) => {
    onChange((prev) => ({
      ...prev,
      prints: prev.prints.map((p) => ({
        ...p,
        isDefault: p.templateCode === templateCode,
      })),
    }));
  };

  return (
    <div className="space-y-4">
      <div className="grid grid-cols-1 gap-4 lg:grid-cols-12">
        {/* 左侧：已绑定模板 */}
        <div className="space-y-3 rounded-xl border border-border bg-card p-4 lg:col-span-6">
          <div className="flex items-center justify-between">
            <div className="flex items-center gap-2">
              <Printer className="h-4 w-4 text-primary" />
              <h3 className="text-sm font-semibold text-foreground">
                已绑定打印模板 ({config.prints.length})
              </h3>
            </div>
            <span className="text-xs text-muted-foreground">
              仅可设置一个默认模板
            </span>
          </div>

          {config.prints.length === 0 ? (
            <div className="rounded-lg border border-dashed border-border py-12 text-center text-xs text-muted-foreground">
              尚未绑定打印模板，请从右侧可用模板库选择绑定。
            </div>
          ) : (
            <div className="space-y-2">
              {config.prints.map((binding) => {
                const tpl = templateMap.get(binding.templateCode);
                return (
                  <div
                    key={binding.templateCode}
                    className="flex flex-wrap items-center justify-between gap-2 rounded-lg border border-border bg-muted/20 px-3 py-2.5"
                  >
                    <div className="min-w-0 space-y-0.5">
                      <div className="flex items-center gap-1.5">
                        <span className="truncate text-xs font-medium text-foreground">
                          {tpl?.name ?? binding.templateCode}
                        </span>
                        {binding.isDefault ? (
                          <Badge variant="success" className="text-[10px]">
                            默认模板
                          </Badge>
                        ) : null}
                      </div>
                      <div className="flex items-center gap-2 text-[11px] text-muted-foreground">
                        <code className="font-mono">{binding.templateCode}</code>
                        {tpl ? (
                          <span>
                            {tpl.paperType} · {tpl.orientation === 'landscape' ? '横向' : '纵向'}
                          </span>
                        ) : null}
                      </div>
                    </div>

                    <div className="flex items-center gap-1.5">
                      {!binding.isDefault ? (
                        <Button
                          type="button"
                          variant="outline"
                          size="sm"
                          className="h-7 px-2 text-xs"
                          onClick={() => handleSetDefault(binding.templateCode)}
                        >
                          <Star className="h-3 w-3" />
                          设为默认
                        </Button>
                      ) : null}
                      <Button
                        type="button"
                        variant="ghost"
                        size="sm"
                        className="h-7 px-2 text-xs text-destructive hover:bg-destructive/10 hover:text-destructive"
                        onClick={() => handleUnbind(binding.templateCode)}
                      >
                        <Unlink className="h-3 w-3" />
                        解绑
                      </Button>
                    </div>
                  </div>
                );
              })}
            </div>
          )}
        </div>

        {/* 右侧：可用打印模板库 */}
        <div className="space-y-3 rounded-xl border border-border bg-card p-4 lg:col-span-6">
          <div className="flex flex-wrap items-center justify-between gap-2">
            <h3 className="text-sm font-semibold text-foreground">可用打印模板</h3>
            <div className="relative w-48">
              <Search className="pointer-events-none absolute top-1/2 left-2.5 h-3.5 w-3.5 -translate-y-1/2 text-muted-foreground" />
              <Input
                aria-label="搜索打印模板"
                placeholder="搜索名称或编码..."
                className="h-7 pl-8 text-xs"
                value={templateKeyword}
                onChange={(e) => setTemplateKeyword(e.target.value)}
              />
            </div>
          </div>

          {templatesQuery.isLoading ? (
            <div className="py-12 text-center text-xs text-muted-foreground">
              正在加载打印模板列表...
            </div>
          ) : filteredTemplates.length === 0 ? (
            <div className="rounded-lg border border-dashed border-border py-12 text-center text-xs text-muted-foreground">
              暂无可用的打印模板，请先在“打印模板管理”中设计模板。
            </div>
          ) : (
            <div className="max-h-96 space-y-2 overflow-y-auto pr-1">
              {filteredTemplates.map((tpl) => {
                const isBound = boundCodes.has(tpl.code);
                const isLinkedForm =
                  Boolean(selectedPageId) && tpl.lowCodeFormId === selectedPageId;
                return (
                  <div
                    key={tpl.id}
                    className="flex flex-wrap items-center justify-between gap-2 rounded-lg border border-border bg-background px-3 py-2"
                  >
                    <div className="min-w-0 space-y-0.5">
                      <div className="flex flex-wrap items-center gap-1.5">
                        <span className="truncate text-xs font-medium text-foreground">
                          {tpl.name}
                        </span>
                        {isLinkedForm ? (
                          <Badge variant="info" className="text-[10px]">
                            本页关联
                          </Badge>
                        ) : null}
                        <Badge
                          variant={tpl.status === 1 ? 'outline' : 'secondary'}
                          className="text-[10px]"
                        >
                          {tpl.status === 1 ? '启用' : '停用'}
                        </Badge>
                      </div>
                      <div className="flex items-center gap-2 text-[11px] text-muted-foreground">
                        <code className="font-mono">{tpl.code}</code>
                        <span>
                          {tpl.paperType} ({tpl.width}×{tpl.height}mm)
                        </span>
                      </div>
                    </div>

                    {isBound ? (
                      <Badge variant="secondary" className="gap-1 text-xs">
                        <Check className="h-3 w-3" />
                        已绑定
                      </Badge>
                    ) : (
                      <Button
                        type="button"
                        variant="outline"
                        size="sm"
                        className="h-7 px-2.5 text-xs"
                        onClick={() => handleBind(tpl)}
                      >
                        <Link2 className="h-3 w-3" />
                        绑定
                      </Button>
                    )}
                  </div>
                );
              })}
            </div>
          )}
        </div>
      </div>
    </div>
  );
}

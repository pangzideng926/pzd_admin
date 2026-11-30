import { useState } from 'react';
import {
  ArrowDown,
  ArrowUp,
  Columns3,
  Loader2,
  Pin,
  RotateCcw,
  Save,
} from 'lucide-react';
import { Button } from '@/components/ui/button';
import { Checkbox } from '@/components/ui/checkbox';
import {
  Popover,
  PopoverContent,
  PopoverTrigger,
} from '@/components/ui/popover';
import { Switch } from '@/components/ui/switch';
import { cn } from '@/lib/utils';
import type { UserColumnItemDto } from './runtimeApi';
import type { ColumnSettingMeta } from './runtimeUtils';

export type { ColumnSettingMeta };

export interface ColumnSettingsPopoverProps {
  columns: ColumnSettingMeta[];
  items: UserColumnItemDto[];
  hasSummaryColumns?: boolean;
  showPageSummary?: boolean;
  showTotalSummary?: boolean;
  saving?: boolean;
  onChange: (nextItems: UserColumnItemDto[]) => void;
  onShowPageSummaryChange?: (checked: boolean) => void;
  onShowTotalSummaryChange?: (checked: boolean) => void;
  onSave: (nextItems: UserColumnItemDto[]) => Promise<void>;
  onReset: () => Promise<void>;
}

/** 列设置弹出面板：支持列显隐切换、上下排序、左右固定、合计行开关、重置与服务端持久化 */
export function ColumnSettingsPopover({
  columns,
  items,
  hasSummaryColumns = false,
  showPageSummary = true,
  showTotalSummary = true,
  saving = false,
  onChange,
  onShowPageSummaryChange,
  onShowTotalSummaryChange,
  onSave,
  onReset,
}: ColumnSettingsPopoverProps) {
  const [open, setOpen] = useState(false);
  const labelMap = new Map(columns.map((c) => [c.code, c.label]));

  const moveItem = (index: number, delta: -1 | 1) => {
    const targetIndex = index + delta;
    if (targetIndex < 0 || targetIndex >= items.length) {
      return;
    }
    const next = [...items];
    const [moved] = next.splice(index, 1);
    next.splice(targetIndex, 0, moved);
    onChange(next);
  };

  const toggleVisible = (code: string, visible: boolean) => {
    onChange(
      items.map((item) =>
        item.code === code ? { ...item, visible } : item,
      ),
    );
  };

  const setPin = (code: string, pin: 'left' | 'right' | null) => {
    onChange(
      items.map((item) =>
        item.code === code ? { ...item, pin } : item,
      ),
    );
  };

  return (
    <Popover open={open} onOpenChange={setOpen}>
      <PopoverTrigger asChild>
        <Button type="button" variant="outline" size="sm" className="gap-1.5">
          <Columns3 className="h-3.5 w-3.5" />
          列设置
        </Button>
      </PopoverTrigger>
      <PopoverContent align="end" className="w-[360px] p-3">
        <div className="space-y-3">
          <div className="flex items-center justify-between border-b border-border pb-2">
            <span className="text-xs font-semibold text-foreground">
              列表列配置
            </span>
            <Button
              type="button"
              variant="ghost"
              size="sm"
              className="h-6 px-2 text-xs"
              disabled={saving}
              onClick={() => void onReset()}
            >
              <RotateCcw className="h-3 w-3" />
              重置
            </Button>
          </div>

          <div className="max-h-72 space-y-1.5 overflow-y-auto pr-1">
            {items.map((item, idx) => {
              const label = labelMap.get(item.code) ?? item.code;
              return (
                <div
                  key={item.code}
                  data-testid={`column-setting-item-${item.code}`}
                  className="flex items-center justify-between gap-2 rounded-md border border-border/60 bg-background px-2 py-1.5"
                >
                  <label className="flex min-w-0 flex-1 cursor-pointer items-center gap-2 text-xs">
                    <Checkbox
                      aria-label={`显示列 ${label}`}
                      checked={item.visible}
                      onCheckedChange={(checked) =>
                        toggleVisible(item.code, checked === true)
                      }
                    />
                    <span className="truncate font-medium text-foreground">
                      {label}
                    </span>
                  </label>

                  <div className="flex items-center gap-1">
                    <Button
                      type="button"
                      variant="ghost"
                      size="icon-sm"
                      className="h-6 w-6"
                      aria-label={`上移 ${label}`}
                      disabled={idx === 0}
                      onClick={() => moveItem(idx, -1)}
                    >
                      <ArrowUp className="h-3 w-3" />
                    </Button>
                    <Button
                      type="button"
                      variant="ghost"
                      size="icon-sm"
                      className="h-6 w-6"
                      aria-label={`下移 ${label}`}
                      disabled={idx === items.length - 1}
                      onClick={() => moveItem(idx, 1)}
                    >
                      <ArrowDown className="h-3 w-3" />
                    </Button>

                    <div
                      className="ml-1 inline-flex items-center rounded border border-border bg-muted/30 p-0.5"
                      role="group"
                      aria-label={`固定列 ${label}`}
                    >
                      {(
                        [
                          { val: 'left', text: '左' },
                          { val: null, text: '无' },
                          { val: 'right', text: '右' },
                        ] as const
                      ).map((opt) => {
                        const active = (item.pin ?? null) === opt.val;
                        return (
                          <button
                            key={opt.text}
                            type="button"
                            aria-label={`${label}固定${opt.text}`}
                            onClick={() => setPin(item.code, opt.val)}
                            className={cn(
                              'inline-flex h-5 cursor-pointer items-center gap-0.5 rounded px-1.5 text-[10px] font-medium transition-colors',
                              active
                                ? 'bg-primary text-primary-foreground'
                                : 'text-muted-foreground hover:text-foreground',
                            )}
                          >
                            {opt.val ? <Pin className="h-2.5 w-2.5" /> : null}
                            {opt.text}
                          </button>
                        );
                      })}
                    </div>
                  </div>
                </div>
              );
            })}
          </div>

          <div className="space-y-2 rounded-md border border-border/60 bg-muted/20 px-2.5 py-2">
            <div className="flex items-center justify-between">
              <span className="text-[11px] font-semibold text-foreground">
                合计行显示
              </span>
              {!hasSummaryColumns ? (
                <span className="text-[10px] text-muted-foreground">
                  需先在字段中配置汇总方式
                </span>
              ) : null}
            </div>
            <div className="flex items-center justify-between gap-4">
              <label className="inline-flex cursor-pointer items-center gap-2 text-xs">
                <Switch
                  aria-label="显示本页合计"
                  checked={showPageSummary}
                  disabled={!hasSummaryColumns}
                  onCheckedChange={(checked) =>
                    onShowPageSummaryChange?.(checked === true)
                  }
                />
                <span>本页合计</span>
              </label>
              <label className="inline-flex cursor-pointer items-center gap-2 text-xs">
                <Switch
                  aria-label="显示全部合计"
                  checked={showTotalSummary}
                  disabled={!hasSummaryColumns}
                  onCheckedChange={(checked) =>
                    onShowTotalSummaryChange?.(checked === true)
                  }
                />
                <span>全部合计</span>
              </label>
            </div>
          </div>

          <div className="flex items-center justify-end gap-2 border-t border-border pt-2">
            <Button
              type="button"
              variant="outline"
              size="sm"
              className="h-7 text-xs"
              onClick={() => setOpen(false)}
            >
              关闭
            </Button>
            <Button
              type="button"
              size="sm"
              className="h-7 text-xs"
              disabled={saving}
              onClick={async () => {
                await onSave(items);
                setOpen(false);
              }}
            >
              {saving ? (
                <Loader2 className="h-3 w-3 animate-spin" />
              ) : (
                <Save className="h-3 w-3" />
              )}
              保存列设置
            </Button>
          </div>
        </div>
      </PopoverContent>
    </Popover>
  );
}

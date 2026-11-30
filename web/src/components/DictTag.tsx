import { useQuery } from '@tanstack/react-query';
import { dictApi } from '@/app/http';
import { Badge, type BadgeProps } from '@/components/ui/badge';

export interface DictTagProps {
  dictCode: string;
  value?: string | number | boolean | null;
  fallback?: string;
}

const COLOR_TO_VARIANT: Record<string, BadgeProps['variant']> = {
  green: 'success',
  success: 'success',
  cyan: 'info',
  blue: 'info',
  processing: 'info',
  orange: 'warning',
  gold: 'warning',
  warning: 'warning',
  red: 'destructive',
  error: 'destructive',
  purple: 'purple',
  indigo: 'indigo',
  default: 'secondary',
};

export function DictTag({ dictCode, value, fallback = '-' }: DictTagProps) {
  const { data: items = [] } = useQuery({
    queryKey: ['dict', 'items', dictCode],
    queryFn: () => dictApi.itemsByCode(dictCode),
    enabled: Boolean(dictCode),
    staleTime: 5 * 60 * 1000,
  });

  if (value === null || value === undefined || value === '') {
    return <span className="text-muted-foreground">{fallback}</span>;
  }

  const normalized = String(value);
  const matched = items.find((item) => String(item.value) === normalized);

  if (!matched) {
    return <Badge variant="secondary">{normalized}</Badge>;
  }

  const colorKey = (matched.color || '').trim().toLowerCase();
  const variant = COLOR_TO_VARIANT[colorKey] ?? 'secondary';

  return <Badge variant={variant}>{matched.label}</Badge>;
}

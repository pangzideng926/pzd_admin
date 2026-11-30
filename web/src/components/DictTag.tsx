import { useQuery } from '@tanstack/react-query';
import { Tag } from 'antd';
import { dictApi } from '@/app/http';

export interface DictTagProps {
  dictCode: string;
  value?: string | number | boolean | null;
  fallback?: string;
}

export function DictTag({ dictCode, value, fallback = '-' }: DictTagProps) {
  const { data: items = [] } = useQuery({
    queryKey: ['dict', 'items', dictCode],
    queryFn: () => dictApi.itemsByCode(dictCode),
    enabled: Boolean(dictCode),
    staleTime: 5 * 60 * 1000,
  });

  if (value === null || value === undefined || value === '') {
    return <span>{fallback}</span>;
  }

  const normalized = String(value);
  const matched = items.find((item) => String(item.value) === normalized);

  if (!matched) {
    return <Tag>{normalized}</Tag>;
  }

  return <Tag color={matched.color || undefined}>{matched.label}</Tag>;
}

import { History } from 'lucide-react';
import {
  Sheet,
  SheetContent,
  SheetDescription,
  SheetHeader,
  SheetTitle,
} from '@/components/ui/sheet';
import { RecordChangeLogList } from './RecordChangeLogList';

export interface RecordChangeLogDrawerProps {
  open: boolean;
  code: string;
  pageName: string;
  recordId?: string | null;
  onOpenChange: (open: boolean) => void;
}

/** 单据字段级变更异动时间线抽屉（支持单条记录维度与页面全局维度） */
export function RecordChangeLogDrawer({
  open,
  code,
  pageName,
  recordId,
  onOpenChange,
}: RecordChangeLogDrawerProps) {
  return (
    <Sheet open={open} onOpenChange={onOpenChange}>
      <SheetContent
        side="right"
        className="flex w-full flex-col gap-0 p-0 sm:max-w-3xl"
      >
        <SheetHeader className="border-b border-border px-6 py-4">
          <SheetTitle className="flex items-center gap-2">
            <History className="h-5 w-5 text-primary" />
            <span>
              {recordId
                ? `变更记录 · ${pageName} #${recordId}`
                : `异动日志 · ${pageName}`}
            </span>
          </SheetTitle>
          <SheetDescription>
            {recordId
              ? '按操作批次展示该单据的字段级前后变更记录与操作审计信息。'
              : '按操作批次展示当前页面全部可见单据的字段级变更时间线。'}
          </SheetDescription>
        </SheetHeader>

        <div className="flex-1 overflow-y-auto px-6 py-4">
          <RecordChangeLogList
            code={code}
            recordId={recordId}
            enabled={open}
          />
        </div>
      </SheetContent>
    </Sheet>
  );
}

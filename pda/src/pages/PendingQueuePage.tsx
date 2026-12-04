import { useState } from 'react';
import { PdaOfflineQueueDrawer } from '@/components/PdaOfflineQueueDrawer';
import { PdaShell } from '@/components/PdaShell';
import { useOnlineStatus } from '@/core/pdaAuthStore';
import { usePdaOfflineQueueStore } from '@/core/pdaOfflineQueue';
import { Notice } from '@/ui/Notice';

export default function PendingQueuePage() {
  const isOnline = useOnlineStatus();
  const items = usePdaOfflineQueueStore((s) => s.items);
  const doneCount = usePdaOfflineQueueStore((s) => s.lastSyncSummary?.succeededItems?.length ?? 0);
  const pendingCount = items.filter((item) => item.status !== 'failed').length;
  const failedCount = items.filter((item) => item.status === 'failed').length;
  const [tab, setTab] = useState<'pending' | 'done' | 'failed'>('pending');

  return (
    <PdaShell title="待确认提交" pageKey="pending-confirm" hideOfflineButton>
      {isOnline ? <Notice tone="info">逐笔确认后才会过账</Notice> : null}
      <div className="mx-3.5 flex rounded-pda bg-pda-card p-[3px] text-sm">
        {(
          [
            ['pending', `待确认 ${pendingCount}`],
            ['done', `已完成 ${doneCount}`],
            ['failed', `失败 ${failedCount}`],
          ] as const
        ).map(([key, label]) => (
          <button
            key={key}
            type="button"
            onClick={() => setTab(key)}
            className={`h-[30px] flex-1 rounded-[5px] ${tab === key ? 'bg-white font-bold text-pda-primary shadow-sm' : 'text-pda-body'}`}
          >
            {label}
          </button>
        ))}
      </div>
      <PdaOfflineQueueDrawer forceOpen hideTrigger filter={tab} />
    </PdaShell>
  );
}

import { useEffect, useMemo, useState } from 'react';
import {
  AlertOctagon,
  BellRing,
  CheckCircle2,
  PackageX,
  RefreshCw,
  ShieldAlert,
  WifiOff,
  Wrench,
} from 'lucide-react';
import { useNavigate } from 'react-router-dom';
import { PdaShell } from '@/components/PdaShell';
import { PdaSubmitFooter } from '@/components/PdaSubmitFooter';
import { useOnlineStatus, usePdaAuthStore } from '@/core/pdaAuthStore';
import { playScanFeedback } from '@/core/pdaFeedback';
import { pdaHttpClient } from '@/core/pdaHttp';
import { usePdaSubmit } from '@/core/pdaSubmitGuard';
import type { PdaCommandResponseDto } from '@/core/pdaTypes';

export type AndonCallType = 'equipment' | 'material' | 'quality' | 'safety' | 'other';

export interface PdaAndonWorkCenterOptionDto {
  id: string;
  code: string;
  name: string;
  equipmentId?: string | null;
}

export interface PdaAndonEquipmentOptionDto {
  id: string;
  equipmentCode: string;
  equipmentName: string;
  workCenterId?: string | null;
  workCenterName?: string | null;
  status: string;
}

export interface PdaAndonCallDto {
  id: string;
  callNo: string;
  callType: AndonCallType | string;
  callTypeName: string;
  workCenterId: string;
  workCenterCode: string;
  workCenterName: string;
  equipmentId?: string | null;
  equipmentCode?: string | null;
  equipmentName?: string | null;
  description?: string | null;
  status: 'Open' | 'Acknowledged' | 'Escalated' | 'Resolved' | 'Closed' | string;
  currentLevel: number;
  reportedByName: string;
  reportedAt: string;
  responseSeconds?: number | null;
  resolveSeconds?: number | null;
}

export interface PdaAndonOptionsDto {
  workCenters: PdaAndonWorkCenterOptionDto[];
  equipments: PdaAndonEquipmentOptionDto[];
  activeCalls: PdaAndonCallDto[];
}

const pdaAndonApi = {
  getOptions(): Promise<PdaAndonOptionsDto> {
    return pdaHttpClient.get<PdaAndonOptionsDto>('/pda/mes/andon/options');
  },

  getActiveCalls(): Promise<{ items: PdaAndonCallDto[]; total: number }> {
    return pdaHttpClient.get<{ items: PdaAndonCallDto[]; total: number }>(
      '/pda/mes/andon/calls',
      { params: { onlyActive: true, page: 1, pageSize: 20 } },
    );
  },

  triggerCall(
    payload: {
      callType: string;
      workCenterId: string;
      equipmentId?: string | null;
      description?: string;
    },
    idempotencyKey: string,
  ): Promise<PdaCommandResponseDto<PdaAndonCallDto>> {
    return pdaHttpClient.post<PdaCommandResponseDto<PdaAndonCallDto>>(
      '/pda/mes/andon/call',
      payload,
      { headers: { 'Idempotency-Key': idempotencyKey } },
    );
  },

  acknowledge(
    id: string,
    payload: { note?: string },
    idempotencyKey: string,
  ): Promise<PdaCommandResponseDto<PdaAndonCallDto>> {
    return pdaHttpClient.post<PdaCommandResponseDto<PdaAndonCallDto>>(
      `/pda/mes/andon/calls/${encodeURIComponent(id)}/acknowledge`,
      payload,
      { headers: { 'Idempotency-Key': idempotencyKey } },
    );
  },

  resolve(
    id: string,
    payload: { note?: string; resumeEquipment?: boolean },
    idempotencyKey: string,
  ): Promise<PdaCommandResponseDto<PdaAndonCallDto>> {
    return pdaHttpClient.post<PdaCommandResponseDto<PdaAndonCallDto>>(
      `/pda/mes/andon/calls/${encodeURIComponent(id)}/resolve`,
      payload,
      { headers: { 'Idempotency-Key': idempotencyKey } },
    );
  },
};

const CALL_TYPE_CARDS: Array<{
  type: AndonCallType;
  label: string;
  hint: string;
  activeClass: string;
  icon: typeof Wrench;
}> = [
  {
    type: 'equipment',
    label: '设备故障',
    hint: '停机 · 报警 · 故障报修',
    activeClass: 'border-red-600 bg-red-50 text-red-900 ring-2 ring-red-500',
    icon: Wrench,
  },
  {
    type: 'material',
    label: '缺料呼叫',
    hint: '线边缺料 · 配送催料',
    activeClass: 'border-amber-600 bg-amber-50 text-amber-900 ring-2 ring-amber-500',
    icon: PackageX,
  },
  {
    type: 'quality',
    label: '质量异常',
    hint: '首检/巡检 · 批量不良',
    activeClass: 'border-indigo-600 bg-indigo-50 text-indigo-900 ring-2 ring-indigo-500',
    icon: AlertOctagon,
  },
  {
    type: 'safety',
    label: '安全告警',
    hint: '现场隐患 · 紧急支援',
    activeClass: 'border-rose-700 bg-rose-50 text-rose-950 ring-2 ring-rose-600',
    icon: ShieldAlert,
  },
];

const STATUS_BADGES: Record<string, { label: string; cls: string }> = {
  Open: { label: '待响应', cls: 'bg-red-100 text-red-800' },
  Escalated: { label: '已升级', cls: 'bg-rose-600 text-white' },
  Acknowledged: { label: '处理中', cls: 'bg-amber-100 text-amber-900' },
  Resolved: { label: '已解决', cls: 'bg-emerald-100 text-emerald-800' },
  Closed: { label: '已关闭', cls: 'bg-slate-200 text-slate-700' },
};

function isBrowserOffline(): boolean {
  return typeof navigator !== 'undefined' && navigator.onLine === false;
}

export default function MesAndonPage() {
  const navigate = useNavigate();
  const storeOnline = useOnlineStatus();
  const isOnline = storeOnline && !isBrowserOffline();
  const enableMes = usePdaAuthStore((s) => s.enableMes);
  const canCreate = usePdaAuthStore((s) => s.can('mes:andon:create'));
  const canAck = usePdaAuthStore((s) => s.can('mes:andon:acknowledge'));
  const canResolve = usePdaAuthStore((s) => s.can('mes:andon:resolve'));

  const [workCenters, setWorkCenters] = useState<PdaAndonWorkCenterOptionDto[]>([]);
  const [equipments, setEquipments] = useState<PdaAndonEquipmentOptionDto[]>([]);
  const [activeCalls, setActiveCalls] = useState<PdaAndonCallDto[]>([]);
  const [loading, setLoading] = useState(false);

  const [callType, setCallType] = useState<AndonCallType>('equipment');
  const [workCenterId, setWorkCenterId] = useState('');
  const [equipmentId, setEquipmentId] = useState('');
  const [description, setDescription] = useState('');

  const [feedbackBanner, setFeedbackBanner] = useState<{
    kind: 'success' | 'error';
    message: string;
  } | null>(null);

  const submitState = usePdaSubmit<PdaCommandResponseDto<PdaAndonCallDto>>({
    actionLabel: '安灯呼叫操作',
  });

  useEffect(() => {
    if (!enableMes || isBrowserOffline()) return;
    let cancelled = false;
    pdaAndonApi
      .getOptions()
      .then((opts) => {
        if (cancelled) return;
        const wcs = Array.isArray(opts.workCenters) ? opts.workCenters : [];
        const eqs = Array.isArray(opts.equipments) ? opts.equipments : [];
        const calls = Array.isArray(opts.activeCalls) ? opts.activeCalls : [];
        setWorkCenters(wcs);
        setEquipments(eqs);
        setActiveCalls(calls);

        const defaultWc = wcs[0];
        if (defaultWc) {
          setWorkCenterId((prev) => (prev && wcs.some((w) => w.id === prev) ? prev : defaultWc.id));
          if (defaultWc.equipmentId) {
            setEquipmentId((prev) => prev || defaultWc.equipmentId || '');
          }
        }
      })
      .catch((err) => {
        if (cancelled) return;
        const msg = err instanceof Error ? err.message : '加载安灯配置失败';
        setFeedbackBanner({ kind: 'error', message: msg });
      });
    return () => {
      cancelled = true;
    };
  }, [enableMes]);

  const filteredEquipments = useMemo(() => {
    if (!workCenterId) return equipments;
    const bound = equipments.filter((e) => e.workCenterId === workCenterId);
    return bound.length > 0 ? bound : equipments;
  }, [equipments, workCenterId]);

  const handleWorkCenterChange = (nextWcId: string) => {
    setWorkCenterId(nextWcId);
    const wc = workCenters.find((w) => w.id === nextWcId);
    if (wc?.equipmentId) {
      setEquipmentId(wc.equipmentId);
    }
  };

  const refreshCalls = async () => {
    if (!enableMes || isBrowserOffline()) return;
    setLoading(true);
    try {
      const res = await pdaAndonApi.getActiveCalls();
      setActiveCalls(Array.isArray(res.items) ? res.items : []);
    } catch {
      // ignore silent refresh errors
    } finally {
      setLoading(false);
    }
  };

  const handleTriggerCall = async () => {
    if (!enableMes) return;
    if (!isOnline || isBrowserOffline()) {
      playScanFeedback('error');
      setFeedbackBanner({
        kind: 'error',
        message: '当前处于离线状态，禁止发起安灯呼叫',
      });
      return;
    }

    if (!workCenterId) {
      playScanFeedback('error');
      setFeedbackBanner({
        kind: 'error',
        message: '请先选择发生异常的工作中心/产线',
      });
      return;
    }

    const outcome = await submitState.submit(
      (key) =>
        pdaAndonApi.triggerCall(
          {
            callType,
            workCenterId,
            ...(equipmentId ? { equipmentId } : {}),
            ...(description.trim() ? { description: description.trim() } : {}),
          },
          key,
        ),
      `安灯呼叫-${callType}`,
    );

    if (outcome.ok) {
      playScanFeedback('success');
      const callNo = outcome.data?.data?.callNo ?? '';
      setFeedbackBanner({
        kind: 'success',
        message: callNo
          ? `安灯呼叫已发出（单号：${callNo}），已指派 Level 1 责任人`
          : '安灯呼叫已发出',
      });
      setDescription('');
      await refreshCalls();
    } else if (!outcome.pendingConfirm && outcome.error) {
      playScanFeedback('error');
      setFeedbackBanner({ kind: 'error', message: outcome.error });
    }
  };

  const handleAcknowledge = async (call: PdaAndonCallDto) => {
    if (!enableMes) return;
    if (!isOnline || isBrowserOffline()) {
      playScanFeedback('error');
      setFeedbackBanner({
        kind: 'error',
        message: '当前处于离线状态，禁止响应安灯呼叫',
      });
      return;
    }

    const outcome = await submitState.submit(
      (key) => pdaAndonApi.acknowledge(call.id, { note: 'PDA现场响应' }, key),
      `响应-${call.callNo}`,
    );

    if (outcome.ok) {
      playScanFeedback('success');
      setFeedbackBanner({
        kind: 'success',
        message: `已响应安灯呼叫 ${call.callNo}`,
      });
      await refreshCalls();
    } else if (!outcome.pendingConfirm && outcome.error) {
      playScanFeedback('error');
      setFeedbackBanner({ kind: 'error', message: outcome.error });
    }
  };

  const handleResolve = async (call: PdaAndonCallDto) => {
    if (!enableMes) return;
    if (!isOnline || isBrowserOffline()) {
      playScanFeedback('error');
      setFeedbackBanner({
        kind: 'error',
        message: '当前处于离线状态，禁止解决安灯呼叫',
      });
      return;
    }

    const outcome = await submitState.submit(
      (key) =>
        pdaAndonApi.resolve(
          call.id,
          { note: 'PDA现场已解决', resumeEquipment: Boolean(call.equipmentId) },
          key,
        ),
      `解决-${call.callNo}`,
    );

    if (outcome.ok) {
      playScanFeedback('success');
      setFeedbackBanner({
        kind: 'success',
        message: `安灯呼叫 ${call.callNo} 已解决`,
      });
      await refreshCalls();
    } else if (!outcome.pendingConfirm && outcome.error) {
      playScanFeedback('error');
      setFeedbackBanner({ kind: 'error', message: outcome.error });
    }
  };

  if (!enableMes) {
    return (
      <PdaShell title="MES 一键安灯呼叫">
        <div
          role="alert"
          data-testid="mes-disabled-notice"
          className="space-y-3 rounded-xl border border-amber-300 bg-amber-50 p-5 text-center shadow-xs"
        >
          <Wrench className="mx-auto h-8 w-8 text-amber-600" />
          <div className="text-sm font-bold text-amber-900">
            当前租户未开启 MES 生产制造功能
          </div>
          <p className="text-xs text-amber-800">
            如需使用产线安灯呼叫与异常响应，请联系管理员在租户配置中开启 MES 模块。
          </p>
          <button
            type="button"
            data-testid="mes-disabled-back-home"
            onClick={() => navigate('/')}
            className="inline-flex min-h-10 items-center justify-center rounded-lg bg-slate-900 px-4 text-xs font-bold text-white active:bg-slate-800"
          >
            返回首页
          </button>
        </div>
      </PdaShell>
    );
  }

  return (
    <PdaShell title="MES 一键安灯呼叫">
      {!isOnline ? (
        <div
          role="alert"
          data-testid="andon-offline-warning"
          className="flex items-center gap-2 rounded-xl border border-red-300 bg-red-50 p-3 text-xs font-bold text-red-800"
        >
          <WifiOff className="h-4 w-4 shrink-0 text-red-600" />
          <span>当前网络离线，禁止发起或处置安灯呼叫</span>
        </div>
      ) : null}

      {feedbackBanner ? (
        <div
          role={feedbackBanner.kind === 'error' ? 'alert' : 'status'}
          data-testid="andon-feedback-banner"
          className={`flex items-center gap-2 rounded-xl border p-3 text-xs font-semibold ${
            feedbackBanner.kind === 'error'
              ? 'border-red-300 bg-red-50 text-red-900'
              : 'border-emerald-300 bg-emerald-50 text-emerald-900'
          }`}
        >
          <CheckCircle2
            className={`h-4 w-4 shrink-0 ${
              feedbackBanner.kind === 'error' ? 'text-red-600' : 'text-emerald-600'
            }`}
          />
          <span>{feedbackBanner.message}</span>
        </div>
      ) : null}

      {/* 一键呼叫类型大按钮区 */}
      <section className="space-y-2.5 rounded-xl border border-slate-300 bg-white p-3 shadow-xs">
        <div className="flex items-center gap-1.5 text-xs font-bold text-slate-800">
          <BellRing className="h-4 w-4 text-red-600" />
          <span>1. 选择安灯呼叫类型（大按钮一键直达）</span>
        </div>

        <div className="grid grid-cols-2 gap-2.5">
          {CALL_TYPE_CARDS.map((card) => {
            const Icon = card.icon;
            const active = callType === card.type;
            return (
              <button
                key={card.type}
                type="button"
                data-testid={`andon-type-btn-${card.type}`}
                onClick={() => setCallType(card.type)}
                className={`flex min-h-[76px] flex-col items-start justify-center gap-1 rounded-xl border p-3 text-left transition active:scale-[0.98] ${
                  active
                    ? card.activeClass
                    : 'border-slate-200 bg-slate-50 text-slate-800'
                }`}
              >
                <div className="flex items-center gap-1.5 text-sm font-extrabold">
                  <Icon className="h-4 w-4" />
                  <span>{card.label}</span>
                </div>
                <div className="text-[11px] opacity-80">{card.hint}</div>
              </button>
            );
          })}
        </div>

        <div className="space-y-2 pt-1">
          <div>
            <label
              htmlFor="andon-work-center"
              className="mb-1 block text-xs font-semibold text-slate-700"
            >
              2. 工作中心 / 产线
            </label>
            <select
              id="andon-work-center"
              value={workCenterId}
              onChange={(e) => handleWorkCenterChange(e.target.value)}
              className="h-11 w-full rounded-lg border border-slate-300 bg-slate-50 px-3 text-sm font-semibold text-slate-900"
            >
              {workCenters.length === 0 ? (
                <option value="">暂无可用工作中心</option>
              ) : (
                workCenters.map((wc) => (
                  <option key={wc.id} value={wc.id}>
                    {wc.code} · {wc.name}
                  </option>
                ))
              )}
            </select>
          </div>

          <div>
            <label
              htmlFor="andon-equipment"
              className="mb-1 block text-xs font-semibold text-slate-700"
            >
              关联设备（可选）
            </label>
            <select
              id="andon-equipment"
              value={equipmentId}
              onChange={(e) => setEquipmentId(e.target.value)}
              className="h-11 w-full rounded-lg border border-slate-300 bg-slate-50 px-3 text-sm text-slate-900"
            >
              <option value="">不指定具体设备</option>
              {filteredEquipments.map((eq) => (
                <option key={eq.id} value={eq.id}>
                  {eq.equipmentCode} · {eq.equipmentName} ({eq.status})
                </option>
              ))}
            </select>
          </div>

          <div>
            <label
              htmlFor="andon-description"
              className="mb-1 block text-xs font-semibold text-slate-700"
            >
              异常描述（可选）
            </label>
            <input
              id="andon-description"
              type="text"
              value={description}
              onChange={(e) => setDescription(e.target.value)}
              placeholder="简述故障现象、缺料料号或异常位置"
              className="h-11 w-full rounded-lg border border-slate-300 bg-slate-50 px-3 text-sm text-slate-900"
            />
          </div>
        </div>

        <PdaSubmitFooter
          label="一键发起安灯呼叫"
          status={submitState.status}
          isLocked={submitState.isLocked}
          error={submitState.error}
          queryMessage={submitState.queryMessage}
          notFoundConfirmed={submitState.notFoundConfirmed}
          confirmedFromQuery={submitState.confirmedFromQuery}
          disabled={!isOnline || !canCreate || !workCenterId}
          onSubmit={() => void handleTriggerCall()}
          onQueryResult={() => void submitState.queryResult()}
          onConfirmReset={submitState.confirmReset}
          successText="安灯呼叫提交成功"
        />
      </section>

      {/* 当前进行中呼叫 */}
      <section className="space-y-2 rounded-xl border border-slate-300 bg-white p-3 shadow-xs">
        <div className="flex items-center justify-between">
          <span className="text-xs font-bold text-slate-800">
            进行中安灯呼叫（{activeCalls.length}）
          </span>
          <button
            type="button"
            aria-label="刷新安灯呼叫"
            onClick={() => void refreshCalls()}
            disabled={!isOnline || loading}
            className="inline-flex min-h-10 items-center gap-1 rounded-lg border border-slate-300 bg-slate-50 px-2.5 text-xs font-semibold text-slate-700 disabled:opacity-50"
          >
            <RefreshCw className={`h-3.5 w-3.5 ${loading ? 'animate-spin' : ''}`} />
            刷新
          </button>
        </div>

        {activeCalls.length === 0 ? (
          <div className="rounded-lg bg-slate-50 py-6 text-center text-xs text-slate-500">
            当前产线无进行中安灯呼叫
          </div>
        ) : (
          <div className="space-y-2">
            {activeCalls.map((call) => {
              const badge = STATUS_BADGES[call.status] ?? {
                label: call.status,
                cls: 'bg-slate-200 text-slate-700',
              };
              const canAckRow =
                canAck && (call.status === 'Open' || call.status === 'Escalated');
              const canResolveRow =
                canResolve &&
                (call.status === 'Open' ||
                  call.status === 'Escalated' ||
                  call.status === 'Acknowledged');

              return (
                <div
                  key={call.id}
                  data-testid={`andon-call-card-${call.callNo}`}
                  className="space-y-2 rounded-lg border border-slate-200 bg-slate-50 p-2.5"
                >
                  <div className="flex items-center justify-between gap-2">
                    <div className="text-sm font-bold text-slate-900">
                      {call.callNo} · {call.callTypeName}
                    </div>
                    <div className="flex items-center gap-1">
                      <span className="rounded-full bg-slate-200 px-2 py-0.5 text-[10px] font-bold text-slate-800">
                        L{call.currentLevel}
                      </span>
                      <span
                        className={`rounded-full px-2 py-0.5 text-[11px] font-bold ${badge.cls}`}
                      >
                        {badge.label}
                      </span>
                    </div>
                  </div>

                  <div className="text-xs text-slate-600">
                    产线：{call.workCenterName}
                    {call.equipmentName ? ` · 设备：${call.equipmentName}` : ''}
                  </div>
                  {call.description ? (
                    <div className="text-xs text-slate-700">{call.description}</div>
                  ) : null}

                  <div className="flex gap-2 pt-1">
                    {canAckRow ? (
                      <button
                        type="button"
                        data-testid={`andon-ack-btn-${call.callNo}`}
                        disabled={!isOnline || submitState.isLocked}
                        onClick={() => void handleAcknowledge(call)}
                        className="min-h-10 flex-1 rounded-lg bg-amber-600 py-2 text-xs font-bold text-white active:bg-amber-700 disabled:bg-slate-300"
                      >
                        一键响应
                      </button>
                    ) : null}
                    {canResolveRow ? (
                      <button
                        type="button"
                        data-testid={`andon-resolve-btn-${call.callNo}`}
                        disabled={!isOnline || submitState.isLocked}
                        onClick={() => void handleResolve(call)}
                        className="min-h-10 flex-1 rounded-lg bg-emerald-600 py-2 text-xs font-bold text-white active:bg-emerald-700 disabled:bg-slate-300"
                      >
                        一键解决
                      </button>
                    ) : null}
                  </div>
                </div>
              );
            })}
          </div>
        )}
      </section>
    </PdaShell>
  );
}

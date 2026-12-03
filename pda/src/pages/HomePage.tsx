import { useEffect, useState, type ComponentType } from 'react';
import {
  AlertTriangle,
  ArrowLeftRight,
  BellRing,
  Boxes,
  ClipboardCheck,
  Factory,
  Layers,
  PackageCheck,
  PackageMinus,
  PackageOpen,
  PackagePlus,
  QrCode,
  RefreshCw,
  ScanSearch,
  Search,
  ShieldCheck,
  Truck,
  Wrench,
} from 'lucide-react';
import { useNavigate } from 'react-router-dom';
import { hasAnyPermission, hasPermission } from '@shared/auth/permissions';
import { PdaScanBar } from '@/components/PdaScanBar';
import { PdaShell } from '@/components/PdaShell';
import { usePdaAuthStore } from '@/core/pdaAuthStore';
import { pdaApi } from '@/core/pdaHttp';
import { usePdaScanner } from '@/core/pdaScanner';

interface TileEntry {
  key: string;
  title: string;
  subtitle: string;
  path: string;
  permission?: string;
  todoKeys?: string[];
  colorClass: string;
  icon: ComponentType<{ className?: string }>;
}

interface TileGroup {
  groupTitle: string;
  items: TileEntry[];
}

const TILE_GROUPS: TileGroup[] = [
  {
    groupTitle: '收发与出入库作业',
    items: [
      {
        key: 'purchase',
        title: '采购暂收/入库',
        subtitle: '暂收 · 入库 · 暂收入库 · IQC',
        path: '/work/purchase',
        permission: 'lc:pur_receipt:select',
        todoKeys: ['pur_order', 'pur_receive', 'pur_receipt', 'pur_iqc', 'purchase'],
        colorClass: 'bg-blue-600 text-white',
        icon: PackageCheck,
      },
      {
        key: 'picking',
        title: '拣货打包',
        subtitle: '按库位拣货 · 缺货上报 · 复核打包',
        path: '/work/picking',
        permission: 'wms:pick:select',
        todoKeys: ['wms_pick_list', 'picking'],
        colorClass: 'bg-sky-600 text-white',
        icon: PackageOpen,
      },
      {
        key: 'sales',
        title: '销售发货/退货',
        subtitle: '订单直发 · 发货出库 · 销退',
        path: '/work/sales',
        permission: 'lc:sal_delivery:select',
        todoKeys: ['sal_order', 'sal_delivery', 'sal_return', 'sales'],
        colorClass: 'bg-indigo-600 text-white',
        icon: Truck,
      },
      {
        key: 'move',
        title: '移库与调拨',
        subtitle: '同仓移库 · 调拨调出 · 调入确认',
        path: '/work/move',
        permission: 'lc:inv_move:select',
        todoKeys: ['inv_move', 'inv_transfer', 'transfer'],
        colorClass: 'bg-teal-600 text-white',
        icon: ArrowLeftRight,
      },
      {
        key: 'putaway-replenish',
        title: '上架与补货',
        subtitle: '推荐上架库位 · 覆盖留痕 · 补货移库',
        path: '/work/putaway-replenish',
        permission: 'wms:putaway:select',
        todoKeys: ['wms_replenish_task', 'putaway'],
        colorClass: 'bg-cyan-600 text-white',
        icon: Layers,
      },
      {
        key: 'other',
        title: '其他出入/报废',
        subtitle: '其他入库 · 其他出库 · 报废执行',
        path: '/work/other',
        permission: 'lc:oth_in:select',
        todoKeys: ['oth_in_apply', 'oth_out_apply', 'inv_scrap', 'other'],
        colorClass: 'bg-orange-600 text-white',
        icon: PackageMinus,
      },
    ],
  },
  {
    groupTitle: '盘点、条码与容器',
    items: [
      {
        key: 'stocktake',
        title: '盘点扫码录入',
        subtitle: '初盘 · 复盘 · 生成差异单',
        path: '/work/stocktake',
        permission: 'lc:stk_plan:select',
        todoKeys: ['stk_plan', 'stocktake'],
        colorClass: 'bg-amber-600 text-white',
        icon: ClipboardCheck,
      },
      {
        key: 'barcode',
        title: '条码现场作业',
        subtitle: '生成 · 补打 · 拆分 · 合并',
        path: '/work/barcode',
        permission: 'barcode:barcode:select',
        colorClass: 'bg-violet-600 text-white',
        icon: QrCode,
      },
      {
        key: 'container',
        title: '容器装拆转箱',
        subtitle: '装箱 · 拆箱 · 转箱',
        path: '/work/container',
        permission: 'barcode:container:select',
        colorClass: 'bg-cyan-700 text-white',
        icon: Boxes,
      },
      {
        key: 'scan',
        title: '万能扫码解析',
        subtitle: '条码 · 容器展开 · 库位 · 单据',
        path: '/scan',
        colorClass: 'bg-slate-800 text-white',
        icon: ScanSearch,
      },
    ],
  },
  {
    groupTitle: '质量与异常处理',
    items: [
      {
        key: 'stage-inspections',
        title: '阶段检验判定',
        subtitle: 'OQC 出货 · IPQC / FQC 检验判定',
        path: '/work/stage-inspections',
        permission: 'qm:stage_inspect:select',
        todoKeys: ['qm_stage_inspection', 'stage_inspection'],
        colorClass: 'bg-rose-600 text-white',
        icon: ShieldCheck,
      },
      {
        key: 'quality-nc',
        title: '不合格品处置',
        subtitle: 'MRB 三选一评审 · NC 异常处置',
        path: '/work/quality-nc',
        todoKeys: ['qm_nonconforming_review', 'qm_nc'],
        colorClass: 'bg-amber-700 text-white',
        icon: AlertTriangle,
      },
    ],
  },
  {
    groupTitle: '现场查询',
    items: [
      {
        key: 'inventory',
        title: '现存量与履历',
        subtitle: '可用量检索 · 条码追溯流水',
        path: '/query/inventory',
        permission: 'inv:balance:select',
        colorClass: 'bg-emerald-700 text-white',
        icon: Search,
      },
    ],
  },
];

function resolveTodoBadge(
  todoCounts: Record<string, number>,
  keys?: string[],
): number {
  if (!keys || keys.length === 0) return 0;
  let sum = 0;
  for (const k of keys) {
    const val = todoCounts[k];
    if (typeof val === 'number' && val > 0) {
      sum += val;
    }
  }
  return sum;
}

export default function HomePage() {
  const navigate = useNavigate();
  const permissions = usePdaAuthStore((s) => s.permissions);
  const menus = usePdaAuthStore((s) => s.menus);
  const enableMes = usePdaAuthStore((s) => s.enableMes);
  const todoCounts = usePdaAuthStore((s) => s.todoCounts);
  const setBootstrap = usePdaAuthStore((s) => s.setBootstrap);
  const [refreshing, setRefreshing] = useState(false);

  const loadBootstrap = async () => {
    setRefreshing(true);
    try {
      const boot = await pdaApi.bootstrap();
      setBootstrap(boot);
    } catch {
      // Keep existing store state if offline/unreachable
    } finally {
      setRefreshing(false);
    }
  };

  useEffect(() => {
    let cancelled = false;
    pdaApi
      .bootstrap()
      .then((boot) => {
        if (!cancelled) setBootstrap(boot);
      })
      .catch(() => {
        // Keep existing store state if offline/unreachable
      });
    return () => {
      cancelled = true;
    };
  }, [setBootstrap]);

  const scanner = usePdaScanner({
    onScan: (value) => {
      navigate(`/scan?code=${encodeURIComponent(value)}`);
    },
  });

  return (
    <PdaShell title="WMS 作业工作台" hideBackHome>
      <PdaScanBar
        value={scanner.inputValue}
        onChange={scanner.setInputValue}
        onKeyDown={scanner.handleInputKeyDown}
        onScanClick={scanner.submitManual}
        onCameraScan={scanner.submitCameraScan}
        inputRef={scanner.inputRef}
        scanning={scanner.scanning}
        feedback={scanner.feedback}
        label="快速扫码解析"
        placeholder="扫描任意条码 / 容器 / 物料 / 库位直达详情"
      />

      <div className="flex items-center justify-between px-1">
        <span className="text-xs font-bold text-slate-600">
          移动作业入口（可用 {menus.length} 项）
        </span>
        <button
          type="button"
          onClick={() => void loadBootstrap()}
          disabled={refreshing}
          className="inline-flex min-h-10 items-center gap-1 rounded-lg px-3 py-2 text-xs font-semibold text-blue-700 hover:bg-blue-50"
        >
          <RefreshCw className={`h-3.5 w-3.5 ${refreshing ? 'animate-spin' : ''}`} />
          刷新待办
        </button>
      </div>

      {TILE_GROUPS.map((group) => {
        const visibleItems = group.items.filter(
          (item) =>
            permissions.length === 0 ||
            hasPermission(permissions, item.permission),
        );
        if (visibleItems.length === 0) return null;

        return (
          <section key={group.groupTitle} className="space-y-2">
            <h2 className="px-1 text-xs font-bold uppercase tracking-wide text-slate-500">
              {group.groupTitle}
            </h2>
            <div className="grid grid-cols-2 gap-2.5">
              {visibleItems.map((tile) => {
                const Icon = tile.icon;
                const badge = resolveTodoBadge(todoCounts, tile.todoKeys);
                return (
                  <button
                    key={tile.key}
                    type="button"
                    onClick={() => navigate(tile.path)}
                    className="relative flex flex-col items-start gap-2 rounded-xl border border-slate-200 bg-white p-3 text-left shadow-xs transition active:scale-[0.98]"
                  >
                    <div className="flex w-full items-center justify-between">
                      <div
                        className={`flex h-10 w-10 items-center justify-center rounded-lg ${tile.colorClass}`}
                      >
                        <Icon className="h-5 w-5" />
                      </div>
                      {badge > 0 ? (
                        <span
                          data-testid={`todo-badge-${tile.key}`}
                          className="rounded-full bg-red-600 px-2 py-0.5 font-mono text-xs font-bold tabular-nums text-white"
                        >
                          {badge}
                        </span>
                      ) : null}
                    </div>
                    <div>
                      <div className="text-sm font-bold text-slate-900">{tile.title}</div>
                      <div className="mt-0.5 text-[11px] leading-tight text-slate-500">
                        {tile.subtitle}
                      </div>
                    </div>
                  </button>
                );
              })}
            </div>
          </section>
        );
      })}

      {enableMes ? (
        <section
          data-testid="pda-mes-entry-section"
          className="space-y-2 rounded-xl border border-indigo-200 bg-indigo-50/70 p-3"
        >
          <div className="flex items-center justify-between px-0.5">
            <h2 className="text-xs font-bold uppercase tracking-wide text-indigo-800">
              MES 工位作业入口
            </h2>
            <span className="rounded-full bg-indigo-100 px-2 py-0.5 text-[10px] font-semibold text-indigo-700">
              已启用 MES
            </span>
          </div>
          {(() => {
            const canWorkstation =
              permissions.length === 0 || hasPermission(permissions, 'mes:report:select');
            const canAndon =
              permissions.length === 0 || hasPermission(permissions, 'mes:andon:select');
            const canMaterials =
              permissions.length === 0 ||
              hasAnyPermission(permissions, [
                'mes:material:select',
                'mes:issue:select',
                'mes:return:select',
              ]);
            const canCompletion =
              permissions.length === 0 || hasPermission(permissions, 'mes:completion:select');

            if (!canWorkstation && !canAndon && !canMaterials && !canCompletion) {
              return (
                <div className="rounded-lg border border-indigo-100 bg-white p-3 text-xs text-slate-600">
                  当前租户已开启 MES 生产制造模块，生产工位领料、报工与完工入库作业入口已就绪。
                </div>
              );
            }

            return (
              <div className="space-y-2">
                {canWorkstation ? (
                  <button
                    type="button"
                    data-testid="pda-mes-workstation-btn"
                    onClick={() => navigate('/work/mes')}
                    className="flex min-h-11 w-full items-center gap-3 rounded-xl border border-indigo-200 bg-white p-3 text-left shadow-xs transition active:scale-[0.98]"
                  >
                    <div className="flex h-10 w-10 shrink-0 items-center justify-center rounded-lg bg-indigo-600 text-white">
                      <Wrench className="h-5 w-5" />
                    </div>
                    <div className="min-w-0 flex-1">
                      <div className="text-sm font-bold text-slate-900">工位报工</div>
                      <div className="mt-0.5 text-[11px] leading-tight text-slate-500">
                        扫码定位工单/工序 · 一键开工 · 完工报工 · 异常上报
                      </div>
                    </div>
                  </button>
                ) : null}
                {canMaterials ? (
                  <button
                    type="button"
                    data-testid="pda-mes-materials-btn"
                    onClick={() => navigate('/work/mes-materials')}
                    className="flex min-h-11 w-full items-center gap-3 rounded-xl border border-blue-200 bg-white p-3 text-left shadow-xs transition active:scale-[0.98]"
                  >
                    <div className="flex h-10 w-10 shrink-0 items-center justify-center rounded-lg bg-blue-600 text-white">
                      <PackagePlus className="h-5 w-5" />
                    </div>
                    <div className="min-w-0 flex-1">
                      <div className="text-sm font-bold text-slate-900">生产领料/退料</div>
                      <div className="mt-0.5 text-[11px] leading-tight text-slate-500">
                        工单 BOM 选批领料 · 车间退料质检与过账
                      </div>
                    </div>
                  </button>
                ) : null}
                {canCompletion ? (
                  <button
                    type="button"
                    data-testid="pda-mes-completion-btn"
                    onClick={() => navigate('/work/mes-completion')}
                    className="flex min-h-11 w-full items-center gap-3 rounded-xl border border-emerald-200 bg-white p-3 text-left shadow-xs transition active:scale-[0.98]"
                  >
                    <div className="flex h-10 w-10 shrink-0 items-center justify-center rounded-lg bg-emerald-600 text-white">
                      <Factory className="h-5 w-5" />
                    </div>
                    <div className="min-w-0 flex-1">
                      <div className="text-sm font-bold text-slate-900">完工入库</div>
                      <div className="mt-0.5 text-[11px] leading-tight text-slate-500">
                        关联 FQC 合格检验 · 自动生码 · 成品扫码入库
                      </div>
                    </div>
                  </button>
                ) : null}
                {canAndon ? (
                  <button
                    type="button"
                    data-testid="pda-mes-andon-btn"
                    onClick={() => navigate('/work/andon')}
                    className="flex min-h-11 w-full items-center gap-3 rounded-xl border border-rose-200 bg-white p-3 text-left shadow-xs transition active:scale-[0.98]"
                  >
                    <div className="flex h-10 w-10 shrink-0 items-center justify-center rounded-lg bg-rose-600 text-white">
                      <BellRing className="h-5 w-5" />
                    </div>
                    <div className="min-w-0 flex-1">
                      <div className="text-sm font-bold text-slate-900">安灯呼叫</div>
                      <div className="mt-0.5 text-[11px] leading-tight text-slate-500">
                        一键呼叫设备/缺料/质量/安全支援 · 响应与闭环
                      </div>
                    </div>
                  </button>
                ) : null}
              </div>
            );
          })()}
        </section>
      ) : null}
    </PdaShell>
  );
}

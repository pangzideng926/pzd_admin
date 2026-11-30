import { useMemo, useState, type FormEvent } from 'react';
import { useQuery } from '@tanstack/react-query';
import {
  AlertCircle,
  AlertTriangle,
  ArrowDown,
  ArrowRight,
  Barcode,
  Box,
  FileText,
  GitBranch,
  Link2Off,
  Loader2,
  Package,
  Search,
  Truck,
} from 'lucide-react';
import { useSearchParams } from 'react-router-dom';
import { useAuth } from '@/components/Auth';
import { Alert, AlertDescription, AlertTitle } from '@/components/ui/alert';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { PageHeader } from '@/components/ui/page-header';
import { Segmented } from '@/components/ui/segmented';
import { SimpleSelect } from '@/components/ui/select';
import { inventoryApi, inventoryMasterDataApi } from '../api';
import type {
  InvTraceNodeDto,
  InvTraceQuery,
  InventoryTraceDirection,
} from '../types';
import {
  INVENTORY_PERMISSIONS,
  INVENTORY_TRACE_NODE_TYPE_META,
  formatDateTime,
} from '../utils';

type TraceInputMode = 'lot' | 'barcode' | 'document';

function inferInitialMode(sp: URLSearchParams): TraceInputMode {
  if (sp.get('barcodeCode')) return 'barcode';
  if (sp.get('docNo') || sp.get('docPage')) return 'document';
  return 'lot';
}

function buildInitialSubmitted(sp: URLSearchParams): InvTraceQuery | null {
  const dir =
    sp.get('direction') === 'backward' ? 'backward' : 'forward';
  const materialId = sp.get('materialId') || undefined;
  const lotNo = sp.get('lotNo') || undefined;
  const barcodeCode = sp.get('barcodeCode') || undefined;
  const docPage = sp.get('docPage') || undefined;
  const docNo = sp.get('docNo') || undefined;
  if (!materialId && !lotNo && !barcodeCode && !docNo) {
    return null;
  }
  return {
    direction: dir,
    materialId,
    lotNo,
    barcodeCode,
    docPage,
    docNo,
  };
}

function NodeTypeIcon({ nodeType }: { nodeType: string }) {
  switch (nodeType) {
    case 'barcode':
      return <Barcode className="h-4 w-4 text-purple-600" />;
    case 'material':
      return <Package className="h-4 w-4 text-sky-600" />;
    case 'lot':
      return <Box className="h-4 w-4 text-indigo-600" />;
    case 'supplier':
    case 'customer':
      return <Truck className="h-4 w-4 text-emerald-600" />;
    default:
      return <FileText className="h-4 w-4 text-primary" />;
  }
}

export default function InventoryTracePage() {
  const auth = useAuth();
  const [searchParams] = useSearchParams();

  const canSelect = auth.hasPermission(INVENTORY_PERMISSIONS.TraceSelect);

  const [direction, setDirection] = useState<InventoryTraceDirection>(() =>
    searchParams.get('direction') === 'backward' ? 'backward' : 'forward',
  );
  const [mode, setMode] = useState<TraceInputMode>(() =>
    inferInitialMode(searchParams),
  );
  const [materialId, setMaterialId] = useState(
    () => searchParams.get('materialId') ?? '',
  );
  const [lotNo, setLotNo] = useState(() => searchParams.get('lotNo') ?? '');
  const [barcodeCode, setBarcodeCode] = useState(
    () => searchParams.get('barcodeCode') ?? '',
  );
  const [docPage, setDocPage] = useState(
    () => searchParams.get('docPage') ?? '',
  );
  const [docNo, setDocNo] = useState(() => searchParams.get('docNo') ?? '');
  const [validationError, setValidationError] = useState<string | null>(null);
  const [submittedQuery, setSubmittedQuery] = useState<InvTraceQuery | null>(
    () => buildInitialSubmitted(searchParams),
  );

  const materialsQuery = useQuery({
    queryKey: ['inv-trace-materials'],
    queryFn: () => inventoryMasterDataApi.listMaterials(),
    enabled: canSelect,
  });

  const pagesQuery = useQuery({
    queryKey: ['inv-trace-pages'],
    queryFn: () => inventoryMasterDataApi.listPublishedPages(),
    enabled: canSelect,
  });

  const traceQuery = useQuery({
    queryKey: ['inv-trace', submittedQuery],
    queryFn: () => inventoryApi.trace(submittedQuery!),
    enabled: canSelect && Boolean(submittedQuery),
  });

  const buildQueryFromInputs = (
    nextDirection: InventoryTraceDirection,
  ): InvTraceQuery | null => {
    if (mode === 'lot') {
      if (!materialId && !lotNo.trim()) {
        setValidationError('请至少选择物料或输入批号');
        return null;
      }
      return {
        direction: nextDirection,
        ...(materialId ? { materialId } : {}),
        ...(lotNo.trim() ? { lotNo: lotNo.trim() } : {}),
      };
    }
    if (mode === 'barcode') {
      if (!barcodeCode.trim()) {
        setValidationError('请输入条码号');
        return null;
      }
      return {
        direction: nextDirection,
        barcodeCode: barcodeCode.trim(),
      };
    }
    if (!docNo.trim()) {
      setValidationError('请输入单据号');
      return null;
    }
    return {
      direction: nextDirection,
      ...(docPage ? { docPage } : {}),
      docNo: docNo.trim(),
    };
  };

  const handleSubmit = (e: FormEvent) => {
    e.preventDefault();
    setValidationError(null);
    const next = buildQueryFromInputs(direction);
    if (next) {
      setSubmittedQuery(next);
    }
  };

  const handleDirectionChange = (nextDir: InventoryTraceDirection) => {
    setDirection(nextDir);
    if (submittedQuery) {
      setSubmittedQuery({ ...submittedQuery, direction: nextDir });
    }
  };

  const traceData = traceQuery.data ?? null;

  const edgesByFromNode = useMemo(() => {
    const map = new Map<string, string[]>();
    for (const edge of traceData?.edges ?? []) {
      const existing = map.get(edge.fromNodeId) ?? [];
      if (edge.label) {
        existing.push(edge.label);
      }
      map.set(edge.fromNodeId, existing);
    }
    return map;
  }, [traceData?.edges]);

  const renderNodeCard = (node: InvTraceNodeDto, idx: number) => {
    const isBroken = Boolean(node.brokenReason);
    const typeMeta = INVENTORY_TRACE_NODE_TYPE_META[node.nodeType];
    const edgeLabels = edgesByFromNode.get(node.nodeId) ?? [];
    const hasNext = traceData && idx < traceData.nodes.length - 1;

    return (
      <div key={node.nodeId || `${node.nodeType}-${idx}`} className="space-y-2">
        <div
          data-testid={`trace-node-${node.nodeId}`}
          className={`rounded-lg border p-4 transition-colors ${
            isBroken
              ? 'border-destructive bg-destructive/5'
              : 'border-border bg-card'
          }`}
        >
          <div className="flex flex-wrap items-start justify-between gap-2">
            <div className="flex items-start gap-2.5">
              <div
                className={`mt-0.5 flex h-7 w-7 shrink-0 items-center justify-center rounded-full border text-xs font-semibold ${
                  isBroken
                    ? 'border-destructive/50 bg-destructive/15 text-destructive'
                    : 'border-border bg-muted text-foreground'
                }`}
              >
                {idx + 1}
              </div>
              <div className="space-y-1">
                <div className="flex flex-wrap items-center gap-2">
                  <NodeTypeIcon nodeType={node.nodeType} />
                  <Badge variant={typeMeta?.variant ?? 'outline'}>
                    {typeMeta?.label ?? node.nodeType}
                  </Badge>
                  <span className="text-sm font-semibold text-foreground">
                    {node.title}
                  </span>
                  {node.status ? (
                    <Badge variant="secondary">{node.status}</Badge>
                  ) : null}
                  {isBroken ? (
                    <Badge
                      variant="destructive"
                      data-testid={`broken-badge-${node.nodeId}`}
                    >
                      <Link2Off className="h-3 w-3" />
                      断链
                    </Badge>
                  ) : null}
                </div>

                {node.subtitle ? (
                  <p className="text-xs text-muted-foreground">
                    {node.subtitle}
                  </p>
                ) : null}

                <div className="flex flex-wrap items-center gap-x-4 gap-y-1 text-xs text-muted-foreground pt-0.5">
                  {node.docNo ? (
                    <span>
                      单号：
                      <code className="font-mono text-foreground">
                        {node.docNo}
                      </code>
                    </span>
                  ) : null}
                  {node.docPage ? (
                    <span>
                      单据页：
                      <code className="font-mono">{node.docPage}</code>
                    </span>
                  ) : null}
                  {node.timestamp ? (
                    <span>时间：{formatDateTime(node.timestamp)}</span>
                  ) : null}
                  {node.traceId ? (
                    <span>
                      TraceId：
                      <code className="font-mono text-foreground">
                        {node.traceId}
                      </code>
                    </span>
                  ) : null}
                </div>
              </div>
            </div>
          </div>

          {isBroken ? (
            <div className="mt-3 rounded-md border border-destructive/30 bg-destructive/10 px-3 py-2 text-xs text-destructive">
              <strong>断链说明：</strong>
              {node.brokenReason}
            </div>
          ) : null}
        </div>

        {hasNext ? (
          <div className="flex items-center gap-2 pl-6 py-0.5 text-xs text-muted-foreground">
            <ArrowDown className="h-4 w-4 text-primary/70" />
            {edgeLabels.length > 0 ? (
              <div className="flex flex-wrap gap-1.5">
                {edgeLabels.map((lbl, eIdx) => (
                  <Badge key={`${lbl}-${eIdx}`} variant="outline">
                    <ArrowRight className="h-3 w-3" />
                    {lbl}
                  </Badge>
                ))}
              </div>
            ) : (
              <span>流转关联</span>
            )}
          </div>
        ) : null}
      </div>
    );
  };

  return (
    <div className="space-y-4">
      <PageHeader
        title="库存全链路追溯"
        subtitle="基于库存流水、条码履历与单据关联实现正反向全链路追溯，并在链路断裂处明确标出“断链”原因。"
      />

      {!canSelect ? (
        <Alert variant="warning">
          <AlertTriangle className="h-4 w-4" />
          <AlertTitle>无追溯权限</AlertTitle>
          <AlertDescription>
            当前账号缺少 <code>inv:trace:select</code> 权限，无法执行库存追溯查询。
          </AlertDescription>
        </Alert>
      ) : (
        <>
          <Card>
            <CardHeader className="pb-3">
              <div className="flex flex-wrap items-center justify-between gap-3">
                <CardTitle className="flex items-center gap-2 text-base">
                  <GitBranch className="h-4 w-4 text-primary" />
                  追溯方向与检索条件
                </CardTitle>
                <div className="flex flex-wrap items-center gap-2">
                  <Segmented<InventoryTraceDirection>
                    value={direction}
                    onChange={handleDirectionChange}
                    options={[
                      { value: 'forward', label: '正向追溯' },
                      { value: 'backward', label: '反向追溯' },
                    ]}
                  />
                  <Segmented<TraceInputMode>
                    size="sm"
                    value={mode}
                    onChange={(nextMode) => {
                      setMode(nextMode);
                      setValidationError(null);
                    }}
                    options={[
                      { value: 'lot', label: '按物料+批号' },
                      { value: 'barcode', label: '按条码号' },
                      { value: 'document', label: '按单据号' },
                    ]}
                  />
                </div>
              </div>
              <p className="text-xs text-muted-foreground">
                {direction === 'forward'
                  ? '正向路径：物料 → 批号 / 条码 → 入库单 → 来源单 → 供应商'
                  : '反向路径：发货 / 出库单 → 条码 / 批号 → 入库单 → 供应商'}
              </p>
            </CardHeader>

            <CardContent className="space-y-3">
              {validationError ? (
                <Alert variant="destructive">
                  <AlertCircle className="h-4 w-4" />
                  <AlertDescription>{validationError}</AlertDescription>
                </Alert>
              ) : null}

              <form
                onSubmit={handleSubmit}
                className="flex flex-wrap items-end gap-3"
              >
                {mode === 'lot' ? (
                  <>
                    <div className="w-64 space-y-1.5">
                      <Label htmlFor="trace-material">物料</Label>
                      <SimpleSelect
                        id="trace-material"
                        aria-label="追溯物料"
                        allowClear
                        clearLabel="全部物料"
                        value={materialId}
                        onValueChange={setMaterialId}
                        placeholder="选择物料（可选）"
                        options={(materialsQuery.data ?? []).map((m) => ({
                          value: m.id,
                          label: `${m.code} ${m.name}`,
                        }))}
                      />
                    </div>
                    <div className="w-56 space-y-1.5">
                      <Label htmlFor="trace-lot">批号</Label>
                      <Input
                        id="trace-lot"
                        className="font-mono"
                        placeholder="输入批号..."
                        value={lotNo}
                        onChange={(e) => setLotNo(e.target.value)}
                      />
                    </div>
                  </>
                ) : null}

                {mode === 'barcode' ? (
                  <div className="w-72 space-y-1.5">
                    <Label htmlFor="trace-barcode">条码号 *</Label>
                    <Input
                      id="trace-barcode"
                      className="font-mono"
                      placeholder="输入或扫描条码号..."
                      value={barcodeCode}
                      onChange={(e) => setBarcodeCode(e.target.value)}
                    />
                  </div>
                ) : null}

                {mode === 'document' ? (
                  <>
                    <div className="w-56 space-y-1.5">
                      <Label htmlFor="trace-doc-page">单据类型（选填）</Label>
                      <SimpleSelect
                        id="trace-doc-page"
                        aria-label="单据类型"
                        allowClear
                        clearLabel="全部单据类型"
                        value={docPage}
                        onValueChange={setDocPage}
                        placeholder="选择单据页"
                        options={(pagesQuery.data ?? []).map((p) => ({
                          value: p.code,
                          label: `${p.name} (${p.code})`,
                        }))}
                      />
                    </div>
                    <div className="w-56 space-y-1.5">
                      <Label htmlFor="trace-doc-no">单据号 *</Label>
                      <Input
                        id="trace-doc-no"
                        className="font-mono"
                        placeholder="输入单据编号..."
                        value={docNo}
                        onChange={(e) => setDocNo(e.target.value)}
                      />
                    </div>
                  </>
                ) : null}

                <Button type="submit" disabled={traceQuery.isFetching}>
                  {traceQuery.isFetching ? (
                    <Loader2 className="h-4 w-4 animate-spin" />
                  ) : (
                    <Search className="h-4 w-4" />
                  )}
                  开始追溯
                </Button>
              </form>
            </CardContent>
          </Card>

          {traceQuery.error ? (
            <Alert variant="destructive">
              <AlertCircle className="h-4 w-4" />
              <AlertTitle>追溯查询失败</AlertTitle>
              <AlertDescription>
                {traceQuery.error instanceof Error
                  ? traceQuery.error.message
                  : '请检查追溯条件后重试'}
              </AlertDescription>
            </Alert>
          ) : null}

          {!submittedQuery ? (
            <div className="flex flex-col items-center justify-center rounded-lg border border-dashed border-border py-16 text-center text-sm text-muted-foreground">
              <GitBranch className="mb-2 h-10 w-10 opacity-35" />
              <p>选择追溯方向并输入物料/批号、条码号或单据号后点击“开始追溯”。</p>
            </div>
          ) : traceQuery.isLoading ? (
            <div className="flex items-center justify-center rounded-lg border border-border py-16 text-sm text-muted-foreground">
              <Loader2 className="mr-2 h-4 w-4 animate-spin" />
              正在构建全链路追溯视图...
            </div>
          ) : traceData ? (
            <div className="space-y-4">
              {traceData.hasBrokenLink ? (
                <Alert variant="destructive" data-testid="trace-broken-alert">
                  <Link2Off className="h-4 w-4" />
                  <AlertTitle className="flex items-center gap-2">
                    检测到追溯断链
                    <Badge variant="destructive">断链</Badge>
                  </AlertTitle>
                  <AlertDescription>
                    {traceData.brokenSummary ||
                      '部分节点缺少上游来源或下游流转关联，请检查对应节点断链说明。'}
                  </AlertDescription>
                </Alert>
              ) : null}

              <Card>
                <CardHeader className="pb-3">
                  <div className="flex flex-wrap items-center justify-between gap-2">
                    <CardTitle className="text-base">
                      {traceData.direction === 'backward'
                        ? '反向追溯链路'
                        : '正向追溯链路'}
                      （共 {traceData.nodes.length} 个节点）
                    </CardTitle>
                    <Badge
                      variant={
                        traceData.hasBrokenLink ? 'destructive' : 'success'
                      }
                    >
                      {traceData.hasBrokenLink ? '存在断链' : '链路完整'}
                    </Badge>
                  </div>
                </CardHeader>
                <CardContent>
                  {traceData.nodes.length === 0 ? (
                    <div className="py-10 text-center text-sm text-muted-foreground">
                      未查询到相关追溯节点，请确认查询参数是否正确。
                    </div>
                  ) : (
                    <div className="space-y-2" data-testid="trace-timeline">
                      {traceData.nodes.map((node, idx) =>
                        renderNodeCard(node, idx),
                      )}
                    </div>
                  )}
                </CardContent>
              </Card>
            </div>
          ) : null}
        </>
      )}
    </div>
  );
}

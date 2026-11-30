import { useMemo, useState } from 'react';
import { useMutation, useQuery } from '@tanstack/react-query';
import {
  AlertCircle,
  CheckCircle2,
  ChevronLeft,
  ChevronRight,
  Eye,
  Loader2,
  Printer,
  QrCode,
  Sparkles,
} from 'lucide-react';
import { useInRouterContext, useNavigate } from 'react-router-dom';
import { toast } from 'sonner';
import { useAuth } from '@/components/Auth';
import { Alert, AlertDescription, AlertTitle } from '@/components/ui/alert';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { PageHeader } from '@/components/ui/page-header';
import { SimpleSelect } from '@/components/ui/select';
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from '@/components/ui/table';
import { printTemplatesApi } from '@/features/print/api';
import { PrintPreviewModal } from '@/features/print/preview/PrintPreviewModal';
import type { PrintTemplateDto } from '@/features/print/types';
import { barcodeApi, barcodeMasterDataApi } from '../api';
import { ScanResolveDialog } from '../components/ScanResolveDialog';
import type { BarcodeGenerateResultDto } from '../types';
import {
  BARCODE_FLOW_STATUS_META,
  BARCODE_KIND_META,
  BARCODE_PERMISSIONS,
  BARCODE_QUALITY_STATUS_META,
  DEFAULT_LABEL_TEMPLATES,
  MATERIAL_CONTROL_TYPE_META,
  MATERIAL_INSPECT_MODE_META,
  buildBarcodeLabelPrintData,
  calculateBarcodePackBreakdown,
  calculateExpireDate,
  createIdempotencyKey,
  formatDate,
  formatQty,
  hasExcessPrecision,
} from '../utils';

const PREVIEW_PAGE_SIZE = 50;
const LARGE_PRINT_GUARD_THRESHOLD = 100;

type BarcodePrintScope = 'all' | 'first100' | 'currentPage';

export default function BarcodeGeneratePage() {
  const auth = useAuth();
  const inRouter = useInRouterContext();
  const navigate = useNavigate();

  const canCreate = auth.hasPermission(BARCODE_PERMISSIONS.GenerateCreate);

  const [materialKeyword, setMaterialKeyword] = useState('');
  const [selectedMaterialId, setSelectedMaterialId] = useState('');
  const [lotNo, setLotNo] = useState('');
  const [totalQtyInput, setTotalQtyInput] = useState('');
  const [perPackQtyInput, setPerPackQtyInput] = useState('');
  const [produceDate, setProduceDate] = useState('');
  const [sourcePage, setSourcePage] = useState('');
  const [sourceId, setSourceId] = useState('');
  const [sourceLineId, setSourceLineId] = useState('');
  const [remark, setRemark] = useState('');

  const [idempotencyKey, setIdempotencyKey] = useState(() =>
    createIdempotencyKey('bcgen'),
  );
  const [formError, setFormError] = useState<string | null>(null);
  const [previewResult, setPreviewResult] =
    useState<BarcodeGenerateResultDto | null>(null);
  const [generatedResult, setGeneratedResult] =
    useState<BarcodeGenerateResultDto | null>(null);
  const [listPage, setListPage] = useState(1);

  const [selectedTemplateCode, setSelectedTemplateCode] = useState('');
  const [printScope, setPrintScope] = useState<BarcodePrintScope>('all');
  const [printOpen, setPrintOpen] = useState(false);
  const [scanOpen, setScanOpen] = useState(false);

  const materialsQuery = useQuery({
    queryKey: ['barcode-gen-materials'],
    queryFn: () => barcodeMasterDataApi.listMaterials(),
  });

  const packageSpecsQuery = useQuery({
    queryKey: ['barcode-gen-package-specs'],
    queryFn: () => barcodeMasterDataApi.listPackageSpecs(),
  });

  const uomsQuery = useQuery({
    queryKey: ['barcode-gen-uoms'],
    queryFn: () => barcodeMasterDataApi.listUoms(),
  });

  const pagesQuery = useQuery({
    queryKey: ['barcode-gen-source-pages'],
    queryFn: () => barcodeMasterDataApi.listPublishedPages(),
  });

  const templatesQuery = useQuery({
    queryKey: ['barcode-gen-label-templates'],
    queryFn: () => printTemplatesApi.page({ page: 1, pageSize: 100, status: 1 }),
  });

  const enabledMaterials = useMemo(() => {
    const kw = materialKeyword.trim().toLowerCase();
    return (materialsQuery.data ?? [])
      .filter((m) => m.status === 1)
      .filter((m) => {
        if (!kw) return true;
        return (
          m.code.toLowerCase().includes(kw) ||
          m.name.toLowerCase().includes(kw) ||
          (m.spec ?? '').toLowerCase().includes(kw)
        );
      });
  }, [materialsQuery.data, materialKeyword]);

  const selectedMaterial = useMemo(
    () =>
      (materialsQuery.data ?? []).find((m) => m.id === selectedMaterialId) ??
      null,
    [materialsQuery.data, selectedMaterialId],
  );

  const uomMap = useMemo(() => {
    const map = new Map<string, { name: string; code: string; precision: number }>();
    for (const u of uomsQuery.data ?? []) {
      map.set(u.id, { name: u.name, code: u.code, precision: u.precision });
    }
    return map;
  }, [uomsQuery.data]);

  const selectedUom = selectedMaterial
    ? uomMap.get(selectedMaterial.stockUomId) ?? null
    : null;

  const barcodeKind: 'unit' | 'lot' =
    selectedMaterial?.controlType === 'unit' ? 'unit' : 'lot';

  const defaultPackSpec = useMemo(() => {
    if (!selectedMaterial) return null;
    const specs = (packageSpecsQuery.data ?? []).filter((s) => s.status === 1);
    if (selectedMaterial.defaultPackageSpecId) {
      const exact = specs.find(
        (s) => s.id === selectedMaterial.defaultPackageSpecId,
      );
      if (exact) return exact;
    }
    return specs.find((s) => s.materialId === selectedMaterial.id) ?? null;
  }, [selectedMaterial, packageSpecsQuery.data]);

  const handleSelectMaterial = (materialId: string) => {
    setSelectedMaterialId(materialId);
    setFormError(null);
    setPreviewResult(null);
    setGeneratedResult(null);
    setIdempotencyKey(createIdempotencyKey('bcgen'));

    const mat = (materialsQuery.data ?? []).find((m) => m.id === materialId);
    if (!mat) return;

    if (mat.controlType === 'unit') {
      setPerPackQtyInput('1');
      setSelectedTemplateCode(DEFAULT_LABEL_TEMPLATES.unit);
    } else {
      const specs = (packageSpecsQuery.data ?? []).filter((s) => s.status === 1);
      const spec =
        (mat.defaultPackageSpecId
          ? specs.find((s) => s.id === mat.defaultPackageSpecId)
          : undefined) ?? specs.find((s) => s.materialId === mat.id);
      setPerPackQtyInput(spec && spec.qtyPerPack > 0 ? String(spec.qtyPerPack) : '');
      setSelectedTemplateCode(DEFAULT_LABEL_TEMPLATES.lot);
    }
  };

  const parsedTotalQty = Number(totalQtyInput);
  const parsedPerPackQty =
    barcodeKind === 'unit'
      ? 1
      : perPackQtyInput.trim() !== ''
        ? Number(perPackQtyInput)
        : undefined;

  const breakdown = useMemo(() => {
    if (!selectedMaterial || totalQtyInput.trim() === '') {
      return null;
    }
    return calculateBarcodePackBreakdown({
      kind: barcodeKind,
      totalQty: parsedTotalQty,
      perPackQty: parsedPerPackQty,
    });
  }, [
    selectedMaterial,
    totalQtyInput,
    barcodeKind,
    parsedTotalQty,
    parsedPerPackQty,
  ]);

  const previewExpireDate = useMemo(
    () => calculateExpireDate(produceDate, selectedMaterial?.shelfLifeDays),
    [produceDate, selectedMaterial?.shelfLifeDays],
  );

  const labelTemplates = useMemo<PrintTemplateDto[]>(() => {
    const items = templatesQuery.data?.items ?? [];
    return items.filter(
      (t) => t.templateType !== 'Document' || t.code.startsWith('bc_'),
    );
  }, [templatesQuery.data]);

  const activeTemplate = useMemo(() => {
    const preferred =
      selectedTemplateCode ||
      (barcodeKind === 'unit'
        ? DEFAULT_LABEL_TEMPLATES.unit
        : DEFAULT_LABEL_TEMPLATES.lot);
    return (
      labelTemplates.find((t) => t.code === preferred) ??
      labelTemplates[0] ??
      null
    );
  }, [labelTemplates, selectedTemplateCode, barcodeKind]);

  const buildRequestPayload = (previewOnly: boolean) => {
    if (!selectedMaterial) {
      throw new Error('请先选择需要生成条码的物料');
    }
    if (selectedMaterial.controlType === 'item') {
      throw new Error('品号管控物料不支持生成条码');
    }
    if (totalQtyInput.trim() === '' || !Number.isFinite(parsedTotalQty) || parsedTotalQty <= 0) {
      throw new Error('请输入大于 0 的总数量');
    }
    const precision = selectedUom?.precision ?? 6;
    if (hasExcessPrecision(parsedTotalQty, precision)) {
      throw new Error(`总数量超出库存单位精度（最多 ${precision} 位小数）`);
    }
    if (barcodeKind === 'lot' && parsedPerPackQty !== undefined) {
      if (!Number.isFinite(parsedPerPackQty) || parsedPerPackQty <= 0) {
        throw new Error('每码数量必须大于 0');
      }
      if (hasExcessPrecision(parsedPerPackQty, precision)) {
        throw new Error(`每码数量超出库存单位精度（最多 ${precision} 位小数）`);
      }
    }
    if (breakdown && !breakdown.valid) {
      throw new Error(breakdown.error || '条码张数计算校验失败');
    }

    return {
      previewOnly,
      kind: barcodeKind,
      materialId: selectedMaterial.id,
      lotNo: lotNo.trim() || undefined,
      totalQty: parsedTotalQty,
      perPackQty: barcodeKind === 'unit' ? 1 : parsedPerPackQty,
      produceDate: produceDate.trim() || undefined,
      sourcePage: sourcePage.trim() || undefined,
      sourceId: sourceId.trim() || undefined,
      sourceLineId: sourceLineId.trim() || undefined,
      remark: remark.trim() || undefined,
    };
  };

  const previewMutation = useMutation({
    mutationFn: () => {
      const payload = buildRequestPayload(true);
      return barcodeApi.generate(payload);
    },
    onSuccess: (res) => {
      setFormError(null);
      setPreviewResult(res);
      setGeneratedResult(null);
      setListPage(1);
    },
    onError: (err) => {
      setFormError(err instanceof Error ? err.message : '预览条码失败');
    },
  });

  const generateMutation = useMutation({
    mutationFn: () => {
      const payload = buildRequestPayload(false);
      return barcodeApi.generate(
        { ...payload, idempotencyKey },
        idempotencyKey,
      );
    },
    onSuccess: (res) => {
      setFormError(null);
      setGeneratedResult(res);
      setPreviewResult(null);
      setListPage(1);
      setPrintScope('all');
      if (res.duplicated) {
        toast.info('检测到重复提交，已幂等返回该批次结果');
      } else {
        toast.success(`已成功生成 ${res.packCount} 张条码`);
      }
    },
    onError: (err) => {
      setFormError(err instanceof Error ? err.message : '确认生成条码失败');
    },
  });

  const printRecordMutation = useMutation({
    mutationFn: (codes: string[]) =>
      barcodeApi.recordPrint({
        codes,
        copies: 1,
        remark: generatedResult?.batch
          ? `批次 ${generatedResult.batch.batchNo} 生成后打印标签`
          : '条码生成后打印标签',
      }),
    onSuccess: () => {
      toast.success('已完成标签打印并登记打印次数');
    },
  });

  const activeListResult = generatedResult ?? previewResult;
  const totalCodesCount = generatedResult
    ? generatedResult.barcodes.length
    : previewResult?.previewCodes.length ?? 0;
  const totalListPages = Math.max(
    1,
    Math.ceil(totalCodesCount / PREVIEW_PAGE_SIZE),
  );
  const safePage = Math.min(listPage, totalListPages);
  const pageStart = (safePage - 1) * PREVIEW_PAGE_SIZE;

  const pagedGeneratedBarcodes = useMemo(
    () =>
      generatedResult
        ? generatedResult.barcodes.slice(pageStart, pageStart + PREVIEW_PAGE_SIZE)
        : [],
    [generatedResult, pageStart],
  );

  const isLargePrintBatch =
    (generatedResult?.barcodes.length ?? 0) > LARGE_PRINT_GUARD_THRESHOLD;

  const printTargetBarcodes = useMemo(() => {
    if (!generatedResult) return [];
    if (!isLargePrintBatch || printScope === 'all') {
      return generatedResult.barcodes;
    }
    if (printScope === 'first100') {
      return generatedResult.barcodes.slice(0, LARGE_PRINT_GUARD_THRESHOLD);
    }
    return pagedGeneratedBarcodes;
  }, [generatedResult, isLargePrintBatch, printScope, pagedGeneratedBarcodes]);

  const pagedPreviewCodes = useMemo(
    () =>
      previewResult
        ? previewResult.previewCodes.slice(pageStart, pageStart + PREVIEW_PAGE_SIZE)
        : [],
    [previewResult, pageStart],
  );

  const handleResetAfterSuccess = () => {
    setGeneratedResult(null);
    setPreviewResult(null);
    setIdempotencyKey(createIdempotencyKey('bcgen'));
  };

  return (
    <div className="space-y-6">
      <PageHeader
        title="条码生成"
        subtitle="支持单品码与批号码预览计算、尾数拆解、批量生成及标签打印留痕。"
        actions={
          <>
            <Button
              type="button"
              variant="outline"
              onClick={() => setScanOpen(true)}
            >
              <QrCode className="h-4 w-4" />
              扫码解析
            </Button>
            <Button
              type="button"
              variant="outline"
              onClick={() => {
                if (inRouter) {
                  navigate('/barcode/records');
                } else {
                  window.location.assign('/barcode/records');
                }
              }}
            >
              条码记录
            </Button>
          </>
        }
      />

      {!canCreate ? (
        <Alert variant="warning">
          <AlertCircle className="h-4 w-4" />
          <AlertTitle>无生成权限</AlertTitle>
          <AlertDescription>
            当前账号缺少 <code>barcode:generate:create</code> 权限，仅可查看界面。
          </AlertDescription>
        </Alert>
      ) : null}

      <div className="grid grid-cols-1 gap-6 xl:grid-cols-12">
        <Card className="xl:col-span-5">
          <CardHeader className="pb-3">
            <CardTitle className="text-base">生成参数配置</CardTitle>
          </CardHeader>
          <CardContent className="space-y-4">
            {formError ? (
              <Alert variant="destructive" data-testid="generate-error-alert">
                <AlertCircle className="h-4 w-4" />
                <AlertDescription>{formError}</AlertDescription>
              </Alert>
            ) : null}

            <div className="space-y-1.5">
              <div className="flex items-center justify-between gap-2">
                <Label htmlFor="material-search">物料选择（屏蔽品号管控物料）*</Label>
                {selectedMaterial ? (
                  <Badge
                    variant={
                      MATERIAL_CONTROL_TYPE_META[selectedMaterial.controlType]
                        ?.variant ?? 'outline'
                    }
                  >
                    {MATERIAL_CONTROL_TYPE_META[selectedMaterial.controlType]
                      ?.label ?? selectedMaterial.controlType}
                  </Badge>
                ) : null}
              </div>
              <Input
                id="material-search"
                placeholder="输入物料编码、名称或规格筛选..."
                value={materialKeyword}
                onChange={(e) => setMaterialKeyword(e.target.value)}
              />
              <SimpleSelect
                id="material-select"
                aria-label="选择物料"
                value={selectedMaterialId}
                onValueChange={handleSelectMaterial}
                placeholder={
                  materialsQuery.isLoading ? '正在加载物料...' : '请选择单品或批号管控物料'
                }
                options={enabledMaterials.map((m) => {
                  const isItem = m.controlType === 'item';
                  const meta = MATERIAL_CONTROL_TYPE_META[m.controlType];
                  return {
                    value: m.id,
                    disabled: isItem,
                    label: (
                      <span className="flex items-center gap-2">
                        <span className="font-mono text-xs">{m.code}</span>
                        <span>{m.name}</span>
                        <Badge variant={meta?.variant ?? 'outline'}>
                          {isItem ? '品号管控·不可生码' : meta?.label ?? m.controlType}
                        </Badge>
                      </span>
                    ),
                  };
                })}
              />
              {selectedMaterial ? (
                <div className="flex flex-wrap items-center gap-2 text-xs text-muted-foreground pt-1">
                  <span>
                    条码类型：
                    <strong className="text-foreground">
                      {BARCODE_KIND_META[barcodeKind]?.label}
                    </strong>
                  </span>
                  <span>·</span>
                  <span>
                    库存单位：{selectedUom ? `${selectedUom.name} (精度 ${selectedUom.precision})` : '-'}
                  </span>
                  <span>·</span>
                  <span>
                    初始质量：
                    {MATERIAL_INSPECT_MODE_META[selectedMaterial.inspectMode]
                      ?.initialQuality === 'qualified'
                      ? '合格（免检）'
                      : '未检（需检/严控）'}
                  </span>
                </div>
              ) : null}
            </div>

            <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
              <div className="space-y-1.5">
                <Label htmlFor="gen-total-qty">总数量 *</Label>
                <Input
                  id="gen-total-qty"
                  type="number"
                  step={barcodeKind === 'unit' ? '1' : 'any'}
                  min="0"
                  placeholder={barcodeKind === 'unit' ? '输入正整数' : '输入生成总量'}
                  value={totalQtyInput}
                  onChange={(e) => {
                    setTotalQtyInput(e.target.value);
                    setGeneratedResult(null);
                    setIdempotencyKey(createIdempotencyKey('bcgen'));
                  }}
                />
              </div>

              <div className="space-y-1.5">
                <div className="flex items-center justify-between">
                  <Label htmlFor="gen-per-pack-qty">每码数量</Label>
                  {defaultPackSpec && barcodeKind === 'lot' ? (
                    <span className="text-[11px] text-muted-foreground">
                      默认规格 {defaultPackSpec.qtyPerPack}
                    </span>
                  ) : null}
                </div>
                <Input
                  id="gen-per-pack-qty"
                  type="number"
                  step="any"
                  min="0"
                  disabled={barcodeKind === 'unit'}
                  placeholder={
                    barcodeKind === 'unit'
                      ? '单品固定为 1'
                      : '留空则按总数量生成 1 张'
                  }
                  value={barcodeKind === 'unit' ? '1' : perPackQtyInput}
                  onChange={(e) => {
                    setPerPackQtyInput(e.target.value);
                    setGeneratedResult(null);
                    setIdempotencyKey(createIdempotencyKey('bcgen'));
                  }}
                />
              </div>
            </div>

            {breakdown ? (
              <div
                data-testid="pack-breakdown-banner"
                className={`rounded-lg border px-3 py-2.5 text-sm ${
                  breakdown.valid
                    ? 'border-sky-200 bg-sky-50/70 text-sky-900 dark:border-sky-900 dark:bg-sky-950/30 dark:text-sky-200'
                    : 'border-destructive/40 bg-destructive/10 text-destructive'
                }`}
              >
                <div className="text-xs font-medium opacity-80">张数与尾数拆解预览</div>
                <div className="mt-0.5 font-mono font-semibold" data-testid="pack-breakdown-text">
                  {breakdown.summaryText}
                </div>
              </div>
            ) : null}

            <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
              <div className="space-y-1.5">
                <Label htmlFor="gen-lot-no">
                  批号 {barcodeKind === 'lot' ? '（留空自动按 bc_lot_no 生成）' : '（选填）'}
                </Label>
                <Input
                  id="gen-lot-no"
                  placeholder="留空自动生成"
                  value={lotNo}
                  onChange={(e) => {
                    setLotNo(e.target.value);
                    setIdempotencyKey(createIdempotencyKey('bcgen'));
                  }}
                />
              </div>

              <div className="space-y-1.5">
                <div className="flex items-center justify-between">
                  <Label htmlFor="gen-produce-date">生产日期</Label>
                  {previewExpireDate ? (
                    <span className="text-xs text-emerald-700 dark:text-emerald-300 font-medium">
                      有效期：{previewExpireDate}
                    </span>
                  ) : selectedMaterial?.shelfLifeDays ? (
                    <span className="text-xs text-muted-foreground">
                      保质期 {selectedMaterial.shelfLifeDays} 天
                    </span>
                  ) : null}
                </div>
                <Input
                  id="gen-produce-date"
                  type="date"
                  value={produceDate}
                  onChange={(e) => {
                    setProduceDate(e.target.value);
                    setIdempotencyKey(createIdempotencyKey('bcgen'));
                  }}
                />
              </div>
            </div>

            <div className="grid grid-cols-1 gap-3 sm:grid-cols-3">
              <div className="space-y-1.5">
                <Label htmlFor="gen-source-page">来源单据页（选填）</Label>
                <SimpleSelect
                  id="gen-source-page"
                  allowClear
                  clearLabel="无关联单据"
                  value={sourcePage}
                  onValueChange={setSourcePage}
                  placeholder="选择来源单据"
                  options={(pagesQuery.data ?? []).map((p) => ({
                    value: p.code,
                    label: `${p.name} (${p.code})`,
                  }))}
                />
              </div>
              <div className="space-y-1.5">
                <Label htmlFor="gen-source-id">来源单据 ID</Label>
                <Input
                  id="gen-source-id"
                  placeholder="选填"
                  value={sourceId}
                  onChange={(e) => setSourceId(e.target.value)}
                />
              </div>
              <div className="space-y-1.5">
                <Label htmlFor="gen-source-line-id">来源明细行 ID</Label>
                <Input
                  id="gen-source-line-id"
                  placeholder="选填"
                  value={sourceLineId}
                  onChange={(e) => setSourceLineId(e.target.value)}
                />
              </div>
            </div>

            <div className="space-y-1.5">
              <Label htmlFor="gen-remark">来源说明 / 备注</Label>
              <Input
                id="gen-remark"
                placeholder="例如：采购到货现场打标"
                value={remark}
                onChange={(e) => setRemark(e.target.value)}
              />
            </div>

            <div className="flex flex-wrap items-center gap-2 pt-2">
              <Button
                type="button"
                variant="outline"
                disabled={
                  !canCreate ||
                  !selectedMaterial ||
                  previewMutation.isPending ||
                  generateMutation.isPending
                }
                onClick={() => previewMutation.mutate()}
              >
                {previewMutation.isPending ? (
                  <Loader2 className="h-4 w-4 animate-spin" />
                ) : (
                  <Eye className="h-4 w-4" />
                )}
                预览条码
              </Button>
              <Button
                type="button"
                disabled={
                  !canCreate ||
                  !selectedMaterial ||
                  generateMutation.isPending ||
                  previewMutation.isPending
                }
                onClick={() => generateMutation.mutate()}
              >
                {generateMutation.isPending ? (
                  <Loader2 className="h-4 w-4 animate-spin" />
                ) : (
                  <Sparkles className="h-4 w-4" />
                )}
                确认生成
              </Button>
              {generatedResult ? (
                <Button
                  type="button"
                  variant="ghost"
                  onClick={handleResetAfterSuccess}
                >
                  继续下一批
                </Button>
              ) : null}
            </div>
          </CardContent>
        </Card>

        <Card className="xl:col-span-7">
          <CardHeader className="pb-3">
            <div className="flex flex-wrap items-center justify-between gap-2">
              <CardTitle className="text-base">
                {generatedResult
                  ? '生成结果清单'
                  : previewResult
                    ? '条码预览清单（未落库不占号）'
                    : '条码清单预览区'}
              </CardTitle>
              {generatedResult && generatedResult.barcodes.length > 0 ? (
                <div className="flex flex-wrap items-center gap-2">
                  {isLargePrintBatch ? (
                    <SimpleSelect
                      aria-label="选择打印范围"
                      className="w-44"
                      value={printScope}
                      onValueChange={(v) =>
                        setPrintScope(v as BarcodePrintScope)
                      }
                      options={[
                        {
                          value: 'first100',
                          label: `仅前 ${LARGE_PRINT_GUARD_THRESHOLD} 张（推荐）`,
                        },
                        {
                          value: 'currentPage',
                          label: `仅当前页 (${pagedGeneratedBarcodes.length} 张)`,
                        },
                        {
                          value: 'all',
                          label: `全部 (${generatedResult.barcodes.length} 张)`,
                        },
                      ]}
                    />
                  ) : null}
                  <SimpleSelect
                    aria-label="选择打印模板"
                    className="w-52"
                    value={activeTemplate?.code ?? ''}
                    onValueChange={setSelectedTemplateCode}
                    placeholder="选择标签模板"
                    options={labelTemplates.map((t) => ({
                      value: t.code,
                      label: `${t.name} (${t.code})`,
                    }))}
                  />
                  <Button
                    type="button"
                    disabled={!activeTemplate || printTargetBarcodes.length === 0}
                    onClick={() => setPrintOpen(true)}
                  >
                    <Printer className="h-4 w-4" />
                    打印标签 ({printTargetBarcodes.length})
                  </Button>
                </div>
              ) : null}
            </div>
          </CardHeader>

          <CardContent className="space-y-4">
            {!activeListResult ? (
              <div className="flex flex-col items-center justify-center rounded-lg border border-dashed border-border py-20 text-center text-sm text-muted-foreground">
                <QrCode className="mb-2 h-10 w-10 opacity-35" />
                <p>请在左侧配置物料与数量后，点击“预览条码”或“确认生成”。</p>
              </div>
            ) : (
              <>
                {generatedResult?.batch ? (
                  <Alert variant="success">
                    <CheckCircle2 className="h-4 w-4" />
                    <AlertTitle>
                      批次 {generatedResult.batch.batchNo} 已落库（共{' '}
                      {generatedResult.packCount} 张，总量{' '}
                      {formatQty(generatedResult.batch.totalQty)}）
                    </AlertTitle>
                    <AlertDescription className="flex flex-wrap gap-3 text-xs pt-1">
                      <span>批号：{generatedResult.lotNo || '-'}</span>
                      <span>每码数量：{formatQty(generatedResult.perPackQty)}</span>
                      <span>
                        有效期：{formatDate(generatedResult.expireDate)}
                      </span>
                      <span>
                        质量状态：
                        {BARCODE_QUALITY_STATUS_META[
                          generatedResult.qualityStatus
                        ]?.label ?? generatedResult.qualityStatus}
                      </span>
                      {generatedResult.batch.traceId ? (
                        <span>
                          TraceId：
                          <code className="font-mono">
                            {generatedResult.batch.traceId}
                          </code>
                        </span>
                      ) : null}
                    </AlertDescription>
                  </Alert>
                ) : previewResult ? (
                  <Alert variant="info">
                    <Eye className="h-4 w-4" />
                    <AlertTitle>
                      预览共 {previewResult.packCount} 张条码（尚未占号与落库）
                    </AlertTitle>
                    <AlertDescription className="flex flex-wrap gap-3 text-xs pt-1">
                      <span>预计批号：{previewResult.lotNo || '-'}</span>
                      <span>每码数量：{formatQty(previewResult.perPackQty)}</span>
                      <span>
                        预计有效期：{formatDate(previewResult.expireDate)}
                      </span>
                      <span>
                        初始质量：
                        {BARCODE_QUALITY_STATUS_META[previewResult.qualityStatus]
                          ?.label ?? previewResult.qualityStatus}
                      </span>
                    </AlertDescription>
                  </Alert>
                ) : null}

                {isLargePrintBatch ? (
                  <Alert variant="warning" data-testid="large-batch-print-guard">
                    <AlertCircle className="h-4 w-4" />
                    <AlertTitle>
                      大批量预览打印保护（共 {generatedResult?.barcodes.length}{' '}
                      张）
                    </AlertTitle>
                    <AlertDescription className="space-y-2 pt-1 text-xs">
                      <p>
                        一次在预览弹窗 DOM 渲染超过{' '}
                        {LARGE_PRINT_GUARD_THRESHOLD}{' '}
                        张 SVG 标签可能导致浏览器卡顿，可切换为“仅预览打印前{' '}
                        {LARGE_PRINT_GUARD_THRESHOLD} 张”或“仅当前页”。
                      </p>
                      <div className="flex flex-wrap items-center gap-2">
                        <Button
                          type="button"
                          size="sm"
                          variant={
                            printScope === 'first100' ? 'default' : 'outline'
                          }
                          onClick={() => setPrintScope('first100')}
                        >
                          仅预览打印前 {LARGE_PRINT_GUARD_THRESHOLD} 张
                        </Button>
                        <Button
                          type="button"
                          size="sm"
                          variant={
                            printScope === 'currentPage' ? 'default' : 'outline'
                          }
                          onClick={() => setPrintScope('currentPage')}
                        >
                          仅预览打印当前页 ({pagedGeneratedBarcodes.length} 张)
                        </Button>
                        <Button
                          type="button"
                          size="sm"
                          variant={printScope === 'all' ? 'default' : 'outline'}
                          onClick={() => setPrintScope('all')}
                        >
                          全部预览打印 ({generatedResult?.barcodes.length} 张)
                        </Button>
                      </div>
                    </AlertDescription>
                  </Alert>
                ) : null}

                <div className="rounded-lg border border-border overflow-hidden">
                  <Table>
                    <TableHeader>
                      <TableRow>
                        <TableHead className="w-16">序号</TableHead>
                        <TableHead>条码号</TableHead>
                        <TableHead>批号</TableHead>
                        <TableHead className="text-right">数量</TableHead>
                        <TableHead>状态</TableHead>
                        <TableHead>有效期</TableHead>
                      </TableRow>
                    </TableHeader>
                    <TableBody>
                      {generatedResult
                        ? pagedGeneratedBarcodes.map((b, idx) => (
                            <TableRow key={b.id || b.code}>
                              <TableCell className="text-xs text-muted-foreground tabular-nums">
                                {pageStart + idx + 1}
                              </TableCell>
                              <TableCell className="font-mono text-xs font-medium">
                                {b.code}
                              </TableCell>
                              <TableCell className="font-mono text-xs">
                                {b.lotNo || '-'}
                              </TableCell>
                              <TableCell className="text-right tabular-nums text-xs">
                                {formatQty(b.qty)} {b.uomName || ''}
                              </TableCell>
                              <TableCell>
                                <div className="flex flex-wrap gap-1">
                                  <Badge
                                    variant={
                                      BARCODE_FLOW_STATUS_META[b.flowStatus]
                                        ?.variant ?? 'outline'
                                    }
                                  >
                                    {BARCODE_FLOW_STATUS_META[b.flowStatus]
                                      ?.label ?? b.flowStatus}
                                  </Badge>
                                  <Badge
                                    variant={
                                      BARCODE_QUALITY_STATUS_META[
                                        b.qualityStatus
                                      ]?.variant ?? 'outline'
                                    }
                                  >
                                    {BARCODE_QUALITY_STATUS_META[
                                      b.qualityStatus
                                    ]?.label ?? b.qualityStatus}
                                  </Badge>
                                </div>
                              </TableCell>
                              <TableCell className="text-xs">
                                {formatDate(b.expireDate)}
                              </TableCell>
                            </TableRow>
                          ))
                        : pagedPreviewCodes.map((code, idx) => {
                            const globalIdx = pageStart + idx;
                            const isRemainder =
                              breakdown &&
                              breakdown.remainderQty > 0 &&
                              globalIdx === totalCodesCount - 1;
                            const previewQty = isRemainder
                              ? breakdown.remainderQty
                              : previewResult?.perPackQty ?? 1;
                            return (
                              <TableRow key={`${code}-${globalIdx}`}>
                                <TableCell className="text-xs text-muted-foreground tabular-nums">
                                  {globalIdx + 1}
                                </TableCell>
                                <TableCell className="font-mono text-xs font-medium">
                                  {code}
                                </TableCell>
                                <TableCell className="font-mono text-xs">
                                  {previewResult?.lotNo || '-'}
                                </TableCell>
                                <TableCell className="text-right tabular-nums text-xs">
                                  {formatQty(previewQty)} {selectedUom?.name || ''}
                                  {isRemainder ? (
                                    <Badge variant="warning" className="ml-1.5">
                                      尾数
                                    </Badge>
                                  ) : null}
                                </TableCell>
                                <TableCell>
                                  <Badge variant="secondary">待生成</Badge>
                                </TableCell>
                                <TableCell className="text-xs">
                                  {formatDate(previewResult?.expireDate)}
                                </TableCell>
                              </TableRow>
                            );
                          })}
                    </TableBody>
                  </Table>
                </div>

                {totalCodesCount > PREVIEW_PAGE_SIZE ? (
                  <div className="flex items-center justify-between text-xs text-muted-foreground">
                    <span>
                      共 {totalCodesCount} 条，当前第 {safePage} / {totalListPages} 页
                      （每页 {PREVIEW_PAGE_SIZE} 条）
                    </span>
                    <div className="flex items-center gap-1.5">
                      <Button
                        type="button"
                        size="sm"
                        variant="outline"
                        disabled={safePage <= 1}
                        onClick={() => setListPage((p) => Math.max(1, p - 1))}
                      >
                        <ChevronLeft className="h-3.5 w-3.5" />
                        上一页
                      </Button>
                      <Button
                        type="button"
                        size="sm"
                        variant="outline"
                        disabled={safePage >= totalListPages}
                        onClick={() =>
                          setListPage((p) => Math.min(totalListPages, p + 1))
                        }
                      >
                        下一页
                        <ChevronRight className="h-3.5 w-3.5" />
                      </Button>
                    </div>
                  </div>
                ) : null}
              </>
            )}
          </CardContent>
        </Card>
      </div>

      {generatedResult ? (
        <PrintPreviewModal
          open={printOpen}
          title={`条码标签打印 - ${generatedResult.batch?.batchNo || ''}`}
          template={activeTemplate}
          data={buildBarcodeLabelPrintData(printTargetBarcodes)}
          bizType="bc_barcode"
          bizIds={printTargetBarcodes.map((b) => b.code)}
          onPrinted={() => {
            const codes = printTargetBarcodes.map((b) => b.code);
            if (codes.length > 0) {
              printRecordMutation.mutate(codes);
            }
          }}
          onClose={() => setPrintOpen(false)}
        />
      ) : null}

      <ScanResolveDialog open={scanOpen} onOpenChange={setScanOpen} />
    </div>
  );
}

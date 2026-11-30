import { useMemo, useRef, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  AlertCircle,
  CheckCircle2,
  Download,
  FileSpreadsheet,
  History,
  Loader2,
  Save,
  Trash2,
  Upload,
} from 'lucide-react';
import { toast } from 'sonner';
import { Alert, AlertDescription, AlertTitle } from '@/components/ui/alert';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from '@/components/ui/dialog';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { RadioGroup, RadioGroupItem } from '@/components/ui/radio-group';
import { SimpleSelect } from '@/components/ui/select';
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from '@/components/ui/table';
import { cn } from '@/lib/utils';
import {
  importApi,
  type ImportExecuteResult,
  type ImportFieldOptionDto,
  type ImportMappingDto,
  type ImportMode,
  type ImportPreviewResponse,
  type ImportStatus,
} from './importAuditApi';
import { triggerBlobDownload } from './runtimeApi';

export interface ImportWizardDialogProps {
  open: boolean;
  code: string;
  pageName: string;
  onOpenChange: (open: boolean) => void;
  onImported: () => void | Promise<void>;
  onOpenLogs: () => void;
}

function getImportStatusMeta(status: ImportStatus): {
  label: string;
  variant: 'success' | 'warning' | 'destructive';
} {
  switch (status) {
    case 'Succeeded':
      return { label: '成功', variant: 'success' };
    case 'Partial':
      return { label: '部分成功', variant: 'warning' };
    case 'Failed':
    default:
      return { label: '失败', variant: 'destructive' };
  }
}

function formatSampleValue(val: unknown): string {
  if (val === null || val === undefined || val === '') {
    return '-';
  }
  if (typeof val === 'object') {
    return JSON.stringify(val);
  }
  return String(val);
}

function filterValidColumnMapping(
  mapping: Record<string, string> | null | undefined,
  availableColumns: ReadonlySet<string>,
): Record<string, string> {
  if (!mapping) return {};
  const result: Record<string, string> = {};
  for (const [fieldCode, excelCol] of Object.entries(mapping)) {
    if (excelCol && availableColumns.has(excelCol)) {
      result[fieldCode] = excelCol;
    }
  }
  return result;
}

/** 通用 Excel / CSV 三步导入向导弹窗 */
export function ImportWizardDialog({
  open,
  code,
  pageName,
  onOpenChange,
  onImported,
  onOpenLogs,
}: ImportWizardDialogProps) {
  const queryClient = useQueryClient();
  const fileInputRef = useRef<HTMLInputElement | null>(null);

  const [step, setStep] = useState<1 | 2 | 3>(1);
  const [dragOver, setDragOver] = useState(false);
  const [selectedFile, setSelectedFile] = useState<File | null>(null);
  const [previewData, setPreviewData] = useState<ImportPreviewResponse | null>(
    null,
  );
  const [previewError, setPreviewError] = useState<string | null>(null);

  const [headerMapping, setHeaderMapping] = useState<Record<string, string>>(
    {},
  );
  const [detailCode, setDetailCode] = useState<string>('');
  const [detailMapping, setDetailMapping] = useState<Record<string, string>>(
    {},
  );
  const [groupByColumn, setGroupByColumn] = useState<string>('');
  const [mode, setMode] = useState<ImportMode>('partial');
  const [selectedMappingId, setSelectedMappingId] = useState<string>('');
  const [saveMappingName, setSaveMappingName] = useState<string>('');

  const [executeResult, setExecuteResult] = useState<ImportExecuteResult | null>(
    null,
  );
  const [executeError, setExecuteError] = useState<string | null>(null);
  const [downloadingTemplate, setDownloadingTemplate] = useState(false);
  const [downloadingErrors, setDownloadingErrors] = useState(false);

  const resetWizard = () => {
    setStep(1);
    setDragOver(false);
    setSelectedFile(null);
    setPreviewData(null);
    setPreviewError(null);
    setHeaderMapping({});
    setDetailCode('');
    setDetailMapping({});
    setGroupByColumn('');
    setMode('partial');
    setSelectedMappingId('');
    setSaveMappingName('');
    setExecuteResult(null);
    setExecuteError(null);
    if (fileInputRef.current) {
      fileInputRef.current.value = '';
    }
  };

  const handleOpenChange = (next: boolean) => {
    if (!next) {
      resetWizard();
    }
    onOpenChange(next);
  };

  const mappingsQuery = useQuery({
    queryKey: ['lowcode-runtime', 'import-mappings', code],
    queryFn: () => importApi.listMappings(code),
    enabled: open && step === 2 && Boolean(code),
  });

  const savedMappings = useMemo(
    () => mappingsQuery.data ?? [],
    [mappingsQuery.data],
  );

  const availableColumnSet = useMemo(
    () => new Set(previewData?.columns ?? []),
    [previewData],
  );

  const applySuggestedMapping = (preview: ImportPreviewResponse) => {
    const colSet = new Set(preview.columns);
    setHeaderMapping(
      filterValidColumnMapping(preview.suggestedMapping?.headerMapping, colSet),
    );
    const nextDetailCode = preview.suggestedMapping?.detailCode ?? '';
    setDetailCode(
      nextDetailCode && preview.details.some((d) => d.code === nextDetailCode)
        ? nextDetailCode
        : '',
    );
    setDetailMapping(
      filterValidColumnMapping(preview.suggestedMapping?.detailMapping, colSet),
    );
    const nextGroupBy = preview.suggestedMapping?.groupByColumn ?? '';
    setGroupByColumn(
      nextGroupBy && colSet.has(nextGroupBy) ? nextGroupBy : '',
    );
  };

  const previewMutation = useMutation({
    mutationFn: (file: File) => importApi.preview(code, file),
    onSuccess: (data) => {
      setPreviewError(null);
      setPreviewData(data);
      applySuggestedMapping(data);
      setSelectedMappingId('');
      setSaveMappingName('');
      setStep(2);
    },
    onError: (err) => {
      setPreviewError(
        err instanceof Error ? err.message : '解析导入文件失败，请检查文件格式',
      );
    },
  });

  const saveMappingMutation = useMutation({
    mutationFn: async (name: string) => {
      const existingById = savedMappings.find((m) => m.id === selectedMappingId);
      const existingByName = savedMappings.find((m) => m.name === name);
      const target =
        existingById && existingById.name === name ? existingById : existingByName;
      const payload = {
        name,
        headerMapping,
        detailCode: detailCode || null,
        detailMapping: detailCode ? detailMapping : null,
        groupByColumn: groupByColumn || null,
      };
      if (target) {
        return importApi.updateMapping(code, String(target.id), payload);
      }
      return importApi.createMapping(code, payload);
    },
    onSuccess: async (saved) => {
      toast.success(`映射方案「${saved.name}」已保存`);
      setSelectedMappingId(String(saved.id));
      await queryClient.invalidateQueries({
        queryKey: ['lowcode-runtime', 'import-mappings', code],
      });
    },
  });

  const deleteMappingMutation = useMutation({
    mutationFn: (id: string) => importApi.deleteMapping(code, id),
    onSuccess: async () => {
      toast.success('已删除映射方案');
      setSelectedMappingId('');
      setSaveMappingName('');
      if (previewData) {
        applySuggestedMapping(previewData);
      }
      await queryClient.invalidateQueries({
        queryKey: ['lowcode-runtime', 'import-mappings', code],
      });
    },
  });

  const executeMutation = useMutation({
    mutationFn: async () => {
      if (!selectedFile) {
        throw new Error('请先选择要导入的文件');
      }
      const activeMapping = savedMappings.find(
        (m) => String(m.id) === selectedMappingId,
      );
      return importApi.execute(code, selectedFile, {
        headerMapping,
        detailCode: detailCode || null,
        detailMapping: detailCode ? detailMapping : null,
        groupByColumn: groupByColumn || null,
        mode,
        mappingName: activeMapping?.name ?? null,
      });
    },
    onSuccess: async (result) => {
      setExecuteError(null);
      setExecuteResult(result);
      setStep(3);
      if (result.successRows > 0) {
        await onImported();
      }
      await queryClient.invalidateQueries({
        queryKey: ['lowcode-runtime', 'import-logs', code],
      });
    },
    onError: (err) => {
      setExecuteError(
        err instanceof Error ? err.message : '执行导入失败，请稍后重试',
      );
    },
  });

  const handleFilePicked = (file: File | null | undefined) => {
    if (!file) return;
    setSelectedFile(file);
    setPreviewError(null);
    setExecuteError(null);
    previewMutation.mutate(file);
  };

  const handleDownloadTemplate = async () => {
    setDownloadingTemplate(true);
    try {
      const blob = await importApi.downloadTemplate(code);
      triggerBlobDownload(blob, `${code}-import-template.xlsx`);
      toast.success('导入模板下载已开始');
    } catch {
      // 拦截器已弹出错误提示
    } finally {
      setDownloadingTemplate(false);
    }
  };

  const handleDownloadErrorsExcel = async () => {
    if (!executeResult?.logId) return;
    setDownloadingErrors(true);
    try {
      const blob = await importApi.downloadErrorExcel(
        code,
        String(executeResult.logId),
      );
      triggerBlobDownload(blob, `${code}-import-errors-${executeResult.logId}.xlsx`);
      toast.success('失败行 Excel 下载已开始');
    } catch {
      // 拦截器已弹出错误提示
    } finally {
      setDownloadingErrors(false);
    }
  };

  const handleSelectSavedMapping = (mappingId: string) => {
    setSelectedMappingId(mappingId);
    if (!mappingId) {
      setSaveMappingName('');
      if (previewData) {
        applySuggestedMapping(previewData);
      }
      return;
    }
    const found: ImportMappingDto | undefined = savedMappings.find(
      (m) => String(m.id) === mappingId,
    );
    if (!found) return;
    setSaveMappingName(found.name);
    setHeaderMapping(
      filterValidColumnMapping(found.headerMapping, availableColumnSet),
    );
    const nextDetail =
      found.detailCode &&
      previewData?.details.some((d) => d.code === found.detailCode)
        ? found.detailCode
        : '';
    setDetailCode(nextDetail);
    setDetailMapping(
      filterValidColumnMapping(found.detailMapping, availableColumnSet),
    );
    const nextGroupBy = found.groupByColumn ?? '';
    setGroupByColumn(
      nextGroupBy && availableColumnSet.has(nextGroupBy) ? nextGroupBy : '',
    );
  };

  const selectedDetailSchema = useMemo(
    () => previewData?.details.find((d) => d.code === detailCode) ?? null,
    [previewData, detailCode],
  );

  const columnOptions = useMemo(
    () =>
      (previewData?.columns ?? []).map((col) => ({
        value: col,
        label: col,
      })),
    [previewData],
  );

  const firstSampleRow = previewData?.sampleRows?.[0];

  const renderFieldMappingRows = (
    fields: ImportFieldOptionDto[],
    mapping: Record<string, string>,
    onFieldMapChange: (fieldCode: string, excelCol: string) => void,
    ariaPrefix: string,
  ) => (
    <Table>
      <TableHeader>
        <TableRow>
          <TableHead className="w-[34%]">目标字段</TableHead>
          <TableHead className="w-[38%]">导入文件列名</TableHead>
          <TableHead className="w-[28%]">首行样本值</TableHead>
        </TableRow>
      </TableHeader>
      <TableBody>
        {fields.map((field) => {
          const mappedCol = mapping[field.code] ?? '';
          const sampleVal =
            mappedCol && firstSampleRow ? firstSampleRow[mappedCol] : undefined;
          return (
            <TableRow key={field.code}>
              <TableCell className="align-middle">
                <div className="flex flex-wrap items-center gap-1.5">
                  <span className="font-medium text-foreground">
                    {field.label}
                  </span>
                  {field.required ? (
                    <span className="text-destructive" title="必填字段">
                      *
                    </span>
                  ) : null}
                  {field.unique ? (
                    <Badge variant="outline" className="px-1 py-0 text-[10px]">
                      唯一
                    </Badge>
                  ) : null}
                  {field.isSerial ? (
                    <Badge variant="info" className="px-1 py-0 text-[10px]">
                      流水号
                    </Badge>
                  ) : null}
                </div>
                <div className="font-mono text-[11px] text-muted-foreground">
                  {field.code} · {field.dataType}
                </div>
              </TableCell>
              <TableCell className="align-middle">
                <SimpleSelect
                  aria-label={`${ariaPrefix}-${field.label}`}
                  allowClear
                  clearLabel="-- 忽略不映射 --"
                  placeholder="-- 忽略不映射 --"
                  value={mappedCol}
                  onValueChange={(val) => onFieldMapChange(field.code, val)}
                  options={columnOptions}
                  className="h-8 text-xs"
                />
              </TableCell>
              <TableCell className="max-w-44 truncate align-middle text-xs text-muted-foreground">
                {mappedCol ? formatSampleValue(sampleVal) : '-'}
              </TableCell>
            </TableRow>
          );
        })}
      </TableBody>
    </Table>
  );

  const statusMeta = executeResult
    ? getImportStatusMeta(executeResult.status)
    : null;

  return (
    <Dialog open={open} onOpenChange={handleOpenChange}>
      <DialogContent className="max-h-[90vh] w-[calc(100%-2rem)] max-w-4xl overflow-hidden flex flex-col gap-0 p-0">
        <DialogHeader className="border-b border-border px-6 py-4">
          <DialogTitle className="flex items-center gap-2">
            <FileSpreadsheet className="h-5 w-5 text-primary" />
            <span>导入数据 · {pageName}</span>
          </DialogTitle>
          <DialogDescription>
            支持 Excel (.xlsx) 与 CSV 文件，支持字段映射方案保存、主从分组与失败行导出。
          </DialogDescription>

          {/* 步骤指示器 */}
          <div className="mt-2 flex flex-wrap items-center gap-2 text-xs">
            {[
              { num: 1 as const, title: '1. 选择文件' },
              { num: 2 as const, title: '2. 字段映射与规则' },
              { num: 3 as const, title: '3. 导入结果' },
            ].map((item) => (
              <Badge
                key={item.num}
                variant={
                  step === item.num
                    ? 'default'
                    : step > item.num
                      ? 'success'
                      : 'secondary'
                }
              >
                {item.title}
              </Badge>
            ))}
          </div>
        </DialogHeader>

        <div className="flex-1 overflow-y-auto px-6 py-4 space-y-4">
          {step === 1 ? (
            <div className="space-y-4">
              <div className="flex flex-wrap items-center justify-between gap-2 rounded-lg border border-border bg-muted/20 px-4 py-3">
                <div className="space-y-0.5">
                  <div className="text-sm font-medium text-foreground">
                    标准导入模板
                  </div>
                  <p className="text-xs text-muted-foreground">
                    下载包含字段标题与必填提示的 Excel 模板，填好后上传即可自动匹配字段映射。
                  </p>
                </div>
                <Button
                  type="button"
                  variant="outline"
                  size="sm"
                  disabled={downloadingTemplate}
                  onClick={() => void handleDownloadTemplate()}
                >
                  {downloadingTemplate ? (
                    <Loader2 className="h-4 w-4 animate-spin" />
                  ) : (
                    <Download className="h-4 w-4" />
                  )}
                  下载导入模板 (.xlsx)
                </Button>
              </div>

              <div
                onDragOver={(e) => {
                  e.preventDefault();
                  setDragOver(true);
                }}
                onDragLeave={() => setDragOver(false)}
                onDrop={(e) => {
                  e.preventDefault();
                  setDragOver(false);
                  const dropped = e.dataTransfer.files?.[0];
                  handleFilePicked(dropped);
                }}
                className={cn(
                  'flex flex-col items-center justify-center gap-3 rounded-xl border-2 border-dashed px-6 py-10 text-center transition-colors',
                  dragOver
                    ? 'border-primary bg-primary/5'
                    : 'border-border bg-muted/10 hover:bg-muted/20',
                )}
              >
                {previewMutation.isPending ? (
                  <>
                    <Loader2 className="h-9 w-9 animate-spin text-primary" />
                    <div className="text-sm font-medium text-foreground">
                      正在解析文件并自动匹配字段映射...
                    </div>
                  </>
                ) : (
                  <>
                    <Upload className="h-9 w-9 text-muted-foreground" />
                    <div className="space-y-1">
                      <p className="text-sm font-medium text-foreground">
                        将 .xlsx 或 .csv 文件拖拽到此处，或点击选择文件
                      </p>
                      <p className="text-xs text-muted-foreground">
                        选择文件后将自动读取列名与前 5 行样本数据
                      </p>
                    </div>
                    <input
                      ref={fileInputRef}
                      type="file"
                      accept=".xlsx,.csv"
                      aria-label="选择导入文件"
                      className="sr-only"
                      onChange={(e) => handleFilePicked(e.target.files?.[0])}
                    />
                    <Button
                      type="button"
                      variant="outline"
                      onClick={() => fileInputRef.current?.click()}
                    >
                      <Upload className="h-4 w-4" />
                      选择 Excel / CSV 文件
                    </Button>
                    {selectedFile ? (
                      <div className="text-xs text-muted-foreground">
                        当前文件：{selectedFile.name}
                      </div>
                    ) : null}
                  </>
                )}
              </div>

              {previewError ? (
                <Alert variant="destructive">
                  <AlertCircle className="h-4 w-4" />
                  <AlertTitle>文件解析失败</AlertTitle>
                  <AlertDescription>{previewError}</AlertDescription>
                </Alert>
              ) : null}
            </div>
          ) : null}

          {step === 2 && previewData ? (
            <div className="space-y-4">
              {/* 文件概览 */}
              <div className="flex flex-wrap items-center justify-between gap-2 rounded-lg border border-border bg-muted/20 px-4 py-2.5 text-xs">
                <div className="flex flex-wrap items-center gap-2">
                  <span className="font-medium text-foreground">
                    已解析文件：{previewData.fileName}
                  </span>
                  <Badge variant="outline" className="tabular-nums">
                    共 {previewData.totalRows} 行
                  </Badge>
                  <Badge variant="secondary" className="tabular-nums">
                    {previewData.columns.length} 列
                  </Badge>
                </div>
              </div>

              {/* 顶部工具栏：选择/删除/保存映射方案 */}
              <div className="grid grid-cols-1 gap-3 rounded-xl border border-border bg-card p-3.5 md:grid-cols-2">
                <div className="space-y-1.5">
                  <Label className="text-xs">已保存映射方案</Label>
                  <div className="flex items-center gap-2">
                    <div className="min-w-0 flex-1">
                      <SimpleSelect
                        aria-label="选择已保存映射方案"
                        allowClear
                        clearLabel="使用自动匹配建议"
                        placeholder="选择已保存映射方案"
                        value={selectedMappingId}
                        onValueChange={handleSelectSavedMapping}
                        options={savedMappings.map((m) => ({
                          value: String(m.id),
                          label: m.isDefault ? `${m.name} (默认)` : m.name,
                        }))}
                        className="h-8 text-xs"
                      />
                    </div>
                    {selectedMappingId ? (
                      <Button
                        type="button"
                        variant="ghost"
                        size="sm"
                        className="h-8 px-2 text-destructive hover:bg-destructive/10 hover:text-destructive"
                        aria-label="删除映射方案"
                        disabled={deleteMappingMutation.isPending}
                        onClick={() =>
                          deleteMappingMutation.mutate(selectedMappingId)
                        }
                      >
                        <Trash2 className="h-3.5 w-3.5" />
                      </Button>
                    ) : null}
                  </div>
                </div>

                <div className="space-y-1.5">
                  <Label htmlFor="import-save-mapping-name" className="text-xs">
                    保存当前映射为方案
                  </Label>
                  <div className="flex items-center gap-2">
                    <Input
                      id="import-save-mapping-name"
                      aria-label="映射方案名称"
                      placeholder="输入方案名称，如：标准销售单映射"
                      value={saveMappingName}
                      onChange={(e) => setSaveMappingName(e.target.value)}
                      className="h-8 text-xs"
                    />
                    <Button
                      type="button"
                      variant="outline"
                      size="sm"
                      className="h-8 shrink-0"
                      disabled={
                        !saveMappingName.trim() || saveMappingMutation.isPending
                      }
                      onClick={() =>
                        saveMappingMutation.mutate(saveMappingName.trim())
                      }
                    >
                      {saveMappingMutation.isPending ? (
                        <Loader2 className="h-3.5 w-3.5 animate-spin" />
                      ) : (
                        <Save className="h-3.5 w-3.5" />
                      )}
                      保存映射方案
                    </Button>
                  </div>
                </div>
              </div>

              {/* 主从配置：明细表选择与分组键列 */}
              {previewData.details.length > 0 ? (
                <div className="grid grid-cols-1 gap-3 rounded-xl border border-border bg-muted/15 p-3.5 md:grid-cols-2">
                  <div className="space-y-1.5">
                    <Label className="text-xs">明细表选择</Label>
                    <SimpleSelect
                      aria-label="明细表选择"
                      allowClear
                      clearLabel="仅导入主表（不导入明细）"
                      placeholder="选择要导入的明细表"
                      value={detailCode}
                      onValueChange={(next) => {
                        setDetailCode(next);
                        if (!next) {
                          setDetailMapping({});
                          setGroupByColumn('');
                        }
                      }}
                      options={previewData.details.map((d) => ({
                        value: d.code,
                        label: `${d.title} (${d.code})`,
                      }))}
                      className="h-8 text-xs"
                    />
                  </div>
                  <div className="space-y-1.5">
                    <Label className="text-xs">
                      分组键列（Excel 列名，用于聚合主从多行）
                    </Label>
                    <SimpleSelect
                      aria-label="分组键列"
                      allowClear
                      clearLabel="按单行独立导入（不合并）"
                      placeholder="选择分组键列"
                      value={groupByColumn}
                      onValueChange={setGroupByColumn}
                      options={columnOptions}
                      className="h-8 text-xs"
                    />
                  </div>
                </div>
              ) : null}

              {/* 单头字段映射表 */}
              <div className="space-y-2 rounded-xl border border-border bg-card p-3.5">
                <div className="text-sm font-semibold text-foreground">
                  单头字段映射
                </div>
                {renderFieldMappingRows(
                  previewData.headerFields,
                  headerMapping,
                  (fieldCode, excelCol) => {
                    setHeaderMapping((prev) => {
                      const next = { ...prev };
                      if (!excelCol) delete next[fieldCode];
                      else next[fieldCode] = excelCol;
                      return next;
                    });
                  },
                  '映射',
                )}
              </div>

              {/* 明细字段映射表 */}
              {selectedDetailSchema ? (
                <div className="space-y-2 rounded-xl border border-border bg-card p-3.5">
                  <div className="text-sm font-semibold text-foreground">
                    明细字段映射 · {selectedDetailSchema.title}
                  </div>
                  {renderFieldMappingRows(
                    selectedDetailSchema.fields,
                    detailMapping,
                    (fieldCode, excelCol) => {
                      setDetailMapping((prev) => {
                        const next = { ...prev };
                        if (!excelCol) delete next[fieldCode];
                        else next[fieldCode] = excelCol;
                        return next;
                      });
                    },
                    '明细映射',
                  )}
                </div>
              ) : null}

              {/* 错误处理模式 */}
              <div className="space-y-2 rounded-xl border border-border bg-card p-3.5">
                <Label className="text-xs font-semibold">错误处理模式</Label>
                <RadioGroup
                  aria-label="错误处理模式"
                  value={mode}
                  onValueChange={(val) => setMode(val as ImportMode)}
                  className="grid grid-cols-1 gap-2 sm:grid-cols-2"
                >
                  <label className="flex cursor-pointer items-center gap-2.5 rounded-lg border border-border px-3 py-2 text-xs hover:bg-muted/30">
                    <RadioGroupItem id="import-mode-partial" value="partial" />
                    <span>跳过错误行（部分成功，继续导入有效行）</span>
                  </label>
                  <label className="flex cursor-pointer items-center gap-2.5 rounded-lg border border-border px-3 py-2 text-xs hover:bg-muted/30">
                    <RadioGroupItem
                      id="import-mode-rollback"
                      value="rollback"
                    />
                    <span>严格校验（任一行失败整体回滚）</span>
                  </label>
                </RadioGroup>
              </div>

              {/* 前 5 行样本预览 */}
              {previewData.sampleRows.length > 0 ? (
                <div className="space-y-2 rounded-xl border border-border bg-card p-3.5">
                  <div className="text-xs font-semibold text-foreground">
                    文件样本数据预览（前 {Math.min(5, previewData.sampleRows.length)} 行）
                  </div>
                  <div className="overflow-x-auto">
                    <Table>
                      <TableHeader>
                        <TableRow>
                          {previewData.columns.map((col) => (
                            <TableHead key={col} className="whitespace-nowrap">
                              {col}
                            </TableHead>
                          ))}
                        </TableRow>
                      </TableHeader>
                      <TableBody>
                        {previewData.sampleRows.slice(0, 5).map((row, idx) => (
                          <TableRow key={idx}>
                            {previewData.columns.map((col) => (
                              <TableCell
                                key={col}
                                className="max-w-40 truncate whitespace-nowrap text-xs"
                              >
                                {formatSampleValue(row[col])}
                              </TableCell>
                            ))}
                          </TableRow>
                        ))}
                      </TableBody>
                    </Table>
                  </div>
                </div>
              ) : null}

              {executeError ? (
                <Alert variant="destructive">
                  <AlertCircle className="h-4 w-4" />
                  <AlertTitle>导入执行失败</AlertTitle>
                  <AlertDescription>{executeError}</AlertDescription>
                </Alert>
              ) : null}
            </div>
          ) : null}

          {step === 3 && executeResult ? (
            <div className="space-y-4">
              <div className="flex flex-wrap items-center justify-between gap-3 rounded-xl border border-border bg-muted/20 p-4">
                <div className="flex items-center gap-2.5">
                  {executeResult.status === 'Succeeded' ? (
                    <CheckCircle2 className="h-6 w-6 text-emerald-600" />
                  ) : (
                    <AlertCircle className="h-6 w-6 text-amber-600" />
                  )}
                  <div className="space-y-0.5">
                    <div className="flex items-center gap-2 text-sm font-semibold text-foreground">
                      <span>导入完成</span>
                      {statusMeta ? (
                        <Badge variant={statusMeta.variant}>
                          {statusMeta.label}
                        </Badge>
                      ) : null}
                    </div>
                    <p className="text-xs text-muted-foreground">
                      模式：
                      {executeResult.mode === 'rollback'
                        ? '严格校验（整体回滚）'
                        : '跳过错误行（部分成功）'}
                    </p>
                  </div>
                </div>

                <div className="flex flex-wrap items-center gap-2 text-xs">
                  <Badge variant="outline" className="tabular-nums">
                    总行数：{executeResult.totalRows}
                  </Badge>
                  <Badge variant="success" className="tabular-nums">
                    成功：{executeResult.successRows}
                  </Badge>
                  <Badge
                    variant={
                      executeResult.failedRows > 0 ? 'destructive' : 'secondary'
                    }
                    className="tabular-nums"
                  >
                    失败：{executeResult.failedRows}
                  </Badge>
                </div>
              </div>

              {executeResult.errors.length > 0 ? (
                <div className="space-y-2 rounded-xl border border-border bg-card p-3.5">
                  <div className="flex flex-wrap items-center justify-between gap-2">
                    <span className="text-sm font-semibold text-foreground">
                      失败行明细 ({executeResult.errors.length})
                    </span>
                    <Button
                      type="button"
                      variant="outline"
                      size="sm"
                      disabled={downloadingErrors}
                      onClick={() => void handleDownloadErrorsExcel()}
                    >
                      {downloadingErrors ? (
                        <Loader2 className="h-3.5 w-3.5 animate-spin" />
                      ) : (
                        <Download className="h-3.5 w-3.5" />
                      )}
                      下载失败行 Excel
                    </Button>
                  </div>

                  <Table>
                    <TableHeader>
                      <TableRow>
                        <TableHead className="w-24">Excel 行号</TableHead>
                        <TableHead>失败原因</TableHead>
                        <TableHead>原始行摘要</TableHead>
                      </TableRow>
                    </TableHeader>
                    <TableBody>
                      {executeResult.errors.map((err, idx) => (
                        <TableRow key={`${err.rowNumber}-${idx}`}>
                          <TableCell className="tabular-nums font-medium">
                            第 {err.rowNumber} 行
                          </TableCell>
                          <TableCell className="text-xs text-destructive">
                            {err.reason}
                          </TableCell>
                          <TableCell className="max-w-64 truncate font-mono text-[11px] text-muted-foreground">
                            {JSON.stringify(err.rawRow)}
                          </TableCell>
                        </TableRow>
                      ))}
                    </TableBody>
                  </Table>
                </div>
              ) : null}
            </div>
          ) : null}
        </div>

        <DialogFooter className="border-t border-border bg-muted/20 px-6 py-3.5">
          {step === 1 ? (
            <Button
              type="button"
              variant="outline"
              onClick={() => handleOpenChange(false)}
            >
              取消
            </Button>
          ) : null}

          {step === 2 ? (
            <>
              <Button
                type="button"
                variant="outline"
                onClick={() => setStep(1)}
                disabled={executeMutation.isPending}
              >
                上一步
              </Button>
              <Button
                type="button"
                disabled={executeMutation.isPending}
                onClick={() => executeMutation.mutate()}
              >
                {executeMutation.isPending ? (
                  <Loader2 className="h-4 w-4 animate-spin" />
                ) : (
                  <Upload className="h-4 w-4" />
                )}
                开始导入
              </Button>
            </>
          ) : null}

          {step === 3 ? (
            <>
              <Button
                type="button"
                variant="outline"
                onClick={() => {
                  handleOpenChange(false);
                  onOpenLogs();
                }}
              >
                <History className="h-4 w-4" />
                查看导入记录
              </Button>
              <Button
                type="button"
                variant="outline"
                onClick={resetWizard}
              >
                继续导入
              </Button>
              <Button type="button" onClick={() => handleOpenChange(false)}>
                完成
              </Button>
            </>
          ) : null}
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
}

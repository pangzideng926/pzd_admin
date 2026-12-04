import { pdaHttpClient } from './pdaHttp';
import type { PagedResponse } from './pdaTypes';

// ==================== 通用分页归一化 ====================

function normalizePagedResult<T>(
  raw: PagedResponse<T> | T[],
  fallbackPage = 1,
  fallbackPageSize = 20,
): PagedResponse<T> {
  if (Array.isArray(raw)) {
    return {
      items: raw,
      total: raw.length,
      page: fallbackPage,
      pageSize: fallbackPageSize,
    };
  }
  return {
    items: Array.isArray(raw?.items) ? raw.items : [],
    total: typeof raw?.total === 'number' ? raw.total : 0,
    page: typeof raw?.page === 'number' ? raw.page : fallbackPage,
    pageSize: typeof raw?.pageSize === 'number' ? raw.pageSize : fallbackPageSize,
  };
}

// ==================== 1. 阶段检验 (IPQC / FQC / OQC) ====================

export type StageInspectStage = 'IPQC' | 'FQC' | 'OQC';
export type StageInspectResult = 'pending' | 'pass' | 'fail';

export interface StageInspectionItemDto {
  id: string;
  inspectionId: string;
  seq: number;
  planItemId?: string | null;
  inspectItemId?: string | null;
  itemCode: string;
  itemName: string;
  inspectType: string;
  targetValue?: string | null;
  lowerLimit?: number | null;
  upperLimit?: number | null;
  unit?: string | null;
  defectLevel: string;
  isMandatory: boolean;
  sampleQty: number;
  measuredValue?: string | null;
  defectQty: number;
  itemResult: string;
  remark?: string | null;
}

export interface StageInspectionDto {
  id: string;
  inspectNo: string;
  stage: StageInspectStage | string;
  subType: string;
  sourcePage?: string | null;
  sourceId?: string | null;
  sourceNo?: string | null;
  workOrderId?: string | null;
  woNo?: string | null;
  woOperationId?: string | null;
  stepSeq?: number | null;
  operationName?: string | null;
  reportId?: string | null;
  materialId: string;
  materialCode?: string | null;
  materialName?: string | null;
  partnerId?: string | null;
  partnerName?: string | null;
  lotNo?: string | null;
  planId?: string | null;
  planCode?: string | null;
  planName?: string | null;
  lotQty: number;
  sampleQty: number;
  ac?: number | null;
  re?: number | null;
  codeLetter?: string | null;
  severity: string;
  qualifiedQty: number;
  unqualifiedQty: number;
  result: StageInspectResult | string;
  isWipFrozen: boolean;
  wipFreezeReleased: boolean;
  wipReleasedBy?: string | null;
  wipReleasedByName?: string | null;
  wipReleasedAt?: string | null;
  wipReleaseNote?: string | null;
  ncId?: string | null;
  ncNo?: string | null;
  reviewId?: string | null;
  taskId?: string | null;
  inspectorId?: string | null;
  inspectorName?: string | null;
  inspectedAt?: string | null;
  remark?: string | null;
  createdAt: string;
  updatedAt: string;
  items: StageInspectionItemDto[];
}

export interface StageInspectionQuery {
  stage?: string;
  subType?: string;
  result?: string;
  isWipFrozen?: boolean;
  workOrderId?: string;
  woOperationId?: string;
  materialId?: string;
  partnerId?: string;
  sourcePage?: string;
  sourceId?: string;
  keyword?: string;
  page?: number;
  pageSize?: number;
}

export interface JudgeStageInspectionItemRequest {
  itemId?: string;
  seq?: number;
  measuredValue?: string;
  defectQty: number;
  itemResult?: string;
  remark?: string;
}

export interface JudgeStageInspectionRequest {
  result: 'pass' | 'fail';
  qualifiedQty?: number;
  unqualifiedQty?: number;
  defectCode?: string;
  defectName?: string;
  defectDescription?: string;
  severity?: string;
  ownerUserId?: string;
  remark?: string;
  items?: JudgeStageInspectionItemRequest[];
}

export interface ReleaseWipFreezeRequest {
  disposition?: string;
  reason: string;
}

// ==================== 2. MES 工单与生产领退料 ====================

export interface MesWorkOrderListItemDto {
  id: string;
  orgId?: string;
  woNo: string;
  materialId: string;
  materialCode: string;
  materialName: string;
  controlType?: string | null;
  uomId: string;
  uomCode: string;
  uomName: string;
  planQty: number;
  completedQty: number;
  receiptedQty: number;
  goodQty: number;
  ngQty: number;
  scrapQty: number;
  workCenterId?: string | null;
  workCenterCode?: string | null;
  workCenterName?: string | null;
  lineSideWarehouseId?: string | null;
  lineSideWarehouseCode?: string | null;
  lineSideWarehouseName?: string | null;
  materialDefaultWarehouseId?: string | null;
  materialDefaultLocationId?: string | null;
  sourceNo?: string | null;
  priority?: number;
  status: string;
  materialCount?: number;
  operationCount?: number;
}

export interface MesWorkOrderMaterialDto {
  id: string;
  workOrderId: string;
  lineNo: number;
  materialId: string;
  materialCode: string;
  materialName: string;
  controlType?: string | null;
  uomId: string;
  uomCode: string;
  uomName: string;
  unitQty: number;
  scrapRate: number;
  requiredQty: number;
  issuedQty: number;
  returnedQty: number;
  backflushQty: number;
  stillRequiredQty: number;
  issueMode: string;
  remark?: string | null;
}

export interface MesWorkOrderOperationDto {
  id: string;
  workOrderId: string;
  stepSeq: number;
  operationCode: string;
  operationName: string;
  planQty: number;
  goodQty: number;
  ngQty: number;
  scrapQty: number;
  status: string;
}

export interface MesWorkOrderDetailDto extends MesWorkOrderListItemDto {
  version: number;
  materials: MesWorkOrderMaterialDto[];
  operations: MesWorkOrderOperationDto[];
}

export interface SaveProdIssueLineRequest {
  woMaterialId?: string;
  materialId: string;
  uomId?: string;
  warehouseId?: string;
  locationId?: string;
  lotNo?: string;
  qty: number;
  reservationId?: string;
  remark?: string;
}

export interface CreateProdIssueRequest {
  issueNo?: string;
  issueType?: 'issue' | 'supplement';
  workOrderId: string;
  warehouseId: string;
  lineSideWarehouseId?: string;
  isOverIssue?: boolean;
  overIssueReason?: string;
  reserveOnCreate?: boolean;
  remark?: string;
  lines: SaveProdIssueLineRequest[];
}

export interface CreateAndAuditProdIssueRequest extends CreateProdIssueRequest {
  overIssueAuthorizedBy?: string;
  overIssueReason?: string;
}

export type CreateProdIssuePayload = CreateAndAuditProdIssueRequest;

export interface AuditProdIssueRequest {
  overIssueAuthorizedBy?: string;
  overIssueReason?: string;
  remark?: string;
}

export interface ProdIssueLineDto {
  id: string;
  issueId: string;
  lineNo: number;
  woMaterialId?: string | null;
  materialId: string;
  materialCode: string;
  materialName: string;
  controlType?: string | null;
  uomId: string;
  uomCode: string;
  uomName: string;
  warehouseId: string;
  warehouseCode: string;
  warehouseName: string;
  locationId: string;
  locationCode: string;
  locationName: string;
  lotNo: string;
  qty: number;
  requiredQty: number;
  alreadyIssuedNetQty: number;
  remark?: string | null;
}

export interface ProdIssueDto {
  id: string;
  issueNo: string;
  issueType: string;
  workOrderId: string;
  woNo: string;
  warehouseId: string;
  warehouseCode: string;
  warehouseName: string;
  lineSideWarehouseId?: string | null;
  lineSideWarehouseName?: string | null;
  docStatus: number;
  isOverIssue: boolean;
  overIssueReason?: string | null;
  remark?: string | null;
  lines: ProdIssueLineDto[];
}

export interface SaveProdReturnLineRequest {
  woMaterialId?: string;
  materialId: string;
  uomId?: string;
  warehouseId?: string;
  locationId?: string;
  lotNo?: string;
  qty: number;
  remark?: string;
}

export interface CreateProdReturnRequest {
  returnNo?: string;
  workOrderId: string;
  warehouseId: string;
  lineSideWarehouseId?: string;
  needInspect?: boolean;
  remark?: string;
  lines: SaveProdReturnLineRequest[];
}

export interface CreateAndAuditProdReturnRequest extends CreateProdReturnRequest {
  autoPassInspect?: boolean;
}

export type CreateProdReturnPayload = CreateAndAuditProdReturnRequest;

export interface InspectProdReturnRequest {
  passed: boolean;
  remark?: string;
}

export interface ProdReturnLineDto {
  id: string;
  returnId: string;
  lineNo: number;
  woMaterialId?: string | null;
  materialId: string;
  materialCode: string;
  materialName: string;
  controlType?: string | null;
  uomId: string;
  uomCode: string;
  uomName: string;
  warehouseId: string;
  warehouseCode: string;
  warehouseName: string;
  locationId: string;
  locationCode: string;
  locationName: string;
  lotNo: string;
  qty: number;
  remark?: string | null;
}

export interface ProdReturnDto {
  id: string;
  returnNo: string;
  workOrderId: string;
  woNo: string;
  warehouseId: string;
  warehouseCode: string;
  warehouseName: string;
  needInspect: boolean;
  inspectPassed?: boolean | null;
  inspectRemark?: string | null;
  docStatus: number;
  remark?: string | null;
  lines: ProdReturnLineDto[];
}

// ==================== 3. MES 完工入库 ====================

export interface GeneratedBarcodeInfoDto {
  barcodeId: string;
  code: string;
  kind: string;
  lotNo?: string | null;
  qty: number;
}

export interface CreateCompletionReceiptRequest {
  receiptNo?: string;
  workOrderId: string;
  warehouseId: string;
  locationId?: string;
  lotNo?: string;
  produceDate?: string;
  expireDate?: string;
  qty: number;
  autoGenerateBarcodes: boolean;
  isOverProduce?: boolean;
  overProduceReason?: string;
  fqcInspectionId?: string;
  fqcConclusion?: string;
  remark?: string;
}

export interface CreateAndAuditCompletionReceiptRequest extends CreateCompletionReceiptRequest {
  fqcPassed?: boolean;
}

export type CreateCompletionReceiptPayload = CreateAndAuditCompletionReceiptRequest;

export interface AuditCompletionReceiptRequest {
  fqcInspectionId?: string;
  fqcConclusion?: string;
  fqcPassed?: boolean;
  overProduceReason?: string;
  remark?: string;
}

export interface CompletionReceiptDto {
  id: string;
  receiptNo: string;
  workOrderId: string;
  woNo: string;
  workOrderPlanQty: number;
  workOrderCompletedQty: number;
  workOrderStatus: string;
  materialId: string;
  materialCode: string;
  materialName: string;
  materialControlType: string;
  uomId: string;
  uomName: string;
  warehouseId: string;
  warehouseCode: string;
  warehouseName: string;
  locationId: string;
  locationCode: string;
  locationName: string;
  lotNo: string;
  qty: number;
  autoGenerateBarcodes: boolean;
  generatedBarcodes: GeneratedBarcodeInfoDto[];
  isOverProduce: boolean;
  overProduceReason?: string | null;
  fqcInspectionId?: string | null;
  fqcConclusion?: string | null;
  docStatus: number;
  remark?: string | null;
}

// ==================== 4. 不合格品评审 (MRB) 与 NC 质量异常单 ====================

export type NonconformingDisposition = 'return' | 'concession' | 'scrap';

export interface NonconformingReviewDto {
  id: string;
  reviewNo: string;
  iqcId: string;
  iqcLineId: string;
  iqcDocNo: string;
  partnerId?: string | null;
  partnerName?: string | null;
  materialId: string;
  materialCode: string;
  materialName: string;
  uomName?: string | null;
  warehouseId: string;
  warehouseName: string;
  locationId: string;
  locationName: string;
  lotNo: string;
  qty: number;
  freezePostingId?: string;
  lockId?: string | null;
  defectDesc?: string | null;
  status: 'pending' | 'disposed' | string;
  disposition?: NonconformingDisposition | string | null;
  dispositionReason?: string | null;
  resultDocType?: string | null;
  resultDocTypeName?: string | null;
  resultDocId?: string | null;
  resultDocNo?: string | null;
  reviewedAt?: string | null;
  createdAt: string;
}

export interface NonconformingReviewPageDto {
  items: NonconformingReviewDto[];
  total: number;
  page: number;
  pageSize: number;
  pendingCount: number;
  disposedCount: number;
}

export interface DisposeNonconformingRequest {
  disposition: NonconformingDisposition;
  reason: string;
  targetWarehouseId?: string;
  targetLocationId?: string;
}

export type NcDisposition = 'return' | 'concession' | 'scrap' | 'rework' | 'sort';
export type NcStatus = 'Open' | 'UnderReview' | 'Disposed' | 'Closed';

export interface NcDto {
  id: string;
  ncNo: string;
  sourceStage: string;
  sourceDocPage?: string | null;
  sourceDocId?: string | null;
  sourceDocNo?: string | null;
  severity: 'critical' | 'major' | 'minor' | string;
  materialId: string;
  materialCode?: string | null;
  materialName?: string | null;
  partnerId?: string | null;
  partnerName?: string | null;
  lotNo?: string | null;
  warehouseId?: string | null;
  warehouseName?: string | null;
  locationId?: string | null;
  locationName?: string | null;
  defectQty: number;
  defectCode?: string | null;
  defectName?: string | null;
  description?: string | null;
  status: NcStatus | string;
  disposition?: NcDisposition | string | null;
  dispositionReason?: string | null;
  freezeLockId?: string | null;
  freezeLockStatus?: string | null;
  reviewId?: string | null;
  reviewNo?: string | null;
  capaId?: string | null;
  capaNo?: string | null;
  ownerUserId?: string | null;
  ownerUserName?: string | null;
  dueDate?: string | null;
  closedAt?: string | null;
  createdAt: string;
  updatedAt: string;
}

export interface NcPageQuery {
  sourceStage?: string;
  severity?: string;
  status?: string;
  keyword?: string;
  page?: number;
  pageSize?: number;
}

export interface DisposeNcRequest {
  disposition: NcDisposition;
  reason?: string;
}

export interface CloseNcRequest {
  remark?: string;
}

// ==================== API 客户端封装 ====================

export const pdaClosureApi = {
  // ---- 阶段检验 ----
  async getStageInspections(
    query?: StageInspectionQuery,
  ): Promise<PagedResponse<StageInspectionDto>> {
    const res = await pdaHttpClient.get<
      PagedResponse<StageInspectionDto> | StageInspectionDto[]
    >('/qms/stage-inspections', { params: query });
    return normalizePagedResult(res, query?.page ?? 1, query?.pageSize ?? 20);
  },

  getStageInspectionById(id: string): Promise<StageInspectionDto> {
    return pdaHttpClient.get<StageInspectionDto>(
      `/qms/stage-inspections/${encodeURIComponent(String(id))}`,
    );
  },

  judgeStageInspection(
    id: string,
    request: JudgeStageInspectionRequest,
  ): Promise<StageInspectionDto> {
    return pdaHttpClient.post<StageInspectionDto>(
      `/qms/stage-inspections/${encodeURIComponent(String(id))}/judge`,
      request,
    );
  },

  releaseStageWipFreeze(
    id: string,
    request: ReleaseWipFreezeRequest,
  ): Promise<StageInspectionDto> {
    return pdaHttpClient.post<StageInspectionDto>(
      `/qms/stage-inspections/${encodeURIComponent(String(id))}/release-wip-freeze`,
      request,
    );
  },

  // ---- MES 工单 ----
  async getMesWorkOrders(query?: {
    keyword?: string;
    status?: string;
    page?: number;
    pageSize?: number;
  }): Promise<PagedResponse<MesWorkOrderListItemDto>> {
    const res = await pdaHttpClient.get<
      PagedResponse<MesWorkOrderListItemDto> | MesWorkOrderListItemDto[]
    >('/mes/work-orders', { params: query });
    return normalizePagedResult(res, query?.page ?? 1, query?.pageSize ?? 50);
  },

  getMesWorkOrderById(id: string): Promise<MesWorkOrderDetailDto> {
    return pdaHttpClient.get<MesWorkOrderDetailDto>(
      `/mes/work-orders/${encodeURIComponent(String(id))}`,
    );
  },

  // ---- MES 领料与退料 ----
  createAndAuditMesIssue(request: CreateAndAuditProdIssueRequest): Promise<ProdIssueDto> {
    return pdaHttpClient.post<ProdIssueDto>('/mes/materials/issues/create-and-audit', request);
  },

  createMesMaterialIssue(request: CreateProdIssueRequest): Promise<ProdIssueDto> {
    return pdaHttpClient.post<ProdIssueDto>('/mes/materials/issues', request);
  },

  auditMesMaterialIssue(
    id: string,
    request?: AuditProdIssueRequest,
  ): Promise<ProdIssueDto> {
    return pdaHttpClient.post<ProdIssueDto>(
      `/mes/materials/issues/${encodeURIComponent(String(id))}/audit`,
      request ?? {},
    );
  },

  createAndAuditMesReturn(request: CreateAndAuditProdReturnRequest): Promise<ProdReturnDto> {
    return pdaHttpClient.post<ProdReturnDto>('/mes/materials/returns/create-and-audit', request);
  },

  createMesMaterialReturn(request: CreateProdReturnRequest): Promise<ProdReturnDto> {
    return pdaHttpClient.post<ProdReturnDto>('/mes/materials/returns', request);
  },

  inspectMesMaterialReturn(
    id: string,
    request: InspectProdReturnRequest,
  ): Promise<ProdReturnDto> {
    return pdaHttpClient.post<ProdReturnDto>(
      `/mes/materials/returns/${encodeURIComponent(String(id))}/inspect`,
      request,
    );
  },

  auditMesMaterialReturn(id: string): Promise<ProdReturnDto> {
    return pdaHttpClient.post<ProdReturnDto>(
      `/mes/materials/returns/${encodeURIComponent(String(id))}/audit`,
      {},
    );
  },

  // ---- MES 完工入库 ----
  createAndAuditMesCompletion(
    request: CreateAndAuditCompletionReceiptRequest,
  ): Promise<CompletionReceiptDto> {
    return pdaHttpClient.post<CompletionReceiptDto>('/mes/completions/create-and-audit', request);
  },

  createMesCompletion(
    request: CreateCompletionReceiptRequest,
  ): Promise<CompletionReceiptDto> {
    return pdaHttpClient.post<CompletionReceiptDto>('/mes/completions', request);
  },

  auditMesCompletion(
    id: string,
    request?: AuditCompletionReceiptRequest,
  ): Promise<CompletionReceiptDto> {
    return pdaHttpClient.post<CompletionReceiptDto>(
      `/mes/completions/${encodeURIComponent(String(id))}/audit`,
      request ?? {},
    );
  },

  // ---- MRB 不合格品评审 ----
  async getNonconformingReviews(query?: {
    status?: string;
    disposition?: string;
    keyword?: string;
    page?: number;
    pageSize?: number;
  }): Promise<NonconformingReviewPageDto> {
    const res = await pdaHttpClient.get<NonconformingReviewPageDto>(
      '/quality/nonconforming',
      { params: query },
    );
    return {
      items: Array.isArray(res?.items) ? res.items : [],
      total: typeof res?.total === 'number' ? res.total : 0,
      page: typeof res?.page === 'number' ? res.page : (query?.page ?? 1),
      pageSize: typeof res?.pageSize === 'number' ? res.pageSize : (query?.pageSize ?? 20),
      pendingCount: typeof res?.pendingCount === 'number' ? res.pendingCount : 0,
      disposedCount: typeof res?.disposedCount === 'number' ? res.disposedCount : 0,
    };
  },

  disposeNonconformingReview(
    id: string,
    request: DisposeNonconformingRequest,
  ): Promise<NonconformingReviewDto> {
    return pdaHttpClient.post<NonconformingReviewDto>(
      `/quality/nonconforming/${encodeURIComponent(String(id))}/dispose`,
      request,
    );
  },

  // ---- NC 质量异常单 ----
  async getNcList(query?: NcPageQuery): Promise<PagedResponse<NcDto>> {
    const res = await pdaHttpClient.get<PagedResponse<NcDto> | NcDto[]>('/qms/nc', {
      params: query,
    });
    return normalizePagedResult(res, query?.page ?? 1, query?.pageSize ?? 20);
  },

  startNcReview(id: string): Promise<NcDto> {
    return pdaHttpClient.post<NcDto>(
      `/qms/nc/${encodeURIComponent(String(id))}/review`,
      {},
    );
  },

  disposeNc(id: string, request: DisposeNcRequest): Promise<NcDto> {
    return pdaHttpClient.post<NcDto>(
      `/qms/nc/${encodeURIComponent(String(id))}/dispose`,
      request,
    );
  },

  closeNc(id: string, request?: CloseNcRequest): Promise<NcDto> {
    return pdaHttpClient.post<NcDto>(
      `/qms/nc/${encodeURIComponent(String(id))}/close`,
      request ?? {},
    );
  },
};

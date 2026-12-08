import type { MeResponse, MenuTreeNode, UserProfile } from '@shared/api/types';

export type PdaMeResponse = MeResponse & {
  enableMes?: boolean;
};

export interface PdaSystemParamsDto {
  docAutoAudit?: boolean;
  invFifoLevel?: string;
  stocktakeRecountThreshold?: number;
  stocktakeBlindCount?: boolean;
  scrapPdaRequireApproval?: boolean;
  [key: string]: unknown;
}

export interface PdaBootstrapDto {
  user: UserProfile;
  permissions: string[];
  menus: MenuTreeNode[];
  todoCounts?: Record<string, number>;
  params?: PdaSystemParamsDto;
  enableMes?: boolean;
}

export interface PdaRequestStatusDto<T = unknown> {
  found: boolean;
  status: 'completed' | 'not_found' | string;
  idempotencyKey: string;
  commandType?: string | null;
  httpStatusCode?: number | null;
  executedAt?: string | null;
  result?: T;
  message?: string | null;
}

export interface PdaCommandResponseDto<T = unknown> {
  duplicated?: boolean;
  idempotencyKey?: string;
  docNo?: string | null;
  diffDocId?: string | null;
  diffDocNo?: string | null;
  relatedDocType?: string | null;
  relatedDocNo?: string | null;
  data?: T;
  result?: T;
  document?: PdaDocumentDetailDto;
  postingId?: string | null;
  warnings?: string[];
  generatedBarcodes?: BcBarcodeDto[];
  message?: string;
}

export interface BcBarcodeDto {
  id: string;
  code: string;
  kind: string;
  materialId?: string | null;
  materialCode?: string | null;
  materialName?: string | null;
  materialSpec?: string | null;
  lotNo?: string | null;
  qty: number;
  uomId?: string | null;
  uomCode?: string | null;
  uomName?: string | null;
  flowStatus: string;
  validStatus: string;
  qualityStatus: string;
  warehouseId?: string | null;
  warehouseCode?: string | null;
  warehouseName?: string | null;
  locationId?: string | null;
  locationCode?: string | null;
  locationName?: string | null;
  containerId?: string | null;
  containerCode?: string | null;
  produceDate?: string | null;
  expireDate?: string | null;
  inDate?: string | null;
  printCount: number;
  isHeld: boolean;
  holdReason?: string | null;
}

export interface BcBarcodeLogDto {
  id: string;
  barcodeId: string;
  action: string;
  docPage?: string | null;
  docId?: string | null;
  docNo?: string | null;
  qtyBefore?: number | null;
  qtyDelta?: number | null;
  qtyAfter?: number | null;
  fromWarehouseId?: string | null;
  fromLocationId?: string | null;
  toWarehouseId?: string | null;
  toLocationId?: string | null;
  fromContainerId?: string | null;
  toContainerId?: string | null;
  operatorId: string;
  operatorName?: string | null;
  occurredAt: string;
  traceId?: string | null;
  remark?: string | null;
}

export interface BcBarcodeRelationItemDto {
  id: string;
  relatedBarcodeId: string;
  relatedCode: string;
  relatedKind: string;
  relatedLotNo?: string | null;
  relatedQty: number;
  relatedFlowStatus: string;
  relatedValidStatus: string;
  type: string;
  qty: number;
  occurredAt: string;
}

export interface BarcodeDetailDto {
  barcode: BcBarcodeDto;
  logs: BcBarcodeLogDto[];
  parents: BcBarcodeRelationItemDto[];
  children: BcBarcodeRelationItemDto[];
}

export interface BcContainerDto {
  id: string;
  barcodeId: string;
  code: string;
  containerTypeId: string;
  containerTypeCode?: string | null;
  containerTypeName?: string | null;
  kind: string;
  capacityMode: string;
  capacity: number;
  allowNest: boolean;
  status: string;
  parentContainerId?: string | null;
  parentContainerCode?: string | null;
  warehouseId?: string | null;
  warehouseCode?: string | null;
  warehouseName?: string | null;
  locationId?: string | null;
  locationCode?: string | null;
  locationName?: string | null;
  directItemCount: number;
  totalBarcodeCount: number;
  totalQty: number;
  isHeld: boolean;
  holdReason?: string | null;
}

export interface ContainerDetailDto {
  container: BcContainerDto;
  items: BcBarcodeDto[];
  childContainers: BcContainerDto[];
  expandedBarcodes: BcBarcodeDto[];
}

export interface ScanMaterialDto {
  id: string;
  code: string;
  name: string;
  spec?: string | null;
  model?: string | null;
  controlType: string;
  inspectMode: string;
  stockUomId: string;
  stockUomCode?: string | null;
  stockUomName?: string | null;
  status: number;
}

export interface ScanWarehouseDto {
  id: string;
  code: string;
  name: string;
  type: string;
  locationRequired: boolean;
  status: number;
  defaultLocationId?: string | null;
  defaultLocationCode?: string | null;
  defaultLocationName?: string | null;
}

export interface ScanLocationDto {
  id: string;
  code: string;
  name: string;
  warehouseId: string;
  warehouseCode?: string | null;
  warehouseName?: string | null;
  zone?: string | null;
  isDefault: boolean;
  isFrozen: boolean;
  status: number;
}

export interface ScanDocumentDto {
  pageCode: string;
  pageName: string;
  recordId: string;
  docNo: string;
  docStatus?: number | null;
  progress?: number | null;
  createdAt?: string | null;
}

export interface PdaScanRequest {
  scanValue: string;
  docType?: string;
  documentId?: string;
  scene?: string;
  expectedMaterialId?: string;
  sourceDocType?: string;
  sourceDocId?: string;
  warehouseId?: string;
  targetDocType?: string;
  currentDocId?: string;
  alreadyScannedContainers?: string[];
  alreadyScannedBarcodes?: string[];
  lineId?: string;
}

export interface PdaAvailableLotDto {
  materialId: string;
  materialCode?: string | null;
  materialName?: string | null;
  warehouseId: string;
  warehouseCode?: string | null;
  warehouseName?: string | null;
  locationId: string;
  locationCode?: string | null;
  locationName?: string | null;
  lotNo: string;
  onHand: number;
  available: number;
  reservedForSourceQty?: number;
  expireDate?: string | null;
}

export interface PdaScanCheckResultDto {
  valid: boolean;
  errorCode?: string | null;
  reason?: string | null;
  guidance?: string | null;
  matched: boolean;
  rawValue: string;
  kind:
    | 'unit'
    | 'lot'
    | 'container'
    | 'material'
    | 'warehouse'
    | 'location'
    | 'document'
    | 'unknown'
    | string;
  barcode?: BcBarcodeDto | null;
  lot?: PdaAvailableLotDto | null;
  container?: BcContainerDto | null;
  expandedBarcodes: BcBarcodeDto[];
  material?: ScanMaterialDto | null;
  warehouse?: ScanWarehouseDto | null;
  location?: ScanLocationDto | null;
  document?: ScanDocumentDto | null;
}

export interface PdaDocLineDto {
  id: string;
  headerId: string;
  sort: number;
  version: number;
  progress: number;
  materialId: string;
  materialCode?: string | null;
  materialName?: string | null;
  materialSpec?: string | null;
  controlType?: string | null;
  inspectMode?: string | null;
  uomId?: string | null;
  uomCode?: string | null;
  uomName?: string | null;
  qty: number;
  executedQty: number;
  receivedQty?: number;
  inspectQty?: number;
  qualifiedQty?: number;
  unqualifiedQty?: number;
  returnedQty?: number;
  remainingQty?: number;
  defectDesc?: string | null;
  bookQty?: number | null;
  firstCountQty?: number | null;
  recountQty?: number | null;
  finalCountQty?: number | null;
  diffQty?: number | null;
  warehouseId?: string | null;
  warehouseCode?: string | null;
  warehouseName?: string | null;
  locationId?: string | null;
  locationCode?: string | null;
  locationName?: string | null;
  toWarehouseId?: string | null;
  toWarehouseCode?: string | null;
  toWarehouseName?: string | null;
  toLocationId?: string | null;
  toLocationCode?: string | null;
  toLocationName?: string | null;
  lotNo?: string | null;
  sourcePage?: string | null;
  sourceId?: string | null;
  sourceLineId?: string | null;
  inTransitId?: string | null;
  remark?: string | null;
  extraFields?: Record<string, unknown>;
}

export interface PdaDocBarcodeDto {
  id?: string;
  lineId?: string | null;
  lineSort?: number;
  barcodeId?: string | null;
  barcodeCode: string;
  containerId?: string | null;
  containerCode?: string | null;
  materialId?: string | null;
  materialCode?: string | null;
  materialName?: string | null;
  lotNo?: string | null;
  qty: number;
  warehouseId?: string | null;
  locationId?: string | null;
  action?: string | null;
  remark?: string | null;
}

export interface PdaTodoDocDto {
  id: string;
  docNo: string;
  docType: string;
  todoKind?: string;
  docStatus: number;
  progress: number;
  version?: number;
  partnerId?: string | null;
  partnerName?: string | null;
  warehouseId?: string | null;
  warehouseName?: string | null;
  toWarehouseId?: string | null;
  toWarehouseName?: string | null;
  sourceDocNo?: string | null;
  remark?: string | null;
  createdAt?: string | null;
  /** 后端 PDA 待办 DTO 使用 lineCount；历史前端使用 linesCount，两者兼容保留。 */
  lineCount?: number;
  linesCount?: number;
  totalQty?: number;
  executedQty?: number;
  remainingQty?: number;
  diffDocId?: string | null;
  diffDocNo?: string | null;
  diffDocStatus?: number | null;
  extraFields?: Record<string, unknown>;
  lines?: PdaDocLineDto[];
}

export interface PdaDocumentDetailDto extends PdaTodoDocDto {
  lines: PdaDocLineDto[];
  barcodes: PdaDocBarcodeDto[];
  inspectPlanCode?: string | null;
  samplingMode?: string | null;
  sampleQty?: number | null;
  aqlCodeLetter?: string | null;
  aqlAc?: number | null;
  aqlRe?: number | null;
  aqlSeverity?: string | null;
  conclusion?: string | null;
  defectDesc?: string | null;
}

/** 后端 PDA 详情接口中单行明细的包装结构：业务行在 line 内，外侧为可读名称补充。 */
export interface PdaDocumentLineDetailWireDto {
  line?: PdaDocLineDto;
  materialCode?: string | null;
  materialName?: string | null;
  materialSpec?: string | null;
  controlType?: string | null;
  inspectMode?: string | null;
  uomCode?: string | null;
  uomName?: string | null;
  warehouseCode?: string | null;
  warehouseName?: string | null;
  locationCode?: string | null;
  locationName?: string | null;
  toWarehouseCode?: string | null;
  toWarehouseName?: string | null;
  toLocationCode?: string | null;
  toLocationName?: string | null;
  remainingQty?: number | null;
}

/** 后端 PDA 单据详情的真实响应结构（document 聚合 + 包装行集合）。 */
export interface PdaDocumentDetailWireDto {
  document: PdaTodoDocDto & {
    lines?: PdaDocLineDto[];
    barcodes?: PdaDocBarcodeDto[];
  };
  docTypeName?: string;
  partnerName?: string | null;
  warehouseName?: string | null;
  toWarehouseName?: string | null;
  lines?: Array<PdaDocumentLineDetailWireDto | PdaDocLineDto>;
}

export interface PdaDocumentSubmitLineInput {
  id?: string;
  materialId: string;
  uomId?: string | null;
  qty: number;
  warehouseId?: string | null;
  locationId?: string | null;
  toWarehouseId?: string | null;
  toLocationId?: string | null;
  lotNo?: string | null;
  sourcePage?: string | null;
  sourceId?: string | null;
  sourceLineId?: string | null;
  inTransitId?: string | null;
  autoGenerateUnitBarcodes?: boolean;
  produceDate?: string | null;
  expireDate?: string | null;
  remark?: string | null;
  extraFields?: Record<string, unknown>;
}

export interface PdaDocumentSubmitRequest {
  id?: string;
  docNo?: string;
  sourceDocType?: string;
  sourceDocId?: string;
  sourceDocNo?: string;
  partnerId?: string | null;
  warehouseId?: string | null;
  toWarehouseId?: string | null;
  noSource?: boolean;
  submitAndExecute?: boolean;
  autoGenerateUnitBarcodes?: boolean;
  remark?: string;
  extraFields?: Record<string, unknown>;
  lines: PdaDocumentSubmitLineInput[];
  barcodes: PdaDocBarcodeDto[];
}

export interface PdaDocumentActionRequest {
  expectedVersion?: number;
  opinion?: string;
  reason?: string;
  lineId?: string;
  qty?: number;
  allowFifoOverride?: boolean;
  overrideReason?: string;
  payload?: Record<string, unknown>;
}

export interface PdaIqcInspectLineInput {
  lineId: string;
  qualifiedQty: number;
  unqualifiedQty: number;
  defectDesc?: string | null;
}

export interface PdaIqcInspectRequest {
  expectedVersion?: number;
  conclusion: 'qualified' | 'partial_qualified' | 'unqualified' | string;
  defectDesc?: string | null;
  remark?: string | null;
  lines: PdaIqcInspectLineInput[];
}

export interface PdaStocktakeCountItem {
  lineId: string;
  firstCountQty?: number | null;
  recountQty?: number | null;
  diffReason?: string;
  remark?: string;
}

/** 与后端 PdaStocktakeCountRequest 对齐：支持表头与行级 diffReason 透传至差异单。 */
export interface PdaStocktakeCountRequest {
  expectedVersion?: number;
  lines: PdaStocktakeCountItem[];
  submit: boolean;
  diffReason?: string;
  remark?: string;
}

export interface PdaStocktakeDiffReasonLine {
  lineId: string;
  diffReason?: string;
}

export interface PdaAuditStocktakeDiffRequest {
  expectedVersion?: number;
  diffReason?: string;
  lines?: PdaStocktakeDiffReasonLine[];
}

export interface PdaStocktakeCountResultDto {
  document?: PdaDocumentDetailDto;
  diffDocId?: string | null;
  diffDocNo?: string | null;
  docNo?: string | null;
}

export interface PdaBindInStockBarcodeRequest {
  materialId: string;
  warehouseId: string;
  locationId: string;
  lotNo?: string;
  kind: 'lot' | 'unit';
  totalQty: number;
  perPackQty?: number;
  produceDate?: string;
  remark?: string;
}

export interface InvBalanceDto {
  id: string;
  materialId: string;
  materialCode: string;
  materialName: string;
  materialSpec?: string | null;
  controlType: string;
  uomId: string;
  uomName?: string | null;
  warehouseId: string;
  warehouseCode: string;
  warehouseName: string;
  locationId: string;
  locationCode: string;
  locationName: string;
  lotNo: string;
  onHand: number;
  locked: number;
  available: number;
  inTransitQty: number;
  needsCheck: boolean;
  firstInDate?: string | null;
  updatedAt: string;
}

export interface LookupWarehouseDto {
  id: string;
  code: string;
  name: string;
  type?: string;
  locationRequired?: boolean;
  status?: number;
}

export interface BarcodeGenerateResultDto {
  barcodes: BcBarcodeDto[];
  duplicated?: boolean;
}

export interface BarcodeOperationResultDto {
  barcode: BcBarcodeDto;
  affectedBarcodes?: BcBarcodeDto[];
  printRequest?: {
    id: string;
    requestId: string;
    templateCode: string;
    terminal: string;
    copies: number;
    isReprint: boolean;
  } | null;
  duplicated?: boolean;
}

export interface LookupLocationDto {
  id: string;
  code: string;
  name: string;
  warehouseId: string;
  warehouseName?: string | null;
  isDefault?: boolean;
  isFrozen?: boolean;
  status?: number;
}

export interface LookupMaterialDto {
  id: string;
  code: string;
  name: string;
  spec?: string | null;
  controlType?: string;
  inspectMode?: string;
  stockUomId?: string;
  stockUomName?: string | null;
}

export interface PagedResponse<T> {
  items: T[];
  total: number;
  page?: number;
  pageSize?: number;
}

export interface PickedBarcodeItemDto {
  barcodeId?: string | null;
  barcodeCode: string;
  qty: number;
  scannedAt: string;
}

export interface PickListLineDto {
  id: string;
  pickListId: string;
  pickSeq: number;
  sourcePage?: string | null;
  sourceId?: string | null;
  sourceLineId?: string | null;
  sourceNo?: string | null;
  materialId: string;
  materialCode: string;
  materialName: string;
  materialSpec?: string | null;
  controlType: string;
  uomId?: string | null;
  uomName?: string | null;
  warehouseId: string;
  warehouseName: string;
  locationId: string;
  locationCode: string;
  locationName: string;
  lotNo: string;
  expireDate?: string | null;
  planQty: number;
  pickedQty: number;
  shortQty: number;
  remainingQty: number;
  reservationId?: string | null;
  reservationOwnedByPick: boolean;
  status: string;
  pickedBarcodes: PickedBarcodeItemDto[];
}

export interface PickShortageDto {
  id: string;
  pickListId: string;
  pickNo?: string | null;
  pickListLineId: string;
  materialId: string;
  materialCode: string;
  materialName: string;
  warehouseId: string;
  warehouseName: string;
  locationId: string;
  locationCode: string;
  shortQty: number;
  reason: string;
  status: string;
  taskId?: string | null;
  reportedBy: string;
  reportedByName?: string | null;
  reportedAt: string;
}

export interface PackedItemDto {
  pickListLineId: string;
  materialId: string;
  materialCode?: string | null;
  materialName?: string | null;
  qty: number;
}

export interface PackRecordDto {
  id: string;
  pickListId: string;
  packageNo: string;
  carrier?: string | null;
  trackingNo?: string | null;
  weightKg?: number | null;
  boxCount: number;
  packedItems: PackedItemDto[];
  packedBy: string;
  packedByName?: string | null;
  packedAt: string;
  remark?: string | null;
}

export interface PickListSummaryDto {
  id: string;
  pickNo: string;
  waveId?: string | null;
  waveNo?: string | null;
  warehouseId: string;
  warehouseCode: string;
  warehouseName: string;
  sourcePage?: string | null;
  sourceId?: string | null;
  sourceNo?: string | null;
  status: string;
  assigneeUserId?: string | null;
  assigneeUserName?: string | null;
  totalPlanQty: number;
  totalPickedQty: number;
  totalShortQty: number;
  lineCount: number;
  releasedAt?: string | null;
  pickedAt?: string | null;
  packedAt?: string | null;
  cancelledAt?: string | null;
  remark?: string | null;
  createdAt: string;
}

export interface PickListDetailDto extends PickListSummaryDto {
  lines: PickListLineDto[];
  shortages: PickShortageDto[];
  packRecords: PackRecordDto[];
}

export interface PdaPickLineRequest {
  lineId: string;
  qty: number;
  locationId?: string;
  locationCode?: string;
  materialId?: string;
  barcodeId?: string;
  barcodeCode?: string;
  scanValue?: string;
  lotNo?: string;
  bizDedupKey?: string;
}

export interface PdaPickShortageRequest {
  lineId: string;
  shortQty: number;
  reason: string;
  createTask?: boolean;
  taskAssigneeId?: string;
  bizDedupKey?: string;
}

export interface PdaPickPackRequest {
  packageNo?: string;
  carrier?: string;
  trackingNo?: string;
  weightKg?: number;
  boxCount: number;
  packedItems?: PackedItemDto[];
  remark?: string;
  bizDedupKey?: string;
}

export interface PutawayCandidateLocationDto {
  locationId: string;
  locationCode: string;
  locationName: string;
  zone?: string | null;
  currentQty: number;
  isEmpty: boolean;
}

export interface PutawayRecommendResultDto {
  warehouseId: string;
  warehouseCode: string;
  warehouseName: string;
  materialId: string;
  materialCode: string;
  materialName: string;
  lotNo: string;
  qty: number;
  matchedRuleId?: string | null;
  matchedRuleCode?: string | null;
  matchedRuleName?: string | null;
  matchType: string;
  recommendedLocationId: string;
  recommendedLocationCode: string;
  recommendedLocationName: string;
  recommendedZone?: string | null;
  candidates: PutawayCandidateLocationDto[];
}

export interface PdaPutawayRecommendRequest {
  warehouseId: string;
  materialId: string;
  lotNo?: string;
  qty?: number;
  containerTypeId?: string;
  excludeLocationId?: string;
}

export interface PdaPutawayConfirmRequest {
  warehouseId: string;
  materialId: string;
  lotNo?: string;
  qty: number;
  fromLocationId?: string;
  fromLocationCode?: string;
  matchedRuleId?: string | null;
  recommendedLocationId?: string | null;
  recommendedLocationCode?: string | null;
  actualLocationId?: string;
  actualLocationCode?: string;
  overrideReason?: string;
  sourcePage?: string;
  sourceNo?: string;
  remark?: string;
  bizDedupKey?: string;
}

export interface PutawayLogDto {
  id: string;
  warehouseId: string;
  warehouseName: string;
  materialId: string;
  materialCode: string;
  materialName: string;
  lotNo: string;
  qty: number;
  matchedRuleId?: string | null;
  matchedRuleCode?: string | null;
  recommendedLocationId?: string | null;
  recommendedLocationCode?: string | null;
  actualLocationId: string;
  actualLocationCode: string;
  actualLocationName: string;
  isOverridden: boolean;
  overrideReason?: string | null;
  sourcePage?: string | null;
  sourceNo?: string | null;
  operatorId: string;
  operatorName?: string | null;
  occurredAt: string;
}

export interface ConfirmPutawayResultDto {
  log: PutawayLogDto;
  postingId?: string | null;
}

export interface ReplenishTaskDto {
  id: string;
  taskNo: string;
  ruleId: string;
  warehouseId: string;
  warehouseCode: string;
  warehouseName: string;
  materialId: string;
  materialCode: string;
  materialName: string;
  fromLocationId: string;
  fromLocationCode: string;
  fromLocationName: string;
  toLocationId: string;
  toLocationCode: string;
  toLocationName: string;
  lotNo: string;
  planQty: number;
  actualQty: number;
  status: string;
  movePostingId?: string | null;
  completedBy?: string | null;
  completedByName?: string | null;
  completedAt?: string | null;
  remark?: string | null;
  createdAt: string;
}

export interface PdaReplenishExecuteRequest {
  fromLocationId?: string;
  fromLocationCode?: string;
  toLocationId?: string;
  toLocationCode?: string;
  qty?: number;
  lotNo?: string;
  remark?: string;
  bizDedupKey?: string;
}

import type { MenuTreeNode, UserProfile } from '@shared/api/types';

export interface PdaBootstrapDto {
  user: UserProfile;
  permissions: string[];
  menus: MenuTreeNode[];
  todoCounts?: Record<string, number>;
  params?: Record<string, unknown>;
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
  data?: T;
  result?: T;
  document?: PdaDocumentDetailDto;
  postingId?: number | null;
  warnings?: string[];
  message?: string;
}

export interface BcBarcodeDto {
  id: number;
  code: string;
  kind: string;
  materialId?: number | null;
  materialCode?: string | null;
  materialName?: string | null;
  materialSpec?: string | null;
  lotNo?: string | null;
  qty: number;
  uomId?: number | null;
  uomCode?: string | null;
  uomName?: string | null;
  flowStatus: string;
  validStatus: string;
  qualityStatus: string;
  warehouseId?: number | null;
  warehouseCode?: string | null;
  warehouseName?: string | null;
  locationId?: number | null;
  locationCode?: string | null;
  locationName?: string | null;
  containerId?: number | null;
  containerCode?: string | null;
  produceDate?: string | null;
  expireDate?: string | null;
  inDate?: string | null;
  printCount: number;
  isHeld: boolean;
  holdReason?: string | null;
}

export interface BcBarcodeLogDto {
  id: number;
  barcodeId: number;
  action: string;
  docPage?: string | null;
  docId?: number | null;
  docNo?: string | null;
  qtyBefore?: number | null;
  qtyDelta?: number | null;
  qtyAfter?: number | null;
  fromWarehouseId?: number | null;
  fromLocationId?: number | null;
  toWarehouseId?: number | null;
  toLocationId?: number | null;
  fromContainerId?: number | null;
  toContainerId?: number | null;
  operatorId: number;
  operatorName?: string | null;
  occurredAt: string;
  traceId?: string | null;
  remark?: string | null;
}

export interface BcBarcodeRelationItemDto {
  id: number;
  relatedBarcodeId: number;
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
  id: number;
  barcodeId: number;
  code: string;
  containerTypeId: number;
  containerTypeCode?: string | null;
  containerTypeName?: string | null;
  kind: string;
  capacityMode: string;
  capacity: number;
  allowNest: boolean;
  status: string;
  parentContainerId?: number | null;
  parentContainerCode?: string | null;
  warehouseId?: number | null;
  warehouseCode?: string | null;
  warehouseName?: string | null;
  locationId?: number | null;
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
  id: number;
  code: string;
  name: string;
  spec?: string | null;
  model?: string | null;
  controlType: string;
  inspectMode: string;
  stockUomId: number;
  stockUomCode?: string | null;
  stockUomName?: string | null;
  status: number;
}

export interface ScanLocationDto {
  id: number;
  code: string;
  name: string;
  warehouseId: number;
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
  recordId: number;
  docNo: string;
  docStatus?: number | null;
  progress?: number | null;
  createdAt?: string | null;
}

export interface PdaScanRequest {
  scanValue: string;
  expectedMaterialId?: number;
  sourceDocType?: string;
  sourceDocId?: number;
  targetDocType?: string;
  currentDocId?: number;
  alreadyScannedContainers?: string[];
  lineId?: number;
}

export interface PdaScanCheckResultDto {
  valid: boolean;
  errorCode?: string | null;
  reason?: string | null;
  matched: boolean;
  rawValue: string;
  kind: 'unit' | 'lot' | 'container' | 'material' | 'location' | 'document' | 'unknown' | string;
  barcode?: BcBarcodeDto | null;
  container?: BcContainerDto | null;
  expandedBarcodes: BcBarcodeDto[];
  material?: ScanMaterialDto | null;
  location?: ScanLocationDto | null;
  document?: ScanDocumentDto | null;
}

export interface PdaDocLineDto {
  id: number;
  headerId: number;
  sort: number;
  version: number;
  progress: number;
  materialId: number;
  materialCode?: string | null;
  materialName?: string | null;
  materialSpec?: string | null;
  uomId?: number | null;
  uomName?: string | null;
  qty: number;
  executedQty: number;
  receivedQty?: number;
  qualifiedQty?: number;
  unqualifiedQty?: number;
  returnedQty?: number;
  remainingQty?: number;
  bookQty?: number;
  firstCountQty?: number | null;
  recountQty?: number | null;
  finalCountQty?: number | null;
  diffQty?: number;
  warehouseId?: number | null;
  warehouseName?: string | null;
  locationId?: number | null;
  locationCode?: string | null;
  locationName?: string | null;
  toWarehouseId?: number | null;
  toLocationId?: number | null;
  lotNo?: string | null;
  sourcePage?: string | null;
  sourceId?: number | null;
  sourceLineId?: number | null;
  inTransitId?: number | null;
  remark?: string | null;
  extraFields?: Record<string, unknown>;
}

export interface PdaDocBarcodeDto {
  id?: number;
  lineId?: number | null;
  barcodeId?: number | null;
  barcodeCode: string;
  containerId?: number | null;
  containerCode?: string | null;
  materialId?: number | null;
  materialCode?: string | null;
  materialName?: string | null;
  lotNo?: string | null;
  qty: number;
  warehouseId?: number | null;
  locationId?: number | null;
  action?: string | null;
  remark?: string | null;
}

export interface PdaTodoDocDto {
  id: number;
  docNo: string;
  docType: string;
  docStatus: number;
  progress: number;
  version?: number;
  partnerId?: number | null;
  partnerName?: string | null;
  warehouseId?: number | null;
  warehouseName?: string | null;
  toWarehouseId?: number | null;
  toWarehouseName?: string | null;
  sourceDocNo?: string | null;
  remark?: string | null;
  createdAt?: string | null;
  linesCount?: number;
  totalQty?: number;
  executedQty?: number;
  remainingQty?: number;
  extraFields?: Record<string, unknown>;
  lines?: PdaDocLineDto[];
}

export interface PdaDocumentDetailDto extends PdaTodoDocDto {
  lines: PdaDocLineDto[];
  barcodes: PdaDocBarcodeDto[];
}

export interface PdaDocumentSubmitLineInput {
  id?: number;
  materialId: number;
  uomId?: number | null;
  qty: number;
  warehouseId?: number | null;
  locationId?: number | null;
  toWarehouseId?: number | null;
  toLocationId?: number | null;
  lotNo?: string | null;
  sourcePage?: string | null;
  sourceId?: number | null;
  sourceLineId?: number | null;
  inTransitId?: number | null;
  remark?: string | null;
  extraFields?: Record<string, unknown>;
}

export interface PdaDocumentSubmitRequest {
  id?: number;
  docNo?: string;
  sourceDocType?: string;
  sourceDocId?: number;
  partnerId?: number | null;
  warehouseId?: number | null;
  toWarehouseId?: number | null;
  noSource?: boolean;
  submitAndExecute?: boolean;
  remark?: string;
  extraFields?: Record<string, unknown>;
  lines: PdaDocumentSubmitLineInput[];
  barcodes: PdaDocBarcodeDto[];
}

export interface PdaDocumentActionRequest {
  expectedVersion?: number;
  opinion?: string;
  reason?: string;
  lineId?: number;
  qty?: number;
  allowFifoOverride?: boolean;
  overrideReason?: string;
  payload?: Record<string, unknown>;
}

export interface PdaStocktakeCountItem {
  lineId: number;
  materialId?: number;
  locationId?: number | null;
  lotNo?: string | null;
  firstCountQty?: number | null;
  recountQty?: number | null;
  barcodeCode?: string | null;
  remark?: string;
}

export interface PdaStocktakeCountRequest {
  counts: PdaStocktakeCountItem[];
  submit: boolean;
  isRecount?: boolean;
}

export interface InvBalanceDto {
  id: number;
  materialId: number;
  materialCode: string;
  materialName: string;
  materialSpec?: string | null;
  controlType: string;
  uomId: number;
  uomName?: string | null;
  warehouseId: number;
  warehouseCode: string;
  warehouseName: string;
  locationId: number;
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
  id: number;
  code: string;
  name: string;
  status?: number;
}

export interface LookupLocationDto {
  id: number;
  code: string;
  name: string;
  warehouseId: number;
  warehouseName?: string | null;
  isDefault?: boolean;
  isFrozen?: boolean;
  status?: number;
}

export interface LookupMaterialDto {
  id: number;
  code: string;
  name: string;
  spec?: string | null;
  controlType?: string;
  inspectMode?: string;
  stockUomId?: number;
  stockUomName?: string | null;
}

export interface PagedResponse<T> {
  items: T[];
  total: number;
  page?: number;
  pageSize?: number;
}

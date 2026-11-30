export type BarcodeKind = 'unit' | 'lot' | 'container';

export type BarcodeFlowStatus =
  | 'created'
  | 'received'
  | 'in_stock'
  | 'in_transit'
  | 'issued';

export type BarcodeValidStatus = 'normal' | 'void';

export type BarcodeQualityStatus =
  | 'uninspected'
  | 'qualified'
  | 'unqualified'
  | 'scrapped';

export type ContainerStatus = 'empty' | 'in_use' | 'disabled';

export type MaterialControlType = 'unit' | 'lot' | 'item';

export interface BarcodeGenerateRequest {
  previewOnly: boolean;
  kind: 'unit' | 'lot';
  materialId: string;
  lotNo?: string;
  totalQty: number;
  perPackQty?: number;
  produceDate?: string;
  batchNo?: string;
  sourcePage?: string;
  sourceId?: string;
  sourceLineId?: string;
  remark?: string;
  idempotencyKey?: string;
  bizDedupKey?: string;
}

export interface BcGenerateBatchDto {
  id: string;
  batchNo: string;
  materialId: string;
  materialCode?: string | null;
  materialName?: string | null;
  kind: BarcodeKind | string;
  lotNo?: string | null;
  totalQty: number;
  perPackQty: number;
  packCount: number;
  uomId: string;
  uomCode?: string | null;
  uomName?: string | null;
  produceDate?: string | null;
  expireDate?: string | null;
  sourcePage?: string | null;
  sourceId?: string | null;
  sourceLineId?: string | null;
  generatedBy: string;
  generatedByName?: string | null;
  generatedAt: string;
  printedCount: number;
  traceId?: string | null;
  remark?: string | null;
}

export interface BcBarcodeDto {
  id: string;
  code: string;
  kind: BarcodeKind | string;
  materialId?: string | null;
  materialCode?: string | null;
  materialName?: string | null;
  materialSpec?: string | null;
  lotNo?: string | null;
  qty: number;
  uomId?: string | null;
  uomCode?: string | null;
  uomName?: string | null;
  flowStatus: BarcodeFlowStatus | string;
  validStatus: BarcodeValidStatus | string;
  qualityStatus: BarcodeQualityStatus | string;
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
  generateBatchId?: string | null;
  generateBatchNo?: string | null;
  sourcePage?: string | null;
  sourceId?: string | null;
  sourceLineId?: string | null;
  printCount: number;
  lastPrintedAt?: string | null;
  isHeld: boolean;
  holdReason?: string | null;
  createdAt: string;
  updatedAt: string;
}

export interface BarcodeGenerateResultDto {
  batch?: BcGenerateBatchDto | null;
  barcodes: BcBarcodeDto[];
  previewCodes: string[];
  lotNo?: string | null;
  perPackQty: number;
  packCount: number;
  expireDate?: string | null;
  qualityStatus: BarcodeQualityStatus | string;
  duplicated: boolean;
}

export interface BarcodeBatchPageQuery {
  page?: number;
  pageSize?: number;
  batchNo?: string;
  materialId?: string;
  kind?: string;
  lotNo?: string;
  dateFrom?: string;
  dateTo?: string;
  keyword?: string;
}

export interface BarcodePageQuery {
  page?: number;
  pageSize?: number;
  code?: string;
  materialId?: string;
  lotNo?: string;
  kind?: string;
  flowStatus?: string;
  validStatus?: string;
  qualityStatus?: string;
  warehouseId?: string;
  locationId?: string;
  containerId?: string;
  batchId?: string;
  dateFrom?: string;
  dateTo?: string;
  keyword?: string;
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
  fromQualityStatus?: string | null;
  toQualityStatus?: string | null;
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
  type: 'split' | 'merge' | 'replace' | string;
  qty: number;
  operatorId: string;
  occurredAt: string;
  traceId?: string | null;
}

export interface BarcodeHoldDto {
  id: string;
  reason: string;
  heldBy: string;
  heldByName?: string | null;
  heldAt: string;
}

export interface BarcodeDocLinkDto {
  docPage: string;
  docId: string;
  docNo?: string | null;
  action?: string | null;
  occurredAt?: string | null;
}

export interface BarcodeDetailDto {
  barcode: BcBarcodeDto;
  logs: BcBarcodeLogDto[];
  parents: BcBarcodeRelationItemDto[];
  children: BcBarcodeRelationItemDto[];
  hold?: BarcodeHoldDto | null;
  docLinks: BarcodeDocLinkDto[];
}

export interface BarcodeReprintRequest {
  templateCode?: string;
  copies: number;
  terminal?: string;
  printer?: string;
  requestId?: string;
  remark?: string;
  idempotencyKey?: string;
  bizDedupKey?: string;
}

export interface BarcodeBatchPrintRecordRequest {
  barcodeIds?: string[];
  codes?: string[];
  copies: number;
  docPage?: string;
  docId?: string;
  docNo?: string;
  remark?: string;
}

export interface BarcodeVoidRequest {
  reason?: string;
  remark?: string;
  idempotencyKey?: string;
  bizDedupKey?: string;
}

export interface BarcodeSplitRequest {
  splitQty: number;
  remark?: string;
  idempotencyKey?: string;
  bizDedupKey?: string;
}

export interface BarcodeMergeRequest {
  codes: string[];
  barcodeIds?: string[];
  remark?: string;
  idempotencyKey?: string;
  bizDedupKey?: string;
}

export interface BarcodeReplaceRequest {
  targetRuleCode?: string;
  reason?: string;
  remark?: string;
  idempotencyKey?: string;
  bizDedupKey?: string;
}

export interface BarcodeOperationResultDto {
  barcode: BcBarcodeDto;
  affectedBarcodes: BcBarcodeDto[];
  printRequest?: unknown;
  duplicated: boolean;
}

export interface BcContainerDto {
  id: string;
  barcodeId: string;
  code: string;
  containerTypeId: string;
  containerTypeCode?: string | null;
  containerTypeName?: string | null;
  kind?: string | null;
  capacityMode?: string | null;
  capacity?: number | null;
  allowNest?: boolean;
  allowNested?: boolean;
  status: ContainerStatus | string;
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
  createdAt: string;
  updatedAt: string;
}

export interface BcContainerLogDto {
  id: string;
  containerId: string;
  action: 'pack' | 'unpack' | 'transfer_out' | 'transfer_in' | string;
  targetType: 'barcode' | 'container' | string;
  targetId: string;
  targetCode: string;
  qty: number;
  targetContainerId?: string | null;
  fromWarehouseId?: string | null;
  fromLocationId?: string | null;
  toWarehouseId?: string | null;
  toLocationId?: string | null;
  operatorId: string;
  operatorName?: string | null;
  occurredAt: string;
  traceId?: string | null;
  remark?: string | null;
}

export interface ContainerDetailDto {
  container: BcContainerDto;
  items: BcBarcodeDto[];
  childContainers: BcContainerDto[];
  expandedBarcodes: BcBarcodeDto[];
  logs: BcContainerLogDto[];
}

export interface ContainerPageQuery {
  page?: number;
  pageSize?: number;
  code?: string;
  keyword?: string;
  containerTypeId?: string;
  status?: string;
  warehouseId?: string;
  locationId?: string;
}

export interface ContainerGenerateRequest {
  containerTypeId: string;
  count: number;
  remark?: string;
}

export interface ContainerPackRequest {
  targetCodes: string[];
  remark?: string;
  idempotencyKey?: string;
}

export interface ContainerUnpackRequest {
  targetCodes?: string[];
  unpackAll?: boolean;
  remark?: string;
  idempotencyKey?: string;
}

export interface ContainerTransferRequest {
  toContainerCode: string;
  targetCodes?: string[];
  transferAll?: boolean;
  remark?: string;
  idempotencyKey?: string;
}

export interface ContainerTransferResultDto {
  fromContainer: BcContainerDto;
  toContainer: BcContainerDto;
}

export type ScanResolveKind =
  | 'unit'
  | 'lot'
  | 'container'
  | 'material'
  | 'location'
  | 'document'
  | 'unknown';

export interface ScanResolveResultDto {
  matched: boolean;
  rawValue: string;
  kind: ScanResolveKind | string;
  barcode?: BcBarcodeDto | null;
  container?: BcContainerDto | ContainerDetailDto | null;
  expandedBarcodes: BcBarcodeDto[];
  material?: Record<string, unknown> | null;
  location?: Record<string, unknown> | null;
  document?: Record<string, unknown> | null;
}

export interface MaterialOptionItem {
  id: string;
  code: string;
  name: string;
  spec?: string | null;
  controlType: MaterialControlType | string;
  stockUomId: string;
  shelfLifeDays?: number | null;
  inspectMode: string;
  defaultPackageSpecId?: string | null;
  status: number;
}

export interface PackageSpecItem {
  id: string;
  code: string;
  name: string;
  materialId?: string | null;
  qtyPerPack: number;
  uomId: string;
  status: number;
}

export interface UomItem {
  id: string;
  code: string;
  name: string;
  precision: number;
  status: number;
}

export interface ContainerTypeOptionItem {
  id: string;
  code: string;
  name: string;
  kind: string;
  capacityMode: string;
  capacity: number;
  allowNested: boolean;
  status: number;
}

export interface WarehouseOptionItem {
  id: string;
  code: string;
  name: string;
  status: number;
}

export interface LocationOptionItem {
  id: string;
  warehouseId: string;
  code: string;
  name: string;
  status: number;
}

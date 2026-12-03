export type PickListStatus =
  | 'Draft'
  | 'Released'
  | 'Picking'
  | 'Picked'
  | 'Packed'
  | 'Cancelled';

export type WaveStatus =
  | 'Draft'
  | 'Released'
  | 'Picking'
  | 'Completed'
  | 'Cancelled';

export type WaveGroupBy = 'route' | 'carrier' | 'manual';
export type WavePickStrategy = 'merge' | 'split_by_order';

export const PICKING_PERMISSIONS = {
  PickSelect: 'wms:pick:select',
  PickCreate: 'wms:pick:create',
  PickUpdate: 'wms:pick:update',
  PickOther: 'wms:pick:other',
  WaveSelect: 'wms:wave:select',
  WaveCreate: 'wms:wave:create',
  WaveUpdate: 'wms:wave:update',
  WaveOther: 'wms:wave:other',
} as const;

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
  status: PickListStatus | string;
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

export interface PickListQuery {
  page?: number;
  pageSize?: number;
  warehouseId?: string;
  waveId?: string;
  status?: string;
  sourcePage?: string;
  keyword?: string;
}

export interface GeneratePickListRequest {
  sourcePage: string;
  sourceId?: string;
  reservationIds?: string[];
  assigneeUserId?: string;
  autoRelease?: boolean;
  remark?: string;
}

export interface PickableSourceDocDto {
  sourcePage: string;
  sourceId: string;
  sourceNo: string;
  warehouseId?: string | null;
  warehouseName?: string | null;
  partnerId?: string | null;
  partnerName?: string | null;
  carrier?: string | null;
  remainingQty: number;
  lineCount: number;
  createdAt: string;
}

export interface WaveOrderDto {
  id: string;
  waveId: string;
  sourcePage: string;
  sourceId: string;
  sourceNo: string;
  routeCode?: string | null;
  carrier?: string | null;
  totalQty: number;
  status: string;
}

export interface WaveSummaryDto {
  id: string;
  waveNo: string;
  warehouseId: string;
  warehouseCode: string;
  warehouseName: string;
  groupBy: WaveGroupBy | string;
  routeCode?: string | null;
  carrier?: string | null;
  status: WaveStatus | string;
  orderCount: number;
  totalQty: number;
  pickStrategy: WavePickStrategy | string;
  releasedAt?: string | null;
  completedAt?: string | null;
  cancelledAt?: string | null;
  remark?: string | null;
  createdAt: string;
}

export interface WaveDetailDto extends WaveSummaryDto {
  orders: WaveOrderDto[];
  pickLists: PickListSummaryDto[];
}

export interface WaveQuery {
  page?: number;
  pageSize?: number;
  warehouseId?: string;
  status?: string;
  groupBy?: string;
  keyword?: string;
}

export interface WaveSourceOrderInput {
  sourcePage: string;
  sourceId: string;
  routeCode?: string;
  carrier?: string;
}

export interface CreateWaveRequest {
  warehouseId?: string;
  groupBy: WaveGroupBy | string;
  routeCode?: string;
  carrier?: string;
  pickStrategy: WavePickStrategy | string;
  remark?: string;
  orders: WaveSourceOrderInput[];
}

export interface AutoGroupWaveRequest {
  warehouseId: string;
  groupBy: 'route' | 'carrier';
  pickStrategy: WavePickStrategy | string;
  remark?: string;
  orders?: WaveSourceOrderInput[];
}

export interface InventoryAgingBucketDto {
  bucketCode: string;
  label: string;
  itemCount: number;
  onHandQty: number;
  availableQty: number;
  ratioPct: number;
}

export interface InventoryAgingSummaryDto {
  totalOnHand: number;
  totalAvailable: number;
  buckets: InventoryAgingBucketDto[];
}

export interface InventoryAgingItemDto {
  balanceId: string;
  warehouseId: string;
  warehouseCode: string;
  warehouseName: string;
  locationId: string;
  locationCode: string;
  materialId: string;
  materialCode: string;
  materialName: string;
  materialSpec?: string | null;
  uomName?: string | null;
  lotNo: string;
  onHand: number;
  locked: number;
  reserved: number;
  available: number;
  firstInDate: string;
  agingDays: number;
  bucketCode: string;
  bucketLabel: string;
  expireDate?: string | null;
  remainingShelfLifeDays?: number | null;
}

export interface InventoryAgingReportDto {
  asOfDate: string;
  summary: InventoryAgingSummaryDto;
  items: InventoryAgingItemDto[];
  total: number;
  page: number;
  pageSize: number;
}

export interface InventoryAgingQuery {
  warehouseId?: string;
  materialId?: string;
  ageBucket?: string;
  asOfDate?: string;
  keyword?: string;
  page?: number;
  pageSize?: number;
}

export interface InventorySluggishSummaryDto {
  inactiveDays: number;
  totalItemCount: number;
  totalOnHand: number;
  totalAvailable: number;
}

export interface InventorySluggishItemDto {
  balanceId: string;
  warehouseId: string;
  warehouseCode: string;
  warehouseName: string;
  locationId: string;
  locationCode: string;
  materialId: string;
  materialCode: string;
  materialName: string;
  materialSpec?: string | null;
  uomName?: string | null;
  lotNo: string;
  onHand: number;
  available: number;
  firstInDate: string;
  lastOutboundAt?: string | null;
  sluggishDays: number;
}

export interface InventorySluggishReportDto {
  asOfDate: string;
  summary: InventorySluggishSummaryDto;
  items: InventorySluggishItemDto[];
  total: number;
  page: number;
  pageSize: number;
}

export interface InventorySluggishQuery {
  inactiveDays?: number;
  warehouseId?: string;
  materialId?: string;
  asOfDate?: string;
  keyword?: string;
  page?: number;
  pageSize?: number;
}

export interface InventoryInOutBalanceSummaryDto {
  totalOpeningQty: number;
  totalInQty: number;
  totalOutQty: number;
  totalClosingQty: number;
}

export interface InventoryInOutBalanceItemDto {
  warehouseId: string;
  warehouseCode: string;
  warehouseName: string;
  materialId: string;
  materialCode: string;
  materialName: string;
  materialSpec?: string | null;
  uomName?: string | null;
  openingQty: number;
  inQty: number;
  outQty: number;
  closingQty: number;
}

export interface InventoryInOutBalanceReportDto {
  startDate: string;
  endDate: string;
  summary: InventoryInOutBalanceSummaryDto;
  items: InventoryInOutBalanceItemDto[];
  total: number;
  page: number;
  pageSize: number;
}

export interface InventoryInOutBalanceQuery {
  startDate?: string;
  endDate?: string;
  warehouseId?: string;
  materialId?: string;
  includeZero?: boolean;
  keyword?: string;
  page?: number;
  pageSize?: number;
}

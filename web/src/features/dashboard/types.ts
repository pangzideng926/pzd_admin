export interface DashboardTodoItemDto {
  id: string;
  docType: string;
  docTypeName: string;
  docNo: string;
  summary: string;
  statusLabel: string;
  createdAt: string;
  targetPath: string;
}

export interface DashboardTodoCardDto {
  key: string;
  title: string;
  description: string;
  count: number;
  targetPath: string;
  severity: 'normal' | 'warning' | 'danger' | string;
  items: DashboardTodoItemDto[];
}

export interface DashboardLowStockItemDto {
  materialId: string;
  materialCode: string;
  materialName: string;
  spec?: string | null;
  safetyStock: number;
  onHandQty: number;
  availableQty: number;
  shortageQty: number;
  targetPath: string;
}

export interface DashboardExpiringItemDto {
  sourceKind: 'barcode' | 'balance' | string;
  barcodeCode?: string | null;
  materialId: string;
  materialCode: string;
  materialName: string;
  warehouseId: string;
  warehouseName: string;
  locationName?: string | null;
  lotNo: string;
  qty: number;
  expireDate: string;
  daysRemaining: number;
  isExpired: boolean;
  targetPath: string;
}

export interface DashboardOverdueDocItemDto {
  docType: string;
  docTypeName: string;
  docId: string;
  docNo: string;
  dueDate: string;
  overdueDays: number;
  statusLabel: string;
  summary: string;
  targetPath: string;
}

export interface DashboardDailyInOutDto {
  date: string;
  inQty: number;
  outQty: number;
  otherInQty: number;
  otherOutQty: number;
}

export interface DashboardChangeTypeStatDto {
  changeType: string;
  changeTypeName: string;
  direction: string;
  qty: number;
  ratioPercent: number;
  count: number;
}

export interface DashboardWarehouseStatDto {
  warehouseId: string;
  warehouseName: string;
  inQty: number;
  outQty: number;
}

export interface DashboardInventoryReportDto {
  days: number;
  startDate: string;
  endDate: string;
  totalInQty: number;
  totalOutQty: number;
  netQty: number;
  inCount: number;
  outCount: number;
  otherInQty: number;
  otherInRatioPercent: number;
  otherOutQty: number;
  otherOutRatioPercent: number;
  dailySeries: DashboardDailyInOutDto[];
  changeTypeBreakdown: DashboardChangeTypeStatDto[];
  warehouseBreakdown: DashboardWarehouseStatDto[];
}

export interface DashboardOverviewDto {
  generatedAt: string;
  roleNames: string[];
  roleSummary: string;
  expiryWarnDays: number;
  todos: DashboardTodoCardDto[];
  canViewInventoryAlerts: boolean;
  canViewReports: boolean;
  lowStockTotal: number;
  lowStockAlerts: DashboardLowStockItemDto[];
  expiringTotal: number;
  expiredTotal: number;
  expiringAlerts: DashboardExpiringItemDto[];
  overdueDocTotal: number;
  overdueDocAlerts: DashboardOverdueDocItemDto[];
  reports: DashboardInventoryReportDto | null;
}

import type { PageQuery } from '@/shared/api/types';

// ==================== B7-01 完工入库单 ====================

export interface CompletionReceiptQuery extends PageQuery {
  docStatus?: number;
  workOrderId?: string;
  materialId?: string;
  warehouseId?: string;
  lotNo?: string;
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
  overProduceAuthorizedBy?: string;
  overProduceReason?: string;
  fqcInspectionId?: string;
  fqcConclusion?: string;
  remark?: string;
}

export interface UpdateCompletionReceiptRequest {
  warehouseId: string;
  locationId?: string;
  lotNo?: string;
  produceDate?: string;
  expireDate?: string;
  qty: number;
  autoGenerateBarcodes: boolean;
  isOverProduce?: boolean;
  overProduceAuthorizedBy?: string;
  overProduceReason?: string;
  fqcInspectionId?: string;
  fqcConclusion?: string;
  remark?: string;
}

export interface AuditCompletionReceiptRequest {
  fqcInspectionId?: string;
  fqcConclusion?: string;
  fqcPassed?: boolean;
  overProduceAuthorizedBy?: string;
  overProduceReason?: string;
  remark?: string;
}

export interface GeneratedBarcodeInfoDto {
  barcodeId: string;
  code: string;
  kind: string;
  lotNo?: string | null;
  qty: number;
}

export interface CompletionReceiptDto {
  id: string;
  orgId: string;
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
  produceDate?: string | null;
  expireDate?: string | null;
  qty: number;
  autoGenerateBarcodes: boolean;
  generatedBarcodesJson?: string | null;
  generatedBarcodes: GeneratedBarcodeInfoDto[];
  isOverProduce: boolean;
  overProduceAuthorizedBy?: string | null;
  overProduceAuthorizedByName?: string | null;
  overProduceReason?: string | null;
  fqcInspectionId?: string | null;
  fqcConclusion?: string | null;
  backflushTriggered: boolean;
  docStatus: number;
  postingId?: string | null;
  reversedPostingId?: string | null;
  auditedBy?: string | null;
  auditedAt?: string | null;
  remark?: string | null;
  version: number;
  createdAt: string;
  updatedAt: string;
}

// ==================== B7-02 / B7-03 生产谱系追溯与召回 ====================

export interface GenealogyTraceQuery {
  materialId?: string;
  lotNo?: string;
  barcodeCode?: string;
}

export interface GenealogyLinkDto {
  id: string;
  depth: number;
  completionReceiptId: string;
  receiptNo?: string | null;
  workOrderId: string;
  woNo: string;
  parentMaterialId: string;
  parentMaterialCode: string;
  parentMaterialName: string;
  parentLotNo: string;
  parentBarcodeCode?: string | null;
  parentQty: number;
  childMaterialId: string;
  childMaterialCode: string;
  childMaterialName: string;
  childLotNo: string;
  childBarcodeCode?: string | null;
  childQty: number;
  consumptionType: 'issue' | 'backflush' | string;
  consumptionDocNo?: string | null;
  isReversed: boolean;
  linkedAt: string;
}

export interface GenealogyInStockItemDto {
  balanceId: string;
  warehouseId: string;
  warehouseCode: string;
  warehouseName: string;
  locationId: string;
  locationCode: string;
  locationName: string;
  materialId: string;
  materialCode: string;
  materialName: string;
  lotNo: string;
  onHand: number;
  locked: number;
  reserved: number;
  available: number;
}

export interface GenealogyWipWorkOrderDto {
  workOrderId: string;
  woNo: string;
  materialId: string;
  materialCode: string;
  materialName: string;
  status: string;
  planQty: number;
  completedQty: number;
  wipQty: number;
}

export interface GenealogyShippedDeliveryDto {
  deliveryId: string;
  deliveryNo: string;
  deliveryDate?: string | null;
  partnerId?: string | null;
  partnerCode?: string | null;
  partnerName?: string | null;
  materialId: string;
  materialCode: string;
  materialName: string;
  lotNo: string;
  barcodeCode?: string | null;
  qty: number;
  warehouseId?: string | null;
  warehouseName?: string | null;
}

export interface GenealogyPurchaseSourceDto {
  sourceDocType: string;
  headerId: string;
  docNo: string;
  receiptDate?: string | null;
  supplierId?: string | null;
  supplierCode?: string | null;
  supplierName?: string | null;
  materialId: string;
  materialCode: string;
  materialName: string;
  lotNo: string;
  barcodeCode?: string | null;
  qty: number;
}

export interface GenealogyBatchNodeDto {
  materialId: string;
  materialCode: string;
  materialName: string;
  lotNo: string;
  barcodeCode?: string | null;
  depth: number;
}

export interface GenealogyForwardTraceResultDto {
  rootMaterialId?: string | null;
  rootMaterialCode?: string | null;
  rootMaterialName?: string | null;
  rootLotNo?: string | null;
  rootBarcodeCode?: string | null;
  nodes: GenealogyBatchNodeDto[];
  links: GenealogyLinkDto[];
  inStockItems: GenealogyInStockItemDto[];
  wipWorkOrders: GenealogyWipWorkOrderDto[];
  shippedDeliveries: GenealogyShippedDeliveryDto[];
}

export interface GenealogyBackwardTraceResultDto {
  targetMaterialId?: string | null;
  targetMaterialCode?: string | null;
  targetMaterialName?: string | null;
  targetLotNo?: string | null;
  targetBarcodeCode?: string | null;
  nodes: GenealogyBatchNodeDto[];
  links: GenealogyLinkDto[];
  purchaseSources: GenealogyPurchaseSourceDto[];
}

export interface RecallReportDto {
  rootMaterialId?: string | null;
  rootMaterialCode?: string | null;
  rootMaterialName?: string | null;
  rootLotNo?: string | null;
  rootBarcodeCode?: string | null;
  generatedAt: string;
  affectedLotCount: number;
  totalInStockOnHand: number;
  totalInStockLocked: number;
  totalInStockAvailable: number;
  totalWipQty: number;
  totalShippedQty: number;
  affectedNodes: GenealogyBatchNodeDto[];
  links: GenealogyLinkDto[];
  inStockItems: GenealogyInStockItemDto[];
  wipWorkOrders: GenealogyWipWorkOrderDto[];
  shippedDeliveries: GenealogyShippedDeliveryDto[];
}

export interface RecallFreezeRequest {
  materialId?: string;
  lotNo?: string;
  barcodeCode?: string;
  reason?: string;
  idempotencyKey?: string;
}

export interface RecallFreezeItemDto {
  lockId?: string | null;
  balanceId: string;
  warehouseId: string;
  warehouseCode: string;
  warehouseName: string;
  locationId: string;
  locationCode: string;
  materialId: string;
  materialCode: string;
  materialName: string;
  lotNo: string;
  frozenQty: number;
}

export interface RecallFreezeResultDto {
  postingId?: string | null;
  duplicated: boolean;
  frozenCount: number;
  totalFrozenQty: number;
  alreadyLockedQty: number;
  message: string;
  items: RecallFreezeItemDto[];
}

export interface CompletionLocationOptionItem {
  id: string;
  code: string;
  name: string;
  warehouseId: string;
}

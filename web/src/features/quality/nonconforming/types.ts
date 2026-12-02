export type NonconformingStatus = 'pending' | 'disposed' | 'cancelled' | string;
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
  uomId?: string | null;
  uomName?: string | null;
  warehouseId: string;
  warehouseName: string;
  locationId: string;
  locationName: string;
  lotNo: string;
  qty: number;
  freezePostingId: string;
  lockId?: string | null;
  defectDesc?: string | null;
  status: NonconformingStatus;
  disposition?: NonconformingDisposition | null;
  dispositionReason?: string | null;
  resultDocType?: string | null;
  resultDocTypeName?: string | null;
  resultDocId?: string | null;
  resultDocNo?: string | null;
  resultDocPath?: string | null;
  taskId?: string | null;
  reviewedBy?: string | null;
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

export interface NonconformingReviewQuery {
  page: number;
  pageSize: number;
  status?: string;
  disposition?: string;
  keyword?: string;
}

export interface DisposeNonconformingRequest {
  disposition: NonconformingDisposition;
  reason: string;
  targetWarehouseId?: string;
  targetLocationId?: string;
}

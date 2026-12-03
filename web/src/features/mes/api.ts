import { http } from '@/app/http';
import { lowcodeRuntimeApi } from '@/features/lowcode/api';
import type { PagedResult } from '@/shared/api/types';
import type {
  BomExplodeResultDto,
  BomOptionItem,
  BomWhereUsedItemDto,
  CreateWorkOrderFromSalesOrderRequest,
  CreateWorkOrderRequest,
  MaterialOptionItem,
  SalesOrderPushCandidateDto,
  SaveWorkCenterRequest,
  ShiftCalendarDto,
  ShiftCalendarQuery,
  UpdateWorkOrderRequest,
  WarehouseOptionItem,
  WorkCenterDto,
  WorkCenterOptionDto,
  WorkCenterQuery,
  WorkOrderDetailDto,
  WorkOrderKitCheckDto,
  WorkOrderListItemDto,
  WorkOrderQuery,
} from './types';

function readStr(rec: Record<string, unknown>, ...keys: string[]): string {
  for (const key of keys) {
    const val = rec[key];
    if (val !== undefined && val !== null) {
      return String(val);
    }
  }
  return '';
}

function readNum(rec: Record<string, unknown>, ...keys: string[]): number {
  for (const key of keys) {
    const val = rec[key];
    if (typeof val === 'number' && Number.isFinite(val)) return val;
    if (typeof val === 'string' && val.trim() !== '') {
      const n = Number(val);
      if (Number.isFinite(n)) return n;
    }
  }
  return 0;
}

export const mesWorkOrderApi = {
  getPage(query: WorkOrderQuery): Promise<PagedResult<WorkOrderListItemDto>> {
    return http.get<PagedResult<WorkOrderListItemDto>>('/mes/work-orders', {
      params: query,
    });
  },

  getById(id: string): Promise<WorkOrderDetailDto> {
    return http.get<WorkOrderDetailDto>(
      `/mes/work-orders/${encodeURIComponent(id)}`,
    );
  },

  create(payload: CreateWorkOrderRequest): Promise<WorkOrderDetailDto> {
    return http.post<WorkOrderDetailDto>('/mes/work-orders', payload);
  },

  createFromSalesOrder(
    payload: CreateWorkOrderFromSalesOrderRequest,
  ): Promise<WorkOrderDetailDto> {
    return http.post<WorkOrderDetailDto>(
      '/mes/work-orders/from-sales-order',
      payload,
    );
  },

  update(
    id: string,
    payload: UpdateWorkOrderRequest,
  ): Promise<WorkOrderDetailDto> {
    return http.put<WorkOrderDetailDto>(
      `/mes/work-orders/${encodeURIComponent(id)}`,
      payload,
    );
  },

  remove(id: string): Promise<void> {
    return http.delete<void>(`/mes/work-orders/${encodeURIComponent(id)}`);
  },

  release(id: string): Promise<WorkOrderDetailDto> {
    return http.post<WorkOrderDetailDto>(
      `/mes/work-orders/${encodeURIComponent(id)}/release`,
      {},
    );
  },

  pause(id: string): Promise<WorkOrderDetailDto> {
    return http.post<WorkOrderDetailDto>(
      `/mes/work-orders/${encodeURIComponent(id)}/pause`,
      {},
    );
  },

  resume(id: string): Promise<WorkOrderDetailDto> {
    return http.post<WorkOrderDetailDto>(
      `/mes/work-orders/${encodeURIComponent(id)}/resume`,
      {},
    );
  },

  close(id: string): Promise<WorkOrderDetailDto> {
    return http.post<WorkOrderDetailDto>(
      `/mes/work-orders/${encodeURIComponent(id)}/close`,
      {},
    );
  },

  reopen(id: string): Promise<WorkOrderDetailDto> {
    return http.post<WorkOrderDetailDto>(
      `/mes/work-orders/${encodeURIComponent(id)}/reopen`,
      {},
    );
  },

  cancel(id: string): Promise<WorkOrderDetailDto> {
    return http.post<WorkOrderDetailDto>(
      `/mes/work-orders/${encodeURIComponent(id)}/cancel`,
      {},
    );
  },

  kitCheck(id: string, warehouseId?: string): Promise<WorkOrderKitCheckDto> {
    return http.get<WorkOrderKitCheckDto>(
      `/mes/work-orders/${encodeURIComponent(id)}/kit-check`,
      {
        params: warehouseId ? { warehouseId } : undefined,
      },
    );
  },

  getSalesOrderCandidates(
    keyword?: string,
  ): Promise<SalesOrderPushCandidateDto[]> {
    return http.get<SalesOrderPushCandidateDto[]>(
      '/mes/work-orders/sales-order-candidates',
      {
        params: keyword ? { keyword } : undefined,
      },
    );
  },
};

export const mesWorkCenterApi = {
  getPage(query: WorkCenterQuery): Promise<PagedResult<WorkCenterDto>> {
    return http.get<PagedResult<WorkCenterDto>>('/mes/work-centers', {
      params: query,
    });
  },

  getOptions(): Promise<WorkCenterOptionDto[]> {
    return http.get<WorkCenterOptionDto[]>('/mes/work-centers/options');
  },

  create(payload: SaveWorkCenterRequest): Promise<WorkCenterDto> {
    return http.post<WorkCenterDto>('/mes/work-centers', payload);
  },

  update(id: string, payload: SaveWorkCenterRequest): Promise<WorkCenterDto> {
    return http.put<WorkCenterDto>(
      `/mes/work-centers/${encodeURIComponent(id)}`,
      payload,
    );
  },

  remove(id: string): Promise<void> {
    return http.delete<void>(`/mes/work-centers/${encodeURIComponent(id)}`);
  },

  getShifts(query: ShiftCalendarQuery): Promise<PagedResult<ShiftCalendarDto>> {
    return http.get<PagedResult<ShiftCalendarDto>>('/mes/shifts', {
      params: query,
    });
  },
};

export const mesBomApi = {
  explode(
    bomId: string,
    qty = 1,
    asOfDate?: string,
  ): Promise<BomExplodeResultDto> {
    return http.get<BomExplodeResultDto>(
      `/mes/bom/${encodeURIComponent(bomId)}/explode`,
      {
        params: {
          qty,
          ...(asOfDate ? { asOfDate } : {}),
        },
      },
    );
  },

  whereUsed(
    materialId: string,
    includeSubstitutes = true,
  ): Promise<BomWhereUsedItemDto[]> {
    return http.get<BomWhereUsedItemDto[]>('/mes/bom/where-used', {
      params: { materialId, includeSubstitutes },
    });
  },
};

export const mesMasterDataApi = {
  async listMaterials(keyword?: string): Promise<MaterialOptionItem[]> {
    const res = await lowcodeRuntimeApi.page('md_material', {
      page: 1,
      pageSize: 200,
      ...(keyword?.trim() ? { keyword: keyword.trim() } : {}),
    });
    return (res.items ?? []).map((r) => ({
      id: readStr(r, 'id'),
      code: readStr(r, 'code'),
      name: readStr(r, 'name'),
      stockUomId: readStr(r, 'stock_uom_id', 'stockUomId') || undefined,
    }));
  },

  async listWarehouses(): Promise<WarehouseOptionItem[]> {
    const res = await lowcodeRuntimeApi.page('md_warehouse', {
      page: 1,
      pageSize: 200,
    });
    return (res.items ?? []).map((r) => ({
      id: readStr(r, 'id'),
      code: readStr(r, 'code'),
      name: readStr(r, 'name'),
      type: readStr(r, 'type') || undefined,
    }));
  },

  async listBoms(keyword?: string): Promise<BomOptionItem[]> {
    const res = await lowcodeRuntimeApi.page('md_bom', {
      page: 1,
      pageSize: 200,
      ...(keyword?.trim() ? { keyword: keyword.trim() } : {}),
    });
    return (res.items ?? []).map((r) => ({
      id: readStr(r, 'id'),
      parentMaterialId: readStr(r, 'parent_material_id', 'parentMaterialId'),
      bomVersion: readStr(r, 'bom_version', 'bomVersion'),
      docStatus: readNum(r, 'doc_status', 'docStatus'),
      status: readNum(r, 'status'),
    }));
  },
};

import { http } from '@/app/http';
import { barcodeMasterDataApi } from '@/features/barcode/api';
import type {
  InventoryAgingQuery,
  InventoryAgingReportDto,
  InventoryInOutBalanceQuery,
  InventoryInOutBalanceReportDto,
  InventorySluggishQuery,
  InventorySluggishReportDto,
} from './types';

export const INVENTORY_REPORT_PERMISSIONS = {
  Select: 'inv:report:select',
  Export: 'inv:report:export',
} as const;

export const inventoryReportsApi = {
  getAging(query?: InventoryAgingQuery): Promise<InventoryAgingReportDto> {
    return http.get<InventoryAgingReportDto>('/inventory/reports/aging', {
      params: query,
    });
  },

  exportAging(query?: Omit<InventoryAgingQuery, 'page' | 'pageSize'>): Promise<Blob> {
    return http.get<Blob>('/inventory/reports/aging/export', {
      params: query,
      responseType: 'blob',
    });
  },

  getSluggish(query?: InventorySluggishQuery): Promise<InventorySluggishReportDto> {
    return http.get<InventorySluggishReportDto>('/inventory/reports/sluggish', {
      params: query,
    });
  },

  exportSluggish(
    query?: Omit<InventorySluggishQuery, 'page' | 'pageSize'>,
  ): Promise<Blob> {
    return http.get<Blob>('/inventory/reports/sluggish/export', {
      params: query,
      responseType: 'blob',
    });
  },

  getInOutBalance(
    query?: InventoryInOutBalanceQuery,
  ): Promise<InventoryInOutBalanceReportDto> {
    return http.get<InventoryInOutBalanceReportDto>(
      '/inventory/reports/in-out-balance',
      {
        params: query,
      },
    );
  },

  exportInOutBalance(
    query?: Omit<InventoryInOutBalanceQuery, 'page' | 'pageSize'>,
  ): Promise<Blob> {
    return http.get<Blob>('/inventory/reports/in-out-balance/export', {
      params: query,
      responseType: 'blob',
    });
  },
};

export const inventoryReportMasterDataApi = {
  listMaterials: barcodeMasterDataApi.listMaterials,
  listWarehouses: barcodeMasterDataApi.listWarehouses,
};

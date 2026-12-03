import { http } from '@/app/http';
import type { PagedResult } from '@/shared/api/types';
import type {
  AutoGroupWaveRequest,
  CreateWaveRequest,
  GeneratePickListRequest,
  PickListDetailDto,
  PickListQuery,
  PickListSummaryDto,
  PickShortageDto,
  PickableSourceDocDto,
  WaveDetailDto,
  WaveQuery,
  WaveSummaryDto,
} from './types';

export const pickingApi = {
  list(query?: PickListQuery): Promise<PagedResult<PickListSummaryDto>> {
    return http.get<PagedResult<PickListSummaryDto>>('/wms/pick-lists', {
      params: query,
    });
  },

  getById(id: string): Promise<PickListDetailDto> {
    return http.get<PickListDetailDto>(`/wms/pick-lists/${encodeURIComponent(id)}`);
  },

  listSources(params?: {
    sourcePage?: string;
    warehouseId?: string;
    keyword?: string;
  }): Promise<PickableSourceDocDto[]> {
    return http.get<PickableSourceDocDto[]>('/wms/pick-lists/sources', { params });
  },

  listShortages(pickListId?: string): Promise<PickShortageDto[]> {
    return http.get<PickShortageDto[]>('/wms/pick-lists/shortages', {
      params: pickListId ? { pickListId } : undefined,
    });
  },

  generate(payload: GeneratePickListRequest): Promise<PickListDetailDto> {
    return http.post<PickListDetailDto>('/wms/pick-lists/generate', payload);
  },

  release(
    id: string,
    payload?: { assigneeUserId?: string; remark?: string },
  ): Promise<PickListDetailDto> {
    return http.post<PickListDetailDto>(
      `/wms/pick-lists/${encodeURIComponent(id)}/release`,
      payload ?? {},
    );
  },

  cancel(id: string, payload?: { reason?: string }): Promise<PickListDetailDto> {
    return http.post<PickListDetailDto>(
      `/wms/pick-lists/${encodeURIComponent(id)}/cancel`,
      payload ?? {},
    );
  },

  pickLine(
    id: string,
    payload: {
      lineId: string;
      qty: number;
      locationId?: string;
      locationCode?: string;
      materialId?: string;
      barcodeCode?: string;
      lotNo?: string;
    },
  ): Promise<PickListDetailDto> {
    return http.post<PickListDetailDto>(
      `/wms/pick-lists/${encodeURIComponent(id)}/pick-line`,
      payload,
    );
  },

  reportShortage(
    id: string,
    payload: {
      lineId: string;
      shortQty: number;
      reason: string;
      createTask?: boolean;
    },
  ): Promise<PickListDetailDto> {
    return http.post<PickListDetailDto>(
      `/wms/pick-lists/${encodeURIComponent(id)}/shortage`,
      payload,
    );
  },

  pack(
    id: string,
    payload: {
      packageNo?: string;
      carrier?: string;
      trackingNo?: string;
      weightKg?: number;
      boxCount: number;
      remark?: string;
    },
  ): Promise<PickListDetailDto> {
    return http.post<PickListDetailDto>(
      `/wms/pick-lists/${encodeURIComponent(id)}/pack`,
      payload,
    );
  },
};

export const wavesApi = {
  list(query?: WaveQuery): Promise<PagedResult<WaveSummaryDto>> {
    return http.get<PagedResult<WaveSummaryDto>>('/wms/waves', { params: query });
  },

  getById(id: string): Promise<WaveDetailDto> {
    return http.get<WaveDetailDto>(`/wms/waves/${encodeURIComponent(id)}`);
  },

  create(payload: CreateWaveRequest): Promise<WaveDetailDto> {
    return http.post<WaveDetailDto>('/wms/waves', payload);
  },

  autoGroup(payload: AutoGroupWaveRequest): Promise<WaveDetailDto[]> {
    return http.post<WaveDetailDto[]>('/wms/waves/auto-group', payload);
  },

  release(
    id: string,
    payload?: { pickStrategy?: string; assigneeUserId?: string },
  ): Promise<WaveDetailDto> {
    return http.post<WaveDetailDto>(
      `/wms/waves/${encodeURIComponent(id)}/release`,
      payload ?? {},
    );
  },

  split(
    id: string,
    payload: { orderIds: string[]; remark?: string },
  ): Promise<WaveDetailDto> {
    return http.post<WaveDetailDto>(
      `/wms/waves/${encodeURIComponent(id)}/split`,
      payload,
    );
  },

  rollback(
    id: string,
    payload?: { targetStatus?: 'Draft' | 'Cancelled'; reason?: string },
  ): Promise<WaveDetailDto> {
    return http.post<WaveDetailDto>(
      `/wms/waves/${encodeURIComponent(id)}/rollback`,
      payload ?? {},
    );
  },

  cancel(id: string, payload?: { reason?: string }): Promise<WaveDetailDto> {
    return http.post<WaveDetailDto>(
      `/wms/waves/${encodeURIComponent(id)}/cancel`,
      payload ?? {},
    );
  },
};

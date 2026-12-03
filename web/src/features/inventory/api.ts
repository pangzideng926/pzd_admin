import { dictApi, http } from '@/app/http';
import { barcodeMasterDataApi } from '@/features/barcode/api';
import type { DictDataDto, PagedResult } from '@/shared/api/types';
import type {
  InvBalanceDrilldownDto,
  InvBalanceDto,
  InvBalanceQuery,
  InvCheckQuery,
  InvCheckResultDto,
  InvCheckRunSummaryDto,
  InvFifoViolationDto,
  InvFifoViolationQuery,
  InvLedgerDto,
  InvLedgerQuery,
  InvLockCreateRequest,
  InvLockDto,
  InvLockQuery,
  InvLockUnlockRequest,
  InvReservationDto,
  InvReservationExpireResultDto,
  InvReservationQuery,
  InvReservationReleaseRequest,
  InvTraceQuery,
  InvTraceResultDto,
} from './types';

export const inventoryApi = {
  listBalances(query?: InvBalanceQuery): Promise<PagedResult<InvBalanceDto>> {
    return http.get<PagedResult<InvBalanceDto>>('/inventory/balances', {
      params: query,
    });
  },

  getBalanceDrilldown(id: string): Promise<InvBalanceDrilldownDto> {
    return http.get<InvBalanceDrilldownDto>(
      `/inventory/balances/${encodeURIComponent(id)}/drilldown`,
    );
  },

  listLedger(query?: InvLedgerQuery): Promise<PagedResult<InvLedgerDto>> {
    return http.get<PagedResult<InvLedgerDto>>('/inventory/ledger', {
      params: query,
    });
  },

  listLocks(query?: InvLockQuery): Promise<PagedResult<InvLockDto>> {
    return http.get<PagedResult<InvLockDto>>('/inventory/locks', {
      params: query,
    });
  },

  createLock(payload: InvLockCreateRequest): Promise<InvLockDto> {
    return http.post<InvLockDto>('/inventory/locks', payload, {
      headers: { 'Idempotency-Key': payload.idempotencyKey },
    });
  },

  unlock(id: string, payload: InvLockUnlockRequest): Promise<InvLockDto> {
    return http.post<InvLockDto>(
      `/inventory/locks/${encodeURIComponent(id)}/unlock`,
      payload,
      {
        headers: { 'Idempotency-Key': payload.idempotencyKey },
      },
    );
  },

  listFifoViolations(
    query?: InvFifoViolationQuery,
  ): Promise<PagedResult<InvFifoViolationDto>> {
    return http.get<PagedResult<InvFifoViolationDto>>(
      '/inventory/fifo/violations',
      {
        params: query,
      },
    );
  },

  exportFifoViolations(
    query?: Omit<InvFifoViolationQuery, 'page' | 'pageSize'>,
  ): Promise<Blob> {
    return http.get<Blob>('/inventory/fifo/violations/export', {
      params: query,
      responseType: 'blob',
    });
  },

  listChecks(query?: InvCheckQuery): Promise<PagedResult<InvCheckResultDto>> {
    return http.get<PagedResult<InvCheckResultDto>>('/inventory/checks', {
      params: query,
    });
  },

  runChecks(): Promise<InvCheckRunSummaryDto> {
    return http.post<InvCheckRunSummaryDto>('/inventory/checks/run', {});
  },

  trace(query: InvTraceQuery): Promise<InvTraceResultDto> {
    return http.get<InvTraceResultDto>('/inventory/trace', {
      params: query,
    });
  },

  listReservations(
    query?: InvReservationQuery,
  ): Promise<PagedResult<InvReservationDto>> {
    return http.get<PagedResult<InvReservationDto>>('/inventory/reservations', {
      params: query,
    });
  },

  releaseReservation(
    id: string,
    payload?: InvReservationReleaseRequest,
  ): Promise<InvReservationDto> {
    return http.post<InvReservationDto>(
      `/inventory/reservations/${encodeURIComponent(id)}/release`,
      payload ?? {},
    );
  },

  expireReservations(): Promise<InvReservationExpireResultDto> {
    return http.post<InvReservationExpireResultDto>(
      '/inventory/reservations/expire',
      {},
    );
  },
};

export const inventoryMasterDataApi = {
  listMaterials: barcodeMasterDataApi.listMaterials,
  listWarehouses: barcodeMasterDataApi.listWarehouses,
  listLocations: barcodeMasterDataApi.listLocations,
  listPublishedPages: barcodeMasterDataApi.listPublishedPages,
  async listChangeTypes(): Promise<DictDataDto[]> {
    try {
      return await dictApi.itemsByCode('inv_change_type');
    } catch {
      return [];
    }
  },
};

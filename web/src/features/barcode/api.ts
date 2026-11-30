import { http } from '@/app/http';
import { lowcodePagesApi, lowcodeRuntimeApi } from '@/features/lowcode/api';
import type { PagedResult } from '@/shared/api/types';
import type { PageDto } from '@/shared/lowcode';
import type {
  BarcodeBatchPageQuery,
  BarcodeBatchPrintRecordRequest,
  BarcodeDetailDto,
  BarcodeGenerateRequest,
  BarcodeGenerateResultDto,
  BarcodeMergeRequest,
  BarcodeOperationResultDto,
  BarcodePageQuery,
  BarcodeReplaceRequest,
  BarcodeReprintRequest,
  BarcodeSplitRequest,
  BarcodeVoidRequest,
  BcBarcodeDto,
  BcContainerDto,
  BcGenerateBatchDto,
  ContainerDetailDto,
  ContainerGenerateRequest,
  ContainerPackRequest,
  ContainerPageQuery,
  ContainerTransferRequest,
  ContainerTransferResultDto,
  ContainerTypeOptionItem,
  ContainerUnpackRequest,
  LocationOptionItem,
  MaterialOptionItem,
  PackageSpecItem,
  ScanResolveResultDto,
  UomItem,
  WarehouseOptionItem,
} from './types';
import {
  normalizeContainerTypeRecord,
  normalizeLocationRecord,
  normalizeMaterialRecord,
  normalizePackageSpecRecord,
  normalizeUomRecord,
  normalizeWarehouseRecord,
} from './utils';

export const barcodeApi = {
  generate(
    payload: BarcodeGenerateRequest,
    idempotencyKey?: string,
  ): Promise<BarcodeGenerateResultDto> {
    return http.post<BarcodeGenerateResultDto>('/barcodes/generate', payload, {
      headers: idempotencyKey
        ? { 'Idempotency-Key': idempotencyKey }
        : undefined,
    });
  },

  batches(
    query?: BarcodeBatchPageQuery,
  ): Promise<PagedResult<BcGenerateBatchDto>> {
    return http.get<PagedResult<BcGenerateBatchDto>>('/barcodes/batches', {
      params: query,
    });
  },

  page(query?: BarcodePageQuery): Promise<PagedResult<BcBarcodeDto>> {
    return http.get<PagedResult<BcBarcodeDto>>('/barcodes', {
      params: query,
    });
  },

  detail(code: string): Promise<BarcodeDetailDto> {
    return http.get<BarcodeDetailDto>(
      `/barcodes/${encodeURIComponent(code)}`,
    );
  },

  recordPrint(payload: BarcodeBatchPrintRecordRequest): Promise<void> {
    return http.post<void>('/barcodes/print-record', payload);
  },

  reprint(
    code: string,
    payload: BarcodeReprintRequest,
  ): Promise<BarcodeOperationResultDto> {
    return http.post<BarcodeOperationResultDto>(
      `/barcodes/${encodeURIComponent(code)}/actions/reprint`,
      payload,
    );
  },

  void(
    code: string,
    payload: BarcodeVoidRequest,
  ): Promise<BarcodeOperationResultDto> {
    return http.post<BarcodeOperationResultDto>(
      `/barcodes/${encodeURIComponent(code)}/actions/void`,
      payload,
    );
  },

  split(
    code: string,
    payload: BarcodeSplitRequest,
  ): Promise<BarcodeOperationResultDto> {
    return http.post<BarcodeOperationResultDto>(
      `/barcodes/${encodeURIComponent(code)}/actions/split`,
      payload,
    );
  },

  merge(
    primaryCode: string,
    payload: BarcodeMergeRequest,
  ): Promise<BarcodeOperationResultDto> {
    return http.post<BarcodeOperationResultDto>(
      `/barcodes/${encodeURIComponent(primaryCode)}/actions/merge`,
      payload,
    );
  },

  replace(
    code: string,
    payload: BarcodeReplaceRequest,
  ): Promise<BarcodeOperationResultDto> {
    return http.post<BarcodeOperationResultDto>(
      `/barcodes/${encodeURIComponent(code)}/actions/replace`,
      payload,
    );
  },
};

export const containerApi = {
  page(query?: ContainerPageQuery): Promise<PagedResult<BcContainerDto>> {
    return http.get<PagedResult<BcContainerDto>>('/containers', {
      params: query,
    });
  },

  detail(code: string): Promise<ContainerDetailDto> {
    return http.get<ContainerDetailDto>(
      `/containers/${encodeURIComponent(code)}`,
    );
  },

  generate(payload: ContainerGenerateRequest): Promise<BcContainerDto[]> {
    return http.post<BcContainerDto[]>('/containers/generate', payload);
  },

  pack(
    code: string,
    payload: ContainerPackRequest,
  ): Promise<ContainerDetailDto> {
    return http.post<ContainerDetailDto>(
      `/containers/${encodeURIComponent(code)}/pack`,
      payload,
    );
  },

  unpack(
    code: string,
    payload: ContainerUnpackRequest,
  ): Promise<ContainerDetailDto> {
    return http.post<ContainerDetailDto>(
      `/containers/${encodeURIComponent(code)}/unpack`,
      payload,
    );
  },

  transfer(
    code: string,
    payload: ContainerTransferRequest,
  ): Promise<ContainerTransferResultDto> {
    return http.post<ContainerTransferResultDto>(
      `/containers/${encodeURIComponent(code)}/transfer`,
      payload,
    );
  },
};

export const scanApi = {
  resolve(value: string): Promise<ScanResolveResultDto> {
    return http.get<ScanResolveResultDto>(
      `/scan/${encodeURIComponent(value.trim())}`,
    );
  },
};

export const barcodeMasterDataApi = {
  async listMaterials(keyword?: string): Promise<MaterialOptionItem[]> {
    const res = await lowcodeRuntimeApi.page('md_material', {
      page: 1,
      pageSize: 200,
      ...(keyword?.trim() ? { keyword: keyword.trim() } : {}),
    });
    return (res.items ?? []).map(normalizeMaterialRecord);
  },

  async listPackageSpecs(): Promise<PackageSpecItem[]> {
    const res = await lowcodeRuntimeApi.page('md_package_spec', {
      page: 1,
      pageSize: 200,
    });
    return (res.items ?? []).map(normalizePackageSpecRecord);
  },

  async listUoms(): Promise<UomItem[]> {
    const res = await lowcodeRuntimeApi.page('md_uom', {
      page: 1,
      pageSize: 200,
    });
    return (res.items ?? []).map(normalizeUomRecord);
  },

  async listContainerTypes(): Promise<ContainerTypeOptionItem[]> {
    const res = await lowcodeRuntimeApi.page('md_container_type', {
      page: 1,
      pageSize: 200,
    });
    return (res.items ?? []).map(normalizeContainerTypeRecord);
  },

  async listWarehouses(): Promise<WarehouseOptionItem[]> {
    const res = await lowcodeRuntimeApi.page('md_warehouse', {
      page: 1,
      pageSize: 200,
    });
    return (res.items ?? []).map(normalizeWarehouseRecord);
  },

  async listLocations(): Promise<LocationOptionItem[]> {
    const res = await lowcodeRuntimeApi.page('md_location', {
      page: 1,
      pageSize: 500,
    });
    return (res.items ?? []).map(normalizeLocationRecord);
  },

  async listPublishedPages(): Promise<PageDto[]> {
    try {
      return await lowcodePagesApi.all(1);
    } catch {
      return [];
    }
  },
};

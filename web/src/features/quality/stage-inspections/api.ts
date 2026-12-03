import { http } from '@/app/http';
import { barcodeMasterDataApi } from '@/features/barcode/api';
import { lowcodeRuntimeApi } from '@/features/lowcode/api';
import type { PagedResult } from '@/shared/api/types';
import type {
  CreateStageInspectionRequest,
  JudgeStageInspectionRequest,
  ReleaseWipFreezeRequest,
  StageDeliveryOption,
  StageInspectionDto,
  StageInspectionPageQuery,
  StageInspectionPreviewDto,
  StageInspectionPreviewRequest,
  StageWorkOrderOption,
} from './types';

export const stageInspectionsApi = {
  getPage(
    query?: StageInspectionPageQuery,
  ): Promise<PagedResult<StageInspectionDto>> {
    return http.get<PagedResult<StageInspectionDto>>('/qms/stage-inspections', {
      params: query,
    });
  },

  getById(id: string): Promise<StageInspectionDto> {
    return http.get<StageInspectionDto>(
      `/qms/stage-inspections/${encodeURIComponent(id)}`,
    );
  },

  previewSampling(
    payload: StageInspectionPreviewRequest,
  ): Promise<StageInspectionPreviewDto> {
    return http.post<StageInspectionPreviewDto>(
      '/qms/stage-inspections/preview-sampling',
      payload,
    );
  },

  create(payload: CreateStageInspectionRequest): Promise<StageInspectionDto> {
    return http.post<StageInspectionDto>('/qms/stage-inspections', payload);
  },

  judge(
    id: string,
    payload: JudgeStageInspectionRequest,
  ): Promise<StageInspectionDto> {
    return http.post<StageInspectionDto>(
      `/qms/stage-inspections/${encodeURIComponent(id)}/judge`,
      payload,
    );
  },

  releaseWipFreeze(
    id: string,
    payload: ReleaseWipFreezeRequest,
  ): Promise<StageInspectionDto> {
    return http.post<StageInspectionDto>(
      `/qms/stage-inspections/${encodeURIComponent(id)}/release-wip-freeze`,
      payload,
    );
  },

  remove(id: string): Promise<void> {
    return http.delete<void>(
      `/qms/stage-inspections/${encodeURIComponent(id)}`,
    );
  },
};

export const stageInspectionMasterDataApi = {
  listMaterials: barcodeMasterDataApi.listMaterials,

  async listPartners(): Promise<
    Array<{ id: string; code: string; name: string }>
  > {
    try {
      const res = await lowcodeRuntimeApi.page('md_partner', {
        page: 1,
        pageSize: 200,
      });
      return (res.items ?? []).map((row) => ({
        id: String(row.id ?? ''),
        code: String(row.code ?? ''),
        name: String(row.name ?? ''),
      }));
    } catch {
      return [];
    }
  },

  async listWorkOrders(): Promise<StageWorkOrderOption[]> {
    try {
      const res = await http.get<PagedResult<StageWorkOrderOption>>(
        '/mes/work-orders',
        { params: { page: 1, pageSize: 100 } },
      );
      return res.items ?? [];
    } catch {
      return [];
    }
  },

  async listDeliveries(): Promise<StageDeliveryOption[]> {
    try {
      const res = await lowcodeRuntimeApi.page('sal_delivery', {
        page: 1,
        pageSize: 100,
      });
      return (res.items ?? []).map((row) => {
        const pid = row.partner_id ?? row.partnerId;
        return {
          id: String(row.id ?? ''),
          docNo: String(row.doc_no ?? row.docNo ?? row.id ?? ''),
          partnerId: pid ? String(pid) : null,
        };
      });
    } catch {
      return [];
    }
  },
};

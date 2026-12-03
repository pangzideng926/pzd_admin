import { http } from '@/app/http';
import { barcodeMasterDataApi } from '@/features/barcode/api';
import { lowcodeRuntimeApi } from '@/features/lowcode/runtime/api';
import type { PagedResult, UserDto } from '@/shared/api/types';
import type {
  AdvanceCapaStageRequest,
  CalculateSupplierQualityRequest,
  CapaActionDto,
  CapaDto,
  CapaOverdueScanResult,
  CapaQuery,
  CompleteCapaActionRequest,
  CreateCapaActionRequest,
  CreateCapaRequest,
  CreateNcFromSourceRequest,
  CreateNcRequest,
  DisposeNcRequest,
  EscalateNcToCapaRequest,
  NcDto,
  NcQuery,
  PartnerOptionItem,
  QualityParetoDto,
  QualityReportQuery,
  QualityReportSummaryDto,
  QualityTrendDto,
  SupplierQualityDto,
  SupplierQualityQuery,
  SupplierSuspensionStatusDto,
  ToggleSupplierSuspensionRequest,
  UpdateCapaRequest,
} from './types';

export const qmsClosedLoopApi = {
  // B8-01 质量异常单 NC
  getNcPage(query?: NcQuery): Promise<PagedResult<NcDto>> {
    return http.get<PagedResult<NcDto>>('/qms/nc', { params: query });
  },

  getNcById(id: string): Promise<NcDto> {
    return http.get<NcDto>(`/qms/nc/${encodeURIComponent(id)}`);
  },

  createNc(payload: CreateNcRequest): Promise<NcDto> {
    return http.post<NcDto>('/qms/nc', payload);
  },

  createNcFromSource(payload: CreateNcFromSourceRequest): Promise<NcDto> {
    return http.post<NcDto>('/qms/nc/from-source', payload);
  },

  disposeNc(id: string, payload: DisposeNcRequest): Promise<NcDto> {
    return http.post<NcDto>(`/qms/nc/${encodeURIComponent(id)}/dispose`, payload);
  },

  closeNc(id: string, remark?: string): Promise<NcDto> {
    return http.post<NcDto>(`/qms/nc/${encodeURIComponent(id)}/close`, {
      remark,
    });
  },

  freezeNcInventory(id: string): Promise<NcDto> {
    return http.post<NcDto>(`/qms/nc/${encodeURIComponent(id)}/freeze`, {});
  },

  escalateNcToCapa(
    id: string,
    payload?: EscalateNcToCapaRequest,
  ): Promise<CapaDto> {
    return http.post<CapaDto>(
      `/qms/nc/${encodeURIComponent(id)}/escalate-capa`,
      payload ?? {},
    );
  },

  // B8-02 CAPA / 8D
  getCapaPage(query?: CapaQuery): Promise<PagedResult<CapaDto>> {
    return http.get<PagedResult<CapaDto>>('/qms/capa', { params: query });
  },

  getCapaById(id: string): Promise<CapaDto> {
    return http.get<CapaDto>(`/qms/capa/${encodeURIComponent(id)}`);
  },

  createCapa(payload: CreateCapaRequest): Promise<CapaDto> {
    return http.post<CapaDto>('/qms/capa', payload);
  },

  updateCapa(id: string, payload: UpdateCapaRequest): Promise<CapaDto> {
    return http.put<CapaDto>(`/qms/capa/${encodeURIComponent(id)}`, payload);
  },

  startCapaInvestigation(
    id: string,
    payload?: AdvanceCapaStageRequest,
  ): Promise<CapaDto> {
    return http.post<CapaDto>(
      `/qms/capa/${encodeURIComponent(id)}/investigate`,
      payload ?? {},
    );
  },

  startCapaActioning(
    id: string,
    payload?: AdvanceCapaStageRequest,
  ): Promise<CapaDto> {
    return http.post<CapaDto>(
      `/qms/capa/${encodeURIComponent(id)}/start-action`,
      payload ?? {},
    );
  },

  submitCapaVerification(
    id: string,
    payload?: AdvanceCapaStageRequest,
  ): Promise<CapaDto> {
    return http.post<CapaDto>(
      `/qms/capa/${encodeURIComponent(id)}/submit-verify`,
      payload ?? {},
    );
  },

  closeCapa(id: string, payload?: AdvanceCapaStageRequest): Promise<CapaDto> {
    return http.post<CapaDto>(
      `/qms/capa/${encodeURIComponent(id)}/close`,
      payload ?? {},
    );
  },

  addCapaAction(
    capaId: string,
    payload: CreateCapaActionRequest,
  ): Promise<CapaActionDto> {
    return http.post<CapaActionDto>(
      `/qms/capa/${encodeURIComponent(capaId)}/actions`,
      payload,
    );
  },

  completeCapaAction(
    capaId: string,
    actionId: string,
    payload?: CompleteCapaActionRequest,
  ): Promise<CapaActionDto> {
    return http.post<CapaActionDto>(
      `/qms/capa/${encodeURIComponent(capaId)}/actions/${encodeURIComponent(actionId)}/complete`,
      payload ?? {},
    );
  },

  verifyCapaAction(
    capaId: string,
    actionId: string,
    payload?: CompleteCapaActionRequest,
  ): Promise<CapaActionDto> {
    return http.post<CapaActionDto>(
      `/qms/capa/${encodeURIComponent(capaId)}/actions/${encodeURIComponent(actionId)}/verify`,
      payload ?? {},
    );
  },

  scanCapaOverdue(): Promise<CapaOverdueScanResult> {
    return http.post<CapaOverdueScanResult>('/qms/capa/scan-overdue', {});
  },

  // B8-03 供应商质量绩效与预警
  getSupplierQualityPage(
    query?: SupplierQualityQuery,
  ): Promise<PagedResult<SupplierQualityDto>> {
    return http.get<PagedResult<SupplierQualityDto>>('/qms/supplier-quality', {
      params: query,
    });
  },

  calculateSupplierQuality(
    payload: CalculateSupplierQualityRequest,
  ): Promise<SupplierQualityDto[]> {
    return http.post<SupplierQualityDto[]>(
      '/qms/supplier-quality/calculate',
      payload,
    );
  },

  toggleSupplierSuspension(
    id: string,
    payload: ToggleSupplierSuspensionRequest,
  ): Promise<SupplierQualityDto> {
    return http.post<SupplierQualityDto>(
      `/qms/supplier-quality/${encodeURIComponent(id)}/toggle-suspension`,
      payload,
    );
  },

  getPartnerSuspensionStatus(
    partnerId: string,
  ): Promise<SupplierSuspensionStatusDto> {
    return http.get<SupplierSuspensionStatusDto>(
      `/qms/supplier-quality/partners/${encodeURIComponent(partnerId)}/suspended`,
    );
  },

  // B8-04 质量统计报表
  getReportSummary(
    query?: QualityReportQuery,
  ): Promise<QualityReportSummaryDto> {
    return http.get<QualityReportSummaryDto>('/qms/reports/summary', {
      params: query,
    });
  },

  getReportPareto(query?: QualityReportQuery): Promise<QualityParetoDto> {
    return http.get<QualityParetoDto>('/qms/reports/pareto', {
      params: query,
    });
  },

  getReportTrend(query?: QualityReportQuery): Promise<QualityTrendDto> {
    return http.get<QualityTrendDto>('/qms/reports/trend', {
      params: query,
    });
  },
};

export const qmsClosedLoopMasterDataApi = {
  listMaterials: barcodeMasterDataApi.listMaterials,
  listWarehouses: barcodeMasterDataApi.listWarehouses,
  listLocations: barcodeMasterDataApi.listLocations,

  async listPartners(): Promise<PartnerOptionItem[]> {
    try {
      const res = await lowcodeRuntimeApi.page('md_partner', {
        page: 1,
        pageSize: 200,
      });
      return (res.items ?? []).map((row) => ({
        id: String(row.id ?? ''),
        code: String(row.code ?? ''),
        name: String(row.name ?? ''),
        isSupplier: Boolean(row.is_supplier ?? row.isSupplier),
        isCustomer: Boolean(row.is_customer ?? row.isCustomer),
      }));
    } catch {
      return [];
    }
  },

  async listUsers(): Promise<UserDto[]> {
    try {
      const res = await http.get<PagedResult<UserDto>>('/users', {
        params: { page: 1, pageSize: 200 },
      });
      return res.items ?? [];
    } catch {
      return [];
    }
  },
};

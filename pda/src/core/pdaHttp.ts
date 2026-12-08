import { ApiClientError, createHttpClient } from '@shared/api/client';
import { createAuthApi } from '@shared/api/endpoints';
import type { LoginRequest, TokenPair } from '@shared/api/types';
import { usePdaAuthStore } from './pdaAuthStore';
import { buildLoginRedirectUrl } from './pdaRedirect';
import type {
  BarcodeDetailDto,
  BarcodeGenerateResultDto,
  BarcodeOperationResultDto,
  ContainerDetailDto,
  InvBalanceDto,
  LookupLocationDto,
  LookupMaterialDto,
  LookupWarehouseDto,
  PagedResponse,
  PdaAuditStocktakeDiffRequest,
  PdaAvailableLotDto,
  PdaBindInStockBarcodeRequest,
  PdaBootstrapDto,
  PdaCommandResponseDto,
  PdaDocLineDto,
  PdaDocumentActionRequest,
  PdaDocumentDetailDto,
  PdaDocumentDetailWireDto,
  PdaDocumentLineDetailWireDto,
  PdaDocumentSubmitRequest,
  PdaIqcInspectRequest,
  PdaMeResponse,
  PdaPickLineRequest,
  PdaPickPackRequest,
  PdaPickShortageRequest,
  PdaPutawayConfirmRequest,
  PdaPutawayRecommendRequest,
  PdaReplenishExecuteRequest,
  PdaRequestStatusDto,
  PdaScanCheckResultDto,
  PdaScanRequest,
  PdaStocktakeCountRequest,
  PdaStocktakeCountResultDto,
  PdaTodoDocDto,
  PickListDetailDto,
  PickListSummaryDto,
  ConfirmPutawayResultDto,
  PutawayRecommendResultDto,
  ReplenishTaskDto,
} from './pdaTypes';

let navigateToLogin: ((loginUrl: string) => void) | null = null;

export function registerPdaHttpHandlers(handlers: {
  onLoginRedirect?: (loginUrl: string) => void;
}) {
  if (handlers.onLoginRedirect) {
    navigateToLogin = handlers.onLoginRedirect;
  }
}

export const pdaHttpClient = createHttpClient({
  baseURL: import.meta.env.VITE_API_BASE_URL || '/api/v1',
  timeout: 15000,
  getAccessToken: () => usePdaAuthStore.getState().accessToken,
  getRefreshToken: () => usePdaAuthStore.getState().refreshToken,
  getTenantId: () => usePdaAuthStore.getState().activeTenantId,
  onTokensRefreshed: (tokens) => {
    usePdaAuthStore.getState().setTokens(tokens);
  },
  onAuthFailed: () => {
    usePdaAuthStore.getState().clearAuth();
    const currentPath =
      typeof window !== 'undefined'
        ? `${window.location.pathname}${window.location.search}${window.location.hash}`
        : '';
    const target = buildLoginRedirectUrl(currentPath);
    if (navigateToLogin) {
      navigateToLogin(target);
      return;
    }
    if (typeof window !== 'undefined' && window.location.pathname !== '/login') {
      window.location.replace(target);
    }
  },
});

const baseAuthApi = createAuthApi(pdaHttpClient);

function requireIdempotencyHeaders(idempotencyKey: string): Record<string, string> {
  const key = idempotencyKey?.trim();
  if (!key) {
    throw new ApiClientError('PDA 提交必须携带 Idempotency-Key 请求头', 400, 400);
  }
  return { 'Idempotency-Key': key };
}

type PdaTodoDocWireDto = PdaTodoDocDto & { lineCount?: number };

function normalizeTodoDoc(doc: PdaTodoDocWireDto): PdaTodoDocDto {
  return {
    ...doc,
    linesCount: doc.linesCount ?? doc.lineCount,
  };
}

function numericField(...values: unknown[]): number | null | undefined {
  for (const value of values) {
    if (value === undefined) {
      continue;
    }
    if (value === null || value === '') {
      return null;
    }
    if (typeof value === 'number') {
      return Number.isFinite(value) ? value : undefined;
    }
    if (typeof value === 'string' && value.trim() !== '') {
      const parsed = Number(value);
      return Number.isFinite(parsed) ? parsed : undefined;
    }
  }
  return undefined;
}

function stringField(...values: unknown[]): string | null | undefined {
  for (const value of values) {
    if (value === undefined) {
      continue;
    }
    if (value === null) {
      return null;
    }
    if (typeof value === 'string') {
      return value;
    }
  }
  return undefined;
}

function normalizeDocumentLine(
  item: PdaDocumentLineDetailWireDto | PdaDocLineDto,
): PdaDocLineDto {
  const wire = item as PdaDocumentLineDetailWireDto;
  const line = wire.line ?? (item as PdaDocLineDto);
  const extraFields = line.extraFields ?? {};
  const normalized: PdaDocLineDto = {
    ...line,
    materialCode: wire.materialCode ?? line.materialCode,
    materialName: wire.materialName ?? line.materialName,
    materialSpec: wire.materialSpec ?? line.materialSpec,
    controlType: wire.controlType ?? line.controlType,
    inspectMode: wire.inspectMode ?? line.inspectMode ?? null,
    uomCode: wire.uomCode ?? line.uomCode,
    uomName: wire.uomName ?? line.uomName,
    warehouseCode: wire.warehouseCode ?? line.warehouseCode,
    warehouseName: wire.warehouseName ?? line.warehouseName,
    locationCode: wire.locationCode ?? line.locationCode,
    locationName: wire.locationName ?? line.locationName,
    toWarehouseCode: wire.toWarehouseCode ?? line.toWarehouseCode,
    toWarehouseName: wire.toWarehouseName ?? line.toWarehouseName,
    toLocationCode: wire.toLocationCode ?? line.toLocationCode,
    toLocationName: wire.toLocationName ?? line.toLocationName,
  };

  const inspectQty = numericField(line.inspectQty, extraFields.inspectQty, extraFields.inspect_qty);
  if (inspectQty !== undefined && inspectQty !== null) normalized.inspectQty = inspectQty;
  const qualifiedQty = numericField(
    line.qualifiedQty,
    extraFields.qualifiedQty,
    extraFields.qualified_qty,
  );
  if (qualifiedQty !== undefined && qualifiedQty !== null) normalized.qualifiedQty = qualifiedQty;
  const unqualifiedQty = numericField(
    line.unqualifiedQty,
    extraFields.unqualifiedQty,
    extraFields.unqualified_qty,
  );
  if (unqualifiedQty !== undefined && unqualifiedQty !== null) {
    normalized.unqualifiedQty = unqualifiedQty;
  }
  const defectDesc = stringField(line.defectDesc, extraFields.defectDesc, extraFields.defect_desc);
  if (defectDesc !== undefined) normalized.defectDesc = defectDesc;

  const wrapperRemaining = wire.line
    ? numericField((item as { remainingQty?: unknown }).remainingQty)
    : undefined;
  const lineRemaining = numericField(
    line.remainingQty,
    extraFields.remainingQty,
    extraFields.remaining_qty,
  );
  const remaining = wrapperRemaining !== undefined ? wrapperRemaining : lineRemaining;
  if (remaining !== undefined && remaining !== null) {
    normalized.remainingQty = remaining;
  }

  const bookQty = numericField(line.bookQty, extraFields.bookQty, extraFields.book_qty);
  if (bookQty !== undefined) normalized.bookQty = bookQty;
  const firstCountQty = numericField(
    line.firstCountQty,
    extraFields.firstCountQty,
    extraFields.first_count_qty,
  );
  if (firstCountQty !== undefined) normalized.firstCountQty = firstCountQty;
  const recountQty = numericField(line.recountQty, extraFields.recountQty, extraFields.recount_qty);
  if (recountQty !== undefined) normalized.recountQty = recountQty;
  const finalCountQty = numericField(
    line.finalCountQty,
    extraFields.finalCountQty,
    extraFields.final_count_qty,
  );
  if (finalCountQty !== undefined) normalized.finalCountQty = finalCountQty;
  const diffQty = numericField(line.diffQty, extraFields.diffQty, extraFields.diff_qty);
  if (diffQty !== undefined) normalized.diffQty = diffQty;

  return normalized;
}

function enrichHeaderExtraFields(doc: PdaDocumentDetailDto): PdaDocumentDetailDto {
  const extra = doc.extraFields ?? {};
  const inspectPlanCode = stringField(
    doc.inspectPlanCode,
    extra.inspectPlanCode,
    extra.inspect_plan_code,
  );
  const samplingMode = stringField(doc.samplingMode, extra.samplingMode, extra.sampling_mode);
  const sampleQty = numericField(doc.sampleQty, extra.sampleQty, extra.sample_qty);
  const aqlCodeLetter = stringField(
    doc.aqlCodeLetter,
    extra.aqlCodeLetter,
    extra.aql_code_letter,
  );
  const aqlAc = numericField(doc.aqlAc, extra.aqlAc, extra.aql_ac);
  const aqlRe = numericField(doc.aqlRe, extra.aqlRe, extra.aql_re);
  const aqlSeverity = stringField(doc.aqlSeverity, extra.aqlSeverity, extra.aql_severity);
  const conclusion = stringField(doc.conclusion, extra.conclusion);
  const defectDesc = stringField(doc.defectDesc, extra.defectDesc, extra.defect_desc);

  return {
    ...doc,
    ...(inspectPlanCode !== undefined ? { inspectPlanCode } : {}),
    ...(samplingMode !== undefined ? { samplingMode } : {}),
    ...(sampleQty !== undefined ? { sampleQty } : {}),
    ...(aqlCodeLetter !== undefined ? { aqlCodeLetter } : {}),
    ...(aqlAc !== undefined ? { aqlAc } : {}),
    ...(aqlRe !== undefined ? { aqlRe } : {}),
    ...(aqlSeverity !== undefined ? { aqlSeverity } : {}),
    ...(conclusion !== undefined ? { conclusion } : {}),
    ...(defectDesc !== undefined ? { defectDesc } : {}),
  };
}

/** 将后端 { document, lines: [{ line, ...names }] } 详情结构归一化为页面使用的平铺单据。 */
export function normalizePdaDocumentDetail(
  payload: PdaDocumentDetailDto | PdaDocumentDetailWireDto,
): PdaDocumentDetailDto {
  if (!('document' in payload) || !payload.document) {
    const flat = payload as PdaDocumentDetailDto;
    return enrichHeaderExtraFields({
      ...flat,
      lines: Array.isArray(flat.lines) ? flat.lines.map((row) => normalizeDocumentLine(row)) : [],
      barcodes: flat.barcodes ?? [],
    });
  }

  const detailRows = Array.isArray(payload.lines) ? payload.lines : [];
  const lines = detailRows.map((row) => normalizeDocumentLine(row));
  return enrichHeaderExtraFields({
    ...payload.document,
    partnerName: payload.partnerName ?? payload.document.partnerName ?? null,
    warehouseName: payload.warehouseName ?? payload.document.warehouseName ?? null,
    toWarehouseName: payload.toWarehouseName ?? payload.document.toWarehouseName ?? null,
    lines,
    barcodes: payload.document.barcodes ?? [],
    linesCount: lines.length,
  });
}

export const pdaApi = {
  login(data: Omit<LoginRequest, 'client'>): Promise<TokenPair> {
    return baseAuthApi.login({
      ...data,
      tenantCode: data.tenantCode.trim() || 'default',
      client: 'app',
    });
  },

  me(): Promise<PdaMeResponse> {
    return baseAuthApi.me() as Promise<PdaMeResponse>;
  },

  logout(refreshToken?: string | null): Promise<void> {
    return baseAuthApi.logout(refreshToken);
  },

  bootstrap(): Promise<PdaBootstrapDto> {
    return pdaHttpClient.get<PdaBootstrapDto>('/pda/bootstrap');
  },

  getRequestStatus<T = unknown>(idempotencyKey: string): Promise<PdaRequestStatusDto<T>> {
    return pdaHttpClient.get<PdaRequestStatusDto<T>>(
      `/pda/requests/${encodeURIComponent(idempotencyKey)}`,
    );
  },

  resolveScanGet(value: string): Promise<PdaScanCheckResultDto> {
    return pdaHttpClient.get<PdaScanCheckResultDto>(
      `/pda/scan/${encodeURIComponent(value.trim())}`,
    );
  },

  checkScan(req: PdaScanRequest): Promise<PdaScanCheckResultDto> {
    return pdaHttpClient.post<PdaScanCheckResultDto>('/pda/scan', req);
  },

  async getTodos(
    docType: string,
    params?: { keyword?: string; mode?: string; warehouseId?: string; includePull?: boolean },
  ): Promise<PdaTodoDocDto[]> {
    const response = await pdaHttpClient.get<PdaTodoDocWireDto[] | PagedResponse<PdaTodoDocWireDto>>(
      `/pda/documents/${encodeURIComponent(docType)}/todos`,
      { params },
    );
    const items = Array.isArray(response) ? response : (response.items ?? []);
    return items.map((item) => normalizeTodoDoc(item));
  },

  async getDocument(docType: string, id: string): Promise<PdaDocumentDetailDto> {
    const response = await pdaHttpClient.get<PdaDocumentDetailDto | PdaDocumentDetailWireDto>(
      `/pda/documents/${encodeURIComponent(docType)}/${encodeURIComponent(id)}`,
    );
    return normalizePdaDocumentDetail(response);
  },

  submitDocument(
    docType: string,
    data: PdaDocumentSubmitRequest,
    idempotencyKey: string,
  ): Promise<PdaCommandResponseDto<PdaDocumentDetailDto>> {
    return pdaHttpClient.post<PdaCommandResponseDto<PdaDocumentDetailDto>>(
      `/pda/documents/${encodeURIComponent(docType)}/submit`,
      data,
      { headers: requireIdempotencyHeaders(idempotencyKey) },
    );
  },

  executeDocumentAction(
    docType: string,
    id: string,
    action: string,
    data: PdaDocumentActionRequest,
    idempotencyKey: string,
  ): Promise<PdaCommandResponseDto<PdaDocumentDetailDto>> {
    return pdaHttpClient.post<PdaCommandResponseDto<PdaDocumentDetailDto>>(
      `/pda/documents/${encodeURIComponent(docType)}/${encodeURIComponent(id)}/actions/${encodeURIComponent(action)}`,
      data,
      { headers: requireIdempotencyHeaders(idempotencyKey) },
    );
  },

  submitIqcInspection(
    id: string,
    data: PdaIqcInspectRequest,
    idempotencyKey: string,
  ): Promise<PdaCommandResponseDto<PdaDocumentDetailDto>> {
    return pdaHttpClient.post<PdaCommandResponseDto<PdaDocumentDetailDto>>(
      `/pda/documents/pur_iqc/${encodeURIComponent(id)}/inspect`,
      data,
      { headers: requireIdempotencyHeaders(idempotencyKey) },
    );
  },

  submitStocktakeCount(
    planId: string,
    data: PdaStocktakeCountRequest,
    idempotencyKey: string,
  ): Promise<PdaCommandResponseDto<PdaStocktakeCountResultDto>> {
    return pdaHttpClient.post<PdaCommandResponseDto<PdaStocktakeCountResultDto>>(
      `/pda/stocktake/${encodeURIComponent(planId)}/count`,
      data,
      { headers: requireIdempotencyHeaders(idempotencyKey) },
    );
  },

  auditStocktakeDiff(
    diffId: string,
    data: PdaAuditStocktakeDiffRequest,
    idempotencyKey: string,
  ): Promise<PdaCommandResponseDto<PdaDocumentDetailDto>> {
    return pdaHttpClient.post<PdaCommandResponseDto<PdaDocumentDetailDto>>(
      `/pda/stocktake/diffs/${encodeURIComponent(diffId)}/audit`,
      data,
      { headers: requireIdempotencyHeaders(idempotencyKey) },
    );
  },

  bindInStockBarcode(
    data: PdaBindInStockBarcodeRequest,
    idempotencyKey: string,
  ): Promise<PdaCommandResponseDto<BarcodeGenerateResultDto>> {
    return pdaHttpClient.post<PdaCommandResponseDto<BarcodeGenerateResultDto>>(
      '/pda/barcodes/bind-in-stock',
      data,
      { headers: requireIdempotencyHeaders(idempotencyKey) },
    );
  },

  generateBarcodes(
    data: {
      kind: 'unit' | 'lot';
      materialId: string;
      lotNo?: string;
      totalQty: number;
      perPackQty?: number;
      produceDate?: string;
      remark?: string;
    },
    idempotencyKey: string,
  ): Promise<PdaCommandResponseDto<BarcodeGenerateResultDto>> {
    return pdaHttpClient.post<PdaCommandResponseDto<BarcodeGenerateResultDto>>(
      '/pda/barcodes/generate',
      data,
      { headers: requireIdempotencyHeaders(idempotencyKey) },
    );
  },

  reprintBarcode(
    code: string,
    data: {
      copies?: number;
      templateCode?: string;
      terminal?: string;
      remark?: string;
    },
    idempotencyKey: string,
  ): Promise<PdaCommandResponseDto<BarcodeOperationResultDto>> {
    return pdaHttpClient.post<PdaCommandResponseDto<BarcodeOperationResultDto>>(
      `/pda/barcodes/${encodeURIComponent(code)}/reprint`,
      { terminal: 'Pda', ...data },
      { headers: requireIdempotencyHeaders(idempotencyKey) },
    );
  },

  submitPrintRequest(data: {
    requestId: string;
    templateCode: string;
    bizType: string;
    bizIds: string[];
    copies?: number;
    terminal?: string;
    printer?: string;
    isReprint?: boolean;
    records?: Array<Record<string, unknown>>;
  }): Promise<unknown> {
    return pdaHttpClient.post('/print/requests', {
      terminal: 'Pda',
      copies: 1,
      ...data,
    });
  },

  splitBarcode(
    code: string,
    data: { splitQty: number; remark?: string },
    idempotencyKey: string,
  ): Promise<PdaCommandResponseDto<unknown>> {
    return pdaHttpClient.post<PdaCommandResponseDto<unknown>>(
      `/pda/barcodes/${encodeURIComponent(code)}/split`,
      data,
      { headers: requireIdempotencyHeaders(idempotencyKey) },
    );
  },

  mergeBarcodes(
    code: string,
    data: { codes: string[]; remark?: string },
    idempotencyKey: string,
  ): Promise<PdaCommandResponseDto<unknown>> {
    return pdaHttpClient.post<PdaCommandResponseDto<unknown>>(
      `/pda/barcodes/${encodeURIComponent(code)}/merge`,
      data,
      { headers: requireIdempotencyHeaders(idempotencyKey) },
    );
  },

  packContainer(
    code: string,
    data: { targetCodes: string[]; remark?: string },
    idempotencyKey: string,
  ): Promise<PdaCommandResponseDto<ContainerDetailDto>> {
    return pdaHttpClient.post<PdaCommandResponseDto<ContainerDetailDto>>(
      `/pda/containers/${encodeURIComponent(code)}/pack`,
      data,
      { headers: requireIdempotencyHeaders(idempotencyKey) },
    );
  },

  unpackContainer(
    code: string,
    data: { targetCodes?: string[]; unpackAll?: boolean; remark?: string },
    idempotencyKey: string,
  ): Promise<PdaCommandResponseDto<ContainerDetailDto>> {
    return pdaHttpClient.post<PdaCommandResponseDto<ContainerDetailDto>>(
      `/pda/containers/${encodeURIComponent(code)}/unpack`,
      data,
      { headers: requireIdempotencyHeaders(idempotencyKey) },
    );
  },

  transferContainer(
    code: string,
    data: { toContainerCode: string; targetCodes?: string[]; transferAll?: boolean; remark?: string },
    idempotencyKey: string,
  ): Promise<PdaCommandResponseDto<unknown>> {
    return pdaHttpClient.post<PdaCommandResponseDto<unknown>>(
      `/pda/containers/${encodeURIComponent(code)}/transfer`,
      data,
      { headers: requireIdempotencyHeaders(idempotencyKey) },
    );
  },

  getInventoryBalances(query?: {
    keyword?: string;
    warehouseId?: string;
    locationId?: string;
    materialId?: string;
    lotNo?: string;
    page?: number;
    pageSize?: number;
  }): Promise<PagedResponse<InvBalanceDto> | InvBalanceDto[]> {
    return pdaHttpClient.get<PagedResponse<InvBalanceDto> | InvBalanceDto[]>(
      '/pda/inventory/balances',
      { params: query },
    );
  },

  getAvailableLots(
    materialId: string,
    warehouseId?: string,
    keyword?: string,
    sourceDocType?: string,
    sourceDocId?: string,
  ): Promise<PdaAvailableLotDto[]> {
    return pdaHttpClient.get<PdaAvailableLotDto[]>('/pda/inventory/available-lots', {
      params: {
        materialId,
        ...(warehouseId ? { warehouseId } : {}),
        ...(keyword ? { keyword } : {}),
        ...(sourceDocType ? { sourceDocType } : {}),
        ...(sourceDocId ? { sourceDocId } : {}),
      },
    });
  },

  getBarcodeDetail(code: string): Promise<BarcodeDetailDto> {
    return pdaHttpClient.get<BarcodeDetailDto>(
      `/pda/barcodes/${encodeURIComponent(code.trim())}`,
    );
  },

  getContainerDetail(code: string): Promise<ContainerDetailDto> {
    return pdaHttpClient.get<ContainerDetailDto>(
      `/pda/containers/${encodeURIComponent(code.trim())}`,
    );
  },

  lookupWarehouses(keyword?: string): Promise<LookupWarehouseDto[]> {
    return pdaHttpClient.get<LookupWarehouseDto[]>('/pda/lookup/warehouses', {
      params: keyword ? { keyword } : undefined,
    });
  },

  lookupLocations(warehouseId?: string, keyword?: string): Promise<LookupLocationDto[]> {
    return pdaHttpClient.get<LookupLocationDto[]>('/pda/lookup/locations', {
      params: {
        ...(warehouseId ? { warehouseId } : {}),
        ...(keyword ? { keyword } : {}),
      },
    });
  },

  lookupMaterials(keyword?: string): Promise<LookupMaterialDto[]> {
    return pdaHttpClient.get<LookupMaterialDto[]>('/pda/lookup/materials', {
      params: keyword ? { keyword } : undefined,
    });
  },

  async getPickingTodos(params?: {
    mode?: 'pick' | 'pack' | 'all';
    warehouseId?: string;
    keyword?: string;
    page?: number;
    pageSize?: number;
  }): Promise<PickListSummaryDto[]> {
    const res = await pdaHttpClient.get<PagedResponse<PickListSummaryDto> | PickListSummaryDto[]>(
      '/pda/picking/todos',
      { params },
    );
    return Array.isArray(res) ? res : (res.items ?? []);
  },

  getPickingDetail(id: string): Promise<PickListDetailDto> {
    return pdaHttpClient.get<PickListDetailDto>(`/pda/picking/${encodeURIComponent(id)}`);
  },

  pickLine(
    id: string,
    data: PdaPickLineRequest,
    idempotencyKey: string,
  ): Promise<PdaCommandResponseDto<PickListDetailDto>> {
    return pdaHttpClient.post<PdaCommandResponseDto<PickListDetailDto>>(
      `/pda/picking/${encodeURIComponent(id)}/pick-line`,
      data,
      { headers: requireIdempotencyHeaders(idempotencyKey) },
    );
  },

  reportPickShortage(
    id: string,
    data: PdaPickShortageRequest,
    idempotencyKey: string,
  ): Promise<PdaCommandResponseDto<PickListDetailDto>> {
    return pdaHttpClient.post<PdaCommandResponseDto<PickListDetailDto>>(
      `/pda/picking/${encodeURIComponent(id)}/shortage`,
      data,
      { headers: requireIdempotencyHeaders(idempotencyKey) },
    );
  },

  packPickList(
    id: string,
    data: PdaPickPackRequest,
    idempotencyKey: string,
  ): Promise<PdaCommandResponseDto<PickListDetailDto>> {
    return pdaHttpClient.post<PdaCommandResponseDto<PickListDetailDto>>(
      `/pda/picking/${encodeURIComponent(id)}/pack`,
      data,
      { headers: requireIdempotencyHeaders(idempotencyKey) },
    );
  },

  recommendPutaway(req: PdaPutawayRecommendRequest): Promise<PutawayRecommendResultDto> {
    return pdaHttpClient.post<PutawayRecommendResultDto>('/pda/putaway/recommend', req);
  },

  confirmPutaway(
    data: PdaPutawayConfirmRequest,
    idempotencyKey: string,
  ): Promise<PdaCommandResponseDto<ConfirmPutawayResultDto>> {
    return pdaHttpClient.post<PdaCommandResponseDto<ConfirmPutawayResultDto>>(
      '/pda/putaway/confirm',
      data,
      { headers: requireIdempotencyHeaders(idempotencyKey) },
    );
  },

  async getReplenishmentTodos(params?: {
    warehouseId?: string;
    status?: string;
    keyword?: string;
    page?: number;
    pageSize?: number;
  }): Promise<ReplenishTaskDto[]> {
    const res = await pdaHttpClient.get<PagedResponse<ReplenishTaskDto> | ReplenishTaskDto[]>(
      '/pda/replenishment/todos',
      { params },
    );
    return Array.isArray(res) ? res : (res.items ?? []);
  },

  executeReplenishmentTask(
    id: string,
    data: PdaReplenishExecuteRequest,
    idempotencyKey: string,
  ): Promise<PdaCommandResponseDto<ReplenishTaskDto>> {
    return pdaHttpClient.post<PdaCommandResponseDto<ReplenishTaskDto>>(
      `/pda/replenishment/${encodeURIComponent(id)}/execute`,
      data,
      { headers: requireIdempotencyHeaders(idempotencyKey) },
    );
  },
};

export { ApiClientError };

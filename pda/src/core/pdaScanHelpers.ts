import type { PdaOfflineLineMeta } from './pdaOfflineQueue';
import type {
  BcBarcodeDto,
  PdaDocBarcodeDto,
  PdaDocLineDto,
  PdaDocumentSubmitLineInput,
  PdaScanCheckResultDto,
} from './pdaTypes';

export interface ScannedEntry {
  key: string;
  entryMode?: 'barcode' | 'manual';
  controlType?: string | null;
  barcodeId?: string | null;
  barcodeCode: string;
  containerId?: string | null;
  containerCode?: string | null;
  materialId: string;
  materialCode?: string | null;
  materialName?: string | null;
  lotNo?: string | null;
  qty: number;
  warehouseId?: string | null;
  locationId?: string | null;
  lineId?: string | null;
  sourceLineId?: string | null;
  produceDate?: string | null;
}

export interface ScanMergeResult {
  ok: boolean;
  error?: string;
  addedCount: number;
  entries: ScannedEntry[];
}

function barcodeToEntry(
  bc: BcBarcodeDto,
  containerCode?: string | null,
  containerId?: string | null,
  matchedLineId?: string | null,
): ScannedEntry {
  return {
    key: `${bc.code}::${containerCode ?? ''}`,
    entryMode: 'barcode',
    barcodeId: bc.id,
    barcodeCode: bc.code,
    containerId: containerId ?? bc.containerId ?? null,
    containerCode: containerCode ?? bc.containerCode ?? null,
    materialId: bc.materialId ?? '',
    materialCode: bc.materialCode ?? null,
    materialName: bc.materialName ?? null,
    lotNo: bc.lotNo ?? null,
    qty: bc.qty,
    warehouseId: bc.warehouseId ?? null,
    locationId: bc.locationId ?? null,
    lineId: matchedLineId ?? null,
    sourceLineId: matchedLineId ?? null,
  };
}

export function upsertManualEntry(
  current: ScannedEntry[],
  input: {
    materialId: string;
    materialCode?: string | null;
    materialName?: string | null;
    controlType?: string | null;
    lotNo?: string | null;
    qty: number;
    warehouseId?: string | null;
    locationId?: string | null;
    sourceLineId?: string | null;
    produceDate?: string | null;
    mode?: 'add' | 'replace';
  },
): ScannedEntry[] {
  const cleanQty = Number(input.qty);
  if (!Number.isFinite(cleanQty) || cleanQty <= 0) {
    return current;
  }
  const cleanLot = input.lotNo?.trim() || null;
  const cleanProduceDate = input.produceDate?.trim() || null;
  const locPart = input.locationId ? `::${input.warehouseId ?? ''}::${input.locationId}` : '';
  const key = `manual::${input.materialId}::${cleanLot ?? ''}::${input.sourceLineId ?? ''}${locPart}`;
  const existingIdx = current.findIndex((item) => item.key === key);
  if (existingIdx >= 0) {
    const next = [...current];
    const prev = next[existingIdx];
    next[existingIdx] = {
      ...prev,
      controlType: input.controlType ?? prev.controlType,
      qty: input.mode === 'replace' ? cleanQty : prev.qty + cleanQty,
      warehouseId: input.warehouseId ?? prev.warehouseId,
      locationId: input.locationId ?? prev.locationId,
      produceDate: cleanProduceDate ?? prev.produceDate,
    };
    return next;
  }

  return [
    ...current,
    {
      key,
      entryMode: 'manual',
      controlType: input.controlType ?? 'item',
      barcodeCode: '',
      materialId: input.materialId,
      materialCode: input.materialCode ?? null,
      materialName: input.materialName ?? null,
      lotNo: cleanLot,
      qty: cleanQty,
      warehouseId: input.warehouseId ?? null,
      locationId: input.locationId ?? null,
      lineId: input.sourceLineId ?? null,
      sourceLineId: input.sourceLineId ?? null,
      produceDate: cleanProduceDate,
    },
  ];
}

/**
 * 将 `/api/v1/pda/scan` 返回结果安全合入已扫列表；
 * 任一校验失败（valid=false、重复容器、重复条码、物料不在来源行）均直接返回错误，绝不加入列表。
 * 支持扫入无条码物料编码（`kind === 'material'`）自动生成/累加手工数量行。
 */
export function mergeScanResultIntoEntries(
  current: ScannedEntry[],
  scanRes: PdaScanCheckResultDto,
  expectedLines?: PdaDocLineDto[],
): ScanMergeResult {
  if (!scanRes.matched || !scanRes.valid) {
    return {
      ok: false,
      error: scanRes.reason || '扫码校验未通过，请核对条码或物料',
      addedCount: 0,
      entries: current,
    };
  }

  if (scanRes.kind === 'material' && scanRes.material) {
    const mat = scanRes.material;
    const matchedLine = expectedLines?.find((l) => l.materialId === mat.id);
    if (expectedLines && expectedLines.length > 0 && !matchedLine) {
      return {
        ok: false,
        error: `扫到的物料是 ${mat.code}（${mat.name}），与订单物料不符`,
        addedCount: 0,
        entries: current,
      };
    }

    const nextEntries = upsertManualEntry(current, {
      materialId: mat.id,
      materialCode: mat.code,
      materialName: mat.name,
      controlType: mat.controlType,
      lotNo: matchedLine?.lotNo ?? null,
      qty: 1,
      warehouseId: matchedLine?.warehouseId ?? null,
      locationId: matchedLine?.locationId ?? null,
      sourceLineId: matchedLine?.id ?? null,
      mode: 'add',
    });

    return {
      ok: true,
      addedCount: 1,
      entries: nextEntries,
    };
  }

  if (scanRes.kind === 'lot' && scanRes.lot && !scanRes.barcode) {
    const lot = scanRes.lot;
    const matchedLine = expectedLines?.find((l) => l.materialId === lot.materialId);
    if (expectedLines && expectedLines.length > 0 && !matchedLine) {
      return {
        ok: false,
        error: `扫到的批次物料是 ${lot.materialCode ?? lot.materialId}（${lot.materialName ?? ''}），与订单物料不符`,
        addedCount: 0,
        entries: current,
      };
    }
    const lineRemaining = matchedLine
      ? (matchedLine.remainingQty ?? Math.max(0, matchedLine.qty - matchedLine.executedQty))
      : lot.available;
    const defaultQty =
      lineRemaining > 0 && lot.available > 0
        ? Math.min(lineRemaining, lot.available)
        : lot.available > 0
          ? lot.available
          : 1;
    const nextEntries = upsertManualEntry(current, {
      materialId: lot.materialId,
      materialCode: lot.materialCode,
      materialName: lot.materialName,
      controlType: 'lot',
      lotNo: lot.lotNo,
      qty: defaultQty,
      warehouseId: lot.warehouseId,
      locationId: lot.locationId,
      sourceLineId: matchedLine?.id ?? null,
      mode: 'replace',
    });

    return {
      ok: true,
      addedCount: 1,
      entries: nextEntries,
    };
  }

  const incoming: ScannedEntry[] = [];

  if (scanRes.kind === 'container' && scanRes.container) {
    const cCode = scanRes.container.code;
    if (current.some((item) => item.containerCode && item.containerCode === cCode)) {
      return {
        ok: false,
        error: `容器码「${cCode}」在同一张单据中只能扫入一次`,
        addedCount: 0,
        entries: current,
      };
    }
    const expanded = scanRes.expandedBarcodes ?? [];
    if (expanded.length === 0) {
      return {
        ok: false,
        error: `容器「${cCode}」内没有可用条码`,
        addedCount: 0,
        entries: current,
      };
    }
    for (const bc of expanded) {
      const matchedLine = expectedLines?.find((l) => l.materialId === bc.materialId);
      if (expectedLines && expectedLines.length > 0 && !matchedLine) {
        return {
          ok: false,
          error: `容器内物料 ${bc.materialCode ?? bc.materialId}（${bc.materialName ?? ''}）与当前单据不符`,
          addedCount: 0,
          entries: current,
        };
      }
      if (current.some((e) => e.barcodeCode && e.barcodeCode === bc.code)) {
        return {
          ok: false,
          error: `条码「${bc.code}」已在本单据扫描列表内`,
          addedCount: 0,
          entries: current,
        };
      }
      incoming.push(
        barcodeToEntry(bc, cCode, scanRes.container.id, matchedLine?.id ?? null),
      );
    }
  } else if (scanRes.barcode) {
    const bc = scanRes.barcode;
    if (current.some((e) => e.barcodeCode && e.barcodeCode === bc.code)) {
      return {
        ok: false,
        error: `条码「${bc.code}」已在本单据扫描列表内`,
        addedCount: 0,
        entries: current,
      };
    }
    const matchedLine = expectedLines?.find((l) => l.materialId === bc.materialId);
    if (expectedLines && expectedLines.length > 0 && !matchedLine) {
      return {
        ok: false,
        error: `扫到的物料是 ${bc.materialCode ?? bc.materialId}（${bc.materialName ?? ''}），与订单物料不符`,
        addedCount: 0,
        entries: current,
      };
    }
    incoming.push(barcodeToEntry(bc, bc.containerCode, bc.containerId, matchedLine?.id ?? null));
  } else {
    return {
      ok: false,
      error: scanRes.reason || `扫码类型「${scanRes.kind}」不支持加入作业明细`,
      addedCount: 0,
      entries: current,
    };
  }

  return {
    ok: true,
    addedCount: incoming.length,
    entries: [...current, ...incoming],
  };
}

export function getScannedContainers(entries: readonly ScannedEntry[]): string[] {
  const set = new Set<string>();
  for (const e of entries) {
    if (e.containerCode) {
      set.add(e.containerCode);
    }
  }
  return Array.from(set);
}

export function buildSubmitPayloadFromEntries(
  entries: readonly ScannedEntry[],
  opts: {
    warehouseId?: string | null;
    locationId?: string | null;
    toWarehouseId?: string | null;
    toLocationId?: string | null;
    sourcePage?: string;
    sourceId?: string;
    allowAutoGenerateUnit?: boolean;
    preferItemLocation?: boolean;
  },
): { lines: PdaDocumentSubmitLineInput[]; barcodes: PdaDocBarcodeDto[] } {
  const groupMap = new Map<string, PdaDocumentSubmitLineInput>();
  const groupSortByKey = new Map<string, number>();

  const resolveWh = (item: ScannedEntry) =>
    opts.preferItemLocation
      ? (item.warehouseId ?? opts.warehouseId ?? undefined)
      : (opts.warehouseId ?? item.warehouseId ?? undefined);
  const resolveLoc = (item: ScannedEntry) =>
    opts.preferItemLocation
      ? (item.locationId ?? opts.locationId ?? undefined)
      : (opts.locationId ?? item.locationId ?? undefined);

  const buildLineKey = (item: ScannedEntry) => {
    const wh = resolveWh(item) ?? '';
    const loc = resolveLoc(item) ?? '';
    return `${item.materialId}::${item.lotNo ?? ''}::${item.sourceLineId ?? ''}::${wh}::${loc}`;
  };

  for (const item of entries) {
    const key = buildLineKey(item);
    const isManualUnit =
      opts.allowAutoGenerateUnit === true &&
      item.entryMode === 'manual' &&
      item.controlType?.toLowerCase() === 'unit';
    const existing = groupMap.get(key);
    if (existing) {
      existing.qty += item.qty;
      if (isManualUnit) {
        existing.autoGenerateUnitBarcodes = true;
      }
      if (!existing.produceDate && item.produceDate) {
        existing.produceDate = item.produceDate;
      }
    } else {
      groupSortByKey.set(key, groupMap.size + 1);
      groupMap.set(key, {
        materialId: item.materialId,
        qty: item.qty,
        lotNo: item.lotNo ?? undefined,
        warehouseId: resolveWh(item),
        locationId: resolveLoc(item),
        toWarehouseId: opts.toWarehouseId ?? undefined,
        toLocationId: opts.toLocationId ?? undefined,
        sourcePage: opts.sourcePage,
        sourceId: opts.sourceId,
        sourceLineId: item.sourceLineId ?? undefined,
        ...(isManualUnit ? { autoGenerateUnitBarcodes: true } : {}),
        ...(item.produceDate ? { produceDate: item.produceDate } : {}),
      });
    }
  }

  // 无码/手工行不写入 barcodes 节点，保证 item 管控物料可无码过账
  const barcodes: PdaDocBarcodeDto[] = entries
    .filter((item) => item.entryMode !== 'manual' && Boolean(item.barcodeCode))
    .map((item) => ({
      // item.lineId 是来源单据行 ID，不是本次新建目标单据行 ID；
      // 提交条码必须按 lineSort 映射到本次 lines，否则后端会报“条码记录关联的明细行不存在”。
      lineSort: groupSortByKey.get(buildLineKey(item)),
      barcodeId: item.barcodeId ?? undefined,
      barcodeCode: item.barcodeCode,
      containerId: item.containerId ?? undefined,
      containerCode: item.containerCode ?? undefined,
      materialId: item.materialId,
      materialCode: item.materialCode ?? undefined,
      materialName: item.materialName ?? undefined,
      lotNo: item.lotNo ?? undefined,
      qty: item.qty,
      warehouseId: resolveWh(item),
      locationId: resolveLoc(item),
    }));

  return {
    lines: Array.from(groupMap.values()),
    barcodes,
  };
}

/**
 * 按合并后的提单行顺序生成离线队列的物料上下文元信息（严格与 body.lines 索引对齐）。
 */
export function buildOfflineLineMetaFromEntries(
  lines: readonly PdaDocumentSubmitLineInput[],
  entries: readonly ScannedEntry[],
): PdaOfflineLineMeta[] {
  return lines.map((line) => {
    const matched = entries.find(
      (e) =>
        e.materialId === line.materialId &&
        (e.lotNo ?? '') === (line.lotNo ?? '') &&
        (line.sourceLineId === undefined ||
          (e.sourceLineId ?? undefined) === line.sourceLineId),
    ) ?? entries.find((e) => e.materialId === line.materialId);

    return {
      materialId: line.materialId,
      materialCode: matched?.materialCode ?? undefined,
      materialName: matched?.materialName ?? undefined,
      lotNo: line.lotNo ?? undefined,
      qty: line.qty,
      barcodeCode: matched?.barcodeCode || undefined,
    };
  });
}

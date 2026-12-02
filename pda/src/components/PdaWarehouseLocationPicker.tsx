import { QrCode } from 'lucide-react';
import { useEffect, useState } from 'react';
import { pdaApi } from '@/core/pdaHttp';
import type { LookupLocationDto, LookupWarehouseDto } from '@/core/pdaTypes';

interface PdaWarehouseLocationPickerProps {
  warehouseId?: string;
  locationId?: string;
  onWarehouseChange: (id: string | undefined) => void;
  onLocationChange: (id: string | undefined) => void;
  warehouseLabel?: string;
  locationLabel?: string;
  hideLocation?: boolean;
  scanHint?: string;
}

export function PdaWarehouseLocationPicker({
  warehouseId,
  locationId,
  onWarehouseChange,
  onLocationChange,
  warehouseLabel = '目标仓库',
  locationLabel = '目标库位',
  hideLocation = false,
  scanHint = '支持直接扫仓库 / 库位条码切换，下拉作备用',
}: PdaWarehouseLocationPickerProps) {
  const [warehouses, setWarehouses] = useState<LookupWarehouseDto[]>([]);
  const [locations, setLocations] = useState<LookupLocationDto[]>([]);

  useEffect(() => {
    let cancelled = false;
    pdaApi
      .lookupWarehouses()
      .then((list) => {
        if (!cancelled && Array.isArray(list)) {
          setWarehouses(list);
        }
      })
      .catch(() => {
        if (!cancelled) setWarehouses([]);
      });
    return () => {
      cancelled = true;
    };
  }, []);

  useEffect(() => {
    if (hideLocation) {
      return;
    }
    let cancelled = false;
    pdaApi
      .lookupLocations(warehouseId)
      .then((list) => {
        if (!cancelled && Array.isArray(list)) {
          setLocations(list);
        }
      })
      .catch(() => {
        if (!cancelled) setLocations([]);
      });
    return () => {
      cancelled = true;
    };
  }, [hideLocation, warehouseId]);

  const selectedWh = warehouses.find((w) => w.id === warehouseId);
  const selectedLoc = locations.find((l) => l.id === locationId);

  return (
    <div className="space-y-1.5">
      <div className="flex items-center justify-between gap-2 text-[11px] text-slate-500">
        <span className="inline-flex items-center gap-1 font-medium text-blue-700">
          <QrCode className="h-3.5 w-3.5" />
          {scanHint}
        </span>
        {selectedWh || selectedLoc ? (
          <span className="truncate font-mono text-[10px] font-semibold text-emerald-700">
            {[selectedWh?.code, selectedLoc?.code].filter(Boolean).join(' / ')}
          </span>
        ) : null}
      </div>

      <div className={`grid gap-2 ${hideLocation ? 'grid-cols-1' : 'grid-cols-2'}`}>
        <div>
          <label className="mb-1 block text-xs font-semibold text-slate-600">
            {warehouseLabel}
          </label>
          <select
            aria-label={warehouseLabel}
            value={warehouseId ?? ''}
            onChange={(e) => {
              const next = e.target.value || undefined;
              onWarehouseChange(next);
              onLocationChange(undefined);
            }}
            className={`h-11 w-full rounded-lg border px-2.5 text-sm font-medium text-slate-900 focus:border-blue-600 focus:outline-none ${
              warehouseId ? 'border-emerald-400 bg-emerald-50/40' : 'border-slate-300 bg-white'
            }`}
          >
            <option value="">-- 选择仓库 --</option>
            {warehouses.map((wh) => (
              <option key={wh.id} value={wh.id}>
                {wh.code} - {wh.name}
              </option>
            ))}
          </select>
        </div>

        {!hideLocation ? (
          <div>
            <label className="mb-1 block text-xs font-semibold text-slate-600">
              {locationLabel}
            </label>
            <select
              aria-label={locationLabel}
              value={locationId ?? ''}
              onChange={(e) => {
                const next = e.target.value || undefined;
                onLocationChange(next);
              }}
              className={`h-11 w-full rounded-lg border px-2.5 text-sm font-medium text-slate-900 focus:border-blue-600 focus:outline-none ${
                locationId ? 'border-emerald-400 bg-emerald-50/40' : 'border-slate-300 bg-white'
              }`}
            >
              <option value="">-- 选择库位 --</option>
              {locations.map((loc) => (
                <option key={loc.id} value={loc.id} disabled={loc.isFrozen}>
                  {loc.code} - {loc.name}
                  {loc.isFrozen ? ' (已冻结)' : ''}
                </option>
              ))}
            </select>
          </div>
        ) : null}
      </div>
    </div>
  );
}

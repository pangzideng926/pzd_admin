import { useEffect, useState } from 'react';
import { pdaApi } from '@/core/pdaHttp';
import type { LookupLocationDto, LookupWarehouseDto } from '@/core/pdaTypes';

interface PdaWarehouseLocationPickerProps {
  warehouseId?: number;
  locationId?: number;
  onWarehouseChange: (id: number | undefined) => void;
  onLocationChange: (id: number | undefined) => void;
  warehouseLabel?: string;
  locationLabel?: string;
  hideLocation?: boolean;
}

export function PdaWarehouseLocationPicker({
  warehouseId,
  locationId,
  onWarehouseChange,
  onLocationChange,
  warehouseLabel = '目标仓库',
  locationLabel = '目标库位',
  hideLocation = false,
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

  return (
    <div className={`grid gap-2 ${hideLocation ? 'grid-cols-1' : 'grid-cols-2'}`}>
      <div>
        <label className="mb-1 block text-xs font-semibold text-slate-600">
          {warehouseLabel}
        </label>
        <select
          aria-label={warehouseLabel}
          value={warehouseId ?? ''}
          onChange={(e) => {
            const next = e.target.value ? Number(e.target.value) : undefined;
            onWarehouseChange(next);
            onLocationChange(undefined);
          }}
          className="h-11 w-full rounded-lg border border-slate-300 bg-white px-2.5 text-sm font-medium text-slate-900 focus:border-blue-600 focus:outline-none"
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
              const next = e.target.value ? Number(e.target.value) : undefined;
              onLocationChange(next);
            }}
            className="h-11 w-full rounded-lg border border-slate-300 bg-white px-2.5 text-sm font-medium text-slate-900 focus:border-blue-600 focus:outline-none"
          >
            <option value="">-- 选择库位 --</option>
            {locations.map((loc) => (
              <option key={loc.id} value={loc.id}>
                {loc.code} - {loc.name}
                {loc.isFrozen ? ' (已冻结)' : ''}
              </option>
            ))}
          </select>
        </div>
      ) : null}
    </div>
  );
}

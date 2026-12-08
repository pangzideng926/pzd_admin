import { useEffect, useState } from 'react';
import { pdaApi } from '@/core/pdaHttp';
import type { LookupLocationDto, LookupWarehouseDto } from '@/core/pdaTypes';
import { Btn } from '@/ui/ActionBar';
import { BottomSheet } from '@/ui/BottomSheet';
import { FormCell } from '@/ui/FormCells';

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
}: PdaWarehouseLocationPickerProps) {
  const [warehouses, setWarehouses] = useState<LookupWarehouseDto[]>([]);
  const [locations, setLocations] = useState<LookupLocationDto[]>([]);
  const [sheet, setSheet] = useState<'warehouse' | 'location' | null>(null);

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
  const labelOf = (code: string, name?: string | null) => {
    const trimmed = name?.trim();
    if (!trimmed || trimmed === code) return code;
    return `${code} ${trimmed}`;
  };

  return (
    <div>
      <FormCell label={warehouseLabel} required>
        <button type="button" className="w-full text-left" onClick={() => setSheet('warehouse')}>
          {selectedWh ? (
            <span>{labelOf(selectedWh.code, selectedWh.name)}</span>
          ) : (
            <span className="text-pda-muted">请选择</span>
          )}
        </button>
        <select
          aria-label={warehouseLabel}
          value={warehouseId ?? ''}
          onChange={(e) => {
            const next = e.target.value || undefined;
            onWarehouseChange(next);
            onLocationChange(undefined);
          }}
          className="sr-only"
        >
          <option value="">-- 选择仓库 --</option>
          {warehouses.map((wh) => (
            <option key={wh.id} value={wh.id}>
              {wh.code} - {wh.name}
            </option>
          ))}
        </select>
      </FormCell>

      {!hideLocation ? (
        <FormCell label={locationLabel} required>
          <button type="button" className="w-full text-left" onClick={() => setSheet('location')}>
            {selectedLoc ? (
              <span>
                {labelOf(selectedLoc.code, selectedLoc.name)}
                {selectedLoc.isDefault ? <span className="ml-1 text-pda-primary">默认</span> : null}
              </span>
            ) : (
              <span className="text-pda-muted">请选择</span>
            )}
          </button>
          <select
            aria-label={locationLabel}
            value={locationId ?? ''}
            onChange={(e) => onLocationChange(e.target.value || undefined)}
            className="sr-only"
          >
            <option value="">-- 选择库位 --</option>
            {locations.map((loc) => (
              <option key={loc.id} value={loc.id} disabled={loc.isFrozen}>
                {loc.code} - {loc.name}
                {loc.isFrozen ? ' (已冻结)' : ''}
              </option>
            ))}
          </select>
        </FormCell>
      ) : null}

      <BottomSheet
        open={sheet !== null}
        title={sheet === 'location' ? locationLabel : warehouseLabel}
        onClose={() => setSheet(null)}
        footer={
          <Btn onClick={() => setSheet(null)}>关闭</Btn>
        }
      >
        <div className="px-3.5 pb-3">
          {(sheet === 'location' ? locations : warehouses).map((item) => {
            const frozen = 'isFrozen' in item && item.isFrozen;
            const active = item.id === (sheet === 'location' ? locationId : warehouseId);
            return (
              <button
                key={item.id}
                type="button"
                disabled={frozen}
                onClick={() => {
                  if (sheet === 'location') {
                    onLocationChange(item.id);
                  } else {
                    onWarehouseChange(item.id);
                    onLocationChange(undefined);
                  }
                  setSheet(null);
                }}
                className={`flex min-h-11 w-full items-center justify-between border-b border-[#f3f3f3] text-left text-sm ${
                  active ? 'font-semibold text-pda-primary' : ''
                }`}
              >
                <span>
                  {labelOf(item.code, item.name)}
                  {frozen ? ' (已冻结)' : ''}
                </span>
              </button>
            );
          })}
        </div>
      </BottomSheet>
    </div>
  );
}

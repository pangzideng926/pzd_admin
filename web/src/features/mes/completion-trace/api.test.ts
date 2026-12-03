import { afterEach, describe, expect, it, vi } from 'vitest';
import { http } from '@/app/http';
import { mesMasterDataApi } from '../api';
import { mesCompletionApi } from './api';

describe('MES completion-trace & master data runtime paths', () => {
  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('requests /lc/{code}/page for md_location, md_material, and md_warehouse instead of /lowcode/...', async () => {
    const postSpy = vi.spyOn(http, 'post').mockImplementation(async (url: string) => {
      if (url === '/lc/md_location/page') {
        return {
          items: [
            { id: '11', code: 'LOC-A', name: 'A区01', warehouse_id: '1' },
          ],
          total: 1,
          page: 1,
          pageSize: 200,
        };
      }
      if (url === '/lc/md_material/page') {
        return {
          items: [
            { id: '101', code: 'RM-CU', name: '高纯铜杆', stock_uom_id: '301' },
          ],
          total: 1,
          page: 1,
          pageSize: 200,
        };
      }
      if (url === '/lc/md_warehouse/page') {
        return {
          items: [{ id: '1', code: 'WH-01', name: '成品仓', type: 'normal' }],
          total: 1,
          page: 1,
          pageSize: 200,
        };
      }
      throw new Error(`Unexpected path: ${url}`);
    });

    const locations = await mesCompletionApi.listLocations('1');
    const materials = await mesMasterDataApi.listMaterials();
    const warehouses = await mesMasterDataApi.listWarehouses();

    expect(postSpy).toHaveBeenCalledWith('/lc/md_location/page', {
      page: 1,
      pageSize: 200,
    });
    expect(postSpy).toHaveBeenCalledWith('/lc/md_material/page', {
      page: 1,
      pageSize: 200,
    });
    expect(postSpy).toHaveBeenCalledWith('/lc/md_warehouse/page', {
      page: 1,
      pageSize: 200,
    });
    expect(locations).toEqual([
      { id: '11', code: 'LOC-A', name: 'A区01', warehouseId: '1' },
    ]);
    expect(materials).toEqual([
      { id: '101', code: 'RM-CU', name: '高纯铜杆', stockUomId: '301' },
    ]);
    expect(warehouses).toEqual([
      { id: '1', code: 'WH-01', name: '成品仓', type: 'normal' },
    ]);
  });
});

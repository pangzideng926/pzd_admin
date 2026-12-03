import { afterEach, describe, expect, it, vi } from 'vitest';
import { http } from '@/app/http';
import { stageInspectionMasterDataApi } from './api';

describe('stageInspectionMasterDataApi runtime paths', () => {
  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('requests /lc/md_partner/page and /lc/sal_delivery/page instead of /lowcode/...', async () => {
    const postSpy = vi.spyOn(http, 'post').mockImplementation(async (url: string) => {
      if (url === '/lc/md_partner/page') {
        return {
          items: [{ id: '801', code: 'CUS-A', name: '重点客户A' }],
          total: 1,
          page: 1,
          pageSize: 200,
        };
      }
      if (url === '/lc/sal_delivery/page') {
        return {
          items: [{ id: '901', doc_no: 'SD-001', partner_id: '801' }],
          total: 1,
          page: 1,
          pageSize: 100,
        };
      }
      throw new Error(`Unexpected path: ${url}`);
    });

    const partners = await stageInspectionMasterDataApi.listPartners();
    const deliveries = await stageInspectionMasterDataApi.listDeliveries();

    expect(postSpy).toHaveBeenCalledWith('/lc/md_partner/page', {
      page: 1,
      pageSize: 200,
    });
    expect(postSpy).toHaveBeenCalledWith('/lc/sal_delivery/page', {
      page: 1,
      pageSize: 100,
    });
    expect(partners).toEqual([{ id: '801', code: 'CUS-A', name: '重点客户A' }]);
    expect(deliveries).toEqual([
      { id: '901', docNo: 'SD-001', partnerId: '801' },
    ]);
  });
});

import { afterEach, describe, expect, it, vi } from 'vitest';
import { http } from '@/app/http';
import { qmsClosedLoopMasterDataApi } from './api';

describe('qmsClosedLoopMasterDataApi runtime paths', () => {
  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('requests /lc/md_partner/page instead of /lowcode/... for partner options', async () => {
    const postSpy = vi.spyOn(http, 'post').mockResolvedValue({
      items: [
        {
          id: '301',
          code: 'SUP-01',
          name: '华东精密供应',
          is_supplier: true,
          is_customer: false,
        },
      ],
      total: 1,
      page: 1,
      pageSize: 200,
    });

    const partners = await qmsClosedLoopMasterDataApi.listPartners();

    expect(postSpy).toHaveBeenCalledWith('/lc/md_partner/page', {
      page: 1,
      pageSize: 200,
    });
    expect(postSpy).not.toHaveBeenCalledWith(
      expect.stringContaining('/lowcode/'),
      expect.anything(),
    );
    expect(partners).toEqual([
      {
        id: '301',
        code: 'SUP-01',
        name: '华东精密供应',
        isSupplier: true,
        isCustomer: false,
      },
    ]);
  });
});

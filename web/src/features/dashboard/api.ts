import { http } from '@/app/http';
import type { DashboardOverviewDto } from './types';

export const dashboardApi = {
  getOverview(days = 7): Promise<DashboardOverviewDto> {
    return http.get<DashboardOverviewDto>('/dashboard/overview', {
      params: { days },
    });
  },
};

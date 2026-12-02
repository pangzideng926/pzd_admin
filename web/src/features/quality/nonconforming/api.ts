import { http } from '@/app/http';
import type {
  DisposeNonconformingRequest,
  NonconformingReviewDto,
  NonconformingReviewPageDto,
  NonconformingReviewQuery,
} from './types';

export const qualityNonconformingApi = {
  getPage(query: NonconformingReviewQuery): Promise<NonconformingReviewPageDto> {
    return http.get<NonconformingReviewPageDto>('/quality/nonconforming', {
      params: query,
    });
  },

  dispose(
    id: string,
    payload: DisposeNonconformingRequest,
  ): Promise<NonconformingReviewDto> {
    return http.post<NonconformingReviewDto>(
      `/quality/nonconforming/${encodeURIComponent(id)}/dispose`,
      payload,
    );
  },
};

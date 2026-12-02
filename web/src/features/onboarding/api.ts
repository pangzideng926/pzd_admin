import { http } from '@/app/http';
import type { OnboardingStatusDto } from './types';

export const onboardingApi = {
  getStatus(): Promise<OnboardingStatusDto> {
    return http.get<OnboardingStatusDto>('/onboarding/status');
  },
  complete(): Promise<OnboardingStatusDto> {
    return http.post<OnboardingStatusDto>('/onboarding/complete');
  },
  dismiss(): Promise<OnboardingStatusDto> {
    return http.post<OnboardingStatusDto>('/onboarding/dismiss');
  },
  reopen(): Promise<OnboardingStatusDto> {
    return http.post<OnboardingStatusDto>('/onboarding/reopen');
  },
};

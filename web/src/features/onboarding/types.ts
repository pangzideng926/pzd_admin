export interface OnboardingImportPageRefDto {
  pageCode: string;
  pageName: string;
  permissionCode?: string | null;
}

export interface OnboardingStepMetricDto {
  label: string;
  value: number;
}

export interface OnboardingStepDto {
  key: string;
  order: number;
  title: string;
  description: string;
  completed: boolean;
  count: number;
  summary: string;
  metrics: OnboardingStepMetricDto[];
  managePath: string;
  manageLabel?: string | null;
  importPages: OnboardingImportPageRefDto[];
}

export interface OnboardingStatusDto {
  isCompleted: boolean;
  dismissed: boolean;
  completedAt?: string | null;
  completedStepCount: number;
  totalStepCount: number;
  steps: OnboardingStepDto[];
}

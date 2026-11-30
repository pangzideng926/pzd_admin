import axios, {
  type AxiosAdapter,
  type AxiosError,
  type AxiosInstance,
  type AxiosRequestConfig,
  type InternalAxiosRequestConfig,
} from 'axios';
import type { ApiResult, TokenPair, ValidationErrorItem } from './types';

export class ApiClientError extends Error {
  readonly code: number;
  readonly httpStatus?: number;
  readonly errors?: ValidationErrorItem[];
  readonly raw?: unknown;

  constructor(
    message: string,
    code: number,
    httpStatus?: number,
    raw?: unknown,
    errors?: ValidationErrorItem[],
  ) {
    super(message);
    this.name = 'ApiClientError';
    this.code = code;
    this.httpStatus = httpStatus;
    this.raw = raw;
    this.errors = errors;
  }
}

export interface HttpClientOptions {
  baseURL?: string;
  timeout?: number;
  adapter?: AxiosAdapter;
  getAccessToken: () => string | null | undefined;
  getRefreshToken: () => string | null | undefined;
  getTenantId?: () => string | null | undefined;
  onTokensRefreshed: (tokens: TokenPair) => void;
  onAuthFailed: () => void;
  onError?: (error: ApiClientError) => void;
}

export interface HttpClient {
  readonly instance: AxiosInstance;
  request<T>(config: AxiosRequestConfig): Promise<T>;
  get<T>(url: string, config?: AxiosRequestConfig): Promise<T>;
  post<T>(url: string, data?: unknown, config?: AxiosRequestConfig): Promise<T>;
  put<T>(url: string, data?: unknown, config?: AxiosRequestConfig): Promise<T>;
  patch<T>(url: string, data?: unknown, config?: AxiosRequestConfig): Promise<T>;
  delete<T>(url: string, config?: AxiosRequestConfig): Promise<T>;
}

interface RetriableRequestConfig extends InternalAxiosRequestConfig {
  _retry?: boolean;
  _skipAuthRefresh?: boolean;
}

function isApiResult(payload: unknown): payload is ApiResult<unknown> {
  return (
    typeof payload === 'object' &&
    payload !== null &&
    'code' in payload &&
    typeof (payload as { code: unknown }).code === 'number'
  );
}

function extractErrorDetails(
  data: unknown,
  fallbackMessage: string,
  fallbackCode: number,
  httpStatus?: number,
): ApiClientError {
  if (typeof data === 'object' && data !== null) {
    const record = data as Record<string, unknown>;
    const errors = Array.isArray(record.errors)
      ? (record.errors as ValidationErrorItem[])
      : undefined;
    const message =
      typeof record.message === 'string' && record.message.trim().length > 0
        ? record.message
        : errors && errors.length > 0
          ? errors.map((item) => item.message).join('; ')
          : fallbackMessage;
    const code = typeof record.code === 'number' ? record.code : fallbackCode;
    return new ApiClientError(message, code, httpStatus, data, errors);
  }
  return new ApiClientError(fallbackMessage, fallbackCode, httpStatus, data);
}

function isAuthEndpoint(url?: string): boolean {
  if (!url) {
    return false;
  }
  return url.includes('/auth/login') || url.includes('/auth/refresh');
}

export function createHttpClient(options: HttpClientOptions): HttpClient {
  const instance = axios.create({
    baseURL: options.baseURL ?? '/api/v1',
    timeout: options.timeout ?? 15000,
    adapter: options.adapter,
  });

  let refreshPromise: Promise<TokenPair> | null = null;

  const performRefresh = async (): Promise<TokenPair> => {
    const refreshToken = options.getRefreshToken();
    if (!refreshToken) {
      throw new ApiClientError('登录已过期，请重新登录', 401, 401);
    }

    const config = {
      _skipAuthRefresh: true,
    } as RetriableRequestConfig;

    const payload = await instance.post<unknown, TokenPair>(
      '/auth/refresh',
      { refreshToken },
      config,
    );

    if (!payload || typeof payload.accessToken !== 'string' || !payload.accessToken) {
      throw new ApiClientError('刷新令牌失败', 401, 401, payload);
    }

    options.onTokensRefreshed(payload);
    return payload;
  };

  instance.interceptors.request.use((config) => {
    const reqConfig = config as RetriableRequestConfig;
    const accessToken = options.getAccessToken();
    if (accessToken && !reqConfig._skipAuthRefresh) {
      reqConfig.headers.set('Authorization', `Bearer ${accessToken}`);
    }
    const tenantId = options.getTenantId?.();
    if (tenantId) {
      reqConfig.headers.set('X-Tenant-Id', tenantId);
    }
    return reqConfig;
  });

  instance.interceptors.response.use(
    (response) => {
      const responseType = response.config.responseType;
      if (responseType === 'blob' || responseType === 'arraybuffer') {
        return response.data;
      }

      const payload = response.data;
      if (isApiResult(payload)) {
        if (payload.code !== 0) {
          const err = extractErrorDetails(
            payload,
            payload.message || '业务请求失败',
            payload.code,
            response.status,
          );
          options.onError?.(err);
          return Promise.reject(err);
        }
        return payload.data as never;
      }

      return payload;
    },
    async (error: AxiosError) => {
      if (error instanceof ApiClientError) {
        return Promise.reject(error);
      }

      const originalRequest = error.config as RetriableRequestConfig | undefined;
      const status = error.response?.status;
      const data = error.response?.data;

      if (
        status === 401 &&
        originalRequest &&
        !originalRequest._retry &&
        !originalRequest._skipAuthRefresh &&
        !isAuthEndpoint(originalRequest.url)
      ) {
        const refreshToken = options.getRefreshToken();
        if (!refreshToken) {
          options.onAuthFailed();
          return Promise.reject(
            extractErrorDetails(data, '登录已过期，请重新登录', 401, 401),
          );
        }

        originalRequest._retry = true;

        let tokens: TokenPair;
        try {
          if (!refreshPromise) {
            refreshPromise = performRefresh()
              .catch((refreshError) => {
                options.onAuthFailed();
                throw refreshError;
              })
              .finally(() => {
                refreshPromise = null;
              });
          }
          tokens = await refreshPromise;
        } catch (refreshError) {
          if (refreshError instanceof ApiClientError) {
            return Promise.reject(refreshError);
          }
          return Promise.reject(
            extractErrorDetails(data, '登录已过期，请重新登录', 401, 401),
          );
        }

        originalRequest.headers.set('Authorization', `Bearer ${tokens.accessToken}`);
        return instance.request(originalRequest);
      }

      if (status === 401) {
        const err = extractErrorDetails(
          data,
          originalRequest?.url?.includes('/auth/login')
            ? '账号或密码错误'
            : '登录已过期，请重新登录',
          401,
          401,
        );
        if (originalRequest?.url?.includes('/auth/login')) {
          options.onError?.(err);
        } else if (!originalRequest?._skipAuthRefresh) {
          options.onAuthFailed();
        }
        return Promise.reject(err);
      }

      if (status === 403) {
        const err = extractErrorDetails(data, '没有权限执行该操作', 403, 403);
        options.onError?.(err);
        return Promise.reject(err);
      }

      const err = extractErrorDetails(
        data,
        error.message || '网络请求异常',
        status ?? -1,
        status,
      );
      options.onError?.(err);
      return Promise.reject(err);
    },
  );

  return {
    instance,
    request<T>(config: AxiosRequestConfig): Promise<T> {
      return instance.request<unknown, T>(config) as Promise<T>;
    },
    get<T>(url: string, config?: AxiosRequestConfig): Promise<T> {
      return instance.get<unknown, T>(url, config) as Promise<T>;
    },
    post<T>(url: string, data?: unknown, config?: AxiosRequestConfig): Promise<T> {
      return instance.post<unknown, T>(url, data, config) as Promise<T>;
    },
    put<T>(url: string, data?: unknown, config?: AxiosRequestConfig): Promise<T> {
      return instance.put<unknown, T>(url, data, config) as Promise<T>;
    },
    patch<T>(url: string, data?: unknown, config?: AxiosRequestConfig): Promise<T> {
      return instance.patch<unknown, T>(url, data, config) as Promise<T>;
    },
    delete<T>(url: string, config?: AxiosRequestConfig): Promise<T> {
      return instance.delete<unknown, T>(url, config) as Promise<T>;
    },
  };
}

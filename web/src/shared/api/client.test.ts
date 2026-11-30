import { AxiosError, AxiosHeaders, type AxiosAdapter, type InternalAxiosRequestConfig } from 'axios';
import { describe, expect, it, vi } from 'vitest';
import { ApiClientError, createHttpClient } from './client';
import type { TokenPair } from './types';

function makeResponse<T>(
  config: InternalAxiosRequestConfig,
  status: number,
  data: T,
) {
  return {
    data,
    status,
    statusText: String(status),
    headers: {},
    config,
  };
}

function makeAxiosError(
  config: InternalAxiosRequestConfig,
  status: number,
  data: unknown,
) {
  return new AxiosError(
    `Request failed with status code ${status}`,
    'ERR_BAD_RESPONSE',
    config,
    null,
    makeResponse(config, status, data),
  );
}

describe('createHttpClient', () => {
  it('attaches auth and tenant headers and unwraps ApiResult when code is 0', async () => {
    let capturedHeaders: AxiosHeaders | undefined;

    const adapter: AxiosAdapter = async (config) => {
      capturedHeaders = config.headers;
      return makeResponse(config, 200, {
        code: 0,
        message: 'ok',
        data: { id: '123', name: 'Alice' },
      });
    };

    const client = createHttpClient({
      adapter,
      getAccessToken: () => 'at-1',
      getRefreshToken: () => 'rt-1',
      getTenantId: () => '10001',
      onTokensRefreshed: vi.fn(),
      onAuthFailed: vi.fn(),
      onError: vi.fn(),
    });

    const result = await client.get<{ id: string; name: string }>('/users/123');
    expect(result).toEqual({ id: '123', name: 'Alice' });
    expect(capturedHeaders?.get('Authorization')).toBe('Bearer at-1');
    expect(capturedHeaders?.get('X-Tenant-Id')).toBe('10001');
  });

  it('performs single-flight 401 refresh for concurrent requests and retries once', async () => {
    let accessToken = 'expired-token';
    let refreshToken = 'rt-1';
    let refreshCalls = 0;

    const onTokensRefreshed = vi.fn((tokens: TokenPair) => {
      accessToken = tokens.accessToken;
      refreshToken = tokens.refreshToken;
    });
    const onAuthFailed = vi.fn();
    const onError = vi.fn();

    const adapter: AxiosAdapter = async (config) => {
      if (config.url === '/auth/refresh') {
        refreshCalls += 1;
        await new Promise((resolve) => setTimeout(resolve, 15));
        return makeResponse(config, 200, {
          code: 0,
          message: 'ok',
          data: { accessToken: 'fresh-token', refreshToken: 'rt-2' },
        });
      }

      const authHeader = config.headers?.get('Authorization');
      if (authHeader !== 'Bearer fresh-token') {
        throw makeAxiosError(config, 401, {
          code: 401,
          message: 'Unauthorized',
          data: null,
        });
      }

      return makeResponse(config, 200, {
        code: 0,
        message: 'ok',
        data: { url: config.url },
      });
    };

    const client = createHttpClient({
      adapter,
      getAccessToken: () => accessToken,
      getRefreshToken: () => refreshToken,
      onTokensRefreshed,
      onAuthFailed,
      onError,
    });

    const [r1, r2, r3] = await Promise.all([
      client.get<{ url: string }>('/users'),
      client.get<{ url: string }>('/roles'),
      client.get<{ url: string }>('/menus/tree'),
    ]);

    expect(r1.url).toBe('/users');
    expect(r2.url).toBe('/roles');
    expect(r3.url).toBe('/menus/tree');
    expect(refreshCalls).toBe(1);
    expect(onTokensRefreshed).toHaveBeenCalledTimes(1);
    expect(onTokensRefreshed).toHaveBeenCalledWith({
      accessToken: 'fresh-token',
      refreshToken: 'rt-2',
    });
    expect(onAuthFailed).not.toHaveBeenCalled();
    expect(onError).not.toHaveBeenCalled();
  });

  it('calls onAuthFailed when refresh fails or retry still returns 401', async () => {
    const onAuthFailed = vi.fn();
    const onTokensRefreshed = vi.fn();
    let refreshCalls = 0;

    const adapter: AxiosAdapter = async (config) => {
      if (config.url === '/auth/refresh') {
        refreshCalls += 1;
        throw makeAxiosError(config, 401, {
          code: 401,
          message: 'Refresh token revoked',
          data: null,
        });
      }
      throw makeAxiosError(config, 401, {
        code: 401,
        message: 'Token expired',
        data: null,
      });
    };

    const client = createHttpClient({
      adapter,
      getAccessToken: () => 'bad-at',
      getRefreshToken: () => 'bad-rt',
      onTokensRefreshed,
      onAuthFailed,
    });

    await expect(client.get('/users')).rejects.toBeInstanceOf(ApiClientError);
    expect(refreshCalls).toBe(1);
    expect(onTokensRefreshed).not.toHaveBeenCalled();
    expect(onAuthFailed).toHaveBeenCalled();

    // When retry still returns 401 after a successful refresh, it must not refresh again
    let secondRefreshCalls = 0;
    const onAuthFailedRetry = vi.fn();
    const always401Client = createHttpClient({
      adapter: async (config) => {
        if (config.url === '/auth/refresh') {
          secondRefreshCalls += 1;
          return makeResponse(config, 200, {
            code: 0,
            message: 'ok',
            data: { accessToken: 'new-at', refreshToken: 'new-rt' },
          });
        }
        throw makeAxiosError(config, 401, { code: 401, message: 'Still 401', data: null });
      },
      getAccessToken: () => 'old-at',
      getRefreshToken: () => 'rt-ok',
      onTokensRefreshed: vi.fn(),
      onAuthFailed: onAuthFailedRetry,
    });

    await expect(always401Client.get('/users')).rejects.toBeInstanceOf(ApiClientError);
    expect(secondRefreshCalls).toBe(1);
    expect(onAuthFailedRetry).toHaveBeenCalledTimes(1);
  });

  it('handles 403 forbidden and non-zero business error codes', async () => {
    const onError = vi.fn();
    const onAuthFailed = vi.fn();

    const adapter: AxiosAdapter = async (config) => {
      if (config.url === '/forbidden') {
        throw makeAxiosError(config, 403, {
          code: 403,
          message: '无权访问该资源',
          data: null,
        });
      }
      return makeResponse(config, 200, {
        code: 4001,
        message: '账号已存在',
        data: null,
      });
    };

    const client = createHttpClient({
      adapter,
      getAccessToken: () => 'at-1',
      getRefreshToken: () => 'rt-1',
      onTokensRefreshed: vi.fn(),
      onAuthFailed,
      onError,
    });

    await expect(client.get('/forbidden')).rejects.toMatchObject({
      name: 'ApiClientError',
      code: 403,
      httpStatus: 403,
      message: '无权访问该资源',
    });

    await expect(client.post('/users', { account: 'dup' })).rejects.toMatchObject({
      name: 'ApiClientError',
      code: 4001,
      message: '账号已存在',
    });

    expect(onError).toHaveBeenCalledTimes(2);
    expect(onAuthFailed).not.toHaveBeenCalled();
  });
});

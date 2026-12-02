import { describe, expect, it } from 'vitest';
import { formatDateTime } from '@/core/dateTime';

describe('pda dateTime helper', () => {
  it('formats bare UTC strings identically to Z-suffixed strings in local timezone', () => {
    expect(formatDateTime(null)).toBe('-');
    expect(formatDateTime('2026-12-02T09:30:00')).toBe(
      formatDateTime('2026-12-02T09:30:00Z'),
    );
  });
});

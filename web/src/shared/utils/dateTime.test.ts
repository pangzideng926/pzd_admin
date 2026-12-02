import { describe, expect, it } from 'vitest';
import {
  formatDate,
  formatDateTime,
  fromDateTimeLocalInput,
  parseApiDateTime,
  toDateTimeLocalInput,
} from './dateTime';

describe('shared dateTime utilities', () => {
  it('treats bare ISO datetime strings as UTC when parsing and preserves date-only strings', () => {
    const bareParsed = parseApiDateTime('2026-12-02T09:30:00');
    const explicitParsed = parseApiDateTime('2026-12-02T09:30:00Z');
    expect(bareParsed.valueOf()).toBe(explicitParsed.valueOf());

    expect(formatDate('2026-12-02')).toBe('2026-12-02');
    expect(formatDateTime(null)).toBe('-');
  });

  it('round-trips datetime-local input between local UI format and UTC ISO string', () => {
    const localInput = toDateTimeLocalInput('2026-12-02T09:30:00Z');
    expect(localInput).toMatch(/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}$/);
    const submitted = fromDateTimeLocalInput(localInput);
    expect(submitted).toBe('2026-12-02T09:30:00.000Z');
  });
});

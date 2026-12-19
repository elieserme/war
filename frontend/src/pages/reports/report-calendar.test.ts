import {
  reportDateTime,
  reportToday,
  resolvePeriod,
} from '@/api/report-calendar';
import { describe, expect, it } from 'vitest';

describe('report dates in São Paulo', () => {
  it('switches year at midnight in São Paulo even if UTC is already in January', () => {
    const before = new Date('2027-01-01T02:59:59Z');
    const after = new Date('2027-01-01T03:00:00Z');
    expect(reportToday(before)).toBe('2026-12-31');
    expect(reportDateTime(before.toISOString())).toContain('23:59');
    expect(resolvePeriod('today', after)).toEqual({
      dateFrom: '2027-01-01',
      dateTo: '2027-01-01',
    });
    expect(resolvePeriod('yesterday', after)).toEqual({
      dateFrom: '2026-12-31',
      dateTo: '2026-12-31',
    });
    expect(resolvePeriod('week', after)).toEqual({
      dateFrom: '2026-12-26',
      dateTo: '2027-01-01',
    });
    expect(resolvePeriod('previous', after)).toEqual({
      dateFrom: '2026-12-01',
      dateTo: '2026-12-31',
    });
  });
  it('keeps leap day and the inclusive end of partial periods', () => {
    const date = new Date('2024-03-15T12:00:00Z');
    expect(resolvePeriod('previous', date)).toEqual({
      dateFrom: '2024-02-01',
      dateTo: '2024-02-29',
    });
    expect(resolvePeriod('month', date)).toEqual({
      dateFrom: '2024-03-01',
      dateTo: '2024-03-15',
    });
    expect(resolvePeriod('year', date)).toEqual({
      dateFrom: '2024-01-01',
      dateTo: '2024-03-15',
    });
  });
});

import { describe, expect, it } from 'vitest';
import { safeReturnTo } from './navigation';

describe('safeReturnTo', () => {
  it.each(['/trips', '/properties/123?checkIn=2026-01-01', '/'])('keeps in-app path %s', (path) => {
    expect(safeReturnTo(path)).toBe(path);
  });

  it.each([
    null,
    '',
    '//evil.example/phish',
    '/\\evil.example/phish',
    'https://evil.example/phish',
    'javascript:alert(1)',
    'trips',
    '/\tevil',
    '/%0a',
  ])('falls back to home for %s', (value) => {
    const result = safeReturnTo(value as string | null);
    expect(result.startsWith('/')).toBe(true);
    expect(result.startsWith('//')).toBe(false);
    expect(result).not.toContain('evil');
  });
});

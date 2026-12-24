import { describe, expect, it } from 'vitest';
import { createTemporaryPassword, unmetPasswordRules } from './user-administration';

describe('temporary passwords', () => {
  it('names each unmet part of the server password rule', () => {
    expect(unmetPasswordRules('')).toEqual(['length', 'upper', 'lower', 'digit', 'symbol']);
    expect(unmetPasswordRules('abcdefgh')).toEqual(['upper', 'digit', 'symbol']);
    expect(unmetPasswordRules('Abc1#')).toEqual(['length']);
    expect(unmetPasswordRules('Abcdef1#')).toEqual([]);
  });

  it('meets every rule whatever the random source answers', () => {
    const sources = [
      () => 0,
      (max: number) => max - 1,
      ...Array.from({ length: 200 }, (_, seed) => {
        let state = seed + 1;
        return (max: number) => (state = (state * 48271) % 2147483647) % max;
      }),
    ];
    for (const source of sources) {
      const password = createTemporaryPassword(source);
      expect(password).toHaveLength(16);
      expect(unmetPasswordRules(password)).toEqual([]);
      expect(password).not.toMatch(/[0O1lI]/);
    }
  });
});

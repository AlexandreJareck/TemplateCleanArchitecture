import { AccessTokenStore } from './access-token-store';

describe('AccessTokenStore', () => {
  it('keeps the token in memory only and forgets it on clear', () => {
    const store = new AccessTokenStore();
    expect(store.token).toBeUndefined();
    store.set('synthetic-token');
    expect(store.token).toBe('synthetic-token');
    expect(JSON.stringify(store)).not.toContain('synthetic-token');
    expect(localStorage).toHaveLength(0);
    expect(sessionStorage).toHaveLength(0);
    store.clear();
    expect(store.token).toBeUndefined();
  });
});

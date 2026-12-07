import { RECENT_MAX, addRecentSearch, clearAllRecentSearches, clearRecentSearches, readRecentSearches } from './recent-searches';

describe('recent searches (BR12)', () => {
  beforeEach(() => localStorage.clear());
  afterEach(() => vi.restoreAllMocks());

  it('keeps history per user + company (AC17)', () => {
    addRecentSearch('u1', 'c1', 'rice');
    addRecentSearch('u1', 'c2', 'oil');
    addRecentSearch('u2', 'c1', 'salt');
    expect(readRecentSearches('u1', 'c1')).toEqual(['rice']);
    expect(readRecentSearches('u1', 'c2')).toEqual(['oil']);
    expect(readRecentSearches('u2', 'c1')).toEqual(['salt']);
  });

  it('puts the latest first, de-duplicates case-insensitively and caps the list', () => {
    addRecentSearch('u1', 'c1', 'Rice');
    addRecentSearch('u1', 'c1', 'oil');
    expect(addRecentSearch('u1', 'c1', 'rice')).toEqual(['rice', 'oil']);
    for (let i = 0; i < RECENT_MAX + 3; i++) addRecentSearch('u1', 'c1', `t${i}`);
    expect(readRecentSearches('u1', 'c1')).toHaveLength(RECENT_MAX);
  });

  it('ignores blank terms and missing identity', () => {
    expect(addRecentSearch('u1', 'c1', '   ')).toEqual([]);
    expect(addRecentSearch('', 'c1', 'x')).toEqual([]);
    expect(readRecentSearches('u1', '')).toEqual([]);
  });

  it('clear removes one history; clearAll (logout) removes every user and company but nothing else', () => {
    addRecentSearch('u1', 'c1', 'a');
    addRecentSearch('u2', 'c2', 'b');
    localStorage.setItem('sellora.sidebarOpen', 'true');
    clearRecentSearches('u1', 'c1');
    expect(readRecentSearches('u1', 'c1')).toEqual([]);
    expect(readRecentSearches('u2', 'c2')).toEqual(['b']);
    clearAllRecentSearches();
    expect(readRecentSearches('u2', 'c2')).toEqual([]);
    expect(localStorage.getItem('sellora.sidebarOpen')).toBe('true');
  });

  it('tolerates corrupt data and failing storage', () => {
    localStorage.setItem('sellora.recentSearches.u1.c1', '{not json');
    expect(readRecentSearches('u1', 'c1')).toEqual([]);
    localStorage.setItem('sellora.recentSearches.u1.c1', '{"a":1}');
    expect(readRecentSearches('u1', 'c1')).toEqual([]);
    vi.spyOn(Storage.prototype, 'getItem').mockImplementation(() => {
      throw new Error('blocked');
    });
    vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
      throw new Error('full');
    });
    vi.spyOn(Storage.prototype, 'removeItem').mockImplementation(() => {
      throw new Error('blocked');
    });
    expect(readRecentSearches('u1', 'c1')).toEqual([]);
    expect(() => addRecentSearch('u1', 'c1', 'x')).not.toThrow();
    expect(() => clearRecentSearches('u1', 'c1')).not.toThrow();
    expect(() => clearAllRecentSearches()).not.toThrow();
  });
});

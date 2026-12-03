import { describe, expect, it } from 'vitest';
import type { AccountOption } from './cash-bank.models';
import { accountOptionLabel, accountShortfall, defaultAccountId, shortfallMessage } from './cash-bank.service';

const till: AccountOption = { id: 'till', name: 'Counter 1', kind: 'Cash', balance: 800, overdraftLimit: 0 };
const bank: AccountOption = { id: 'bank', name: 'SBI', kind: 'Bank', balance: 500, overdraftLimit: 1000 };
const hidden: AccountOption = { id: 'shared', name: 'Head office', kind: 'Bank', balance: null, overdraftLimit: null };
const options = [till, bank, hidden];

describe('payment account helpers (FI-D59)', () => {
  it('labels an account with its balance only when the caller may see it', () => {
    expect(accountOptionLabel(till)).toBe('Counter 1 (balance 800.00)');
    expect(accountOptionLabel(hidden)).toBe('Head office');
  });

  it('reports the shortfall against balance plus overdraft limit', () => {
    expect(accountShortfall(options, 'till', 800)).toBeNull();
    expect(accountShortfall(options, 'till', 1000)).toBe(200);
    expect(accountShortfall(options, 'bank', 1500)).toBeNull();
    expect(accountShortfall(options, 'bank', 1500.01)).toBe(0.01);
  });

  it('stays silent with no account, no amount or a hidden balance', () => {
    expect(accountShortfall(options, '', 5000)).toBeNull();
    expect(accountShortfall(options, 'till', null)).toBeNull();
    expect(accountShortfall(options, 'shared', 1_000_000)).toBeNull();
    expect(shortfallMessage(options, 'till', 100)).toBeNull();
  });

  it('words the warning with the shortfall', () => {
    expect(shortfallMessage(options, 'till', 1000)).toContain('short by 200.00');
  });

  it('still picks the default account by payment method', () => {
    expect(defaultAccountId(options, 'Cash')).toBe('till');
    expect(defaultAccountId(options, 'Upi')).toBe('bank');
  });
});

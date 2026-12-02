import { PUSH_LINK_PARAM, pushLinkNotificationId } from './push-link';

describe('push deep link (N5)', () => {
  const id = '3f2b8c1e-9a4d-4e6b-8c2a-1d5e7f9a0b3c';

  it('reads a GUID from ?notification=', () => {
    expect(pushLinkNotificationId(`?${PUSH_LINK_PARAM}=${id}`)).toBe(id);
    expect(pushLinkNotificationId(`?x=1&${PUSH_LINK_PARAM}=${id.toUpperCase()}`)).toBe(id.toUpperCase());
  });

  it('ignores a missing or non-GUID value', () => {
    expect(pushLinkNotificationId('')).toBeNull();
    expect(pushLinkNotificationId(`?${PUSH_LINK_PARAM}=`)).toBeNull();
    expect(pushLinkNotificationId(`?${PUSH_LINK_PARAM}=../../admin`)).toBeNull();
    expect(pushLinkNotificationId(`?${PUSH_LINK_PARAM}=${id}x`)).toBeNull();
  });
});

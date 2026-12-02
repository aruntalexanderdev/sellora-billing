import { inject } from '@angular/core';
import { Router } from '@angular/router';
import { ContextService } from '../../../core/context/context.service';
import { NotificationsStore } from '../notifications.store';

/** Query parameter a push notification's click opens (`/?notification=<id>`, set by the server in the push payload). */
export const PUSH_LINK_PARAM = 'notification';

const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

/** The notification id carried by a push deep link, or null when absent or not a GUID (never trusted beyond that). */
export function pushLinkNotificationId(search: string): string | null {
  const id = new URLSearchParams(search).get(PUSH_LINK_PARAM);
  return id && GUID.test(id) ? id : null;
}

/**
 * N5: handles a push click that landed on `/?notification=<id>`. Removes the parameter from the address bar, waits for the
 * company context, then runs the store's normal open flow (access check, branch switch, navigation, friendly message when
 * the notification or document is gone). Call once from the signed-in shell.
 */
export function openPushLinkOnce(search: string = window.location.search): void {
  const id = pushLinkNotificationId(search);
  if (!id) return;
  const router = inject(Router);
  const context = inject(ContextService);
  const store = inject(NotificationsStore);
  void router.navigate([], { queryParams: { [PUSH_LINK_PARAM]: null }, queryParamsHandling: 'merge', replaceUrl: true })
    .then(() => context.whenSettled())
    .then((status) => {
      if (status === 'ready') return store.open({ id });
      return undefined;
    })
    .catch(() => undefined);
}

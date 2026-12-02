/** Mirrors Sellora.Api Contracts for N5 (camelCase). */
export interface VapidPublicKeyDto {
  publicKey: string;
}

export interface PushSubscriptionRequest {
  endpoint: string;
  p256dh: string;
  auth: string;
  userAgent?: string;
}

/**
 * hidden: unsupported browser or push not configured (VAPID 404) - the option is not shown.
 * ios-install: iPhone/iPad in Safari outside the home-screen app (AC54).
 */
export type PushState = 'checking' | 'hidden' | 'ios-install' | 'off' | 'enabled' | 'blocked';

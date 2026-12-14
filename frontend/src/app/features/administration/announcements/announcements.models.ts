import type { AiAssistedFieldRequest } from '../../../shared/ai/ai.models';
// Mirrors the Sellora.Api announcement DTO records (camelCase). Spec: docs/features/notifications.md "API contract" (N3).

export type AnnouncementPriority = 'Info' | 'Warning';
export type AnnouncementStatus = 'Scheduled' | 'Active' | 'Expired' | 'Recalled';

export const TITLE_MAX = 120;
export const MESSAGE_MAX = 1000;
export const RECALL_REASON_MAX = 500;

export interface AnnouncementDto {
  id: string;
  title: string;
  message: string;
  priority: AnnouncementPriority;
  senderName: string;
  branchIds: string[];
  roleIds: string[];
  scheduledAt?: string | null;
  expiresAt?: string | null;
  createdAt: string;
  recalledAt?: string | null;
  recipientCountAtSend?: number | null;
  status: AnnouncementStatus;
}

export interface AnnouncementTargetsRequest {
  branchIds: string[];
  roleIds: string[];
}

export interface AnnouncementPreviewDto {
  recipientCount: number;
}

export interface CreateAnnouncementRequest {
  title: string;
  message: string;
  priority: AnnouncementPriority;
  branchIds: string[];
  roleIds: string[];
  scheduledAt?: string | null;
  expiresAt?: string | null;
  aiAssistedFields?: AiAssistedFieldRequest[];
}

export interface RecallRequest {
  reason: string;
  aiAssistedFields?: AiAssistedFieldRequest[];
}

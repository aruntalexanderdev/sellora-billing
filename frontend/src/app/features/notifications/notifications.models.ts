// Mirrors the Sellora.Api notification DTO records (camelCase). Spec: docs/features/notifications.md "API contract".

export type NotificationTab = 'all' | 'action' | 'stock' | 'purchase' | 'masters' | 'announcements';
export type NotificationKind = 'Action' | 'Info';
export type NotificationPriority = 'Action' | 'Warning' | 'Info';
export type NotificationCategory = 'Stock' | 'Purchase' | 'Masters' | 'Announcements';

export interface BranchLabelDto {
  id: string;
  name: string;
}

export interface NotificationDto {
  id: string;
  type: string;
  category: string;
  kind: string;
  priority: string;
  publishedAt: string;
  actorName?: string | null;
  actorBranchName?: string | null;
  branchId?: string | null;
  branches: BranchLabelDto[];
  documentType?: string | null;
  documentId?: string | null;
  documentNo?: string | null;
  groupKey: string;
  actionType?: string | null;
  isOpen: boolean;
  payload: Record<string, unknown> | null;
  payloadVersion: number;
}

export interface NotificationCountDto {
  unread: number;
  unreadActions: number;
  latest?: string | null;
}

export interface PendingActionItemDto {
  notificationId: string;
  documentType?: string | null;
  documentId?: string | null;
  documentNo?: string | null;
  branchId?: string | null;
  branchName?: string | null;
  publishedAt: string;
}

export interface PendingActionGroupDto {
  actionType: string;
  count: number;
  items: PendingActionItemDto[];
}

export interface PendingActionsDto {
  total: number;
  groups: PendingActionGroupDto[];
}

export type NotificationTargetStatus = 'Ok' | 'NotFound' | 'NoAccess';

export interface NotificationTargetDto {
  status: NotificationTargetStatus;
  documentType?: string | null;
  documentId?: string | null;
  switchToBranchId?: string | null;
}

export interface MarkReadRequest {
  ids: string[];
}

export interface ReadAllRequest {
  upTo?: string | null;
}

/** Group of notifications of one document (BR12); `items` are newest first. */
export interface NotificationGroup {
  key: string;
  items: NotificationDto[];
  /** Newest item. */
  head: NotificationDto;
  isAction: boolean;
}

import type { NotificationDto } from './notifications.models';

/** Test fixture builder (kept out of *.spec.ts so several specs share it). */
export function notif(over: Partial<NotificationDto> = {}): NotificationDto {
  return {
    id: 'n1', type: 'transfer.requested', category: 'Stock', kind: 'Action', priority: 'Action', publishedAt: '2026-12-01T10:00:00Z',
    actorName: 'usr_2', actorBranchName: 'Branch A', branchId: 'b-a', branches: [{ id: 'b-a', name: 'Branch A' }],
    documentType: 'StockTransfer', documentId: 'd1', documentNo: 'TR-0042', groupKey: 'StockTransfer:d1', actionType: 'transfer.approve',
    isOpen: true, payload: {}, payloadVersion: 1, ...over,
  };
}

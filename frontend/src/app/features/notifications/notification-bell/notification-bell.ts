import { NgTemplateOutlet } from '@angular/common';
import { Component, ElementRef, HostListener, OnInit, computed, inject, signal } from '@angular/core';
import { renderNotification, relativeTime } from '../notification-renderer';
import type { NotificationDto, NotificationGroup, NotificationTab } from '../notifications.models';
import { NotificationsStore } from '../notifications.store';
import { PushOptIn } from '../push/push-optin';
import { WebPushService } from '../push/web-push.service';

export const NOTIFICATION_TABS: { id: NotificationTab; label: string }[] = [
  { id: 'all', label: 'All' },
  { id: 'action', label: 'Action needed' },
  { id: 'stock', label: 'Stock' },
  { id: 'purchase', label: 'Purchase' },
  { id: 'masters', label: 'Masters' },
  { id: 'announcements', label: 'Announcements' },
];

@Component({
  selector: 'app-notification-bell',
  standalone: true,
  imports: [NgTemplateOutlet, PushOptIn],
  templateUrl: './notification-bell.html',
  styleUrl: './notification-bell.scss',
})
export class NotificationBell implements OnInit {
  readonly store = inject(NotificationsStore);
  private readonly push = inject(WebPushService);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);

  readonly tabs = NOTIFICATION_TABS;
  readonly open = signal(false);
  readonly expanded = signal<ReadonlySet<string>>(new Set());

  readonly ariaLabel = computed(() => {
    const n = this.store.unread();
    return n > 0 ? `Notifications, ${n > 99 ? 'more than 99' : n} unread` : 'Notifications';
  });
  readonly pinned = computed(() => this.store.groups().filter((g) => g.isAction));
  readonly others = computed(() => this.store.groups().filter((g) => !g.isAction));

  ngOnInit(): void {
    this.store.start();
    void this.push.init(); // registers the worker and reads state; never prompts (AC48)
  }

  toggle(): void {
    this.setOpen(!this.open());
  }

  close(): void {
    this.setOpen(false);
  }

  private setOpen(v: boolean): void {
    this.open.set(v);
    this.store.setPanelOpen(v);
  }

  @HostListener('document:click', ['$event'])
  onDocumentClick(event: Event): void {
    if (this.open() && !this.host.nativeElement.contains(event.target as Node)) this.close();
  }

  @HostListener('document:keydown.escape')
  onEscape(): void {
    if (this.open()) this.close();
  }

  selectTab(tab: NotificationTab): void {
    void this.store.loadTab(tab);
  }

  render(n: NotificationDto) {
    return renderNotification(n);
  }

  when(n: NotificationDto): string {
    return relativeTime(n.publishedAt);
  }

  branchLabel(n: NotificationDto): string {
    return n.branches.map((b) => b.name).join(' → ');
  }

  tone(n: NotificationDto): 'red' | 'amber' | 'blue' {
    return n.priority === 'Action' ? 'red' : n.priority === 'Warning' ? 'amber' : 'blue';
  }

  isExpanded(key: string): boolean {
    return this.expanded().has(key);
  }

  toggleExpand(key: string): void {
    this.expanded.update((s) => {
      const next = new Set(s);
      if (!next.delete(key)) next.add(key);
      return next;
    });
  }

  tickGroup(g: NotificationGroup): void {
    void this.store.markRead(g.items.map((i) => i.id).slice(0, 200));
  }

  tickItem(n: NotificationDto): void {
    void this.store.markRead([n.id]);
  }

  async go(n: NotificationDto): Promise<void> {
    const result = await this.store.open(n);
    if (result === 'opened') this.close();
  }

  readAll(): void {
    void this.store.readAll();
  }

  toggleChime(event: Event): void {
    this.store.setChime((event.target as HTMLInputElement).checked);
  }
}

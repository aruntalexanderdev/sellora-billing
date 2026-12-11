import { problemMessage, toProblem } from '../../../../core/http/api-errors';
import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, Router } from '@angular/router';
import { UiDataTable } from '../../../../shared/ui/data-table/data-table';
import { UiButton } from '../../../../shared/ui/button/button';
import type { DataTableColumn, DataTableRow, DataTableState } from '../../../../shared/ui/data-table/data-table.types';
import { ToastService } from '../../../../shared/ui/toast/toast.service';
import { ConfirmDialogService } from '../../../../shared/ui/confirm-dialog/confirm-dialog.service';
import { AuthService } from '../../../../core/auth/auth.service';
import { ContextService } from '../../../../core/context/context.service';
import { UsersService } from '../users.service';
import { RolesService } from '../../roles/roles.service';
import type { RoleListItem } from '../../roles/roles.models';
import { userAdminMode } from '../users.logic';
import type { UserListItem } from '../users.models';
import { HelpLink } from '../../../../shared/ui/help-link/help-link';
import { HELP_TARGETS } from '../../../manuals/manuals.catalog';

const COLS: DataTableColumn[] = [
  { label: 'User', align: 'left' },
  { label: 'Role', align: 'left' },
  { label: 'Status', align: 'left' },
  { label: 'Last sign-in', align: 'left' },
  { label: '', align: 'right' },
];

@Component({
  selector: 'app-user-list',
  standalone: true,
  imports: [UiDataTable, UiButton, HelpLink],
  templateUrl: './user-list.html',
  styleUrl: './user-list.scss',
})
export class UserList implements OnInit {
  readonly help = HELP_TARGETS.usersAccess;
  private readonly usersService = inject(UsersService);
  private readonly rolesService = inject(RolesService);
  private readonly toast = inject(ToastService);
  private readonly confirm = inject(ConfirmDialogService);
  private readonly auth = inject(AuthService);
  private readonly context = inject(ContextService);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);

  readonly cols = COLS;
  readonly search = signal('');
  readonly page = signal(1);
  readonly state = signal<DataTableState>('loading');
  readonly items = signal<UserListItem[]>([]);
  readonly total = signal(0);
  readonly roles = signal<RoleListItem[]>([]);

  readonly canCreate = computed(() => this.auth.hasAnyPermission(['Users.Create', 'Branch.Users.Create']));
  readonly hasMore = computed(() => this.page() * 20 < this.total());
  readonly canEdit = computed(() => this.auth.hasAnyPermission(['Users.Edit', 'Branch.Users.Edit']));
  readonly canDisable = computed(() => this.auth.hasAnyPermission(['Users.Disable', 'Branch.Users.Disable']));
  readonly canResetPassword = computed(() => this.auth.hasAnyPermission(['Users.ResetPassword', 'Branch.Users.ResetPassword']));

  readonly rows = computed<DataTableRow[]>(() =>
    this.items().map((u) => ({
      cells: [
        { kind: 'text', text: `${u.firstName} ${u.lastName}`, sub: u.email, weight: '600', wrap: 'normal' },
        { kind: 'text', text: u.roleName, color: 'var(--color-text-muted)' },
        { kind: 'badge', text: u.status, tone: u.status === 'Active' ? 'good' : u.status === 'Invited' ? 'info' : 'mute' },
        { kind: 'text', text: u.lastLoginAt ? new Date(u.lastLoginAt).toLocaleString() : '—', color: 'var(--color-text-muted)' },
        {
          kind: 'actions',
          actions: [
            { label: 'Access & roles', onClick: () => this.router.navigate(['/administration/users', u.id, 'access']) },
            ...(this.canEdit() ? [{ label: 'Edit', onClick: () => this.router.navigate(['/administration/users', u.id, 'edit']) }] : []),
            ...(this.canResetPassword() ? [{ label: 'Reset password', onClick: () => this.resetPassword(u) }] : []),
            ...(this.canDisable()
              ? [{ label: u.status === 'Disabled' ? 'Activate' : 'Deactivate', onClick: () => this.toggleStatus(u) }]
              : []),
          ],
        },
      ],
    })),
  );

  ngOnInit(): void {
    // Branch-only admins get 403 on company roles: list the working branch's roles instead.
    const branchId = this.context.workingBranchId() ?? this.context.workingBranch()?.id ?? null;
    const branchMode = userAdminMode((c) => this.auth.hasPermission(c), 'Users.View', 'Branch.Users.View') === 'branch';
    const roles$ = branchMode ? this.rolesService.list({ scope: 'Branch', branchId }) : this.rolesService.list();
    roles$.subscribe({ next: (roles) => this.roles.set(roles) });
    // Deep link from a "password reset requested" notification (forgot-password AC8).
    this.search.set(this.route.snapshot.queryParamMap.get('search') ?? '');
    this.load();
  }

  onSearch(value: string): void {
    this.search.set(value);
    this.page.set(1);
    this.load();
  }

  onPageChange(page: number): void {
    this.page.set(page);
    this.load();
  }

  retry(): void {
    this.load();
  }

  goToCreate(): void {
    this.router.navigate(['/administration/users/new']);
  }

  private load(): void {
    this.state.set('loading');
    this.usersService.list({ search: this.search(), page: this.page() }).subscribe({
      next: (res) => {
        this.items.set(res.items);
        this.total.set(res.total);
        this.state.set('ready');
      },
      error: () => this.state.set('error'),
    });
  }

  private toggleStatus(u: UserListItem): void {
    const disabling = u.status !== 'Disabled';
    this.confirm
      .ask({
        title: disabling ? `Deactivate ${u.firstName} ${u.lastName}?` : `Activate ${u.firstName} ${u.lastName}?`,
        body: disabling
          ? 'They will no longer be able to sign in. This can be reversed later.'
          : 'They will be able to sign in again.',
        confirmLabel: disabling ? 'Deactivate' : 'Activate',
        destructive: disabling,
      })
      .then((confirmed) => {
        if (!confirmed) return;
        this.usersService.setStatus(u.id, disabling ? 'Disabled' : 'Active').subscribe({
          next: () => {
            this.toast.show(`${u.firstName} ${u.lastName} ${disabling ? 'deactivated' : 'activated'}.`);
            this.load();
          },
          error: (err) => this.toast.error(problemMessage(toProblem(err), 'Could not update this user.')),
        });
      });
  }

  private resetPassword(u: UserListItem): void {
    this.confirm
      .ask({
        title: `Reset password for ${u.firstName} ${u.lastName}?`,
        body: 'A new temporary password will be generated. Share it with them directly — email delivery is not wired up in Phase 1.',
        confirmLabel: 'Generate password',
      })
      .then((confirmed) => {
        if (!confirmed) return;
        this.usersService.resetPassword(u.id).subscribe({
          next: (res) => this.toast.show(`Temporary password for ${u.username}: ${res.temporaryPassword}`, 8000),
          error: (err) => this.toast.error(problemMessage(toProblem(err), 'Could not reset the password.')),
        });
      });
  }
}

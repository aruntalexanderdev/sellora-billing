import { HttpErrorResponse } from '@angular/common/http';
import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { applyProblem, toProblem } from '../../core/http/api-errors';
import type {
  AiCapability, AiConnection, AiConnectionTest, AiPlatformStatus, AiProviderType, CreateAiConnectionRequest, UpdateAiConnectionRequest,
} from '../../shared/ai/ai.models';
import { UiButton } from '../../shared/ui/button/button';
import { UiDataTable } from '../../shared/ui/data-table/data-table';
import type { DataTableColumn, DataTableRow, DataTableState } from '../../shared/ui/data-table/data-table.types';
import { UiModal } from '../../shared/ui/modal/modal';
import { ToastService } from '../../shared/ui/toast/toast.service';
import { PlatformService } from './platform.service';

export const PROVIDER_LABELS: Record<AiProviderType, string> = {
  OpenAi: 'OpenAI', Anthropic: 'Anthropic', Gemini: 'Google Gemini', AzureOpenAi: 'Azure OpenAI', OpenAiCompatible: 'OpenAI-compatible (custom endpoint)',
};
const PROVIDERS = Object.keys(PROVIDER_LABELS) as AiProviderType[];
const NEEDS_ENDPOINT: readonly AiProviderType[] = ['AzureOpenAi', 'OpenAiCompatible'];

export const KEY_RING_WARNING = 'Stored API keys are not protected by Key Vault/certificate';
export const CONCURRENCY_MESSAGE = 'This connection was changed by someone else. Reload and try again.';

const COLS: DataTableColumn[] = [
  { label: 'Name', align: 'left' },
  { label: 'Provider / model', align: 'left' },
  { label: 'Status', align: 'left' },
  { label: 'API key', align: 'left' },
  { label: 'Last test', align: 'left' },
  { label: 'Last error', align: 'left' },
  { label: '', align: 'right' },
];

/** Platform console: the AI provider connections companies use through the "improve text" assist. The API key is write-only. */
@Component({
  selector: 'app-platform-ai-providers',
  standalone: true,
  imports: [ReactiveFormsModule, UiButton, UiDataTable, UiModal],
  templateUrl: './platform-ai-providers.html',
  styleUrl: './platform.scss',
})
export class PlatformAiProviders implements OnInit {
  private readonly fb = inject(FormBuilder);
  private readonly service = inject(PlatformService);
  private readonly toast = inject(ToastService);

  readonly cols = COLS;
  readonly providerLabels = PROVIDER_LABELS;
  readonly keyRingWarning = KEY_RING_WARNING;
  readonly state = signal<DataTableState>('loading');
  readonly items = signal<AiConnection[]>([]);
  readonly status = signal<AiPlatformStatus | null>(null);
  readonly open = signal(false);
  readonly editing = signal<AiConnection | null>(null);
  readonly saving = signal(false);
  readonly banner = signal<string | null>(null);
  readonly conflict = signal(false);
  readonly testing = signal<string | null>(null);
  /** Last Test-connection outcome per connection id this session (the list also carries the persisted one). */
  readonly tests = signal<Record<string, AiConnectionTest>>({});
  private readonly providerType = signal<AiProviderType>('OpenAi');

  readonly form = this.fb.nonNullable.group({
    name: ['', [Validators.required, Validators.maxLength(100)]],
    providerType: ['OpenAi' as AiProviderType, Validators.required],
    capability: ['Text' as AiCapability],
    endpointUrl: [''],
    modelName: ['', [Validators.required, Validators.maxLength(100)]],
    apiKey: [''],
    timeoutSeconds: [15, [Validators.required, Validators.min(1), Validators.max(120)]],
    maxConcurrentRequests: [4, [Validators.required, Validators.min(1), Validators.max(100)]],
    isEnabled: [false],
    isDefault: [false],
  });

  readonly showEndpoint = computed(() => NEEDS_ENDPOINT.includes(this.providerType()));
  /** OpenAiCompatible is offered only when the deployment allows custom endpoints (an existing one stays editable). */
  readonly providerOptions = computed(() => {
    const allowCustom = this.status()?.allowCustomEndpoints === true;
    const current = this.editing()?.providerType;
    return PROVIDERS.filter((p) => p !== 'OpenAiCompatible' || allowCustom || current === p);
  });
  readonly keyPlaceholder = computed(() => {
    const e = this.editing();
    return e?.hasApiKey ? `•••• ${e.apiKeyHint ?? ''} — leave blank to keep` : '';
  });

  readonly rows = computed<DataTableRow[]>(() =>
    this.items().map((c) => ({
      cells: [
        { kind: 'text', text: c.name, sub: c.isDefault ? 'Default' : undefined, weight: '600' },
        { kind: 'text', text: PROVIDER_LABELS[c.providerType], sub: `${c.modelName} · ${c.capability}`, wrap: 'normal' },
        { kind: 'badge', text: c.isEnabled ? 'Enabled' : 'Disabled', tone: c.isEnabled ? 'good' : 'mute' },
        { kind: 'text', text: c.hasApiKey ? `•••• ${c.apiKeyHint ?? ''}`.trim() : 'Not set', color: 'var(--color-text-muted)' },
        { kind: 'text', text: this.testText(c), color: 'var(--color-text-muted)', wrap: 'normal' },
        { kind: 'text', text: c.lastError ? `${c.lastError}${c.lastErrorAt ? ' · ' + new Date(c.lastErrorAt).toLocaleString() : ''}` : '—', color: c.lastError ? 'var(--color-danger-text)' : 'var(--color-text-muted)', wrap: 'normal' },
        {
          kind: 'actions',
          actions: [
            { label: 'Edit', onClick: () => this.startEdit(c) },
            { label: this.testing() === c.id ? 'Testing…' : 'Test', disabled: this.testing() !== null, onClick: () => this.test(c) },
          ],
        },
      ],
    })),
  );

  ngOnInit(): void {
    this.service.aiStatus().subscribe({ next: (s) => this.status.set(s), error: () => this.status.set(null) });
    this.load();
  }

  load(): void {
    this.state.set('loading');
    this.service.aiConnections().subscribe({
      next: (items) => {
        this.items.set(items);
        this.state.set('ready');
      },
      error: () => this.state.set('error'),
    });
  }

  startCreate(): void {
    this.editing.set(null);
    this.form.reset({ name: '', providerType: 'OpenAi', capability: 'Text', endpointUrl: '', modelName: '', apiKey: '', timeoutSeconds: 15, maxConcurrentRequests: 4, isEnabled: false, isDefault: false });
    this.afterOpen('OpenAi');
  }

  startEdit(c: AiConnection): void {
    this.editing.set(c);
    // The key is never prefilled: the control starts empty and a blank value keeps the stored key.
    this.form.reset({
      name: c.name, providerType: c.providerType, capability: c.capability, endpointUrl: c.endpointUrl ?? '', modelName: c.modelName, apiKey: '',
      timeoutSeconds: c.timeoutSeconds, maxConcurrentRequests: c.maxConcurrentRequests, isEnabled: c.isEnabled, isDefault: c.isDefault,
    });
    this.afterOpen(c.providerType);
  }

  private afterOpen(type: AiProviderType): void {
    this.providerType.set(type);
    // Speech arrives with the voice phase: the capability is fixed to Text.
    this.form.controls.capability.disable();
    this.banner.set(null);
    this.conflict.set(false);
    this.open.set(true);
  }

  close(): void {
    this.open.set(false);
    this.form.controls.apiKey.reset('');
    this.editing.set(null);
  }

  onProvider(): void {
    this.providerType.set(this.form.controls.providerType.value);
  }

  reload(): void {
    this.close();
    this.load();
  }

  save(): void {
    this.banner.set(null);
    this.conflict.set(false);
    const edit = this.editing();
    const v = this.form.getRawValue();
    const key = v.apiKey.trim();
    this.form.controls.apiKey.setErrors(!edit && !key ? { required: true } : null);
    this.form.controls.endpointUrl.setErrors(this.showEndpoint() && !v.endpointUrl.trim() ? { required: true } : null);
    if (this.form.invalid) {
      this.form.markAllAsTouched();
      return;
    }
    const common = {
      name: v.name.trim(),
      providerType: v.providerType,
      capability: 'Text' as AiCapability,
      endpointUrl: this.showEndpoint() ? v.endpointUrl.trim() : null,
      modelName: v.modelName.trim(),
      timeoutSeconds: Number(v.timeoutSeconds),
      maxConcurrentRequests: Number(v.maxConcurrentRequests),
      isEnabled: v.isEnabled,
      isDefault: v.isDefault,
    };
    this.saving.set(true);
    const call = edit
      ? this.service.updateAiConnection(edit.id, { ...common, apiKey: key || null, version: edit.version } satisfies UpdateAiConnectionRequest)
      : this.service.createAiConnection({ ...common, apiKey: key } satisfies CreateAiConnectionRequest);
    call.subscribe({
      next: () => {
        this.saving.set(false);
        this.close();
        this.toast.show(edit ? 'AI provider updated.' : 'AI provider added.');
        this.load();
      },
      error: (err: HttpErrorResponse) => {
        this.saving.set(false);
        if (err.status === 409) {
          this.conflict.set(true);
          this.banner.set(CONCURRENCY_MESSAGE);
          return;
        }
        this.banner.set(applyProblem(this.form, toProblem(err)));
      },
    });
  }

  test(c: AiConnection): void {
    this.testing.set(c.id);
    this.service.testAiConnection(c.id).subscribe({
      next: (r) => {
        this.testing.set(null);
        this.tests.update((t) => ({ ...t, [c.id]: r }));
        if (r.ok) this.toast.show(`${c.name}: connection OK (${r.latencyMs} ms).`);
        else this.toast.error(`${c.name}: test failed${r.error ? ' — ' + r.error : ''}.`);
        this.load();
      },
      error: (err: HttpErrorResponse) => {
        this.testing.set(null);
        this.toast.error(applyProblem(this.form, toProblem(err)) ?? 'Could not run the test.');
      },
    });
  }

  private testText(c: AiConnection): string {
    const t = this.tests()[c.id];
    if (t) return t.ok ? `OK · ${t.latencyMs} ms` : `Failed${t.error ? ': ' + t.error : ''}`;
    if (!c.lastTestedAt) return 'Not tested';
    const when = new Date(c.lastTestedAt).toLocaleString();
    return `${c.lastTestResult ?? 'Tested'}${c.lastLatencyMs !== null ? ` · ${c.lastLatencyMs} ms` : ''} · ${when}`;
  }
}

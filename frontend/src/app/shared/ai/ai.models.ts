// Mirrors backend Domain/Ai/AiModels.cs and Api/Contracts/AiContracts.cs (camelCase, enums as strings).

export type AiProviderType = 'OpenAi' | 'Anthropic' | 'Gemini' | 'AzureOpenAi' | 'OpenAiCompatible';
export type AiCapability = 'Text' | 'Speech';
export type AiVoiceMode = 'Off' | 'Browser' | 'Provider';
export type AiAssistMode = 'CorrectEnglish' | 'TranslateToEnglish' | 'Shorter';

export const AI_ASSIST_MODES: readonly AiAssistMode[] = ['CorrectEnglish', 'TranslateToEnglish', 'Shorter'];
export const AI_MODE_LABELS: Record<AiAssistMode, string> = {
  CorrectEnglish: 'Correct English',
  TranslateToEnglish: 'Translate to English',
  Shorter: 'Shorter',
};

/** The DTO property an AI-assisted value is saved in (backend allow-list per save method). */
export type AiAssistField = 'reason' | 'notes' | 'message' | 'title' | 'description' | 'headerLines' | 'footerText' | 'termsText';

/** `unavailableReason` values of GET /ai/capabilities. */
export type AiUnavailableReason = 'deployment_disabled' | 'company_disabled' | 'not_configured' | 'no_permission' | 'monthly_cap_reached';

/** Warning codes of an improve result. */
export type AiWarningCode = 'numbers_changed' | 'exceeds_max_length';

/** `extensions.code` of AI ProblemDetails. */
export type AiErrorCode =
  | 'ai_disabled' | 'ai_not_configured' | 'ai_busy' | 'ai_timeout' | 'ai_provider_error' | 'ai_rate_limited' | 'ai_monthly_cap_reached';

export interface AiCapabilities {
  textAssist: boolean;
  voiceMode: AiVoiceMode;
  languages: string[];
  modes: AiAssistMode[];
  maxInputLength: number;
  unavailableReason: AiUnavailableReason | null;
}

export interface ImproveTextRequest {
  text: string;
  mode: AiAssistMode;
  sourceLanguage?: string | null;
  maxLength?: number | null;
}

export interface ImproveTextResponse {
  suggestion: string;
  changed: boolean;
  warnings: string[];
  detectedLanguage: string | null;
}

/** Audit marker on a save request (D7): carries no text. Optional trailing `aiAssistedFields` (max 2). */
export interface AiAssistedFieldRequest {
  field: AiAssistField;
  mode: AiAssistMode;
  language?: string | null;
}

export interface AiConnection {
  id: string;
  name: string;
  providerType: AiProviderType;
  capability: AiCapability;
  endpointUrl: string | null;
  modelName: string;
  hasApiKey: boolean;
  apiKeyHint: string | null;
  timeoutSeconds: number;
  maxConcurrentRequests: number;
  isEnabled: boolean;
  isDefault: boolean;
  lastTestedAt: string | null;
  lastTestResult: string | null;
  lastLatencyMs: number | null;
  lastError: string | null;
  lastErrorAt: string | null;
  createdAt: string;
  updatedAt: string;
  version: number;
}

export interface CreateAiConnectionRequest {
  name: string;
  providerType: AiProviderType;
  capability: AiCapability;
  endpointUrl: string | null;
  modelName: string;
  apiKey: string;
  timeoutSeconds: number;
  maxConcurrentRequests: number;
  isEnabled: boolean;
  isDefault: boolean;
}

/** A blank `apiKey` keeps the stored key. `version` is the value last read (409 when stale). */
export interface UpdateAiConnectionRequest extends Omit<CreateAiConnectionRequest, 'apiKey'> {
  apiKey: string | null;
  version: number | null;
}

export interface AiConnectionTest {
  ok: boolean;
  latencyMs: number;
  error: string | null;
}

export interface AiPlatformStatus {
  deploymentEnabled: boolean;
  allowCustomEndpoints: boolean;
  keyRingProtected: boolean;
}

export interface AiSettings {
  isEnabled: boolean;
  voiceMode: AiVoiceMode;
  monthlyRequestCap: number | null;
  monthlyTokenCap: number | null;
  enabledAt: string | null;
  enabledByName: string | null;
  requestsThisMonth: number;
  providerConfigured: boolean;
  deploymentEnabled: boolean;
}

export interface UpdateAiSettingsRequest {
  isEnabled: boolean;
  voiceMode: AiVoiceMode;
  monthlyRequestCap: number | null;
  monthlyTokenCap: number | null;
  consentAccepted: boolean;
}

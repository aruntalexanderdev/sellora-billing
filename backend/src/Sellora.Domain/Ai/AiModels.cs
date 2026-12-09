namespace Sellora.Domain.Ai;

// AI assist (docs/features/ai-assist.md). Persisted as strings (HasConversion<string>).

/// <summary>Provider families a platform connection can target.</summary>
public enum AiProviderType { OpenAi, Anthropic, Gemini, AzureOpenAi, OpenAiCompatible }

/// <summary>What a connection is used for. Speech arrives with the voice phase.</summary>
public enum AiCapability { Text, Speech }

/// <summary>Per-company voice input mode. Release 1 accepts Off only.</summary>
public enum AiVoiceMode { Off, Browser, Provider }

/// <summary>Requested text-assist operation (API contract: CorrectEnglish | TranslateToEnglish | Shorter). Output is always English (D8).</summary>
public enum AiAssistMode { CorrectEnglish, TranslateToEnglish, Shorter }

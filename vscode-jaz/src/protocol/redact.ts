import type { JazTraceEvent, TraceMessage } from "./types.js";

export const REDACTION_PLACEHOLDER = "[REDACTED]";

const AUTH_HEADER_RE = /(authorization\s*[:=]\s*(?:bearer|basic|token|apikey)\s+)([^\s"',;}\]]+)/gi;
const JSON_AUTH_RE = /("(?:authorization|x-api-key|api-key|api_key|apikey|access_token|refresh_token|client_secret|apiKey|secret|token|password)"\s*:\s*")([^"\\]*(?:\\.[^"\\]*)*)(")/gi;
const BEARER_RE = /\bBearer\s+[A-Za-z0-9._\-+/=]{8,}/gi;
const KV_SECRET_RE = /((?:x-api-key|api[-_]?key|access[-_]?token|client[-_]?secret)\s*[:=]\s*['"]?)([A-Za-z0-9._\-+/=]{6,})/gi;
const KNOWN_TOKEN_RE = /\b(?:sk-(?:proj-|live-|test-)?[A-Za-z0-9_\-]{12,}|gh[pous]_[A-Za-z0-9]{16,}|github_pat_[A-Za-z0-9_]{20,}|AIza[A-Za-z0-9_\-]{20,})\b/g;
const JWT_RE = /\beyJ[A-Za-z0-9_\-]{10,}\.eyJ[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]{10,}\b/g;

export function redactString(
  text: string | undefined,
  exactSecrets: readonly string[] = []
): string | undefined {
  if (text === undefined || text.length === 0) {
    return text;
  }

  let out = text;
  for (const secret of exactSecrets) {
    if (secret && secret.length >= 4) {
      out = out.split(secret).join(REDACTION_PLACEHOLDER);
    }
  }

  out = out.replace(AUTH_HEADER_RE, `$1${REDACTION_PLACEHOLDER}`);
  out = out.replace(JSON_AUTH_RE, `$1${REDACTION_PLACEHOLDER}$3`);
  out = out.replace(BEARER_RE, `Bearer ${REDACTION_PLACEHOLDER}`);
  out = out.replace(KV_SECRET_RE, `$1${REDACTION_PLACEHOLDER}`);
  out = out.replace(KNOWN_TOKEN_RE, REDACTION_PLACEHOLDER);
  out = out.replace(JWT_RE, REDACTION_PLACEHOLDER);
  return out;
}

export function redactRequired(
  text: string,
  exactSecrets: readonly string[] = []
): string {
  return redactString(text, exactSecrets) ?? "";
}

export function redactTraceMessage(
  message: TraceMessage,
  exactSecrets: readonly string[] = []
): TraceMessage {
  return {
    ...message,
    content: redactRequired(message.content, exactSecrets)
  };
}

export function redactTraceEvent(
  event: JazTraceEvent,
  exactSecrets: readonly string[] = []
): JazTraceEvent {
  return {
    ...event,
    prompt: redactString(event.prompt, exactSecrets),
    responseText: redactString(event.responseText, exactSecrets),
    code: redactString(event.code, exactSecrets),
    stdout: redactString(event.stdout, exactSecrets),
    exception: redactString(event.exception, exactSecrets),
    returnValue: redactString(event.returnValue, exactSecrets),
    messages: event.messages?.map((m) => redactTraceMessage(m, exactSecrets))
  };
}

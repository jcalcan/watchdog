// Typed client for the Watchdog API.
//
// SKILL RULE: the React client NEVER calls Ring directly and NEVER sees Ring
// tokens or secrets. It only talks to the Watchdog backend, which is the single
// server-to-server integration point with Ring. Every type here mirrors the
// backend dashboard DTOs, rendered as camelCase JSON by ASP.NET Core's default
// serializer.
//
// All requests send cookies with `credentials: 'include'` so the session
// cookie (and the wd_csrf cookie) travel with every call. Mutating auth calls
// additionally echo the wd_csrf cookie in an X-CSRF-Token header.

// Base URL of the Watchdog API. Comes from a Vite env var so staging/prod can
// point at the real host; defaults to the local dev backend.
const API_BASE_URL: string =
  import.meta.env.VITE_API_BASE_URL ?? "http://localhost:5000";

/**
 * Thrown when any data call returns 401. Callers at the screen level catch this
 * specifically and route the user back to the sign-in screen with a
 * "your session expired" message.
 */
export class SessionExpiredError extends Error {
  constructor(message = "Your session expired. Please sign in again.") {
    super(message);
    this.name = "SessionExpiredError";
  }
}

/** True when an error is (or wraps) a 401 session-expiry. */
export function isSessionExpired(error: unknown): boolean {
  return error instanceof SessionExpiredError;
}

/**
 * How a device is powered. Mirrors Watchdog.Core.Domain.PowerType, which the
 * API serializes as its integer value (no string enum converter is registered
 * server-side). Modelled as a const object + union rather than a TS `enum`
 * because tsconfig sets `erasableSyntaxOnly`, which forbids runtime enums.
 */
export const PowerType = {
  Unknown: 0,
  Battery: 1,
  LinePowered: 2,
} as const;

export type PowerType = (typeof PowerType)[keyof typeof PowerType];

/** Human-readable label for a {@link PowerType} value. */
export function powerTypeLabel(powerType: PowerType): string {
  switch (powerType) {
    case PowerType.Battery:
      return "Battery";
    case PowerType.LinePowered:
      return "Line-powered";
    default:
      return "Unknown";
  }
}

/**
 * A device as shown in the dashboard list. Mirrors the API's DeviceView record.
 * `removedAt` is set when the device has been removed from the household; the
 * backend does not yet guarantee the field, so a missing/undefined value is
 * treated as "not removed".
 */
export interface Device {
  id: string;
  ringDeviceId: string;
  name: string;
  kind: string | null;
  /** Effective power: manual choice, else Ring-proven, else Unknown. */
  powerType: PowerType;
  /** Power proven by Ring data alone. */
  ringPowerType?: PowerType;
  /** Owner-set power; null/undefined = Auto. */
  manualPowerType?: PowerType | null;
  /** null when the device's online state has never been observed. */
  lastOnlineState: boolean | null;
  lastSeenAt: string | null;
  /** Latest polled/observed battery %; null when the device reports no battery. */
  latestBatteryPercent: number | null;
  /** ISO timestamp when the device was removed; null/undefined means present. */
  removedAt?: string | null;
  /** Latest signal strength as text (e.g. "good"); null when no sample exists. */
  latestSignalStrength?: string | null;
  /** ISO timestamp of the newest health sample; null when none exists. */
  latestSampledAt?: string | null;
  /** Active health conditions (badges), regardless of quiet hours/mutes. */
  attention?: DeviceAttention[];
}

export interface DeviceAttention {
  kind: string;
  reason: string;
  since: string;
  lastSampleAt: string;
}

export interface HealthAttention {
  deviceId: string;
  deviceName: string;
  reason: string;
  since: string;
  lastSampleAt: string;
}

/**
 * Latest signal reading for a device, or null when none is available. Ring
 * reports signal strength as a qualitative STRING (e.g. "good"), not a number.
 */
export interface SignalReading {
  sampledAt: string;
  value: string;
}

/**
 * History series for one device, as returned by the /history endpoint. The
 * signal series value is a categorical STRING (matches the backend SignalPoint),
 * so the chart must not plot it as a numeric line.
 */
export interface DeviceHistory {
  battery: { sampledAt: string; batteryPercent: number }[];
  online: { sampledAt: string; online: boolean }[];
  signal: { sampledAt: string; value: string }[];
}

/** A single alert in the household feed (safe fields only; no Ring ids). */
export interface Alert {
  id: string;
  deviceName: string;
  eventType: string;
  subType: string | null;
  eventTimeUtc: string | null;
  createdAt: string;
  /** Incident group id; null/empty on legacy alerts, which are singletons. */
  groupId: string | null;
}

/** A page of alerts plus an optional cursor for the next page. */
export interface AlertPage {
  alerts: Alert[];
  nextCursor: string | null;
}

/** An incident group: alerts in one household within the 60s window. */
export interface AlertGroup {
  groupId: string;
  /** The incident's newest alert time (used for ordering + the card header). */
  latestAt: string;
  alerts: Alert[];
}

/** The four link states the Link screen can render. */
export const LinkState = {
  Unlinked: "unlinked",
  Awaiting: "awaiting",
  Claimed: "claimed",
  NeedsRelink: "needs_relink",
} as const;

export type LinkState = (typeof LinkState)[keyof typeof LinkState];

/** Result of GET /auth/me when signed in. */
export interface CaregiverPermissions {
  canViewAlerts: boolean;
  canViewHealth: boolean;
  canViewVault: boolean;
  canReceiveAlerts: boolean;
}

export interface Me {
  userId: string;
  householdId: string;
  role?: "owner" | "caregiver";
  permissions?: CaregiverPermissions;
}

/** Reads the value of a cookie by name from document.cookie, or null. */
function readCookie(name: string): string | null {
  const match = document.cookie
    .split("; ")
    .find((row) => row.startsWith(`${name}=`));
  return match ? decodeURIComponent(match.slice(name.length + 1)) : null;
}

/**
 * Core fetch wrapper. Always sends cookies. Maps 401 to SessionExpiredError so
 * every screen can treat an expired session uniformly. Other non-2xx responses
 * throw a generic Error with the status.
 */
async function request(
  path: string,
  init: RequestInit = {},
): Promise<Response> {
  const response = await fetch(`${API_BASE_URL}${path}`, {
    credentials: "include",
    ...init,
    headers: {
      Accept: "application/json",
      ...(init.headers ?? {}),
    },
  });
  if (response.status === 401) {
    throw new SessionExpiredError();
  }
  return response;
}

async function getJson<T>(path: string, signal?: AbortSignal): Promise<T> {
  const response = await request(path, { signal });
  if (!response.ok) {
    throw new Error(
      `Request to ${path} failed: ${response.status} ${response.statusText}`,
    );
  }
  return (await response.json()) as T;
}

// --- Auth -----------------------------------------------------------------

/**
 * POST /auth/request-link — ask the backend to email a magic link. The backend
 * always returns 202 and never reveals whether the account exists, so callers
 * must show a neutral confirmation regardless of the response.
 */
export async function requestMagicLink(
  email: string,
  returnPath?: string,
  inviteCode?: string,
): Promise<void> {
  // returnPath (e.g. "/ring/link?nonce=…&time=…") is bound to the magic-link
  // token server-side and re-sanitized there, so the pending Ring link resumes
  // after the user clicks the email in any tab or device. Omitted when absent.
  await request("/auth/request-link", {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ email, returnPath, inviteCode }),
  });
  // Intentionally ignore the response body/status detail: the UX is neutral.
}

/** Thrown when a sign-in code is rejected (wrong, expired, reused, locked). */
export class InvalidSignInCodeError extends Error {
  constructor(message = "That code is invalid or expired. Request a new one.") {
    super(message);
    this.name = "InvalidSignInCodeError";
  }
}

/**
 * POST /auth/verify-code — redeem the 6-digit code emailed alongside the
 * magic link. This is the installed-PWA path: the code is typed into the app
 * itself, so the session cookie lands in the app instead of the system
 * browser a link would open. Resolves with the return path bound at request
 * time (e.g. a pending /ring/link claim), or null for the dashboard. A
 * rejected code throws InvalidSignInCodeError (the backend answer is neutral:
 * it never says which check failed).
 */
export async function verifySignInCode(
  email: string,
  code: string,
): Promise<string | null> {
  const response = await request("/auth/verify-code", {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ email, code }),
  });
  if (response.status === 400) {
    throw new InvalidSignInCodeError();
  }
  if (!response.ok) {
    throw new Error(`Sign-in code failed: ${response.status}`);
  }
  const body = (await response.json()) as { returnPath?: string | null };
  return body.returnPath ?? null;
}

/** GET /auth/me — resolves to the session identity, or null when not signed in. */
export async function fetchMe(signal?: AbortSignal): Promise<Me | null> {
  try {
    return await getJson<Me>("/auth/me", signal);
  } catch (error) {
    if (isSessionExpired(error)) {
      return null;
    }
    throw error;
  }
}

/**
 * POST /auth/signout — ends the session. Sends the CSRF header echoing the
 * wd_csrf cookie, as the backend requires for mutating auth calls.
 */
export async function signOut(): Promise<void> {
  const csrf = readCookie("wd_csrf") ?? "";
  const response = await request("/auth/signout", {
    method: "POST",
    headers: { "X-CSRF-Token": csrf },
  });
  if (!response.ok) {
    throw new Error(`Sign out failed: ${response.status}`);
  }
}

// --- Ring link ------------------------------------------------------------

/**
 * The household's Ring link status. Carries only the state and safe timestamps;
 * the backend never returns the Ring account id, tokens, nonce, or secrets.
 */
export interface LinkStatus {
  state: LinkState;
  linkedAt: string | null;
  unlinkedAt: string | null;
}

/** GET /api/ring/link-status — the household's current link state. */
export function fetchLinkStatus(signal?: AbortSignal): Promise<LinkStatus> {
  return getJson<LinkStatus>("/api/ring/link-status", signal);
}

/** Result of completing the Ring account link. */
export type CompleteLinkResult = "linked" | "expired" | "failed";

/**
 * POST /auth/ring/complete — claim the pending Ring link for the signed-in
 * household. Sends { nonce, timeMs } as JSON with the CSRF header (mutating,
 * session-scoped). The nonce is NEVER logged. 400 "Link expired" maps to
 * "expired"; any other non-OK maps to "failed"; a 401 throws SessionExpiredError.
 */
export async function completeRingLink(
  nonce: string,
  timeMs: number,
): Promise<CompleteLinkResult> {
  const csrf = readCookie("wd_csrf") ?? "";
  const response = await request("/auth/ring/complete", {
    method: "POST",
    headers: { "Content-Type": "application/json", "X-CSRF-Token": csrf },
    body: JSON.stringify({ nonce, timeMs }),
  });
  if (response.status === 401) {
    throw new SessionExpiredError();
  }
  if (response.ok) {
    return "linked";
  }
  if (response.status === 400) {
    // The backend returns 400 with an "expired" title for a stale nonce window;
    // treat any 400 here as an expired/invalid link (no body is inspected so the
    // nonce is never surfaced).
    return "expired";
  }
  return "failed";
}

/**
 * POST /auth/ring/unlink — disconnect the linked Ring account. Mutating, so it
 * sends the X-CSRF-Token header echoing the wd_csrf cookie.
 */
export async function unlinkRing(): Promise<void> {
  const csrf = readCookie("wd_csrf") ?? "";
  const response = await request("/auth/ring/unlink", {
    method: "POST",
    headers: { "X-CSRF-Token": csrf },
  });
  if (!response.ok) {
    throw new Error(`Unlink failed: ${response.status}`);
  }
}

// --- Devices --------------------------------------------------------------

/** GET /api/devices — the household's devices with online state and battery. */
export function fetchDevices(signal?: AbortSignal): Promise<Device[]> {
  return getJson<Device[]>("/api/devices", signal);
}

/**
 * POST /api/devices/refresh — re-run Ring device discovery for the household and
 * return the current device list. Mutating, so it echoes the wd_csrf cookie in
 * the X-CSRF-Token header. The backend upserts by (household, ring device id),
 * so repeated refreshes never create duplicate devices. A 409 means the Ring
 * link is not in a state that can discover (e.g. needs reconnecting); a 401
 * throws SessionExpiredError.
 */
export async function refreshDevices(signal?: AbortSignal): Promise<Device[]> {
  const csrf = readCookie("wd_csrf") ?? "";
  const response = await request("/api/devices/refresh", {
    method: "POST",
    headers: { "X-CSRF-Token": csrf },
    signal,
  });
  if (!response.ok) {
    if (response.status === 409) {
      throw new Error(
        "Your Ring connection needs to be reconnected before devices can refresh.",
      );
    }
    if (response.status === 503) {
      // Transient Ring/network/refresh failure; the link is still healthy, so
      // this is a "try again", never a reconnect prompt.
      throw new Error(
        "Ring is temporarily unavailable. Please try Refresh devices again in a moment.",
      );
    }
    throw new Error(`Refresh failed: ${response.status}`);
  }
  return (await response.json()) as Device[];
}

export type PowerSourceChoice = "auto" | "battery" | "wired";

/** PUT /api/devices/{id}/power-source — owner power source, CSRF echoed. */
export async function setDevicePowerSource(
  deviceId: string,
  source: PowerSourceChoice,
): Promise<Device[]> {
  const csrf = readCookie("wd_csrf") ?? "";
  const response = await request(`/api/devices/${deviceId}/power-source`, {
    method: "PUT",
    headers: { "X-CSRF-Token": csrf, "Content-Type": "application/json" },
    body: JSON.stringify({ source }),
  });
  if (!response.ok) {
    throw new Error(`Could not save power source: ${response.status}`);
  }
  return (await response.json()) as Device[];
}

/** True when a device has been removed from the household. */
export function isRemoved(device: Device): boolean {
  return device.removedAt != null;
}

// --- Notification settings -------------------------------------------------

/** Household notification preferences (safe fields only). */
export interface NotificationPreferences {
  emailAlertsEnabled: boolean;
  pushAlertsEnabled: boolean;
  /** "HH:mm" or null. */
  quietHoursStart: string | null;
  quietHoursEnd: string | null;
  /** IANA timezone id, or null. */
  quietHoursTimeZone: string | null;
  minEventTypes: string[];
  mutedDeviceIds: string[];
  deviceOfflineAlertsEnabled: boolean;
  lowBatteryThreshold: number | null;
  poorSignalAlertsEnabled: boolean;
  reminderIntervalMinutes: number | null;
}

export interface PushConfig {
  configured: boolean;
  publicKey: string | null;
  subscriptionCount: number;
}

export function fetchPushConfig(signal?: AbortSignal): Promise<PushConfig> {
  return getJson<PushConfig>("/api/push/config", signal);
}

export async function savePushSubscription(sub: PushSubscriptionJSON): Promise<void> {
  const csrf = readCookie("wd_csrf") ?? "";
  const response = await request("/api/push/subscriptions", {
    method: "POST",
    headers: { "Content-Type": "application/json", "X-CSRF-Token": csrf },
    body: JSON.stringify({ endpoint: sub.endpoint, keys: sub.keys }),
  });
  if (!response.ok) throw new Error(`Could not save push subscription: ${response.status}`);
}

export async function deletePushSubscription(endpoint: string): Promise<void> {
  const csrf = readCookie("wd_csrf") ?? "";
  const response = await request("/api/push/subscriptions", {
    method: "DELETE",
    headers: { "Content-Type": "application/json", "X-CSRF-Token": csrf },
    body: JSON.stringify({ endpoint }),
  });
  if (!response.ok) throw new Error(`Could not remove push subscription: ${response.status}`);
}

/** Derived onboarding checklist state (real rows only, safe fields). */
export interface OnboardingStatus {
  linkState: LinkState;
  deviceCount: number;
  pushSubscriptionCount: number;
  testPushSentAt: string | null;
  ringLinked: boolean;
  devicesDiscovered: boolean;
  phoneAlertsEnabled: boolean;
  testAlertSent: boolean;
  complete: boolean;
}

export function fetchOnboardingStatus(signal?: AbortSignal): Promise<OnboardingStatus> {
  return getJson<OnboardingStatus>("/api/onboarding/status", signal);
}

/** Honest per-device outcome counts for one onboarding test push. */
export interface TestPushResult {
  configured: boolean;
  rateLimited: boolean;
  subscriptions: number;
  sent: number;
  failed: number;
  pruned: number;
  pending: number;
}

/** POST /api/push/test — send a test alert to this household's devices. */
export async function sendTestPush(): Promise<TestPushResult> {
  const csrf = readCookie("wd_csrf") ?? "";
  const response = await request("/api/push/test", {
    method: "POST",
    headers: { "X-CSRF-Token": csrf },
  });
  if (response.status === 429) {
    throw new Error("A test alert was just sent. Wait a minute before sending another.");
  }
  if (response.status === 409) {
    throw new Error("Enable phone alerts on a device first.");
  }
  if (response.status === 503) {
    throw new Error("Phone alerts are not configured on the server yet.");
  }
  if (!response.ok) throw new Error(`Test alert failed: ${response.status}`);
  return (await response.json()) as TestPushResult;
}

export function fetchHealthAttention(signal?: AbortSignal): Promise<HealthAttention[]> {
  return getJson<HealthAttention[]>("/api/notifications/health-summary", signal);
}

/** GET /api/notifications — current preferences + muted devices. */
export function fetchNotificationPreferences(
  signal?: AbortSignal,
): Promise<NotificationPreferences> {
  return getJson<NotificationPreferences>("/api/notifications", signal);
}

/**
 * PUT /api/notifications — save preferences. Mutating, so it echoes the wd_csrf
 * cookie. Returns the saved preferences. A 400 (invalid time/timezone) surfaces
 * as an Error; a 401 throws SessionExpiredError.
 */
export async function saveNotificationPreferences(
  prefs: NotificationPreferences,
): Promise<NotificationPreferences> {
  const csrf = readCookie("wd_csrf") ?? "";
  const response = await request("/api/notifications", {
    method: "PUT",
    headers: { "Content-Type": "application/json", "X-CSRF-Token": csrf },
    body: JSON.stringify(prefs),
  });
  if (!response.ok) {
    if (response.status === 400) {
      throw new Error(
        "Those settings are not valid. Check the quiet-hours time and timezone.",
      );
    }
    throw new Error(`Could not save settings: ${response.status}`);
  }
  return (await response.json()) as NotificationPreferences;
}

// --- Alerts ---------------------------------------------------------------

/**
 * GET /api/alerts — the household's alerts newest-first. `limit` is bounded
 * server-side; `cursor` is the opaque token from a prior page's nextCursor.
 * Returns only safe fields (no Ring ids, payloads, tokens).
 */
export function fetchAlerts(
  options?: { limit?: number; cursor?: string },
  signal?: AbortSignal,
): Promise<AlertPage> {
  const params = new URLSearchParams();
  if (options?.limit != null) params.set("limit", String(options.limit));
  if (options?.cursor) params.set("cursor", options.cursor);
  const query = params.toString();
  return getJson<AlertPage>(`/api/alerts${query ? `?${query}` : ""}`, signal);
}

/**
 * Groups a newest-first alert list into incident groups by groupId, preserving
 * the individual alerts and the newest-first order. The backend already assigns
 * groupId by the 60-second window; this only collapses the flat list for display
 * without reordering or dropping any alert.
 */
export function groupAlerts(alerts: Alert[]): AlertGroup[] {
  const groups: AlertGroup[] = [];
  const byId = new Map<string, AlertGroup>();
  for (const alert of alerts) {
    // Legacy alerts without a group are singletons keyed by their own id,
    // which the Vault detail endpoint also accepts.
    const groupId = alert.groupId?.trim() ? alert.groupId : alert.id;
    let group = byId.get(groupId);
    if (!group) {
      group = { groupId, latestAt: alert.createdAt, alerts: [] };
      byId.set(groupId, group);
      groups.push(group);
    }
    group.alerts.push(alert);
    // alerts arrive newest-first, so the first one seen is the latest.
  }
  return groups;
}

/**
 * GET /api/devices/{id}/history?from&to — battery, online and signal series for
 * one device. `from`/`to` are optional ISO timestamps; when omitted the backend
 * applies its default window. Battery series already excludes null readings
 * server-side. A 400 (invalid range) or 404 (unknown device) surfaces as an
 * Error; a 401 surfaces as SessionExpiredError.
 */
export function fetchDeviceHistory(
  deviceId: string,
  range?: { from?: string; to?: string },
  signal?: AbortSignal,
): Promise<DeviceHistory> {
  const params = new URLSearchParams();
  if (range?.from) params.set("from", range.from);
  if (range?.to) params.set("to", range.to);
  const query = params.toString();
  const path = `/api/devices/${encodeURIComponent(deviceId)}/history${
    query ? `?${query}` : ""
  }`;
  return getJson<DeviceHistory>(path, signal);
}

// --- Snooze controls --------------------------------------------------------

/** One active snooze window. deviceId null = silence all devices. */
export interface Snooze {
  deviceId: string | null;
  deviceName: string | null;
  startsAt: string;
  endsAt: string;
}

/** GET /api/notifications/snoozes — currently-active snoozes. */
export function fetchSnoozes(signal?: AbortSignal): Promise<Snooze[]> {
  return getJson<Snooze[]>("/api/notifications/snoozes", signal);
}

/**
 * POST /api/notifications/snoozes — start/replace a snooze (deviceId null
 * silences all). Duration bounded server-side to 1..1440 minutes.
 */
export async function startSnooze(
  deviceId: string | null,
  durationMinutes: number,
): Promise<Snooze[]> {
  const csrf = readCookie("wd_csrf") ?? "";
  const response = await request("/api/notifications/snoozes", {
    method: "POST",
    headers: { "Content-Type": "application/json", "X-CSRF-Token": csrf },
    body: JSON.stringify({ deviceId, durationMinutes }),
  });
  if (!response.ok) throw new Error(`Could not start snooze: ${response.status}`);
  return (await response.json()) as Snooze[];
}

/** DELETE /api/notifications/snoozes — resume now for a scope. */
export async function cancelSnooze(deviceId: string | null): Promise<Snooze[]> {
  const csrf = readCookie("wd_csrf") ?? "";
  const query = deviceId ? `?deviceId=${encodeURIComponent(deviceId)}` : "";
  const response = await request(`/api/notifications/snoozes${query}`, {
    method: "DELETE",
    headers: { "X-CSRF-Token": csrf },
  });
  if (!response.ok) throw new Error(`Could not resume alerts: ${response.status}`);
  return (await response.json()) as Snooze[];
}

// --- Incident Vault -----------------------------------------------------------

export interface IncidentSummary {
  groupId: string;
  startedAt: string;
  endedAt: string;
  eventCount: number;
  deviceNames: string[];
  eventTypes: string[];
  notificationStatus: string | null;
  suppressedReason: string | null;
}

export interface IncidentTimelineEntry {
  at: string;
  kind: string;
  title: string;
  detail: string | null;
  deviceName: string | null;
}

export interface IncidentMedia {
  id: string;
  kind: "snapshot" | "clip" | string;
  status: "pending" | "ready" | "unavailable" | string;
  unavailableReason: string | null;
  deviceName: string;
  eventAt: string;
  contentType: string | null;
  fileName: string | null;
  sizeBytes: number | null;
  sha256: string | null;
  mediaTimestampAt: string | null;
  mediaDurationMs: number | null;
  attemptCount: number;
  nextAttemptAt: string | null;
  fetchedAt: string | null;
  expiresAt: string | null;
}

export interface IncidentDetail {
  groupId: string;
  startedAt: string;
  endedAt: string;
  alerts: Alert[];
  timeline: IncidentTimelineEntry[];
  notificationStatus: string | null;
  suppressedReason: string | null;
  notificationSentAt: string | null;
  mediaNote: string;
  media: IncidentMedia[];
}

/**
 * Plain-language label for a suppression reason code. The API keeps stable
 * machine codes (snoozed_all, quiet_hours, ...); only the display layer
 * humanizes them, so exports and stored rows keep the code. Unknown codes
 * degrade to spaced words instead of leaking snake_case to the screen.
 */
export function suppressedReasonLabel(reason: string): string {
  switch (reason) {
    case "snoozed_all":
      return "Alerts silenced";
    case "device_snoozed":
      return "Device silenced";
    case "quiet_hours":
      return "Quiet hours";
    case "device_muted":
      return "Device muted";
    case "email_disabled":
      return "Email alerts off";
    case "no_notifiable_event":
      return "Event type not set to notify";
    case "no_recipient":
      return "No recipient";
    default: {
      const spaced = reason.replace(/_/g, " ").trim();
      return spaced ? spaced[0].toUpperCase() + spaced.slice(1) : reason;
    }
  }
}

/**
 * Humanizes reason codes embedded in a timeline detail string, e.g. the
 * backend's "Suppressed (snoozed_all)" reads "Suppressed (alerts silenced)".
 */
export function humanizeTimelineDetail(detail: string): string {
  return detail.replace(
    /\b(snoozed_all|device_snoozed|quiet_hours|device_muted|email_disabled|no_notifiable_event|no_recipient)\b/g,
    (code) => {
      const label = suppressedReasonLabel(code);
      return label[0].toLowerCase() + label.slice(1);
    },
  );
}

/** Plain-language label for a media unavailable reason code. */
export function mediaUnavailableLabel(reason: string): string {
  switch (reason) {
    case "recording_not_ready":
      return "Recording not ready";
    default: {
      const spaced = reason.replace(/_/g, " ").trim();
      return spaced ? spaced[0].toUpperCase() + spaced.slice(1) : reason;
    }
  }
}

export interface IncidentFilter {
  deviceId?: string;
  eventType?: string;
  from?: string;
  to?: string;
  q?: string;
  limit?: number;
}

/** GET /api/vault/incidents — filtered incident list, newest first. */
export function fetchIncidents(
  filter: IncidentFilter = {},
  signal?: AbortSignal,
): Promise<IncidentSummary[]> {
  const params = new URLSearchParams();
  if (filter.deviceId) params.set("deviceId", filter.deviceId);
  if (filter.eventType) params.set("eventType", filter.eventType);
  if (filter.from) params.set("from", filter.from);
  if (filter.to) params.set("to", filter.to);
  if (filter.q) params.set("q", filter.q);
  if (filter.limit != null) params.set("limit", String(filter.limit));
  const query = params.toString();
  return getJson<IncidentSummary[]>(
    `/api/vault/incidents${query ? `?${query}` : ""}`,
    signal,
  );
}

/** GET /api/vault/incidents/{id} — one incident's timeline detail. */
export function fetchIncidentDetail(
  groupId: string,
  signal?: AbortSignal,
): Promise<IncidentDetail> {
  return getJson<IncidentDetail>(
    `/api/vault/incidents/${encodeURIComponent(groupId)}`,
    signal,
  );
}

/** Authenticated media URL for <img>/<video>; never a Ring/pre-signed URL. */
export function incidentMediaUrl(
  groupId: string,
  mediaId: string,
  download = false,
): string {
  const query = download ? "?download=true" : "";
  return `${API_BASE_URL}/api/vault/incidents/${encodeURIComponent(groupId)}/media/${encodeURIComponent(mediaId)}${query}`;
}

/** Queues backfill/retry of camera media; returns the refreshed detail. */
export async function fetchIncidentMedia(groupId: string): Promise<IncidentDetail> {
  const csrf = readCookie("wd_csrf") ?? "";
  const response = await request(
    `/api/vault/incidents/${encodeURIComponent(groupId)}/media/fetch`,
    { method: "POST", headers: { "X-CSRF-Token": csrf } },
  );
  if (!response.ok) throw new Error(`Media fetch failed: ${response.status}`);
  const body = (await response.json()) as { detail: IncidentDetail };
  return body.detail;
}

/** Downloads the incident export (JSON, CSV, or ZIP report) with cookies. */
export async function downloadIncidentExport(
  groupId: string,
  format: "json" | "csv" | "zip",
): Promise<void> {
  const response = await request(
    `/api/vault/incidents/${encodeURIComponent(groupId)}/export?format=${format}`,
  );
  if (!response.ok) throw new Error(`Export failed: ${response.status}`);
  const blob = await response.blob();
  const url = URL.createObjectURL(blob);
  const a = document.createElement("a");
  a.href = url;
  a.download = `watchdog-incident.${format}`;
  document.body.appendChild(a);
  a.click();
  a.remove();
  URL.revokeObjectURL(url);
}

/** Plain-text shareable summary of an incident (safe fields only). */
export function incidentSummaryText(detail: IncidentDetail): string {
  const lines = [
    `Watchdog incident ${new Date(detail.startedAt).toLocaleString()}`,
    `${detail.alerts.length} event${detail.alerts.length === 1 ? "" : "s"}: ${[
      ...new Set(detail.alerts.map((a) => a.deviceName)),
    ].join(", ")}`,
  ];
  for (const t of detail.timeline) {
    lines.push(
      `${new Date(t.at).toLocaleString()} — ${t.title}${t.detail ? ` (${humanizeTimelineDetail(t.detail)})` : ""}`,
    );
  }
  lines.push(detail.mediaNote);
  for (const item of detail.media ?? []) {
    lines.push(
      `Media: ${item.deviceName} ${item.kind} ${item.status}` +
        (item.fileName ? ` ${item.fileName}` : "") +
        (item.unavailableReason ? ` (${mediaUnavailableLabel(item.unavailableReason)})` : ""),
    );
  }
  lines.push("Watchdog is an independent project and is not endorsed by Ring.");
  return lines.join("\n");
}

// --- Account data export + deletion ----------------------------------------

/**
 * POST /api/account/export — downloads the full account export ZIP.
 * POST so the CSRF header applies; the blob is saved via a temporary anchor.
 */
export async function downloadAccountExport(): Promise<void> {
  const csrf = readCookie("wd_csrf") ?? "";
  const response = await request("/api/account/export", {
    method: "POST",
    headers: { "X-CSRF-Token": csrf },
  });
  if (!response.ok) throw new Error(`Account export failed: ${response.status}`);
  const blob = await response.blob();
  const url = URL.createObjectURL(blob);
  const a = document.createElement("a");
  a.href = url;
  a.download = "watchdog-account-export.zip";
  document.body.appendChild(a);
  a.click();
  a.remove();
  URL.revokeObjectURL(url);
}

/** POST /api/account/delete/request-code — emails the deletion code. */
export async function requestAccountDeletionCode(): Promise<void> {
  const csrf = readCookie("wd_csrf") ?? "";
  const response = await request("/api/account/delete/request-code", {
    method: "POST",
    headers: { "X-CSRF-Token": csrf },
  });
  if (response.status === 429) {
    throw new Error("Too many codes requested. Wait a few minutes and try again.");
  }
  if (!response.ok) {
    throw new Error(`Deletion code request failed: ${response.status}`);
  }
}

/** Thrown when the deletion confirmation or emailed code is rejected. */
export class InvalidDeletionConfirmationError extends Error {
  constructor(
    message = "Type DELETE exactly and enter the code from your email.",
  ) {
    super(message);
    this.name = "InvalidDeletionConfirmationError";
  }
}

/**
 * POST /api/account/delete — irreversible. Requires the typed word DELETE
 * plus the emailed 6-digit code. On success the server has deleted the
 * account and cleared the session cookies.
 */
export async function deleteAccount(
  confirmation: string,
  code: string,
): Promise<void> {
  const csrf = readCookie("wd_csrf") ?? "";
  const response = await request("/api/account/delete", {
    method: "POST",
    headers: { "Content-Type": "application/json", "X-CSRF-Token": csrf },
    body: JSON.stringify({ confirmation, code }),
  });
  if (response.status === 400) {
    throw new InvalidDeletionConfirmationError();
  }
  if (!response.ok) {
    throw new Error(`Account deletion failed: ${response.status}`);
  }
}

/**
 * POST /api/vault/media/purge — owner-only purge of all Vault snapshots
 * and clips. Requires the typed confirmation "DELETE MEDIA"; account,
 * devices, alerts, and timelines are preserved server-side.
 */
export async function purgeAllVaultMedia(
  confirmation: string,
): Promise<{ purgedCount: number; message: string }> {
  const csrf = readCookie("wd_csrf") ?? "";
  const response = await request("/api/vault/media/purge", {
    method: "POST",
    headers: { "Content-Type": "application/json", "X-CSRF-Token": csrf },
    body: JSON.stringify({ confirmation }),
  });
  if (!response.ok) {
    throw new Error(`Deleting Vault media failed: ${response.status}`);
  }
  return (await response.json()) as { purgedCount: number; message: string };
}

// --- Beta invites and feedback ---------------------------------------------

export interface BetaStatus {
  isAdmin: boolean;
  inviteOnly: boolean;
  maxInvites: number;
}

export function fetchBetaStatus(signal?: AbortSignal): Promise<BetaStatus> {
  return getJson<BetaStatus>("/api/beta/status", signal);
}

export type FeedbackCategory = "bug" | "confusing" | "missing" | "praise" | "other";

export async function submitFeedback(
  rating: number,
  category: FeedbackCategory,
  message: string,
): Promise<void> {
  const csrf = readCookie("wd_csrf") ?? "";
  const response = await request("/api/beta/feedback", {
    method: "POST",
    headers: { "Content-Type": "application/json", "X-CSRF-Token": csrf },
    body: JSON.stringify({ rating, category, message }),
  });
  if (!response.ok) throw new Error(`Feedback failed: ${response.status}`);
}

export interface BetaInvite {
  id: string;
  email: string;
  status: "pending" | "redeemed" | "revoked" | "expired";
  createdAt: string;
  expiresAt: string;
  redeemedAt: string | null;
  revokedAt: string | null;
}

export interface BetaInviteList {
  maxInvites: number;
  slotsUsed: number;
  invites: BetaInvite[];
}

export function fetchBetaInvites(signal?: AbortSignal): Promise<BetaInviteList> {
  return getJson<BetaInviteList>("/api/beta/admin/invites", signal);
}

export interface CreatedBetaInvite {
  id: string;
  email: string;
  expiresAt: string;
  invitePath: string;
  inviteCode: string;
}

export async function createBetaInvite(email: string): Promise<CreatedBetaInvite> {
  const csrf = readCookie("wd_csrf") ?? "";
  const response = await request("/api/beta/admin/invites", {
    method: "POST",
    headers: { "Content-Type": "application/json", "X-CSRF-Token": csrf },
    body: JSON.stringify({ email }),
  });
  if (!response.ok) {
    const problem = (await response.json().catch(() => null)) as { detail?: string } | null;
    throw new Error(problem?.detail ?? `Create invite failed: ${response.status}`);
  }
  return (await response.json()) as CreatedBetaInvite;
}

export async function revokeBetaInvite(id: string): Promise<void> {
  const csrf = readCookie("wd_csrf") ?? "";
  const response = await request(`/api/beta/admin/invites/${encodeURIComponent(id)}/revoke`, {
    method: "POST",
    headers: { "X-CSRF-Token": csrf },
  });
  if (!response.ok) throw new Error(`Revoke invite failed: ${response.status}`);
}

export interface BetaFeedbackItem {
  id: string;
  email: string;
  rating: number;
  category: string;
  message: string;
  createdAt: string;
}

export function fetchBetaFeedback(signal?: AbortSignal): Promise<BetaFeedbackItem[]> {
  return getJson<BetaFeedbackItem[]>("/api/beta/admin/feedback", signal);
}

// --- Caregiver sharing ------------------------------------------------------

export interface CaregiverInviteRow {
  id: string;
  email: string;
  status: "pending" | "accepted" | "revoked" | "expired";
  permissions: CaregiverPermissions;
  createdAt: string;
  expiresAt: string;
  acceptedAt: string | null;
  revokedAt: string | null;
}

export interface CaregiverRow {
  memberId: string;
  email: string;
  permissions: CaregiverPermissions;
  since: string;
  revokedAt: string | null;
}

export interface CaregiverAuditRow {
  action: string;
  actorEmail: string;
  targetEmail: string;
  createdAt: string;
}

export interface CaregiverSharing {
  invites: CaregiverInviteRow[];
  caregivers: CaregiverRow[];
  audit: CaregiverAuditRow[];
}

export interface HouseholdAccess {
  householdId: string;
  role: "owner" | "caregiver";
  ownerEmail: string;
  permissions: CaregiverPermissions;
  current: boolean;
}

function csrfHeaders(): Record<string, string> {
  return { "Content-Type": "application/json", "X-CSRF-Token": readCookie("wd_csrf") ?? "" };
}

async function caregiverMutation(path: string, method: string, body?: unknown): Promise<Response> {
  const response = await request(path, {
    method,
    headers: csrfHeaders(),
    body: body === undefined ? undefined : JSON.stringify(body),
  });
  if (!response.ok) {
    const problem = (await response.json().catch(() => null)) as { detail?: string } | null;
    throw new Error(problem?.detail ?? `Request failed: ${response.status}`);
  }
  return response;
}

export function fetchCaregiverSharing(signal?: AbortSignal): Promise<CaregiverSharing> {
  return getJson<CaregiverSharing>("/api/caregivers", signal);
}

export async function createCaregiverInvite(
  email: string,
  permissions: CaregiverPermissions,
): Promise<{ invitePath: string; expiresAt: string; emailSent: boolean; emailWarning: string | null }> {
  const response = await caregiverMutation("/api/caregivers/invites", "POST", { email, permissions });
  return (await response.json()) as {
    invitePath: string;
    expiresAt: string;
    emailSent: boolean;
    emailWarning: string | null;
  };
}

export async function revokeCaregiverInvite(id: string): Promise<void> {
  await caregiverMutation(`/api/caregivers/invites/${encodeURIComponent(id)}/revoke`, "POST");
}

export async function updateCaregiverPermissions(
  memberId: string,
  permissions: CaregiverPermissions,
): Promise<void> {
  await caregiverMutation(`/api/caregivers/${encodeURIComponent(memberId)}/permissions`, "PUT", permissions);
}

export async function revokeCaregiverAccess(memberId: string): Promise<void> {
  await caregiverMutation(`/api/caregivers/${encodeURIComponent(memberId)}/revoke`, "POST");
}

export function fetchHouseholds(signal?: AbortSignal): Promise<HouseholdAccess[]> {
  return getJson<HouseholdAccess[]>("/api/caregivers/households", signal);
}

export async function switchHousehold(householdId: string): Promise<void> {
  await caregiverMutation("/api/caregivers/switch", "POST", { householdId });
}

// Typed client for the Watchdog API.
//
// SKILL RULE: the React client NEVER calls Ring directly and NEVER sees Ring
// tokens or secrets. It only talks to the Watchdog backend, which is the single
// server-to-server integration point with Ring. Every type here mirrors the
// backend dashboard DTOs (Watchdog.Core/Dashboard/DashboardQueries.cs), rendered
// as camelCase JSON by ASP.NET Core's default serializer.

// Base URL of the Watchdog API. Comes from a Vite env var so staging/prod can
// point at the real host; defaults to the local dev backend.
const API_BASE_URL: string =
  import.meta.env.VITE_API_BASE_URL ?? 'http://localhost:5000'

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
} as const

export type PowerType = (typeof PowerType)[keyof typeof PowerType]

/** Human-readable label for a {@link PowerType} value. */
export function powerTypeLabel(powerType: PowerType): string {
  switch (powerType) {
    case PowerType.Battery:
      return 'Battery'
    case PowerType.LinePowered:
      return 'Line-powered'
    default:
      return 'Unknown'
  }
}

/**
 * A device as shown in the dashboard list. Mirrors the API's DeviceView record:
 * id, ringDeviceId, name, kind, powerType, lastOnlineState, lastSeenAt,
 * latestBatteryPercent.
 */
export interface Device {
  id: string
  ringDeviceId: string
  name: string
  kind: string | null
  powerType: PowerType
  /** null when the device's online state has never been observed. */
  lastOnlineState: boolean | null
  lastSeenAt: string | null
  /** Latest polled/observed battery %; null when the device reports no battery. */
  latestBatteryPercent: number | null
}

/**
 * One health sample point for charting. Mirrors the API's HealthSampleView
 * record: sampledAt, onlineState, batteryPercent, source. `source` is the
 * stringified HealthSampleSource ("Webhook" | "Poll").
 */
export interface HealthSample {
  sampledAt: string
  onlineState: boolean
  batteryPercent: number | null
  source: string
}

async function getJson<T>(path: string, signal?: AbortSignal): Promise<T> {
  const response = await fetch(`${API_BASE_URL}${path}`, {
    headers: { Accept: 'application/json' },
    signal,
  })
  if (!response.ok) {
    throw new Error(`Request to ${path} failed: ${response.status} ${response.statusText}`)
  }
  return (await response.json()) as T
}

/** GET /api/devices — the household's devices with online state and battery. */
export function fetchDevices(signal?: AbortSignal): Promise<Device[]> {
  return getJson<Device[]>('/api/devices', signal)
}

/**
 * GET /api/devices/{id}/health — stored health samples for one device, ordered
 * by sampledAt. This is the data the Week-1 health chart renders from.
 */
export function fetchDeviceHealth(
  deviceId: string,
  signal?: AbortSignal,
): Promise<HealthSample[]> {
  return getJson<HealthSample[]>(
    `/api/devices/${encodeURIComponent(deviceId)}/health`,
    signal,
  )
}

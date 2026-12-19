/**
 * Which restart a rotated forwarding key still waits for (OI-332 PR 2): the
 * server's state behind the Secret keys page's notice. The API sends the enum's
 * name while the schema types it as a number, so both shapes are read here,
 * and only here.
 */
export type ForwardingKeyRestartNotice = {
  titleKey: string
  bodyKey: string
}

const NOTICES: Record<string, ForwardingKeyRestartNotice> = {
  api: {
    titleKey: "secrets.forwardingKey.pendingApi.title",
    bodyKey: "secrets.forwardingKey.pendingApi.body",
  },
  gateway: {
    titleKey: "secrets.forwardingKey.pendingGateway.title",
    bodyKey: "secrets.forwardingKey.pendingGateway.body",
  },
}

// ForwardingKeyRestart: None = 0, Api = 1, Gateway = 2.
const BY_NUMBER: Record<string, string> = {
  "0": "none",
  "1": "api",
  "2": "gateway",
}

/** The notice for the restart the key waits for, or undefined while none does. */
export function forwardingKeyRestartNotice(
  value: number | string | null | undefined
): ForwardingKeyRestartNotice | undefined {
  if (value === undefined || value === null) {
    return undefined
  }

  const name = String(value).trim().toLowerCase()
  return NOTICES[BY_NUMBER[name] ?? name]
}

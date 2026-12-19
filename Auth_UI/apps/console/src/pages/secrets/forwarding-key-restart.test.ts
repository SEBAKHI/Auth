import { describe, expect, it } from "vitest"

import { en } from "@authsystem/i18n/locales/en"

import { forwardingKeyRestartNotice } from "./forwarding-key-restart"

// The English text a key names, so a misspelt key cannot pass for a notice.
function english(key: string): unknown {
  return key
    .split(".")
    .reduce<unknown>(
      (node, part) => (node as Record<string, unknown>)?.[part],
      en
    )
}

describe("forwardingKeyRestartNotice", () => {
  it.each([["Api"], ["api"], [1], ["1"]])(
    "reads %p as the API's restart",
    (value) => {
      const notice = forwardingKeyRestartNotice(value)

      expect(notice?.titleKey).toBe("secrets.forwardingKey.pendingApi.title")
      expect(english(notice!.titleKey)).toBe("Restart the API")
      expect(english(notice!.bodyKey)).toMatch(
        /^The secrets file holds a new forwarding key/
      )
    }
  )

  it.each([["Gateway"], [2], ["2"]])(
    "reads %p as the gateway's restart",
    (value) => {
      const notice = forwardingKeyRestartNotice(value)

      expect(notice?.titleKey).toBe(
        "secrets.forwardingKey.pendingGateway.title"
      )
      expect(english(notice!.titleKey)).toBe("Restart the API Gateway")
      expect(english(notice!.bodyKey)).toMatch(/^In the last ten minutes/)
    }
  )

  it.each([["None"], [0], [undefined], [null], ["Something else"]])(
    "shows nothing for %p",
    (value) => {
      expect(forwardingKeyRestartNotice(value)).toBeUndefined()
    }
  )
})

import { render, screen } from "@testing-library/react"
import { describe, expect, it, vi } from "vitest"

import "@authsystem/i18n"

import { AuditLogDetailDialog } from "./audit-log-detail-dialog"

/**
 * What an audit row recorded is there to be read: the reason of a lock and the role given were
 * stored and shown nowhere, and what is stored escapes every letter outside English.
 *
 * Deliberate breaks, each verified red: the details left out; the stored text shown as it is.
 */

const open = (log: object) =>
  render(
    <AuditLogDetailDialog
      open
      onOpenChange={vi.fn()}
      log={{ action: "user.updated", isSuccess: true, ...log }}
    />
  )

describe("the details of an audit row", () => {
  it("show what changed and what was said, in the letters they were written in", () => {
    open({
      oldValues: '{"lastName":"Doe"}',
      newValues: '{"lastName":"\\u062D\\u062F\\u0627\\u062F"}',
      additionalData: '{"reason":"Reported by the bank"}',
    })

    expect(screen.getByText(/"lastName": "Doe"/)).toBeVisible()
    expect(screen.getByText(/"lastName": "حداد"/)).toBeVisible()
    expect(screen.getByText(/"reason": "Reported by the bank"/)).toBeVisible()
  })

  it("show a text that is no JSON as it is, and nothing where nothing was recorded", () => {
    open({ additionalData: "plain words" })

    expect(screen.getByText("plain words")).toBeVisible()
    expect(screen.queryByText("Old values")).toBeNull()
  })
})

import { QueryClient, QueryClientProvider } from "@tanstack/react-query"
import { render, screen, waitFor, within } from "@testing-library/react"
import userEvent from "@testing-library/user-event"
import type * as React from "react"
import { RouterProvider, createMemoryRouter } from "react-router-dom"
import { beforeEach, describe, expect, it, vi } from "vitest"

import { RecentProofProvider } from "@authsystem/auth/recent-proof-provider"
import i18n from "@authsystem/i18n"
import { TooltipProvider } from "@authsystem/ui/tooltip"

/**
 * Putting an email's template or layout live, or taking one away, needs a recent proof of who the
 * administrator is (OI-342), and so does a test message to somebody else (OI-341). The API refuses the first request; the window opens over the
 * confirmation, and after the proof the same request goes again with nothing more to click.
 *
 * Deliberate break, verified red: one act sent without `withRecentProof`.
 */

const get = vi.fn()
const send = vi.fn()
const toastError = vi.hoisted(() => vi.fn())
vi.mock("@authsystem/api/client", () => ({
  api: {
    GET: (...args: unknown[]) => get(...args),
    POST: (path: string, options: unknown) =>
      path.endsWith("/preview")
        ? Promise.resolve({ data: {} })
        : send(`POST ${path}`, options),
    PUT: vi.fn(),
    DELETE: (path: string, options: unknown) => send(`DELETE ${path}`, options),
  },
}))
vi.mock("sonner", () => ({ toast: { success: vi.fn(), error: toastError } }))
vi.mock("@authsystem/auth/auth-context", () => ({
  useAuth: () => ({ status: "authenticated", hasPermission: () => true }),
}))
// The window has tests of its own: it closes, then hands the proof over.
vi.mock("@authsystem/auth/reauthenticate-dialog", () => ({
  ReauthenticateDialog: ({
    onOpenChange,
    onProved,
  }: {
    onOpenChange: (open: boolean) => void
    onProved: () => void
  }) => (
    <div data-testid="proof">
      <button
        style={{ pointerEvents: "auto" }}
        onClick={() => {
          onOpenChange(false)
          onProved()
        }}
      >
        prove
      </button>
    </div>
  ),
}))
vi.mock("./components/code-editor", () => ({
  CodeEditor: () => <div aria-label="code editor" />,
}))
vi.mock("./components/preview-pane", () => ({ PreviewPane: () => null }))
vi.mock("./components/template-preview", () => ({
  TemplatePreview: () => null,
}))

import { NotificationLayoutDetailPage } from "./notification-layout-detail-page"
import { NotificationTemplateDetailPage } from "./notification-template-detail-page"

const ID = "11111111-1111-1111-1111-111111111111"
const DRAFT = "22222222-2222-2222-2222-222222222222"
const LIVE = "33333333-3333-3333-3333-333333333333"
const OLD = "44444444-4444-4444-4444-444444444444"
const application = {
  applicationId: "66666666-6666-6666-6666-666666666666",
  applicationName: "Customer portal",
}
const dates = {
  createdAt: "2026-08-20T07:00:00Z",
  modifiedAt: "2026-08-21T07:00:00Z",
}
const template = {
  id: ID,
  ...application,
  ...dates,
  typeName: "Receipt",
  typeIsSystem: false,
  typeVariablesJson: "[]",
  channel: "Email",
  defaultLanguage: "en",
  draftVersionId: DRAFT,
  publishedVersionId: LIVE,
  draftVersion: { id: DRAFT, versionNumber: 3, translations: [] },
  publishedVersion: { id: LIVE, versionNumber: 2, translations: [] },
  versions: [
    { id: LIVE, versionNumber: 2, isPublished: true, ...dates },
    { id: OLD, versionNumber: 1, isPublished: false, ...dates },
  ],
}
const layout = {
  id: ID,
  ...application,
  ...dates,
  channel: "Email",
  name: "Portal email",
  draftContent: "<html>{{ content | raw }}</html>",
  draftStringsJson: "{}",
  isPublished: true,
  hasUnpublishedChanges: true,
}

type User = ReturnType<typeof userEvent.setup>
const confirm = async (user: User, name: string) =>
  user.click(
    within(await screen.findByRole("alertdialog")).getByRole("button", { name })
  )
const choose = async (user: User, name: string) => {
  await user.click(await screen.findByRole("button", { name: "Actions" }))
  await user.click(await screen.findByRole("menuitem", { name }))
}

const ACTS: [
  request: string,
  record: "templates" | "layouts",
  act: (user: User) => Promise<void>,
][] = [
  [
    "POST /api/v1/notification-templates/{id}/publish",
    "templates",
    async (user) => {
      await user.click(await screen.findByRole("button", { name: "Publish" }))
      await confirm(user, "Publish")
    },
  ],
  [
    "POST /api/v1/notification-templates/{id}/unpublish",
    "templates",
    async (user) => {
      await choose(user, "Unpublish")
      await confirm(user, "Unpublish")
    },
  ],
  [
    "POST /api/v1/notification-templates/{id}/rollback",
    "templates",
    async (user) => {
      await choose(user, "Version history")
      await user.click(await screen.findByRole("button", { name: "Roll back" }))
      await confirm(user, "Roll back")
    },
  ],
  [
    "DELETE /api/v1/notification-templates/{id}",
    "templates",
    async (user) => {
      await choose(user, "Delete")
      await confirm(user, "Delete")
    },
  ],
  [
    "POST /api/v1/notification-templates/{id}/test-send",
    "templates",
    async (user) => {
      await choose(user, "Send test")
      await user.type(
        await screen.findByLabelText("Recipient email"),
        "someone@example.org"
      )
      await confirm(user, "Send test")
    },
  ],
  [
    "POST /api/v1/notification-layouts/{id}/publish",
    "layouts",
    async (user) => {
      await user.click(await screen.findByRole("button", { name: "Publish" }))
      await confirm(user, "Publish")
    },
  ],
  [
    "DELETE /api/v1/notification-layouts/{id}",
    "layouts",
    async (user) => {
      await user.click(await screen.findByRole("button", { name: "Delete" }))
      await confirm(user, "Delete")
    },
  ],
]

function open(record: "templates" | "layouts") {
  const element: React.ReactNode =
    record === "templates" ? (
      <NotificationTemplateDetailPage />
    ) : (
      <NotificationLayoutDetailPage />
    )
  const list = `/notifications/${record}`
  const client = new QueryClient({
    defaultOptions: { queries: { retry: false, staleTime: Infinity } },
  })
  render(
    <QueryClientProvider client={client}>
      <TooltipProvider>
        <RecentProofProvider>
          <RouterProvider
            router={createMemoryRouter(
              [
                { path: `${list}/:id`, element },
                { path: list, element: <h1>The list</h1> },
              ],
              { initialEntries: [`${list}/${ID}`] }
            )}
          />
        </RecentProofProvider>
      </TooltipProvider>
    </QueryClientProvider>
  )
}

describe("an act on a published email", () => {
  beforeEach(async () => {
    await i18n.changeLanguage("en")
    toastError.mockReset()
    send.mockReset()
    send
      .mockResolvedValueOnce({
        error: {
          type: "about:blank",
          status: 403,
          code: "Auth.ReauthenticationRequired",
        },
      })
      .mockResolvedValue({ data: {}, response: new Response(null) })
  })

  it.each(ACTS)(
    "%s goes again by itself after the proof",
    async (request, record, act) => {
      get.mockResolvedValue({ data: record === "templates" ? template : layout })
      const user = userEvent.setup()
      open(record)

      await act(user)
      expect(await screen.findByTestId("proof")).toBeInTheDocument()
      expect(send).toHaveBeenCalledTimes(1)
      await user.click(within(screen.getByTestId("proof")).getByText("prove"))

      await waitFor(() => expect(send).toHaveBeenCalledTimes(2))
      const [first, second] = send.mock.calls
      expect(first?.[0]).toBe(request)
      expect(second).toEqual(first)
      await waitFor(() => expect(screen.queryByRole("alertdialog")).toBeNull())
      expect(toastError).not.toHaveBeenCalled()
    },
    20_000
  )
})

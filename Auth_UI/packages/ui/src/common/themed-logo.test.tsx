import { render, screen, within } from "@testing-library/react"
import userEvent from "@testing-library/user-event"
import { describe, expect, it, vi } from "vitest"

import "@authsystem/i18n"

const theme = vi.hoisted(() => ({ resolved: "light" as "light" | "dark" }))

vi.mock("@authsystem/ui/theme-provider", () => ({
  useResolvedTheme: () => theme.resolved,
}))
// The dialog's slots open the real AvatarMenu; a removal reaches the slot's own save.
vi.mock("@authsystem/api/use-logo", () => ({
  useLogo: ({ persist }: { persist: (key: string | null) => Promise<void> }) => ({
    onChange: vi.fn(),
    onRemove: () => void persist(null),
    pending: false,
  }),
}))

import { ThemedLogo } from "./themed-logo"

function renderLogo(canEdit = true, favicon?: React.ComponentProps<typeof ThemedLogo>["favicon"]) {
  return render(
    <ThemedLogo
      name="CMS"
      lightSrc="https://cdn.test/light.webp"
      darkSrc="https://cdn.test/dark.webp"
      canEdit={canEdit}
      persistLight={vi.fn()}
      persistDark={vi.fn()}
      favicon={favicon}
      invalidate={vi.fn()}
      successMessage="Saved"
      dialogTitle="Application logo"
      dialogDescription="Pick a logo for each mode."
    />
  )
}

describe("ThemedLogo", () => {
  it("shows one circle on the page, for an editor too", () => {
    renderLogo()

    // One trigger: the page carries a single mark, not one per mode.
    expect(screen.getAllByRole("button", { name: /avatar/i })).toHaveLength(1)
  })

  it("opens one circle per mode from Change", async () => {
    const user = userEvent.setup()
    renderLogo()

    await user.click(screen.getByRole("button", { name: /avatar/i }))
    await user.click(await screen.findByRole("menuitem", { name: "Change" }))

    const dialog = await screen.findByRole("dialog", { name: "Application logo" })
    expect(within(dialog).getByText("Pick a logo for each mode.")).toBeTruthy()
    expect(within(dialog).getByText("Light mode")).toBeTruthy()
    expect(within(dialog).getByText("Dark mode")).toBeTruthy()
    // Each mode's circle is named by the label under it, not as an avatar.
    expect(within(dialog).getByRole("button", { name: "Light mode" })).toBeTruthy()
    expect(within(dialog).getByRole("button", { name: "Dark mode" })).toBeTruthy()
    expect(within(dialog).queryByRole("button", { name: /avatar/i })).toBeNull()
    // Each slot is painted in its own mode, whatever mode the page is in: a
    // white wordmark meant for dark pages is invisible on a light tile.
    expect(dialog.querySelector('[data-mode="light"]')?.classList.contains("light")).toBe(true)
    expect(dialog.querySelector('[data-mode="dark"]')?.classList.contains("dark")).toBe(true)
    // The platform's page has its icon beside the logo, not here.
    expect(within(dialog).queryByRole("button", { name: "Favicon" })).toBeNull()
  })

  it("has one circle for the tab icon, in the page's mode, saved by itself", async () => {
    const user = userEvent.setup()
    const persist = vi.fn(() => Promise.resolve())
    renderLogo(true, { src: "https://cdn.test/icon.webp", persist })
    await user.click(screen.getByRole("button", { name: /avatar/i }))
    await user.click(await screen.findByRole("menuitem", { name: "Change" }))

    const dialog = await screen.findByRole("dialog", { name: "Application logo" })
    const circle = within(dialog).getByRole("button", { name: "Favicon" })
    expect(circle.closest("[data-mode]")).toBeNull()

    await user.click(circle)
    await user.click(await screen.findByRole("menuitem", { name: "Remove" }))
    expect(persist).toHaveBeenCalledExactlyOnceWith(null)
  })

  it("offers no menu to a reader", () => {
    renderLogo(false)

    expect(screen.queryByRole("button", { name: /avatar/i })).toBeNull()
  })
})

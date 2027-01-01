import { QueryClient, QueryClientProvider } from "@tanstack/react-query"
import { render, screen } from "@testing-library/react"
import { MemoryRouter, Route, Routes } from "react-router-dom"
import { expect, it, vi } from "vitest"

import { toThemeConfig, type ThemeConfig } from "@authsystem/ui/theme/theme-config"

import { ApplicationLoginDesignPage } from "./application-login-design-page"

/** OI-353: a design is previewed in the appearance its application's sign-in page shows. */

const platform = vi.hoisted(() => ({ isPending: false, savedTheme: {} as ThemeConfig }))
const application = vi.hoisted(() => ({ current: {} as object }))

vi.mock("@authsystem/ui/branding", () => ({ useBranding: () => platform, useThemePreview: () => platform }))
vi.mock("@authsystem/auth/auth-context", () => ({ useAuth: () => ({ hasPermission: () => true }) }))
vi.mock("@authsystem/api/client", () => ({ api: { GET: () => Promise.resolve({ data: application.current }) } }))
vi.mock("@/components/login-designs/login-design-page", () => ({
  LoginDesignPage: ({ appearance }: { appearance: ThemeConfig | null }) => (
    <p data-testid="appearance">{appearance ? `${appearance.theme.preset}, ${appearance.radius}` : "the platform's"}</p>
  ),
}))

const theme = toThemeConfig({ theme: { preset: "violet" }, radius: "small" })

it.each([
  ["its own theme, the platform's corners", { themeEnabled: true, themeOwnChoices: ["theme"] }, false, "violet, large"],
  ["every choice its own, saved before the list", { themeEnabled: true }, false, "violet, small"],
  ["the values of its last save, until the platform answers", { themeEnabled: true, themeOwnChoices: [] }, true, "violet, small"],
  ["the platform's, while its own is switched off", { themeEnabled: false, themeOwnChoices: [] }, false, "the platform's"],
])("previews %s", async (_name, answer, isPending, shown) => {
  Object.assign(platform, { isPending, savedTheme: toThemeConfig({ theme: { preset: "green" }, radius: "large" }) })
  application.current = { theme, ...answer }
  render(
    <QueryClientProvider client={new QueryClient()}>
      <MemoryRouter initialEntries={["/applications/a1/designs/d1"]}>
        <Routes>
          <Route path="/applications/:id/designs/:designId" element={<ApplicationLoginDesignPage />} />
        </Routes>
      </MemoryRouter>
    </QueryClientProvider>
  )
  expect(await screen.findByTestId("appearance")).toHaveTextContent(shown)
})

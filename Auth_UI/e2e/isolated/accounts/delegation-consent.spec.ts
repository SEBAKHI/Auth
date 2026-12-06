import { expect, test, type Page } from "@playwright/test"

import {
  fulfillJson,
  installAnonymousApi,
  type SeenRequest,
} from "./mock-anonymous-api"
import { fulfillProblem, problem } from "../problem"

/**
 * OI-293 P5: the consent page an application that acts for its users in other applications sends
 * a person to, through authorize, before its first code for a program. Walked in a real browser
 * against the production build: every API call is fulfilled here and every write recorded, so the
 * assertions cover what was SENT and where the browser WENT, not only what was drawn.
 */

const HANDLE = "0123456789abcdef".repeat(4)
const HANDLE_QUERY = `?client_id=MCP&auth_request=${HANDLE}`
const RESUME = `https://auth.example.com/api/v1/auth/authorize/resume${HANDLE_QUERY}`
const PAGE = `/delegation-consent${HANDLE_QUERY}`

interface ConsentState {
  programOrigin: string
  applicationName: string
  email: string
  applications: { code: string; name: string }[]
}

const STATE: ConsentState = {
  programOrigin: "https://chat.example.com",
  applicationName: "Assistant",
  email: "customer@example.com",
  applications: [
    { code: "CRM", name: "Customers" },
    { code: "DOCS", name: "Documents" },
  ],
}

async function installConsentApi(
  page: Page,
  seen: SeenRequest[],
  answer: ConsentState | ReturnType<typeof problem>,
  landed: string[]
) {
  await installAnonymousApi(
    page,
    async (route, url) => {
      const path = url.pathname.toLowerCase()
      const method = route.request().method()
      if (path === "/api/v1/applications/mcp/public-branding") {
        await fulfillJson(route, { name: "Assistant", logoUrl: null })
        return true
      }
      if (path === "/api/v1/auth/delegation-consent" && method === "GET") {
        if ("status" in answer) {
          await fulfillProblem(route, answer)
        } else {
          await fulfillJson(route, answer)
        }
        return true
      }
      if (path === "/api/v1/auth/delegation-consent" && method === "POST") {
        await route.fulfill({ status: 204 })
        return true
      }
      if (path === "/api/v1/auth/authorize/resume") {
        // The browser came back to the resume endpoint: stop here.
        landed.push(url.toString())
        await route.fulfill({ status: 200, contentType: "text/html", body: "<p>authorize</p>" })
        return true
      }
      return false
    },
    { seen }
  )
}

const posts = (seen: SeenRequest[]) =>
  seen.filter((request) => request.path === "/api/v1/auth/delegation-consent")

test("Allow posts the request once and resumes it", async ({ page }) => {
  const seen: SeenRequest[] = []
  const landed: string[] = []
  await installConsentApi(page, seen, STATE, landed)

  await page.goto(PAGE)
  await expect(page.getByRole("heading", { name: "Allow delegated access?" })).toBeVisible()
  await expect(page.getByTestId("program-origin")).toHaveText("https://chat.example.com")
  await expect(page.getByTestId("program-origin")).not.toHaveAttribute("dir", /.*/)
  await expect(
    page.getByText("If you allow it, it acts in your name, with all your permissions, in these applications:")
  ).toBeVisible()
  await expect(page.getByRole("listitem")).toHaveText(["Customers", "Documents"])
  await expect(page.getByText("Signed in as customer@example.com")).toBeVisible()

  await page.getByRole("button", { name: "Allow", exact: true }).dblclick()

  await expect.poll(() => landed.length).toBeGreaterThan(0)
  expect(landed[0]).toBe(RESUME)
  expect(posts(seen)).toHaveLength(1)
  expect(posts(seen)[0].body).toEqual({ clientId: "MCP", authRequest: HANDLE })
})

test("No resumes the request with the refusal and writes nothing", async ({ page }) => {
  const seen: SeenRequest[] = []
  const landed: string[] = []
  await installConsentApi(page, seen, STATE, landed)

  await page.goto(PAGE)
  await page.getByRole("button", { name: "Don't allow" }).click()

  await expect.poll(() => landed.length).toBeGreaterThan(0)
  const target = new URL(landed[0])
  expect(target.searchParams.get("deny_consent")).toBe("true")
  expect(target.searchParams.get("auth_request")).toBe(HANDLE)
  expect(target.searchParams.get("client_id")).toBe("MCP")
  expect(posts(seen)).toHaveLength(0)
})

test("without a single sign-on session, the person signs in again for the same request", async ({
  page,
}) => {
  const seen: SeenRequest[] = []
  const landed: string[] = []
  await installConsentApi(page, seen, problem(401, "Http.Unauthenticated"), landed)

  await page.goto(PAGE)

  await expect(page).toHaveURL(new RegExp(`/login\\?client_id=MCP&auth_request=${HANDLE}`))
  expect(posts(seen)).toHaveLength(0)
  expect(landed).toEqual([])
})

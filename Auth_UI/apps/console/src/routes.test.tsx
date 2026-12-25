import { cleanup, render } from "@testing-library/react"
import { createElement, type ReactElement } from "react"
import { afterEach, describe, expect, it, vi } from "vitest"

import { ACCOUNTS_URL } from "@authsystem/api/env"
import { RequireAnonymous, RequireAuth } from "@authsystem/auth/require-auth"

import { router } from "./routes"

type RouteNode = {
  path?: string
  index?: boolean
  element?: ReactElement
  lazy?: () => Promise<{ Component: unknown }>
  children?: RouteNode[]
}

function walk(
  routes: RouteNode[],
  trail: string[] = []
): Array<[string, RouteNode]> {
  return routes.flatMap((route) => {
    const here = [...trail, route.path ?? (route.index ? "(index)" : "")]
    return [
      [here.filter(Boolean).join("/") || "/", route] as [string, RouteNode],
      ...walk(route.children ?? [], here),
    ]
  })
}

/**
 * The thunk is captured here, not read off the route when the case runs.
 *
 * `router.routes` is live and the router consumes it: once it resolves a route
 * it assigns `Component` and clears `lazy`. In jsdom the document URL matches
 * the root, so the router resolves that chain on its own while these cases are
 * running, and a case that reached for `route.lazy` later found it gone.
 */
const lazyRoutes = walk(router.routes as RouteNode[])
  .filter(([, route]) => typeof route.lazy === "function")
  .map(([path, route]) => [path, route.lazy!] as const)

/**
 * Every lazy route resolves to a component that still exists.
 *
 * `lazyRoute` pairs a dynamic import with a named export, and nothing checks
 * that pairing until someone opens the page: rename the export or move the file
 * and the build stays green while the route renders undefined. Loading each one
 * here turns that into a test failure.
 */
/**
 * An invitation's or a reset's link that points at this host is sent on to the
 * accounts site as it came. A redirect that names a new address drops what stands
 * after `#` unless it is passed on, and there the token stands (OI-330).
 */
describe("the console's redirects of emailed links", () => {
  afterEach(() => {
    cleanup()
    vi.unstubAllGlobals()
  })

  const elements = new Map(
    walk(router.routes as RouteNode[]).map(([path, route]) => [
      path,
      route.element,
    ])
  )

  it.each(
    ["/accept-invitation", "/reset-password"].flatMap((path) => [
      [path, "#token=a-b_1"],
      [path, "?token=a-b_1"],
    ])
  )("%s passes on %s", (path, rest) => {
    const replace = vi.fn()
    const { search, hash } = new URL(path + rest, "https://console.example.com")
    vi.stubGlobal("location", { search, hash, replace })

    render(createElement(() => elements.get(path)))

    expect(replace.mock.calls).toEqual([[ACCOUNTS_URL + path + rest]])
  })
})

describe("console routes", () => {
  it("has lazy routes to check", () => {
    expect(lazyRoutes.length).toBeGreaterThan(20)
  })

  // Generous, and only here: the first case pays for compiling a page chunk
  // and everything it imports, which is slow under coverage instrumentation.
  //
  // 60s rather than 20s because this is bound by COMPILATION, not by logic. On
  // an otherwise idle machine the whole file runs in about seven seconds, but
  // inside the full suite - eighty-nine files in parallel, each with its own
  // transform - the first case has been measured at 48s and timed out at 20s
  // twice. A ceiling this high hides nothing: a lazy route that genuinely fails
  // to resolve throws a module error immediately, it does not hang.
  it.each(lazyRoutes)(
    "%s resolves to a component",
    async (_path, load) => {
      const resolved = await load()
      expect(resolved.Component).toBeTypeOf("function")
    },
    60_000
  )

  /**
   * A sign-in whose account owes a new password has no session until the page
   * ends it (OI-318). A guard for the signed-in would send its person back to
   * the sign-in page, and one for visitors would race the session it creates.
   * Deliberate break, verified red: the route put back under RequireAuth.
   */
  it("keeps the new-password page outside both guards", () => {
    const all = walk(router.routes as RouteNode[])
    for (const guard of [RequireAuth, RequireAnonymous]) {
      const guarded = all.filter(([, route]) => route.element?.type === guard)
      expect(guarded.length, guard.name).toBeGreaterThan(0)
      for (const [, route] of guarded) {
        expect(walk(route.children ?? []).map(([path]) => path)).not.toContain(
          "/force-password-change"
        )
      }
    }

    const root = (router.routes as RouteNode[])[0]
    const top = root.children?.map((route) => route.path)
    expect(top).toContain("/two-factor")
    expect(top).toContain("/force-password-change")
  })
})

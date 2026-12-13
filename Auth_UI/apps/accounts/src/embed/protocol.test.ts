import { afterEach, describe, expect, it, vi } from "vitest"

import { hostClient, hostLanguage, isLinkedAppOrigin, onHostMessage, readParentOrigin, tellHost, NAMESPACE } from "./protocol"

/** Which pages the bar's frames talk to: the IAM site itself and its subdomains, over https, nothing else. */
describe("isLinkedAppOrigin", () => {
  it.each([
    ["https://crm.example.com", true],
    ["https://a.b.example.com", true],
    ["https://crm.example.com:8443", true],
    // The site itself is the deployment's own, as its subdomains are.
    ["https://example.com", true],
    ["https://example.com:8443", true],
    // A look-alike is another site, and the site itself takes https and an origin alone.
    ["https://evilexample.com", false],
    ["https://example.com.evil.net", false],
    ["http://example.com", false],
    ["https://example.com/path", false],
    ["http://crm.example.com", false],
    ["null", false],
    ["https://crm.example.com/path", false],
    ["", false],
  ])("%s -> %s", (origin, expected) => {
    expect(isLinkedAppOrigin(origin, "example.com")).toBe(expected)
  })

  it("accepts https://localhost on any port in local development only", () => {
    expect(isLinkedAppOrigin("https://localhost:5180", "localhost")).toBe(true)
    expect(isLinkedAppOrigin("https://localhost:5180", "example.com")).toBe(false)
    expect(isLinkedAppOrigin("http://localhost:5180", "localhost")).toBe(false)
  })
})

/** The application's page language: one IAM ships, by its language part; anything else is none. */
describe("hostLanguage", () => {
  it.each([
    ["?lang=ar", "ar"],
    ["?lang=ar-SA", "ar"],
    ["?lang=TR", "tr"],
    ["?lang=zh-Hans-CN", "zh"],
    ["?lang=en", "en"],
    ["?lang=de", null],
    ["?lang=", null],
    ["?lang=not%20a%20tag", null],
    [`?lang=ar-${"a".repeat(33)}`, null],
    ["", null],
    ["?origin=https%3A%2F%2Flocalhost&theme=dark", null],
  ])("reads %j as %j", (search, language) => {
    expect(hostLanguage(search)).toBe(language)
  })
})

/** The linked application's code: as IAM issues one, and never dots alone (OI-324). */
describe("hostClient", () => {
  it.each([
    ["?client=CRM", "CRM"],
    ["?client=crm.app_2-x", "crm.app_2-x"],
    ["?client=a.", "a."],
    [`?client=${"a".repeat(100)}`, "a".repeat(100)],
    [`?client=${"a".repeat(101)}`, null],
    ["?client=.", null],
    ["?client=..", null],
    ["?client=...", null],
    ["?client=a%2Fb", null],
    ["?client=a%20b", null],
    ["?client=", null],
    ["", null],
  ])("reads %j as %j", (search, code) => {
    expect(hostClient(search)).toBe(code)
  })
})

describe("readParentOrigin", () => {
  afterEach(() => vi.restoreAllMocks())

  function framedAt(search: string, ancestorOrigins?: string[]) {
    vi.spyOn(window, "parent", "get").mockReturnValue({} as Window)
    return {
      search,
      ancestorOrigins: ancestorOrigins ? Object.assign([...ancestorOrigins], { contains: () => false }) : undefined,
    } as unknown as Location
  }

  it("is the origin the loader named, when it is a linked application's", () => {
    expect(readParentOrigin(framedAt("?origin=https%3A%2F%2Flocalhost%3A5180"))).toBe("https://localhost:5180")
  })

  it("is null for an origin that is not a linked application's", () => {
    expect(readParentOrigin(framedAt("?origin=https%3A%2F%2Fevil.net"))).toBeNull()
    expect(readParentOrigin(framedAt(""))).toBeNull()
  })

  it("is null when the browser says another page framed the frame", () => {
    const location = framedAt("?origin=https%3A%2F%2Flocalhost%3A5180", ["https://localhost:6000"])
    expect(readParentOrigin(location)).toBeNull()
  })

  it("is null when nothing framed the page", () => {
    expect(readParentOrigin({ search: "?origin=https%3A%2F%2Flocalhost%3A5180" } as Location)).toBeNull()
  })
})

describe("messages", () => {
  afterEach(() => vi.restoreAllMocks())

  it("posts to the parent's origin only, with the namespace", () => {
    const postMessage = vi.fn()
    vi.spyOn(window, "parent", "get").mockReturnValue({ postMessage } as unknown as Window)
    tellHost("https://crm.example.com", { type: "close", focusBar: true })
    expect(postMessage).toHaveBeenCalledWith({ ns: NAMESPACE, type: "close", focusBar: true }, "https://crm.example.com")
  })

  it("hears only its parent, from its origin, in its namespace", () => {
    const parent = {} as Window
    vi.spyOn(window, "parent", "get").mockReturnValue(parent)
    const heard = vi.fn()
    const stop = onHostMessage("https://crm.example.com", heard)
    const send = (data: unknown, origin: string, source: unknown) =>
      window.dispatchEvent(new MessageEvent("message", { data, origin, source: source as Window }))

    send({ ns: NAMESPACE, type: "theme", value: "dark" }, "https://evil.example.com", parent)
    send({ ns: NAMESPACE, type: "theme", value: "dark" }, "https://crm.example.com", window)
    send({ type: "theme", value: "dark" }, "https://crm.example.com", parent)
    expect(heard).not.toHaveBeenCalled()

    send({ ns: NAMESPACE, type: "theme", value: "dark" }, "https://crm.example.com", parent)
    expect(heard).toHaveBeenCalledTimes(1)
    stop()
  })
})

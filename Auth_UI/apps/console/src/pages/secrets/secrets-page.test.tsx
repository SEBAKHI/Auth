import { QueryClient, QueryClientProvider } from "@tanstack/react-query"
import {
  act,
  fireEvent,
  render,
  screen,
  waitFor,
  within,
} from "@testing-library/react"
import userEvent from "@testing-library/user-event"
import { MemoryRouter } from "react-router-dom"
import { beforeEach, describe, expect, it, vi } from "vitest"

import i18n from "@authsystem/i18n"
import { en } from "@authsystem/i18n/locales/en"

const get = vi.fn()
const put = vi.fn()
const del = vi.fn()
const post = vi.fn()

vi.mock("@authsystem/api/client", () => ({
  api: {
    GET: (...args: unknown[]) => get(...args),
    PUT: (...args: unknown[]) => put(...args),
    DELETE: (...args: unknown[]) => del(...args),
    POST: (...args: unknown[]) => post(...args),
  },
}))

// input-otp schedules pointer hit-testing that jsdom does not implement. This
// adapter preserves the flow's value/onComplete contract without browser-only
// geometry, as the flow's own tests do.
vi.mock("@authsystem/ui/common/otp-input", () => ({
  OTP_CODE_LENGTH: 6,
  RESEND_COOLDOWN_MS: 60_000,
  OtpInput: ({
    value,
    onChange,
    onComplete,
    label,
    disabled,
  }: {
    value: string
    onChange: (value: string) => void
    onComplete?: (value: string) => void
    label: string
    disabled?: boolean
  }) => (
    <input
      aria-label={label}
      disabled={disabled}
      value={value}
      onChange={(event) => {
        const next = event.target.value
        onChange(next)
        if (next.length === 6) onComplete?.(next)
      }}
    />
  ),
}))

/**
 * The confirmation flow reads the signed-in administrator's own address — it is
 * both where the code is sent and what has to be typed back on the last screen.
 * Standing up a real AuthProvider here would test the provider, not the page.
 */
vi.mock("@authsystem/auth/auth-context", () => ({
  useAuth: () => ({ user: { email: "admin@company.com" } }),
}))

import { SecretsPage } from "./secrets-page"

const CONNECTION_STRING = "Server=db;Database=AuthDb;User Id=app;Password=new"

/**
 * The real 400 body for this failure. ApiController.Problem puts the ErrorOr code
 * in `title` and only adds an `errors` array when there is more than one error —
 * and this handler returns exactly one, so `errors` is absent in production.
 * A fixture carrying the array would test a branch the console never takes here.
 */
function unreachableProblem() {
  return {
    status: 400,
    code: "Secret.ConnectionStringUnreachable",
    detail:
      "The connection string was not saved because no connection could be opened with it: " +
      "Login failed for user 'app'. If you are staging a password that is not active yet, " +
      "resubmit with confirmation to save it anyway.",
    instance: "/api/v1/admin/Secrets/connection-string",
  }
}

function renderPage() {
  const client = new QueryClient({
    defaultOptions: { queries: { retry: false, staleTime: Infinity } },
  })
  const page = render(
    <QueryClientProvider client={client}>
      <MemoryRouter>
        <SecretsPage />
      </MemoryRouter>
    </QueryClientProvider>
  )
  return { ...page, client }
}

/**
 * The status payload the console renders the badge list from. Carries every
 * first-class secret because the row's action is chosen per key: a payload with
 * only three of them would leave five governance branches unexercised.
 */
function statusPayload() {
  return {
    data: {
      secretFileExists: true,
      secretFilePath: "C:/secrets/secrets.dpapi",
      machineName: "TESTHOST",
      schemaVersion: 1,
      plainTextInForce: false,
      forwardingKeyRestart: "None",
      secrets: {
        JwtPrivateKeyPem: "Configured",
        JwtPublicKeyPem: "Configured",
        RefreshTokenHmacKey: "Configured",
        GatewayToken: "Configured",
        GatewayForwardingKey: "Configured",
        // OI-332 PR 2: a deployment with no proxy in front has none.
        GatewayEdgeSecret: "NotConfigured",
        AccountDeletionIdentifierHmacKey: "Configured",
        PasswordPepper: "Configured",
        SmtpPassword: "NotConfigured",
        GoogleClientSecret: "Configured",
        TurnstileSecretKey: "Configured",
        "ConnectionStrings.AuthDb": "NotConfigured",
      },
    },
  }
}

/**
 * The HMAC keyring panel's payload (S11): a deployment that never rotated, key 1
 * current. The page reads it beside the status; each GET answers by its path.
 */
function keyringPayload() {
  return {
    data: {
      currentKeyId: 1,
      processCurrentKeyId: 1,
      nextKeyId: null,
      processNextKeyId: null,
      inSync: true,
      legacyCutoverUtc: null,
      keys: [
        {
          id: 1,
          state: "Current",
          createdAtUtc: null,
          demotedAtUtc: null,
          verifyUntilUtc: null,
          webhookGraceUntilUtc: null,
          compromised: false,
          webhookKeyCount: 0,
          loadedInProcess: true,
        },
      ],
    },
  }
}

function answerGets() {
  get.mockReset().mockImplementation((path: string) =>
    Promise.resolve(
      path === "/api/v1/admin/Secrets/keyring" ? keyringPayload() : statusPayload()
    )
  )
}

/**
 * The whole row for a secret. The key name now sits in a two-line column beside
 * its description, so its parent is no longer the row — reach for the `li`.
 */
function rowFor(key: string) {
  return screen.getByText(key).closest("li")!
}

async function openDialogFor(rowLabel: string) {
  const user = userEvent.setup()
  renderPage()
  await screen.findByText(rowLabel)
  await user.click(
    within(rowFor(rowLabel)).getByRole("button", { name: "Edit" })
  )
  return user
}

/**
 * Every other test here mocks a successful status call, which is why the page
 * shipped reporting a 500 as "administration is disabled" — the opposite of the
 * truth, in front of a fault that names its own fix. These two pin the split.
 */
describe("SecretsPage — when the status call fails", () => {
  beforeEach(() => {
    put.mockReset().mockResolvedValue({})
  })

  it("reports a refusal as the setting it is", async () => {
    get.mockReset().mockResolvedValue({
      error: { status: 403, title: "Forbidden" },
    })

    renderPage()

    await screen.findByText("Secret administration is disabled")
    // Nothing to retry: a switched-off API answers the same way every time.
    expect(
      screen.queryByRole("button", { name: "Retry" })
    ).not.toBeInTheDocument()
  })

  it("reports the cause the catalog names, not a generic fault", async () => {
    // What an undecryptable secrets file actually returns: the handler catches
    // SecretDecryptionException and answers with a domain error naming the
    // cause. That sentence is authored and hand-translated into all seven
    // languages, and it points the admin at the key path - which the generic
    // "try again, then contact support" copy cannot do.
    get.mockReset().mockResolvedValue({
      error: {
        status: 500,
        code: "Secret.DecryptionFailed",
        detail:
          "Failed to decrypt the secret file. It may have been encrypted on a different machine or the DPAPI keys may have changed.",
      },
    })

    renderPage()

    await screen.findByText("Secret status could not be read")
    expect(
      screen.getByText(/may have been encrypted on a different machine/)
    ).toBeInTheDocument()
    expect(
      screen.queryByText(en.errors.feedback.server)
    ).not.toBeInTheDocument()
    expect(screen.getByRole("button", { name: "Retry" })).toBeInTheDocument()
    expect(
      screen.queryByText("Secret administration is disabled")
    ).not.toBeInTheDocument()
  })

  /**
   * The status query remains language-keyed because successful payloads and
   * other response fields can be localized. Error recovery copy itself is
   * selected locally from the stable code/status classification.
   */
  it("refetches the status when the language changes", async () => {
    get.mockReset().mockResolvedValue({
      error: { status: 500, code: "Secret.DecryptionFailed", detail: "…" },
    })

    renderPage()
    await screen.findByText("Secret status could not be read")
    const callsInEnglish = get.mock.calls.length

    await act(async () => {
      await i18n.changeLanguage("tr")
    })

    await waitFor(() =>
      expect(get.mock.calls.length).toBeGreaterThan(callsInEnglish)
    )
    await i18n.changeLanguage("en")
  })
})

describe("SecretsPage — storing the credential secrets", () => {
  beforeEach(() => {
    answerGets()
    put.mockReset().mockResolvedValue({})
  })

  /**
   * Each row gets exactly the action its governance allows, and the three
   * classes must not leak into one another. An Edit box beside a signing key
   * would be an import that silently bypasses the confirmation flow; a
   * confirmation flow in front of the SMTP password would deliver its code
   * through the very mail path being repaired.
   */
  it("gives every row exactly the action its governance allows", async () => {
    renderPage()

    await screen.findByText("ConnectionStrings.AuthDb")

    // An external party owns the value, so it can only be transcribed.
    for (const key of ["SmtpPassword", "GoogleClientSecret", "TurnstileSecretKey", "ConnectionStrings.AuthDb"]) {
      expect(
        within(rowFor(key)).getByRole("button", { name: "Edit" })
      ).toBeInTheDocument()
    }

    // The system owns the value, so replacing it runs the confirmation flow.
    for (const key of ["JwtPrivateKeyPem", "GatewayToken"]) {
      expect(
        within(rowFor(key)).getByRole("button", { name: "Replace" })
      ).toBeInTheDocument()
    }

    // Generated and never imported (OI-332): one Rotate button, no Replace menu.
    expect(
      within(rowFor("GatewayForwardingKey"))
        .getAllByRole("button")
        .map((button) => button.textContent)
    ).toEqual(["Rotate"])
    // OI-332 PR 2: likewise generated, and named for what it does while missing.
    expect(
      within(rowFor("GatewayEdgeSecret"))
        .getAllByRole("button")
        .map((button) => button.textContent)
    ).toEqual(["Generate"])

    // Derived, permanent, not a single value, or rotated in the keyring panel
    // (the HMAC key, S11): nothing to offer on the row itself.
    for (const key of [
      "JwtPublicKeyPem",
      "RefreshTokenHmacKey",
      "AccountDeletionIdentifierHmacKey",
      "PasswordPepper",
    ]) {
      expect(within(rowFor(key)).queryByRole("button")).toBeNull()
    }
  })

  /**
   * A row with no button and no sentence reads as an unfinished feature rather
   * than a deliberate refusal — which is exactly how the page was misread. The
   * three action-less rows are the ones that must carry their reason.
   */
  it("states why the action-less rows offer nothing", async () => {
    renderPage()

    await screen.findByText("ConnectionStrings.AuthDb")

    expect(rowFor("JwtPublicKeyPem")).toHaveTextContent(
      /Derived from the private key/
    )
    expect(rowFor("AccountDeletionIdentifierHmacKey")).toHaveTextContent(
      /Permanent/
    )
    expect(rowFor("PasswordPepper")).toHaveTextContent(/not one value/)
    expect(rowFor("RefreshTokenHmacKey")).toHaveTextContent(
      /HMAC keyring panel below/
    )
  })

  /**
   * Rows differ in whether they carry an action, and in how many. If the badge
   * came first it would sit one or two button-widths inboard on some rows and
   * the column the eye scans down would break. Asserting the badge is the LAST
   * child keeps every badge on the same edge, in both text directions.
   */
  it("puts the badge last in the row so every badge stays aligned", async () => {
    renderPage()

    await screen.findByText("ConnectionStrings.AuthDb")

    for (const key of [
      "JwtPrivateKeyPem",
      "JwtPublicKeyPem",
      "SmtpPassword",
      "ConnectionStrings.AuthDb",
    ]) {
      const trailing = rowFor(key).lastElementChild!
      expect(trailing.lastElementChild).toHaveAttribute("data-slot", "badge")
    }
  })

  /**
   * The import path has no "which secret" parameter — each endpoint writes to a
   * fixed name — so the shape is decided by the row, not by the operator. The
   * dialog used to ask, which is what made importing look like a general editor
   * for any secret. The field names the encoding the server will check against.
   */
  it("locks the import dialog to the shape of the row it was opened from", async () => {
    const user = userEvent.setup()
    renderPage()

    await screen.findByText("JwtPrivateKeyPem")
    await user.click(
      within(rowFor("JwtPrivateKeyPem")).getByRole("button", {
        name: "Replace",
      })
    )
    // S12: the signing key is never replaced at once from here; both items stage.
    expect(
      await screen.findByRole("menuitem", { name: "Stage a generated key" })
    ).toBeInTheDocument()
    expect(screen.queryByRole("menuitem", { name: "Generate RSA key" })).toBeNull()
    await user.click(
      await screen.findByRole("menuitem", { name: "Stage a signing key you supply" })
    )

    expect(
      await screen.findByLabelText("RSA private key (PEM)")
    ).toBeInTheDocument()
    expect(screen.queryByRole("combobox")).toBeNull()
  })

  it("keeps the open dialog, and what is typed in it, when a later read of the status fails", async () => {
    const user = userEvent.setup()
    const { client } = renderPage()
    await screen.findByText("JwtPrivateKeyPem")
    await user.click(
      within(rowFor("JwtPrivateKeyPem")).getByRole("button", {
        name: "Replace",
      })
    )
    await user.click(
      await screen.findByRole("menuitem", {
        name: "Stage a signing key you supply",
      })
    )
    await user.type(
      await screen.findByLabelText("RSA private key (PEM)"),
      "half a key"
    )

    get.mockResolvedValue({ error: { status: 503, code: "Http.Unavailable" } })
    await act(async () => {
      await client.refetchQueries({ queryKey: ["secrets", "status"] })
      // The page hears of it a tick later.
      await new Promise((done) => setTimeout(done, 10))
    })

    expect(screen.getByLabelText("RSA private key (PEM)")).toHaveValue(
      "half a key"
    )
  })

  /**
   * Generating is the other half of the same governance: it must reach the
   * confirmation flow, not the storage endpoint. Nothing is written until the
   * emailed code and the impact screen have both been answered.
   */
  it("routes a row's generate through the confirmation flow, not a write", async () => {
    const user = userEvent.setup()
    renderPage()

    await screen.findByText("GatewayToken")
    await user.click(
      within(rowFor("GatewayToken")).getByRole("button", { name: "Replace" })
    )
    await user.click(
      await screen.findByRole("menuitem", { name: "Generate gateway token" })
    )

    await screen.findByText("This changes a key the whole platform runs on")
    expect(put).not.toHaveBeenCalled()
  })

  /**
   * OI-332 PR 2: the forwarding key is generated and never imported, so its row
   * opens the confirmation flow from one Rotate button, with the key's own
   * warning: the signing key's would say every token dies, and none does.
   * Deliberate break: the row given the gateway token's material; red.
   */
  it("rotates the forwarding key through the confirmation flow, with its own warning", async () => {
    const user = userEvent.setup()
    renderPage()

    await screen.findByText("GatewayForwardingKey")
    await user.click(
      within(rowFor("GatewayForwardingKey")).getByRole("button", {
        name: "Rotate",
      })
    )

    await screen.findByText("This changes a key the whole platform runs on")
    expect(
      screen.getByText(
        /^Nobody is signed out, and the new key is never shown\./
      )
    ).toBeInTheDocument()
    expect(screen.queryByText(/Regenerating signing keys/)).toBeNull()
    expect(put).not.toHaveBeenCalled()
  })

  /**
   * Review of #234 (R2-10): where PlainText is in force the hosts read the key
   * from their own settings, so the server refuses the rotation. The button stays,
   * disabled, and the row says why: hidden, it would read as a missing button;
   * enabled, it would mail a code for an operation that cannot run. The test is
   * the mode in force the status carries, the one the server refuses on: a
   * secrets file can exist while this process never reads it. Deliberate break:
   * the button left enabled in PlainText; red.
   */
  it("offers Rotate disabled where PlainText is in force, and says why", async () => {
    get.mockReset().mockImplementation((path: string) => {
      if (path === "/api/v1/admin/Secrets/keyring") {
        return Promise.resolve(keyringPayload())
      }
      const status = statusPayload()
      return Promise.resolve({
        data: { ...status.data, plainTextInForce: true },
      })
    })
    renderPage()

    await screen.findByText("GatewayForwardingKey")
    const row = rowFor("GatewayForwardingKey")
    const rotate = within(row).getByRole("button", { name: "Rotate" })
    const reason = within(row).getByText(en.secrets.forwardingKey.plainText)

    expect(rotate).toBeDisabled()
    expect(rotate).toHaveAttribute("aria-describedby", reason.id)
  })

  /**
   * T2-14 of OI-332 PR 2 (R2-23): the edge secret's line says it is needed only
   * where a proxy stands in front of the gateway; its one button generates it
   * while it is missing and rotates it once it is there, through the
   * confirmation flow with its own warning, and the server's refusal in
   * PlainText is shown as a disabled button with its reason (the R2-10 pattern).
   * Deliberate break: the button left enabled in PlainText; red.
   */
  it("names the edge secret as needed only behind a proxy, and generates it through the confirmation", async () => {
    const user = userEvent.setup()
    renderPage()

    await screen.findByText("GatewayEdgeSecret")
    const row = rowFor("GatewayEdgeSecret")
    expect(row).toHaveTextContent(en.secrets.about.gatewayEdgeSecret)
    await user.click(within(row).getByRole("button", { name: "Generate" }))

    await screen.findByText("This changes a key the whole platform runs on")
    expect(screen.getByText(en.secrets.edgeSecret.warning)).toBeInTheDocument()
    expect(put).not.toHaveBeenCalled()
    expect(post).not.toHaveBeenCalled()
  })

  it("rotates the edge secret once it is there", async () => {
    get.mockReset().mockImplementation((path: string) => {
      if (path === "/api/v1/admin/Secrets/keyring") {
        return Promise.resolve(keyringPayload())
      }
      const status = statusPayload()
      return Promise.resolve({
        data: {
          ...status.data,
          secrets: { ...status.data.secrets, GatewayEdgeSecret: "Configured" },
        },
      })
    })
    renderPage()

    await screen.findByText("GatewayEdgeSecret")
    expect(
      within(rowFor("GatewayEdgeSecret"))
        .getAllByRole("button")
        .map((button) => button.textContent)
    ).toEqual(["Rotate"])
  })

  it("offers the edge secret's Generate disabled where PlainText is in force, and says why", async () => {
    get.mockReset().mockImplementation((path: string) => {
      if (path === "/api/v1/admin/Secrets/keyring") {
        return Promise.resolve(keyringPayload())
      }
      const status = statusPayload()
      return Promise.resolve({
        data: { ...status.data, plainTextInForce: true },
      })
    })
    renderPage()

    await screen.findByText("GatewayEdgeSecret")
    const row = rowFor("GatewayEdgeSecret")
    const generate = within(row).getByRole("button", { name: "Generate" })
    const reason = within(row).getByText(en.secrets.edgeSecret.plainText)

    expect(generate).toBeDisabled()
    expect(generate).toHaveAttribute("aria-describedby", reason.id)
  })

  /**
   * The value is shown this once, under its own title and with where it goes:
   * the reveal used to be titled as a public key for every value, and a secret
   * called public is one an administrator might paste anywhere (R2-23).
   * Deliberate break: the edge secret revealed under the public key's title; red.
   */
  it("reveals the generated edge secret once, as a secret, with where it goes", async () => {
    post.mockReset().mockImplementation((path: string) => {
      if (path === "/api/v1/admin/Secrets/challenges") {
        return Promise.resolve({
          data: {
            challengeId: "challenge-1",
            maskedEmail: "a***@company.com",
            expiresAt: "2099-01-01T00:00:00Z",
          },
        })
      }
      if (path.includes("/verify")) {
        return Promise.resolve({
          data: {
            affectedUsers: "0",
            approvalExpiresAt: "2099-01-01T00:00:00Z",
            requiresApiRestart: false,
            requiresGatewayReconfiguration: true,
            details: [],
          },
        })
      }
      if (path === "/api/v1/admin/Secrets/generate/edge-secret") {
        return Promise.resolve({ data: { secret: "edge-secret-value" } })
      }
      return Promise.resolve({ data: undefined })
    })
    const user = userEvent.setup()
    renderPage()

    await screen.findByText("GatewayEdgeSecret")
    await user.click(
      within(rowFor("GatewayEdgeSecret")).getByRole("button", {
        name: "Generate",
      })
    )
    await user.click(await screen.findByRole("button", { name: "Continue" }))
    await user.type(await screen.findByLabelText("Confirmation code"), "123456")
    await screen.findByText("Last chance to stop")
    await user.type(
      screen.getByLabelText("Type admin@company.com to confirm."),
      "admin@company.com"
    )
    await user.click(
      screen.getByRole("button", { name: "I understand — do it" })
    )

    const dialog = await screen.findByRole("dialog", {
      name: en.secrets.edgeSecret.revealTitle,
    })
    expect(dialog).toHaveTextContent(en.secrets.edgeSecret.revealBody)
    expect(
      within(dialog).getByDisplayValue("edge-secret-value")
    ).toBeInTheDocument()
    expect(within(dialog).queryByText(en.secrets.publicKey)).toBeNull()
  }, 10_000)

  /**
   * Review of #234 (R2-21): under PlainText in force the server refuses every
   * import, so the Replace menu keeps its import item, disabled, and the row says
   * why (the R2-10 pattern). Deliberate break: one import item left enabled; red.
   */
  it.each([
    ["JwtPrivateKeyPem", "Stage a signing key you supply"],
    ["GatewayToken", "Import gateway token"],
  ])(
    "offers %s's import disabled where PlainText is in force, and says why",
    async (key, label) => {
      get.mockReset().mockImplementation((path: string) => {
        if (path === "/api/v1/admin/Secrets/keyring") {
          return Promise.resolve(keyringPayload())
        }
        const status = statusPayload()
        return Promise.resolve({
          data: { ...status.data, plainTextInForce: true },
        })
      })
      const user = userEvent.setup()
      renderPage()

      await screen.findByText(key)
      const row = rowFor(key)
      const reason = within(row).getByText(en.secrets.importRefusedInPlainText)
      await user.click(within(row).getByRole("button", { name: "Replace" }))
      const item = await screen.findByRole("menuitem", { name: label })

      expect(item).toHaveAttribute("aria-disabled", "true")
      expect(item).toHaveAttribute("aria-describedby", reason.id)
    }
  )

  /**
   * Review of #234 (R2-32, R2-37): the generations are refused in PlainText too:
   * the gateway token's handler refuses, and the signing key's stage has no
   * keyring there. Each item is disabled with its reason, and a click that still
   * reaches a disabled item opens nothing: the items act on onSelect, which Radix
   * withholds from a disabled one, where it runs onClick. Deliberate break: an
   * item back on onClick; red.
   */
  it.each([
    [
      "JwtPrivateKeyPem",
      en.secrets.signingKeyring.stageGenerate,
      en.secrets.signingKeyring.stageImportTitle,
    ],
    [
      "GatewayToken",
      en.secrets.generateGatewayToken,
      en.secrets.importGatewayToken,
    ],
  ])(
    "offers %s's generation disabled where PlainText is in force, says why, and a click opens nothing",
    async (key, generateLabel, importLabel) => {
      get.mockReset().mockImplementation((path: string) => {
        if (path === "/api/v1/admin/Secrets/keyring") {
          return Promise.resolve(keyringPayload())
        }
        const status = statusPayload()
        return Promise.resolve({
          data: { ...status.data, plainTextInForce: true },
        })
      })
      const user = userEvent.setup()
      renderPage()

      await screen.findByText(key)
      const row = rowFor(key)
      const reason = within(row).getByText(
        en.secrets.generateRefusedInPlainText
      )
      await user.click(within(row).getByRole("button", { name: "Replace" }))
      const generate = await screen.findByRole("menuitem", {
        name: generateLabel,
      })

      expect(generate).toHaveAttribute("aria-disabled", "true")
      expect(generate).toHaveAttribute("aria-describedby", reason.id)
      fireEvent.click(generate)
      fireEvent.click(screen.getByRole("menuitem", { name: importLabel }))
      expect(screen.queryByText(en.secrets.confirmTitle)).toBeNull()
      expect(screen.queryByRole("dialog")).toBeNull()
    }
  )

  /**
   * Review of #234 (R2-33): the values an external party issues are stored in
   * the secrets file as well, so under PlainText in force their Edit and Remove
   * are disabled with the reason, as the server refuses them. Deliberate break:
   * the Edit left enabled; red.
   */
  it("offers Edit and Remove disabled where PlainText is in force, and says why", async () => {
    get.mockReset().mockImplementation((path: string) => {
      if (path === "/api/v1/admin/Secrets/keyring") {
        return Promise.resolve(keyringPayload())
      }
      const status = statusPayload()
      return Promise.resolve({
        data: { ...status.data, plainTextInForce: true },
      })
    })
    renderPage()

    await screen.findByText("ConnectionStrings.AuthDb")
    for (const key of [
      "SmtpPassword",
      "GoogleClientSecret",
      "TurnstileSecretKey",
      "ConnectionStrings.AuthDb",
    ]) {
      const row = rowFor(key)
      const reason = within(row).getByText(en.secrets.setRefusedInPlainText)
      const editButton = within(row).getByRole("button", { name: "Edit" })
      expect(editButton).toBeDisabled()
      expect(editButton).toHaveAttribute("aria-describedby", reason.id)
    }
    for (const key of ["GoogleClientSecret", "TurnstileSecretKey"]) {
      expect(
        within(rowFor(key)).getByRole("button", { name: "Remove" })
      ).toBeDisabled()
    }
  })

  /**
   * Review of #234 (R2-31): the gateway token is revealed as what it is, a
   * secret, with where it goes, never under the public key's title it carried
   * since the console's first commit. Deliberate break: back to the public key's
   * title; red.
   */
  it("reveals a generated gateway token as a secret, with where it goes", async () => {
    post.mockReset().mockImplementation((path: string) => {
      if (path === "/api/v1/admin/Secrets/challenges") {
        return Promise.resolve({
          data: {
            challengeId: "challenge-1",
            maskedEmail: "a***@company.com",
            expiresAt: "2099-01-01T00:00:00Z",
          },
        })
      }
      if (path.includes("/verify")) {
        return Promise.resolve({
          data: {
            affectedUsers: "3",
            approvalExpiresAt: "2099-01-01T00:00:00Z",
            requiresApiRestart: true,
            requiresGatewayReconfiguration: true,
            details: [{ code: "usersWithActiveSessions", count: "3" }],
          },
        })
      }
      if (path === "/api/v1/admin/Secrets/generate/gateway-token") {
        return Promise.resolve({
          data: { success: true, message: "", token: "gateway-token-value" },
        })
      }
      return Promise.resolve({ data: undefined })
    })
    const user = userEvent.setup()
    renderPage()

    await screen.findByText("GatewayToken")
    await user.click(
      within(rowFor("GatewayToken")).getByRole("button", { name: "Replace" })
    )
    await user.click(
      await screen.findByRole("menuitem", {
        name: en.secrets.generateGatewayToken,
      })
    )
    await user.click(await screen.findByRole("button", { name: "Continue" }))
    await user.type(await screen.findByLabelText("Confirmation code"), "123456")
    await screen.findByText("Last chance to stop")
    await user.type(
      screen.getByLabelText("Type admin@company.com to confirm."),
      "admin@company.com"
    )
    await user.click(
      screen.getByRole("button", { name: "I understand — do it" })
    )

    const dialog = await screen.findByRole("dialog", {
      name: en.secrets.gatewayToken.revealTitle,
    })
    expect(dialog).toHaveTextContent(en.secrets.gatewayToken.revealBody)
    // Review of #234 (R2-39): the two phases apart, as the forwarding key's
    // texts say them: nothing changes until the restarts, and the gap between.
    expect(dialog).toHaveTextContent(
      "Nothing changes until the API and the API Gateway restart"
    )
    expect(dialog).toHaveTextContent(
      "Between the API's restart and the gateway's, every request through the gateway is refused"
    )
    expect(dialog).toHaveTextContent(
      "where the gateway runs on its own server, copy the new secrets file there first"
    )
    expect(
      within(dialog).getByDisplayValue("gateway-token-value")
    ).toBeInTheDocument()
    expect(within(dialog).queryByText(en.secrets.publicKey)).toBeNull()
  }, 10_000)

  /**
   * R2-17 (the condition on one key, decided 2026-12-19): after a rotation the
   * page keeps a notice up while a restart is pending, from the server's state:
   * the API's first, then the gateway's, each with its reason and its effect,
   * and none once both are done. Deliberate breaks: the notice of either state
   * not shown; red.
   */
  it.each([
    ["Api", en.secrets.forwardingKey.pendingApi],
    ["Gateway", en.secrets.forwardingKey.pendingGateway],
  ])(
    "keeps a notice up while the %s still has to restart",
    async (restart, notice) => {
      get.mockReset().mockImplementation((path: string) => {
        if (path === "/api/v1/admin/Secrets/keyring") {
          return Promise.resolve(keyringPayload())
        }
        const status = statusPayload()
        return Promise.resolve({
          data: { ...status.data, forwardingKeyRestart: restart },
        })
      })
      renderPage()

      const title = await screen.findByText(notice.title)
      const alert = title.closest("[role=alert]")
      expect(alert).not.toBeNull()
      expect(alert).toHaveTextContent(notice.body)
    }
  )

  it("shows no restart notice once both restarts are done", async () => {
    renderPage()

    await screen.findByText("GatewayForwardingKey")
    expect(
      screen.queryByText(en.secrets.forwardingKey.pendingApi.title)
    ).not.toBeInTheDocument()
    expect(
      screen.queryByText(en.secrets.forwardingKey.pendingGateway.title)
    ).not.toBeInTheDocument()
  })

  /**
   * S02 PR D: Google's client secret is owned by Google Cloud Console, so its row is a plain
   * edit form like the SMTP password, plus a Remove that asks first and is offered only while
   * a secret is set. Deliberate breaks, verified red: the PUT sent to the SMTP endpoint; Remove
   * offered while nothing is set; DELETE sent without the confirmation.
   */
  it("posts Google's client secret to its own endpoint, masked while typing", async () => {
    const user = await openDialogFor("GoogleClientSecret")

    const input = await screen.findByLabelText("Value")
    expect(input).toHaveAttribute("type", "password")
    await user.type(input, "GOCSPX-new")
    await user.click(screen.getByRole("button", { name: "Save" }))

    await waitFor(() =>
      expect(put).toHaveBeenCalledWith("/api/v1/admin/Secrets/google-client-secret", {
        body: { value: "GOCSPX-new" },
      })
    )
    expect(rowFor("GoogleClientSecret")).toHaveTextContent(/Google Cloud Console/)
  })

  it("removes Google's client secret only after the confirmation", async () => {
    del.mockReset().mockResolvedValue({})
    const user = userEvent.setup()
    renderPage()
    await screen.findByText("GoogleClientSecret")

    await user.click(within(rowFor("GoogleClientSecret")).getByRole("button", { name: "Remove" }))
    const dialog = await screen.findByRole("alertdialog")
    expect(dialog).toHaveTextContent("Remove the Google client secret?")
    expect(del).not.toHaveBeenCalled()

    await user.click(within(dialog).getByRole("button", { name: "Remove" }))
    await waitFor(() => expect(del).toHaveBeenCalledWith("/api/v1/admin/Secrets/google-client-secret"))
  })

  // S13: the server's half of the bot check. Cloudflare issues it, so the row is a
  // plain edit form, with a Remove that asks first, like Google's.
  it("posts the Turnstile secret to its own endpoint, masked while typing", async () => {
    const user = await openDialogFor("TurnstileSecretKey")

    const input = await screen.findByLabelText("Value")
    expect(input).toHaveAttribute("type", "password")
    await user.type(input, "0x4AAAAAAA-new")
    await user.click(screen.getByRole("button", { name: "Save" }))

    await waitFor(() =>
      expect(put).toHaveBeenCalledWith("/api/v1/admin/Secrets/turnstile-secret", {
        body: { value: "0x4AAAAAAA-new" },
      })
    )
    expect(rowFor("TurnstileSecretKey")).toHaveTextContent(/Issued by Cloudflare/)
  })

  it("removes the Turnstile secret only after the confirmation", async () => {
    del.mockReset().mockResolvedValue({})
    const user = userEvent.setup()
    renderPage()
    await screen.findByText("TurnstileSecretKey")

    await user.click(within(rowFor("TurnstileSecretKey")).getByRole("button", { name: "Remove" }))
    const dialog = await screen.findByRole("alertdialog")
    expect(dialog).toHaveTextContent("Remove the Turnstile secret?")
    expect(del).not.toHaveBeenCalled()

    await user.click(within(dialog).getByRole("button", { name: "Remove" }))
    await waitFor(() => expect(del).toHaveBeenCalledWith("/api/v1/admin/Secrets/turnstile-secret"))
  })

  it("offers no Remove while no Google client secret is set", async () => {
    get.mockReset().mockImplementation((path: string) => {
      if (path === "/api/v1/admin/Secrets/keyring") return Promise.resolve(keyringPayload())
      const status = statusPayload()
      status.data.secrets.GoogleClientSecret = "NotConfigured"
      return Promise.resolve(status)
    })
    renderPage()
    await screen.findByText("GoogleClientSecret")

    expect(within(rowFor("GoogleClientSecret")).getByRole("button", { name: "Edit" })).toBeInTheDocument()
    expect(within(rowFor("GoogleClientSecret")).queryByRole("button", { name: "Remove" })).toBeNull()
  })

  it("posts the SMTP password to its own endpoint, masked while typing", async () => {
    const user = await openDialogFor("SmtpPassword")

    const input = await screen.findByLabelText("Value")
    expect(input).toHaveAttribute("type", "password")

    await user.type(input, "smtp-secret")
    await user.click(screen.getByRole("button", { name: "Save" }))

    await waitFor(() =>
      expect(put).toHaveBeenCalledWith("/api/v1/admin/Secrets/smtp-password", {
        body: { value: "smtp-secret" },
      })
    )
  })

  /**
   * The password-rotation path. The first save is refused because the new
   * credential is not live at the database yet; the operator must be told, and
   * then be able to store it anyway — otherwise rotating a database password has
   * no valid order at all.
   */
  it("re-sends the connection string with forceSave after an unreachable warning", async () => {
    put.mockResolvedValueOnce({ error: unreachableProblem() })

    const user = await openDialogFor("ConnectionStrings.AuthDb")
    await user.type(await screen.findByLabelText("Value"), CONNECTION_STRING)
    await user.click(screen.getByRole("button", { name: "Save" }))

    // The warning names the failure and the button changes what it promises.
    await screen.findByText(/Could not connect with this connection string/)
    expect(screen.getByRole("alert")).toHaveTextContent(
      en.errors.feedback.connectionUnreachable
    )
    expect(screen.queryByText(/Login failed for user/)).not.toBeInTheDocument()

    await user.click(screen.getByRole("button", { name: "Save anyway" }))

    await waitFor(() =>
      expect(put).toHaveBeenLastCalledWith(
        "/api/v1/admin/Secrets/connection-string",
        { body: { value: CONNECTION_STRING, forceSave: true } }
      )
    )
  })

  /**
   * The warning described the value that failed. Editing produces a different
   * value, so the confirmation it armed must not carry over to it.
   */
  it("retracts the force-save confirmation when the value is edited", async () => {
    put.mockResolvedValueOnce({ error: unreachableProblem() })

    const user = await openDialogFor("ConnectionStrings.AuthDb")
    const input = await screen.findByLabelText("Value")
    await user.type(input, CONNECTION_STRING)
    await user.click(screen.getByRole("button", { name: "Save" }))
    await screen.findByRole("button", { name: "Save anyway" })

    await user.type(input, "X")

    expect(
      screen.queryByRole("button", { name: "Save anyway" })
    ).not.toBeInTheDocument()
    await user.click(screen.getByRole("button", { name: "Save" }))

    await waitFor(() =>
      expect(put).toHaveBeenLastCalledWith(
        "/api/v1/admin/Secrets/connection-string",
        { body: { value: `${CONNECTION_STRING}X`, forceSave: false } }
      )
    )
  })

  /**
   * The field stays editable while the probe runs, so the failure can arrive
   * describing a string the box no longer holds. Arming "Save anyway" then would
   * store an unprobed value under a confirmation the operator was never shown —
   * force-save skips the server-side reachability check entirely.
   */
  it("does not arm force-save when the value changed while the probe was in flight", async () => {
    let settle: (result: unknown) => void = () => {}
    put.mockReturnValueOnce(
      new Promise((resolve) => {
        settle = resolve
      })
    )

    const user = await openDialogFor("ConnectionStrings.AuthDb")
    const input = await screen.findByLabelText("Value")
    await user.type(input, CONNECTION_STRING)
    await user.click(screen.getByRole("button", { name: "Save" }))

    // Operator spots a typo and fixes it while the probe is still running.
    await user.type(input, "EDITED")
    settle({ error: unreachableProblem() })

    // The stale failure must neither arm the button nor show its warning.
    await waitFor(() =>
      expect(screen.getByRole("button", { name: "Save" })).toBeEnabled()
    )
    expect(
      screen.queryByRole("button", { name: "Save anyway" })
    ).not.toBeInTheDocument()
    expect(
      screen.queryByText(/Could not connect with this connection string/)
    ).not.toBeInTheDocument()

    await user.click(screen.getByRole("button", { name: "Save" }))

    await waitFor(() =>
      expect(put).toHaveBeenLastCalledWith(
        "/api/v1/admin/Secrets/connection-string",
        { body: { value: `${CONNECTION_STRING}EDITED`, forceSave: false } }
      )
    )
  })
})

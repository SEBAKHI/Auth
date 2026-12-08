import { zodResolver } from "@hookform/resolvers/zod"
import { fireEvent, render, screen } from "@testing-library/react"
import { useForm } from "react-hook-form"
import { beforeEach, describe, expect, it, vi } from "vitest"
import { z } from "zod"

import { getErrorMessage } from "@authsystem/api/errors"
import type { PasswordPolicy } from "@authsystem/api/password-policy"
import { Form } from "@authsystem/ui/form"

import { PasswordField } from "./password-field"
import {
  applyPasswordServerErrors,
  passwordIssue,
  passwordSchema,
} from "./password-rules"

const toastMock = vi.hoisted(() => ({ success: vi.fn(), error: vi.fn() }))
vi.mock("sonner", () => ({ toast: toastMock }))

const usePasswordPolicyMock = vi.fn()
vi.mock("@authsystem/api/password-policy", async (importOriginal) => {
  const actual =
    await importOriginal<typeof import("@authsystem/api/password-policy")>()
  return { ...actual, usePasswordPolicy: () => usePasswordPolicyMock() }
})

const STRICT: PasswordPolicy = {
  minimumLength: 8,
  requireUppercase: true,
  requireLowercase: true,
  requireDigit: true,
  requireSpecialCharacter: true,
}

// What the API sends for two broken rules (ADR 0001): its own sentence for the
// first code only, and the rest as codes; the second sentence is local copy.
const TWO_RULES_BROKEN = {
  status: 400,
  code: "Password.TooShort",
  detail: "Password must be at least 12 characters long.",
  errors: [
    { code: "Password.TooShort", pointer: "#/password" },
    { code: "Password.RequiresDigit", pointer: "#/password" },
    // Not about the password: must be left alone for the caller's own feedback.
    { code: "User.DuplicateEmail" },
  ],
}

describe("passwordIssue", () => {
  it("asks for a value before judging it", () => {
    expect(passwordIssue("", STRICT)).toBe("This field is required.")
  })

  it("gives one sentence when any enabled rule is unmet, none when all are met", () => {
    expect(passwordIssue("abc", STRICT)).toBe(
      "The password does not meet all the requirements."
    )
    expect(passwordIssue("Abcdefg1!", STRICT)).toBeUndefined()
  })

  it("enforces only the registry floor while the policy is unknown", () => {
    expect(passwordIssue("abcde", undefined)).toBe(
      "The password does not meet all the requirements."
    )
    expect(passwordIssue("abcdef", undefined)).toBeUndefined()
  })
})

describe("passwordSchema", () => {
  it("is a string schema that applies passwordIssue", () => {
    const schema = passwordSchema(STRICT)

    expect(schema.safeParse("Abcdefg1!").success).toBe(true)

    const refused = schema.safeParse("abc")
    expect(refused.success).toBe(false)
    expect(refused.error?.issues.map((issue) => issue.message)).toEqual([
      "The password does not meet all the requirements.",
    ])
  })
})

describe("applyPasswordServerErrors", () => {
  it("places every password sentence on the field, focuses it, and reports true", () => {
    const form = { setError: vi.fn(), setFocus: vi.fn() }

    const handled = applyPasswordServerErrors<{ password: string }>(
      form,
      "password",
      TWO_RULES_BROKEN
    )

    expect(handled).toBe(true)
    expect(form.setError).toHaveBeenCalledWith("password", {
      type: "server",
      message: "Password must be at least 12 characters long.",
      types: {
        "server-0": "Password must be at least 12 characters long.",
        "server-1": "Password must contain at least one digit.",
      },
    })
    expect(form.setFocus).toHaveBeenCalledWith("password")
  })

  it("leaves a failure about anything else to the caller", () => {
    const form = { setError: vi.fn(), setFocus: vi.fn() }

    const handled = applyPasswordServerErrors<{ password: string }>(
      form,
      "password",
      {
        status: 409,
        code: "User.DuplicateEmail",
        detail: "This email is already registered.",
      }
    )

    expect(handled).toBe(false)
    expect(form.setError).not.toHaveBeenCalled()
    expect(form.setFocus).not.toHaveBeenCalled()
  })

  it.each([
    [
      "User.PasswordBreached",
      400,
      "This password has appeared in a data breach.",
    ],
    [
      "User.PasswordBreachCheckUnavailable",
      500,
      "The password could not be checked right now.",
    ],
    ["User.PasswordRecentlyUsed", 400, "This password was used recently."],
  ])("breach refusal goes under the field: %s", (code, status, detail) => {
    const form = { setError: vi.fn(), setFocus: vi.fn() }

    const handled = applyPasswordServerErrors<{ newPassword: string }>(
      form,
      "newPassword",
      { status, code, detail }
    )

    expect(handled).toBe(true)
    expect(form.setError).toHaveBeenCalledWith("newPassword", {
      type: "server",
      message: detail,
      types: { "server-0": detail },
    })
    expect(form.setFocus).toHaveBeenCalledWith("newPassword")
  })

  it("puts a verdict with no sentence of its own under the field in the toast's words, never a key", () => {
    const form = { setError: vi.fn(), setFocus: vi.fn() }
    const problem = { status: 400, code: "User.PasswordBreached" }

    const handled = applyPasswordServerErrors<{ password: string }>(
      form,
      "password",
      problem
    )

    expect(handled).toBe(true)
    const message = form.setError.mock.calls[0]?.[1]?.message as string
    expect(message).toBe(getErrorMessage(problem))
    expect(message).not.toMatch(/^(auth|errors)\./)
    expect(message.length).toBeGreaterThan(0)
  })

  it("does not mistake a reset-token failure for a password rule", () => {
    const form = { setError: vi.fn(), setFocus: vi.fn() }

    const handled = applyPasswordServerErrors<{ newPassword: string }>(
      form,
      "newPassword",
      {
        status: 400,
        code: "PasswordReset.InvalidToken",
        detail: "This reset link is no longer valid.",
      }
    )

    expect(handled).toBe(false)
  })
})

function Harness({ policy }: { policy: PasswordPolicy | undefined }) {
  const form = useForm({
    resolver: zodResolver(z.object({ password: passwordSchema(policy) })),
    defaultValues: { password: "" },
  })
  return (
    <Form {...form}>
      <form>
        <PasswordField
          control={form.control}
          name="password"
          label="Password"
        />
      </form>
    </Form>
  )
}

describe("PasswordField", () => {
  beforeEach(() => usePasswordPolicyMock.mockReset())

  it("ticks the rules live as the value is typed", () => {
    usePasswordPolicyMock.mockReturnValue({ policy: STRICT, isPending: false })
    render(<Harness policy={STRICT} />)

    const input = screen.getByLabelText("Password")
    const met = () =>
      screen
        .getAllByRole("listitem")
        .map((item) => [item.dataset.rule, item.dataset.met])

    expect(met()).toEqual([
      ["minLength", "false"],
      ["uppercase", "false"],
      ["lowercase", "false"],
      ["digit", "false"],
      ["special", "false"],
    ])

    fireEvent.change(input, { target: { value: "Abc" } })
    expect(met()).toEqual([
      ["minLength", "false"],
      ["uppercase", "true"],
      ["lowercase", "true"],
      ["digit", "false"],
      ["special", "false"],
    ])

    fireEvent.change(input, { target: { value: "Abcdefg1!" } })
    expect(met().every(([, state]) => state === "true")).toBe(true)
  })

  it("draws no list while the policy is unknown, rather than one built on a guess", () => {
    usePasswordPolicyMock.mockReturnValue({
      policy: undefined,
      isPending: true,
    })
    render(<Harness policy={undefined} />)

    expect(screen.getByLabelText("Password")).toBeInTheDocument()
    expect(screen.queryByRole("list")).toBeNull()
  })

  it("keeps the label on the input, and the toggle flips its type", () => {
    usePasswordPolicyMock.mockReturnValue({ policy: STRICT, isPending: false })
    render(<Harness policy={STRICT} />)

    // The label resolves to the control, not to the button beside it; that is
    // what a password manager and a screen reader both key on.
    const input = screen.getByLabelText("Password")
    expect(input.tagName).toBe("INPUT")
    expect(input).toHaveAttribute("type", "password")
    expect(input).toHaveAttribute("autocomplete", "new-password")

    // FormControl is a Slot that stamps its own data-slot; the input group's
    // focus ring is keyed on this value, so losing it loses keyboard focus.
    expect(input).toHaveAttribute("data-slot", "input-group-control")

    const toggle = screen.getByRole("button", { name: "Show password" })
    expect(toggle).toHaveAttribute("type", "button")
    // A plain action button: the name says what a press does, and no
    // aria-pressed contradicts it.
    expect(toggle).not.toHaveAttribute("aria-pressed")

    fireEvent.click(toggle)
    expect(input).toHaveAttribute("type", "text")
    expect(
      screen.getByRole("button", { name: "Hide password" })
    ).toBeInTheDocument()

    fireEvent.click(screen.getByRole("button", { name: "Hide password" }))
    expect(input).toHaveAttribute("type", "password")
    // Still the same control the label points at.
    expect(screen.getByLabelText("Password")).toBe(input)
  })

  it("offers no generator unless the form asks for one", () => {
    usePasswordPolicyMock.mockReturnValue({ policy: STRICT, isPending: false })
    render(<Harness policy={STRICT} />)

    expect(screen.queryByRole("button", { name: "Generate a password" })).toBeNull()
    expect(screen.queryByRole("button", { name: "Copy password" })).toBeNull()
  })
})

function GeneratingHarness() {
  const form = useForm({ defaultValues: { password: "", confirm: "" } })
  return (
    <Form {...form}>
      <form>
        <PasswordField
          control={form.control}
          name="password"
          label="Password"
          generate
          confirmName="confirm"
        />
        <input aria-label="Confirm" {...form.register("confirm")} />
      </form>
    </Form>
  )
}

describe("PasswordField with generate", () => {
  beforeEach(() => {
    usePasswordPolicyMock.mockReset()
    toastMock.success.mockReset()
    toastMock.error.mockReset()
    vi.unstubAllGlobals()
  })

  it("fills the field and its confirmation with a password that meets the policy, and shows it", () => {
    usePasswordPolicyMock.mockReturnValue({ policy: STRICT, isPending: false })
    render(<GeneratingHarness />)

    const input = screen.getByLabelText("Password")
    expect(screen.queryByRole("button", { name: "Copy password" })).toBeNull()

    fireEvent.click(screen.getByRole("button", { name: "Generate a password" }))

    const generated = (input as HTMLInputElement).value
    expect(generated).toHaveLength(20)
    expect(input).toHaveAttribute("type", "text")
    // Read character by character: a symbol at either end must not swap
    // sides in a right-to-left page.
    expect(input).toHaveAttribute("dir", "ltr")
    expect(screen.getByLabelText("Confirm")).toHaveValue(generated)
    expect(
      screen
        .getAllByRole("listitem")
        .every((item) => item.dataset.met === "true")
    ).toBe(true)

    // A second press is a new password, in both fields.
    fireEvent.click(screen.getByRole("button", { name: "Generate a password" }))
    const again = (input as HTMLInputElement).value
    expect(again).not.toBe(generated)
    expect(screen.getByLabelText("Confirm")).toHaveValue(again)
  })

  it("copies the password on screen", async () => {
    usePasswordPolicyMock.mockReturnValue({ policy: STRICT, isPending: false })
    const writeText = vi.fn().mockResolvedValue(undefined)
    vi.stubGlobal("navigator", { ...navigator, clipboard: { writeText } })
    render(<GeneratingHarness />)

    fireEvent.click(screen.getByRole("button", { name: "Generate a password" }))
    fireEvent.click(screen.getByRole("button", { name: "Copy password" }))

    const value = (screen.getByLabelText("Password") as HTMLInputElement).value
    await vi.waitFor(() => expect(writeText).toHaveBeenCalledWith(value))
    await vi.waitFor(() => expect(toastMock.success).toHaveBeenCalled())
  })

  it("says so when there is no clipboard, leaving the password on screen", async () => {
    usePasswordPolicyMock.mockReturnValue({ policy: STRICT, isPending: false })
    vi.stubGlobal("navigator", { ...navigator, clipboard: undefined })
    render(<GeneratingHarness />)

    fireEvent.click(screen.getByRole("button", { name: "Generate a password" }))
    fireEvent.click(screen.getByRole("button", { name: "Copy password" }))

    await vi.waitFor(() =>
      expect(toastMock.error).toHaveBeenCalledWith(
        "Couldn't copy. Select the password and copy it yourself."
      )
    )
    expect(screen.getByLabelText("Password")).toHaveAttribute("type", "text")
  })

  it("meets a minimum above twenty", () => {
    usePasswordPolicyMock.mockReturnValue({
      policy: { ...STRICT, minimumLength: 32 },
      isPending: false,
    })
    render(<GeneratingHarness />)

    fireEvent.click(screen.getByRole("button", { name: "Generate a password" }))

    expect(
      (screen.getByLabelText("Password") as HTMLInputElement).value
    ).toHaveLength(32)
  })

  it("clears a mismatch shown after a failed submit, and leaves the confirmation dirty", async () => {
    usePasswordPolicyMock.mockReturnValue({ policy: STRICT, isPending: false })
    render(<ValidatingHarness />)

    fireEvent.change(screen.getByLabelText("Password"), {
      target: { value: "Typed-one-1!" },
    })
    fireEvent.change(screen.getByLabelText("Confirm"), {
      target: { value: "Typed-two-2!" },
    })
    fireEvent.click(screen.getByRole("button", { name: "Submit" }))
    expect(await screen.findByText("Mismatch")).toBeInTheDocument()
    expect(screen.getByTestId("confirm-dirty")).toHaveTextContent("true")

    fireEvent.change(screen.getByLabelText("Confirm"), {
      target: { value: "" },
    })
    fireEvent.click(screen.getByRole("button", { name: "Generate a password" }))

    await vi.waitFor(() => expect(screen.queryByText("Mismatch")).toBeNull())
    expect(screen.getByLabelText("Confirm")).toHaveValue(
      (screen.getByLabelText("Password") as HTMLInputElement).value
    )
    expect(screen.getByTestId("confirm-dirty")).toHaveTextContent("true")
  })
})

/** A form that validates the confirmation, as the six forms do. */
function ValidatingHarness() {
  const form = useForm({
    resolver: zodResolver(
      z
        .object({ password: z.string(), confirm: z.string() })
        .refine((values) => values.password === values.confirm, {
          message: "Mismatch",
          path: ["confirm"],
        })
    ),
    defaultValues: { password: "", confirm: "" },
  })
  return (
    <Form {...form}>
      <form onSubmit={form.handleSubmit(() => undefined)}>
        <PasswordField
          control={form.control}
          name="password"
          label="Password"
          generate
          confirmName="confirm"
        />
        <input aria-label="Confirm" {...form.register("confirm")} />
        <p>{form.formState.errors.confirm?.message}</p>
        <p data-testid="confirm-dirty">
          {String(Boolean(form.formState.dirtyFields.confirm))}
        </p>
        <button type="submit">Submit</button>
      </form>
    </Form>
  )
}

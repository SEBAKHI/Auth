import { zodResolver } from "@hookform/resolvers/zod"
import { Info, KeyRound, ShieldCheck } from "lucide-react"
import * as React from "react"
import { useForm, useWatch } from "react-hook-form"
import { useTranslation } from "react-i18next"
import { Link, useLocation, useNavigate } from "react-router-dom"
import { toast } from "sonner"
import { z } from "zod"

import { Alert, AlertDescription, AlertTitle } from "@authsystem/ui/alert"
import { Button } from "@authsystem/ui/button"
import { Checkbox } from "@authsystem/ui/checkbox"
import {
  Field,
  FieldContent,
  FieldGroup,
  FieldSet,
  FieldTitle,
} from "@authsystem/ui/field"
import {
  Form,
  FormControl,
  FormField,
  FormItem,
  FormLabel,
  FormMessage,
} from "@authsystem/ui/form"
import { Input } from "@authsystem/ui/input"
import { useAuth } from "@authsystem/auth/auth-context"
import { getErrorCodes, getErrorMessage } from "@authsystem/api/errors"
import { isCookieBlocked } from "@authsystem/api/token-store"
import { AuthLayout } from "@authsystem/ui/auth-layout"
import { useBranding, type SignInMethod } from "@authsystem/ui/branding"

import { useBotCheck, type BotAction } from "../bot-defense/bot-check"
import { AccountPicker } from "../account-picker"
import { AddressChip } from "../address-chip"
import { startEmailCode, type PendingEmailCode } from "../email-code"
import { isAbsoluteUrl } from "../external/recovery-navigation"
import { useFlowBranding } from "../flow-branding"
import { useLoginCompletion } from "../login-completion"
import { PasskeyButton } from "../passkey/passkey-button"
import { passkeyFailureMessage } from "../passkey/passkey-errors"
import { notePasskeysOff } from "../passkey/passkey-offer"
import { PasskeyRequiredProvider, passkeyRequiredNotice } from "../passkey/passkey-required"
import { usePasskeySignIn, type PasskeyOutcome } from "../passkey/use-passkey-sign-in"
import type { AuthenticationResponseJSON } from "../passkey/webauthn"
import { lookUpPasskey, type PasskeyLookup } from "../passkey-lookup"
import {
  forgetAccount,
  readRememberedAccounts,
  type RememberedAccount,
} from "../remembered-accounts"
import { FullScreenLoader } from "../require-auth"
import { toAccountsSearch } from "../return-to"
import { canSkipSignIn } from "../sign-in-marker"
import type { SignInReasonWord } from "../sign-in-reason"
import {
  isFullProofRequested,
  isPasskeySignInRequested,
  readLastSignInMethod,
  rememberMethodForChallenge,
  signInEnded,
  startingWay,
} from "../sign-in-method"
import { StaySignedInProvider } from "../stay-signed-in"
import { Spinner } from "@authsystem/ui/spinner"

// The code screens are loaded when a code is sent, not with the sign-in page:
// the six-box field and the account-completion form weigh on every visit
// otherwise (login-payload.spec.ts measures that payload).
const EmailCodeFlow = React.lazy(() =>
  import("./email-code-flow").then((module) => ({
    default: module.EmailCodeFlow,
  }))
)

const EMAIL_RE = /^[^\s@]+@[^\s@]+\.[^\s@]+$/

/**
 * A choice made on the first screen's address field, before any address is known:
 * it holds for whatever that field holds. Never an address itself.
 */
const ANY_ADDRESS = "*"

/** Two spellings of one address compare equal: case and surrounding spaces. */
function sameAddressKey(address: string): string {
  return address.trim().toLowerCase()
}

/** What the page says for each sign-in reason (S23): a short title, then why. */
const REASON_TEXT: Record<SignInReasonWord, { title: string; body: string }> = {
  mfa_step_up: {
    title: "auth.signInReasonStepUpTitle",
    body: "auth.signInReasonStepUpBody",
  },
  mfa_enroll: {
    title: "auth.signInReasonEnrollTitle",
    body: "auth.signInReasonEnrollBody",
  },
  mfa_reauthenticate: {
    title: "auth.signInReasonReauthenticateTitle",
    body: "auth.signInReasonReauthenticateBody",
  },
  // S20: the account's one qualifying factor is a passkey. The body names the way
  // out for a lost one (sign in, remove it in Profile › Security, add another).
  mfa_passkey: {
    title: "auth.signInReasonPasskeyTitle",
    body: "auth.signInReasonPasskeyBody",
  },
}

/** Where a person who lost their passkey removes it: Profile › Security. */
const LOST_PASSKEY_DESTINATION = { pathname: "/profile", search: "?tab=security" }

/** The passkey screen's list of other ways, which "Try another way" controls. */
const OTHER_WAYS_ID = "passkey-other-ways"

interface LocationState {
  email?: string
  /**
   * The method to open with: a sign-in by code from another screen that needs
   * the password lands here with the password first, not with a second code. A
   * door on another page that answered `Auth.PasskeyRequired` sends "passkey".
   */
  method?: SignInMethod | "passkey"
  /**
   * "Use a different account" was pressed on the account list: this history
   * entry is the address field, and the one before it the list, so the
   * browser's Back and the page's own "Back" both return there.
   */
  addressField?: boolean
}

/**
 * Where the page stands. "credentials" is the address with the password or the
 * code first; "passkey" is the passkey screen, for an address the server said
 * has one (OI-280); "code" is everything after a code was sent; "password" is
 * the password step: after the address while passkeys may run here (OI-280,
 * `afterCode` false), or the password a sign-in by code still needs (the account
 * holds platform authority, or the "sign in again" dialog asked for full proof).
 *
 * `onlyWay` on the passkey screen: the address's own password or emailed code was
 * right, and the server answered that this account signs in with its passkey
 * alone (D-S20-4 (ii-s)). The other ways would meet the same refusal, so the
 * screen offers none of them, and says what does work (owner, 2026-11-24).
 */
type Step =
  | { kind: "credentials" }
  | { kind: "passkey"; email: string; onlyWay?: boolean }
  | { kind: "code"; pending: PendingEmailCode }
  | { kind: "password"; email: string; afterCode: boolean }

export function LoginPage({
  providers,
  footer,
  pageFooter,
  subtitle,
  recoveryPath,
}: {
  /** External sign-in options rendered under the credentials form. */
  providers?: React.ReactNode
  /**
   * Extra content under the card (e.g. a create-account link). Shown while the
   * password comes first: with the code first, the same form creates an account.
   */
  footer?: React.ReactNode
  /** Ambient links pinned to the bottom of the page (e.g. privacy policy). */
  pageFooter?: React.ReactNode
  /** Overrides the console-flavored default subtitle. */
  subtitle?: string
  /**
   * Where to send an account that is pending deletion — a route in this app, or
   * an absolute URL when the recovery screen lives on another origin.
   *
   * This used to be the literal "/account-recovery", which is a route only the
   * accounts app has: in the console the same branch fell through the router to
   * the catch-all and rendered a 404, so valid credentials for a recoverable
   * account produced a not-found page. A prop, like the one the provider
   * buttons already took.
   */
  recoveryPath?: string
} = {}) {
  const { t, i18n } = useTranslation()
  const { login, loginWithPasskey, signOutUnfinished, status } = useAuth()
  const navigate = useNavigate()
  const location = useLocation()
  const state = location.state as LocationState | null
  const presetEmail = state?.email ?? ""

  // Pending OAuth authorize request (hosted-login flow): strictly validated —
  // only the auth origin's authorize endpoint is ever a legal destination.
  const { returnTo, reason, complete, challenge, interstitial } =
    useLoginCompletion()
  // One sign-in, not two (OI-275): the server sent this tab back to set up an
  // authenticator for the request a sign-in here resumed moments ago, for the
  // same account and session. The form is skipped and the completion rule
  // opens the set-up page, spending the marker; any condition false is the
  // form. Decided while rendering, so the form is never painted; handed over
  // once, so a second effect run (StrictMode) adds nothing.
  const skipSignIn = React.useMemo(
    () => status === "authenticated" && canSkipSignIn(returnTo, reason),
    [status, returnTo, reason]
  )
  const handedOver = React.useRef(false)
  React.useEffect(() => {
    if (!skipSignIn || handedOver.current) return
    handedOver.current = true
    complete({})
  }, [skipSignIn, complete])
  // The last session ended at its first refresh because the browser withheld
  // the sign-in cookie from the API host. Without saying so, "you were signed
  // out" would repeat on every sign-in with nothing to act on.
  const [cookieBlocked] = React.useState(isCookieBlocked)
  const { appBranding, layout: appHeader } = useFlowBranding({ returnTo })
  // Hidden when the deployment's administrator decides for everyone (OI-165).
  // The server applies that decision whatever this page sends.
  const { staySignedInOffered, signInOptions } = useBranding()
  // OI-215, OI-358. What follows an address is `startingWay`'s to say, for both
  // doors, the field and a listed account's row: the person's own choice, the
  // server's word when an application's two-step requirement sent them back (S23,
  // D-S23-3 (c)), the way that last worked here for that account, then the
  // deployment's. The one thing the page asks the server about the address is
  // whether it has a passkey, after "Continue" (OI-280, D-S20-10), and only while
  // passkeys may run here.
  const options = signInOptions ?? null
  const codeOffered = options?.codeSignInOffered === true
  const [lastMethod] = React.useState(readLastSignInMethod)
  // The method the person asked for themself: the first screen's link, the
  // passkey screen's list, the password step's link, or another screen that sent
  // them here for the password. A password chosen is asked for at once, beside
  // the address, and nothing is asked about the address first (owner,
  // 2026-11-24): a choice the page then overrode with the passkey screen was a
  // choice it never kept. Either method holds for the address it was made for
  // (owner, 2026-11-25, P3 (b); OI-358): the step's address, the address handed
  // over, or, for the first screen's link, whatever that field holds, and only
  // while it is the field: a choice made on the empty field never carries over to
  // a listed account's row (REVIEW-FIXES 185 R2-1).
  const [choice, setChoice] = React.useState<{
    method: SignInMethod
    address: string
  } | null>(() =>
    state?.method === "password"
      ? {
          method: "password",
          address: state.email ? sameAddressKey(state.email) : ANY_ADDRESS,
        }
      : null
  )
  const chosenFor = (address: string, door: "field" | "row") =>
    choice !== null &&
    (choice.address === sameAddressKey(address) ||
      (door === "field" && choice.address === ANY_ADDRESS))
      ? choice.method
      : null
  // Full proof: a sign-in by code proves the password too where the account
  // has one. Asked by the "sign in again" dialog, and under every sign-in
  // reason (S23): a password account that takes the code link must not come
  // back with the same requirement unmet. An account without a password is
  // never asked, so a forged reason costs its forger a password prompt.
  const [fullProofAsked] = React.useState(isFullProofRequested)
  const fullProof = fullProofAsked || reason !== null
  const [step, setStep] = React.useState<Step>({ kind: "credentials" })
  // S20 (D-S20-4 (ii-s)): a door answered that this account signs in with its
  // passkey. Its sentence stays on the page, above the passkey button, which
  // takes the focus; never a toast that goes.
  const [passkeyNotice, setPasskeyNotice] = React.useState<string | null>(null)
  // The accounts this browser signed in with (owner, 2026-11-22, reversing
  // D-215-4), read once as the page opens. With any, the first step lists them
  // in place of the address field, unless another screen handed the address
  // over. "Use a different account" opens the field as a step of the browser's
  // history, as Microsoft's sign-in does: the browser's Back, and a "Back" beside
  // "Continue", return to the list. The steps after the address go back to
  // where it was chosen: a row's to the list, a typed one's to the list before
  // its field too, as Google's address chip goes back to its account chooser
  // (owner, 2026-11-23).
  const [accounts, setAccounts] = React.useState(readRememberedAccounts)
  const addressFieldChosen = state?.addressField === true
  const showAccounts = presetEmail === "" && !addressFieldChosen
  // The history left the address field for the list before it, by the browser's
  // Back or the address chip, from a step the typed address had reached: the
  // page follows it to the list. Decided while rendering, so no later step is
  // painted on the list's entry of the history.
  const [onAddressField, setOnAddressField] = React.useState(addressFieldChosen)
  if (onAddressField !== addressFieldChosen) {
    setOnAddressField(addressFieldChosen)
    if (!addressFieldChosen && step.kind !== "credentials") {
      setStep({ kind: "credentials" })
      // A refusal's sentence was about the address being left (REVIEW 185 F5).
      setPasskeyNotice(null)
    }
  }
  // The address in the form is a listed account's, put there by its row and not
  // typed: "Use a different account" then opens the field empty, and otherwise
  // with what the person typed, to correct rather than type again.
  const pickedRef = React.useRef(false)
  // The pressed account, on its way to the next step: one at a time, decided in
  // the press, as "Continue" is.
  const pickingRef = React.useRef(false)
  const [picking, setPicking] = React.useState<string | null>(null)
  // OI-280: the lookup answered that passkeys do not run here; it is not asked
  // again for the rest of this page's life, which is then the page as before.
  const [lookupOff, setLookupOff] = React.useState(false)
  // The lookup's last answer for each address of this visit, never stored: an
  // address that holds a passkey carries it on its password step and its code
  // screen (OI-358).
  const [lookups, setLookups] = React.useState<Record<string, PasskeyLookup>>({})
  const holdsPasskey = (address: string) =>
    lookups[sameAddressKey(address)] === "passkey"
  // The lookup on its way, as the press's own handle (REVIEW 159 F1, F2). While
  // it is out, the question is on its way, not a code, so the button keeps its
  // words. Leaving the page, another step or the other method gives it up: its
  // answer is then dropped, and nothing is sent.
  const [pendingLookup, setPendingLookup] =
    React.useState<AbortController | null>(null)
  const lookingUp = pendingLookup !== null
  // The "sign in again" dialog of a passkey account (T-C7), an application's
  // requirement only the passkey meets (`mfa_passkey`), and another page's door
  // that asked for it (`state.method`) put the passkey first.
  const [passkeyAsked] = React.useState(isPasskeySignInRequested)
  const passkeyButtonRef = React.useRef<HTMLButtonElement>(null)
  const passkeyScreenButtonRef = React.useRef<HTMLButtonElement>(null)
  // "Try another way" on the passkey screen (D-S20-16): closed until asked, or
  // until a window ended without a sign-in (`waysAfterWindow`, OI-358).
  const [otherWaysOpen, setOtherWaysOpen] = React.useState(false)
  // Each arrival on the passkey screen, counted by "Continue" (OI-280 PR B,
  // T-B14): the window opens by itself once per arrival.
  const [passkeyArrival, setPasskeyArrival] = React.useState(0)
  // The list's code item sends an email: one at a time, decided in the click.
  const sendingFromListRef = React.useRef(false)
  const [sendingFromList, setSendingFromList] = React.useState(false)

  const passwordToFinish = step.kind === "password" && step.afterCode
  const passwordStep = step.kind === "password" && !step.afterCode

  // The password is required where it is shown; that check is the submit's,
  // since the form keeps the resolver it was made with.
  const schema = z.object({
    email: z
      .string()
      .min(1, t("validation.required"))
      .regex(EMAIL_RE, t("validation.email")),
    password: z.string(),
    staySignedIn: z.boolean(),
  })

  // "Stay signed in" (OI-154) starts unticked on every visit and is never kept
  // anywhere: a choice remembered in the browser would tick itself for the next
  // person at a shared computer.
  const form = useForm<z.infer<typeof schema>>({
    resolver: zodResolver(schema),
    defaultValues: { email: presetEmail, password: "", staySignedIn: false },
  })

  // The provider buttons under the form read the box when they sign in. A box
  // that is not shown sends false, even if it was ticked before it went away.
  // Read through a ref so the reader stays one function: the Google button
  // registers it once, and a new one would reload the button. Updated in a
  // layout effect, before the browser paints the page without the box.
  const offered = React.useRef(staySignedInOffered)
  React.useLayoutEffect(() => {
    offered.current = staySignedInOffered
  }, [staySignedInOffered])
  const { getValues } = form
  // The address the first screen's field holds now: the choice made for it
  // (P3 (b)), and the way it starts with, decide what the field stands with.
  const typedEmail = useWatch({ control: form.control, name: "email" })
  const passwordChosen = chosenFor(typedEmail, "field") === "password"
  // The first step lists the remembered accounts instead of asking the address;
  // the password, where it would share that step, waits for the account pressed.
  const accountsView =
    step.kind === "credentials" && showAccounts && accounts.length > 0
  // Under these the server already said passkeys run here: a first failure is said.
  const passkeyExpected =
    passkeyAsked ||
    state?.method === "passkey" ||
    reason?.reason === "mfa_passkey"
  const wayFor = (
    address: string,
    chosen: SignInMethod | null,
    lookup: PasskeyLookup
  ) =>
    startingWay({
      options,
      account: accounts.find(
        (account) => sameAddressKey(account.email) === sameAddressKey(address)
      ),
      chosen,
      // A door's notice asks for it as the reason and the window do.
      passkeyAsked: passkeyExpected || passkeyNotice !== null,
      serverNamed: reason?.method ?? null,
      lookup,
      lastMethod,
    })
  // What the first screen stands with beside the address: a method, never the
  // passkey, which only the lookup's answer leads to. The list has no address yet.
  const method: SignInMethod =
    wayFor(
      accountsView ? "" : typedEmail,
      chosenFor(typedEmail, "field"),
      "none"
    ) === "code"
      ? "code"
      : "password"
  React.useEffect(() => {
    if (!pendingLookup) return
    return () => pendingLookup.abort()
  }, [pendingLookup, method, step.kind])

  // S13 (D4): one bot check for the whole page, kept across the address, passkey
  // and password steps. Its token is made for the request the page sends next:
  // the password sign-in, or the code start.
  const botAction: BotAction =
    step.kind === "password" || (step.kind === "credentials" && method === "password")
      ? "login"
      : "email-code"
  const botCheck = useBotCheck(botAction)

  const readStaySignedIn = React.useCallback(
    () => offered.current === true && getValues("staySignedIn") === true,
    [getValues]
  )
  // OI-280 PR B (T-B14): a window the passkey screen opened by itself carries the
  // box as it stood when it opened, the choice made on the first screen; a window
  // the button opened reads it when its answer comes back, as before. Taken once.
  const staySignedInAtOpen = React.useRef<boolean | null>(null)
  const takeStaySignedIn = React.useCallback(() => {
    const atOpen = staySignedInAtOpen.current
    staySignedInAtOpen.current = null
    return atOpen ?? readStaySignedIn()
  }, [readStaySignedIn])

  // Pending deletion (only surfaced on VALID credentials): route to the
  // recovery screen instead of a dead-end error. The server's localized message
  // carries the deletion deadline. True when the person was sent there.
  const toRecovery = (error: unknown, email?: string): boolean => {
    if (!recoveryPath || !getErrorCodes(error).includes("User.AccountPendingDeletion")) {
      return false
    }
    if (isAbsoluteUrl(recoveryPath)) {
      // Another origin owns the recovery screen; the email prefill cannot
      // ride along, and the screen asks for it anyway.
      window.location.assign(recoveryPath)
      return true
    }
    navigate(recoveryPath, {
      state: { email, message: getErrorMessage(error) },
    })
    return true
  }

  // S20: the passkey proves two factors, so no second step follows. It leaves no
  // proof (T-C6); a passkey of another account signs that account in. Everything
  // but the verify is the ceremony's (usePasskeySignIn).
  const signInWithPasskey = async (
    credential: AuthenticationResponseJSON
  ): Promise<PasskeyOutcome> => {
    try {
      const result = await loginWithPasskey(credential, takeStaySignedIn())
      if (result.status === "twoFactorRequired") {
        challenge(result.challengeToken, result.methods)
        return { leaving: true }
      }
      signInEnded()
      // The person holds a passkey: no offer to add one follows (OI-280 PR B), and
      // it is the way this browser starts the account with (OI-358).
      complete(result, {
        signedInWithPasskey: true,
        welcome: t("auth.welcomeBack"),
      })
      return { leaving: true }
    } catch (error) {
      if (toRecovery(error)) return { leaving: true }
      return { message: passkeyFailureMessage(error) }
    }
  }
  const passkey = usePasskeySignIn({
    suggestion: true,
    passkeysExpected: passkeyExpected,
    onCredential: signInWithPasskey,
  })
  const passkeyShown = passkey.phase !== "unavailable" && passkey.phase !== "checking"
  const passkeyLeads = passkeyShown && (passkeyExpected || passkeyNotice !== null)
  // OI-280 (T-A4, T-A5, T-A13): whether passkeys may run here. The deployment's
  // hint, read with the method from the same branding answer so the two change
  // together; a browser that can use a passkey; and no answer since that said
  // they do not run. Otherwise the page is as before: no lookup, and in password
  // mode the address and the password on one screen. A cached hint that is wrong
  // (passkeys switched off since) is put right by the options' 404, one round
  // trip after the page loads: the password field then joins the address
  // (T-A13), unless Continue came first, whose lookup then answers 404 (D6).
  const passkeysMayRun =
    options?.passkeySignInOffered === true &&
    passkey.phase !== "unavailable" &&
    !lookupOff
  // OI-280 PR B: what this page learned, that passkeys do not run here (the
  // options' or the lookup's 404) or that this browser cannot use one, is kept
  // for the page's life: no offer to add a passkey follows a sign-in from here.
  const passkeysOffHere = passkey.phase === "unavailable" || lookupOff
  React.useEffect(() => {
    if (passkeysOffHere) notePasskeysOff()
  }, [passkeysOffHere])
  // Password mode while passkeys may run: the address first, the password next.
  // Read only where the password is not shown beside the address, so a password
  // the person chose (`showPassword`) needs no exception here.
  const addressFirst =
    step.kind === "credentials" && passkeysMayRun && method === "password"
  // Whether the page has shown anything but the list while accounts were listed: the
  // list then takes the focus when it comes back, since the control pressed went with
  // the step it left. As the page opens on the list, nothing has it (owner, 2026-12-19).
  // Decided while rendering, as the address field's step above.
  const [listLeft, setListLeft] = React.useState(false)
  if (!listLeft && !accountsView && accounts.length > 0) setListLeft(true)
  const showPassword =
    step.kind === "password" ||
    (step.kind === "credentials" &&
      method === "password" &&
      (!passkeysMayRun || passwordChosen) &&
      !accountsView)
  const codeFirst = step.kind === "credentials" && method === "code"
  // A door answered that the account signs in with its passkey: passkeys run
  // here, so the button is asked for at once, and a failure is said.
  const { confirm: confirmPasskeys } = passkey
  const askForPasskey = React.useCallback(
    (notice: string) => {
      setPasskeyNotice(notice)
      confirmPasskeys()
    },
    [confirmPasskeys]
  )

  // The sentence asks for the passkey: its button takes the focus once it can be
  // pressed (a disabled button cannot hold it, so a button still on its way gets
  // it when its options arrive). The passkey screen's button likewise (T-A7).
  const passkeyReady = passkey.phase === "ready"
  React.useEffect(() => {
    if (passkeyNotice && passkeyReady) passkeyButtonRef.current?.focus()
  }, [passkeyNotice, passkeyReady])
  const onPasskeyScreen = step.kind === "passkey"
  // Whether a window of this step ended without a sign-in, or the passkey's
  // options could not be had. A window of the step before, still open now, is not
  // this one's; options that had failed already are.
  const [arrived, setArrived] = React.useState({ step, cameToNothing: 0 })
  if (arrived.step !== step) {
    setArrived({
      step,
      cameToNothing:
        passkey.cameToNothing +
        (passkey.phase === "busy" ? 1 : 0) -
        (passkey.phase === "failed" ? 1 : 0),
    })
  }
  const cameToNothingHere = passkey.cameToNothing > arrived.cameToNothing
  // The other ways then stand on the passkey screen (OI-358, owner 2027-01-02): the
  // press on "Try another way" is spared. They stay while the person tries again,
  // and the next arrival starts without them.
  const waysAfterWindow = onPasskeyScreen && cameToNothingHere
  // A refusal's sentence is about the step and the address it came on, and goes
  // with them: the next step's button shows its own.
  const passkeyHere = {
    ...passkey,
    message: cameToNothingHere ? passkey.message : null,
  }
  // Not once the other ways are open: the focus moved to the first of them, and
  // options arriving late must not pull it back (REVIEW 185 F12). The ways a window
  // left in sight take no focus: a repeated Enter, left from closing the window,
  // would send an email nobody asked for. Nor is it taken from a person already
  // among them.
  const otherWaysRef = React.useRef<HTMLFieldSetElement>(null)
  React.useEffect(() => {
    if (
      onPasskeyScreen &&
      passkeyReady &&
      !otherWaysOpen &&
      !otherWaysRef.current?.contains(document.activeElement)
    ) {
      passkeyScreenButtonRef.current?.focus()
    }
  }, [onPasskeyScreen, passkeyReady, otherWaysOpen])
  // OI-280 PR B (T-B14, owner Q4 (b), reversing D8): each arrival on the passkey
  // screen opens the browser's window by itself, once, as soon as the options
  // are in hand. Tried, never detected by the browser's name: a browser that
  // grants the window only to a click (WebKit, T-C2) answers NotAllowedError,
  // which the ceremony takes as a cancel, so the screen stays, its button
  // focused, the other ways under it and nothing said. Never twice for one
  // arrival, and not at all once "Try another way" is open, while the cookies
  // note shows, or when passkeys are gone; the first screen's passkey-first
  // entries never reach here. The button stays the way to try again, inside its
  // own click.
  const { start: startPasskey } = passkey
  const passkeyGoneHere = passkey.phase === "unavailable"
  const openedForArrival = React.useRef(0)
  React.useEffect(() => {
    if (!onPasskeyScreen || passkeyArrival === 0) {
      // Off the screen, a window opened from anywhere else reads the box anew.
      staySignedInAtOpen.current = null
      return
    }
    if (openedForArrival.current === passkeyArrival) {
      // That window closed without an answer: the button reads the box anew.
      if (passkeyReady) staySignedInAtOpen.current = null
      return
    }
    if (otherWaysOpen || cookieBlocked || passkeyGoneHere) {
      openedForArrival.current = passkeyArrival
      return
    }
    if (!passkeyReady) return
    openedForArrival.current = passkeyArrival
    staySignedInAtOpen.current = readStaySignedIn()
    startPasskey()
  }, [
    onPasskeyScreen,
    passkeyArrival,
    otherWaysOpen,
    cookieBlocked,
    passkeyGoneHere,
    passkeyReady,
    readStaySignedIn,
    startPasskey,
  ])
  // A provider in that screen's list answered that the account signs in with
  // its passkey: the sentence shows above the button, which takes the focus back.
  React.useEffect(() => {
    if (onPasskeyScreen && passkeyNotice && passkeyReady) {
      passkeyScreenButtonRef.current?.focus()
    }
  }, [onPasskeyScreen, passkeyNotice, passkeyReady])
  // Under `mfa_passkey` the passkey screen's list holds the way out alone
  // (D-152-2). That link drops the request where the person stands: the same
  // page, with no reason left, so the list becomes everyone's list and the
  // focused link is gone. The focus moves to the list's first way, which a
  // screen reader then reads out.
  const lostPasskeyOnly = reason?.reason === "mfa_passkey"
  const otherWaysListRef = React.useRef<HTMLDivElement>(null)
  // "Try another way" goes as the ways it opens appear, so the focus it held
  // moves to the first of them, which a screen reader then reads out; set in the
  // link's click, and spent once.
  const focusOtherWaysOnOpen = React.useRef(false)
  React.useEffect(() => {
    if (!otherWaysOpen || !onPasskeyScreen || !focusOtherWaysOnOpen.current) return
    focusOtherWaysOnOpen.current = false
    otherWaysRef.current?.querySelector<HTMLElement>("button, a")?.focus()
  }, [otherWaysOpen, onPasskeyScreen])
  const lostPasskeyOnlyBeforeRef = React.useRef(lostPasskeyOnly)
  React.useEffect(() => {
    if (lostPasskeyOnlyBeforeRef.current && !lostPasskeyOnly && onPasskeyScreen) {
      otherWaysListRef.current?.querySelector<HTMLElement>("button")?.focus()
    }
    lostPasskeyOnlyBeforeRef.current = lostPasskeyOnly
  }, [lostPasskeyOnly, onPasskeyScreen])

  // Back to the address, keeping what was typed; the sent code is forgotten, and
  // so is a refusal's sentence, which was about the address being left.
  const backToAddress = React.useCallback(() => {
    form.setValue("password", "")
    setPasskeyNotice(null)
    setStep({ kind: "credentials" })
  }, [form])

  // The address's own password or code was right, and the server answered that
  // the account signs in with its passkey alone (D-S20-4 (ii-s)): the passkey
  // screen for that address, with the API's sentence, and none of the ways the
  // server has just refused. Without this the page went back to the address and
  // offered the same ways again, a loop with no way out (owner, 2026-11-24). The
  // window opens by itself, as on every arrival: a device without the passkey
  // offers the phone and the security key there.
  const toPasskeyOnly = React.useCallback(
    (email: string, notice: string) => {
      form.setValue("email", email)
      form.setValue("password", "")
      setPasskeyNotice(notice)
      confirmPasskeys()
      setOtherWaysOpen(false)
      setPasskeyArrival((arrival) => arrival + 1)
      setStep({ kind: "passkey", email, onlyWay: true })
    },
    [form, confirmPasskeys]
  )

  // A sign-in by code that needs the password: the address is the one the code
  // just proved, and only the password is asked.
  const continueWithPassword = React.useCallback(
    (email: string) => {
      form.setValue("email", email)
      form.setValue("password", "")
      setStep({ kind: "password", email, afterCode: true })
    },
    [form]
  )

  const signInWithPassword = async (values: z.infer<typeof schema>) => {
    const bot = await botCheck.prepare("login")
    if (!bot.proceed) return
    try {
      const result = await login(
        values.email,
        values.password,
        // A box not shown sends false. This handler is made afresh on every
        // render, so it reads the current answer; the ref is only for the
        // provider buttons' reader, which must stay one function.
        staySignedInOffered === true && values.staySignedIn,
        bot.token
      )
      if (result.status === "twoFactorRequired") {
        rememberMethodForChallenge(result.challengeToken, "password")
        challenge(result.challengeToken, result.methods)
        return
      }
      signInEnded()
      complete(result, { proof: "password", welcome: t("auth.welcomeBack") })
    } catch (error) {
      // Unconfirmed email: send the user to enter the verification code, which
      // confirms the address and signs them in — no dead-end and no second
      // manual login. The password was already accepted, so it isn't needed.
      if (getErrorCodes(error).includes("User.EmailNotConfirmed")) {
        interstitial("/verify-email", { email: values.email })
        return
      }
      if (toRecovery(error, values.email)) return
      // The account signs in with its passkey alone (D-S20-4 (ii-s)), and the
      // password just proved this address: the passkey screen, with no other way.
      const notice = passkeyRequiredNotice(error)
      if (notice) {
        toPasskeyOnly(values.email, notice)
        return
      }
      // One text for every wrong pair (OI-215): an unknown address, a wrong
      // password, and an account that has no password all read the same, and
      // the last of them is told where its way in is.
      if (
        codeOffered &&
        getErrorCodes(error).includes("User.InvalidCredentials")
      ) {
        toast.error(t("auth.invalidCredentialsOrCode"))
        return
      }
      toast.error(getErrorMessage(error))
    } finally {
      // The token went out with this request, accepted or not: a fresh one is made.
      if (bot.token) botCheck.spent()
    }
  }

  /** True when the code's start was refused, which the toast then says. */
  const sendCode = async (values: z.infer<typeof schema>): Promise<boolean> => {
    const bot = await botCheck.prepare("email-code")
    if (!bot.proceed) return false
    try {
      const pending = await startEmailCode(values.email, i18n.language, bot.token)
      setStep({ kind: "code", pending })
      return false
    } catch (error) {
      toast.error(getErrorMessage(error))
      return true
    } finally {
      if (bot.token) botCheck.spent()
    }
  }

  // The password step of an address-first sign-in (OI-280): the address the
  // person typed, and only the password asked.
  const toPasswordStep = (email: string) => {
    form.setValue("password", "")
    setStep({ kind: "password", email, afterCode: false })
  }

  // OI-280 (D-S20-10): after the address and "Continue", the one question. Its
  // answer and what this browser knows of the account decide the next step
  // (`startingWay`): the passkey screen, the code, or the password step, and
  // nothing said. No code is sent before the answer.
  const continueAfterAddress = async (
    values: z.infer<typeof schema>,
    chosen: SignInMethod | null
  ) => {
    const press = new AbortController()
    setPendingLookup(press)
    // Never rejects: every failure is the answer `unknown`.
    const answer: PasskeyLookup = await lookUpPasskey(values.email)
    // The answer is acted on only where the press left the page (REVIEW 159
    // F2). Given up meanwhile: the page is gone (the sign-in ended another
    // way), the step changed, or the person took the other method.
    const dropped = press.signal.aborted
    setPendingLookup(null)
    // Dropped, and nothing sent; so too when the person changed the address,
    // whose answer this is not: "Continue" asks again.
    if (dropped || form.getValues("email") !== values.email) return
    setLookups((known) => ({ ...known, [sameAddressKey(values.email)]: answer }))
    if (answer === "off") setLookupOff(true)
    const way = wayFor(values.email, chosen, answer)
    // The server said passkeys run here, for this address, or one signed in here.
    if (answer === "passkey" || way === "passkey") confirmPasskeys()
    if (way === "password") return toPasswordStep(values.email)
    // A code that could not be sent leaves an account that holds a passkey with
    // that passkey, never with the address alone.
    if (way === "code" && !((await sendCode(values)) && answer === "passkey")) return
    setOtherWaysOpen(false)
    setPasskeyArrival((arrival) => arrival + 1)
    setStep({ kind: "passkey", email: values.email })
  }

  const onSubmit = async (values: z.infer<typeof schema>) => {
    setPasskeyNotice(null)
    if (showPassword) {
      if (values.password.length === 0) {
        form.setError("password", { message: t("validation.required") })
        return
      }
      return signInWithPassword(values)
    }
    if (passkeysMayRun) {
      return continueAfterAddress(values, chosenFor(values.email, "field"))
    }
    await sendCode(values)
  }

  // The list's code item (T-A8): the code for the address on the screen, as
  // "Continue" in code mode sends it. Latched in the click: one email per press.
  const sendCodeFromList = async (email: string) => {
    if (sendingFromListRef.current) return
    sendingFromListRef.current = true
    setSendingFromList(true)
    try {
      setChoice({ method: "code", address: sameAddressKey(email) })
      await sendCode({ ...getValues(), email })
    } finally {
      sendingFromListRef.current = false
      setSendingFromList(false)
    }
  }

  // A listed account pressed: its address, then what "Continue" does with it.
  // While passkeys may run, the one question and its answer's step; otherwise
  // the code, or the password step with the address chip, which the address
  // field's password mode joins on one screen. Latched in the press: one
  // question, and at most one code, per press.
  const pickAccount = async (account: RememberedAccount) => {
    if (pickingRef.current) return
    pickingRef.current = true
    setPicking(account.id)
    setPasskeyNotice(null)
    form.clearErrors()
    pickedRef.current = true
    form.setValue("email", account.email)
    const values = { ...getValues(), email: account.email }
    try {
      // The password chosen for this account goes to its password step; a choice
      // made for another address, or on the empty field, does not carry over to
      // this one (P3 (b), REVIEW-FIXES 185 R2-1).
      const chosen = chosenFor(account.email, "row")
      if (passkeysMayRun && chosen !== "password") {
        await continueAfterAddress(values, chosen)
      } else if (wayFor(account.email, chosen, "off") === "code") {
        await sendCode(values)
      } else toPasswordStep(account.email)
    } finally {
      pickingRef.current = false
      setPicking(null)
    }
  }

  // Removed from this browser's list only: nothing is sent. The last one gone,
  // the address field is the first step again, with nothing to go back to.
  const removeAccount = (account: RememberedAccount) => {
    setAccounts(forgetAccount(account.id))
  }

  // A step of the browser's history, on the same page and query string, its
  // router state kept (the pending request, the origin to land on): the Back
  // that follows lands on the list.
  const toAddressField = () => {
    form.clearErrors()
    if (pickedRef.current) {
      pickedRef.current = false
      form.setValue("email", "")
    }
    navigate(
      { pathname: location.pathname, search: location.search, hash: location.hash },
      { state: { ...(state ?? {}), addressField: true } }
    )
  }
  // The history entry before this one is the list itself.
  const listBehind = addressFieldChosen && accounts.length > 0
  // Back to the list, from the address field.
  const backToAccounts = step.kind === "credentials" && listBehind
  // The address chip, and the code steps' "Use a different email": back to where
  // the address was chosen. A typed address under "Use a different account" goes
  // back to the list before its field, which then keeps it; a row's address to
  // the list; without a list, to the field with the address in it.
  const changeAddress = () => {
    if (!listBehind) {
      backToAddress()
      return
    }
    form.setValue("password", "")
    navigate(-1)
  }

  if (skipSignIn) return <FullScreenLoader />

  if (step.kind === "code") {
    return (
      <React.Suspense
        fallback={
          <AuthLayout title={t("auth.emailCodeTitle")} {...appHeader}>
            <div className="flex justify-center">
              <Spinner className="text-muted-foreground" />
            </div>
          </AuthLayout>
        }
      >
        <EmailCodeFlow
          pending={step.pending}
          staySignedIn={
            staySignedInOffered === true && getValues("staySignedIn") === true
          }
          requireFullProof={fullProof}
          pageFooter={pageFooter}
          onChangeAddress={changeAddress}
          onPasswordRequired={continueWithPassword}
          // The code proved this address: the passkey screen, with no other way.
          onPasskeyRequired={(notice) => toPasskeyOnly(step.pending.email, notice)}
          passkey={holdsPasskey(step.pending.email) ? passkeyHere : undefined}
        />
      </React.Suspense>
    )
  }

  // The address: picked from the list or typed on the first step; on the steps
  // after it, the chip that goes back to it, beside the hidden `username` field
  // that keeps it paired with the password for password managers (AddressChip).
  const addressField = accountsView ? (
    <AccountPicker
      accounts={accounts}
      picking={picking}
      takeFocus={listLeft}
      onPick={(account) => void pickAccount(account)}
      onRemove={removeAccount}
      onUseAnother={toAddressField}
    />
  ) : step.kind === "credentials" ? (
      <FormField
        control={form.control}
        name="email"
        render={({ field }) => (
          <FormItem>
            <FormLabel>{t("auth.email")}</FormLabel>
            <FormControl>
              <Input
                type="email"
                // The passkey suggestion (conditional UI, T-C5): only where
                // the browser offers it and passkeys run here.
                autoComplete={
                  passkey.suggestionSupported ? "username webauthn" : "username"
                }
                autoFocus
                placeholder="name@example.com"
                dir="ltr"
                {...field}
              />
            </FormControl>
            <FormMessage />
          </FormItem>
        )}
      />
    ) : (
      <AddressChip
        email={step.email}
        label={t("auth.useDifferentEmail")}
        onChange={changeAddress}
      />
    )

  const staySignedInField = staySignedInOffered ? (
    <FormField
      control={form.control}
      name="staySignedIn"
      render={({ field }) => (
        <FormItem orientation="horizontal">
          <FormControl>
            <Checkbox
              name={field.name}
              checked={field.value}
              onCheckedChange={(checked) => field.onChange(checked === true)}
            />
          </FormControl>
          <FieldContent>
            <FormLabel>{t("auth.staySignedIn")}</FormLabel>
          </FieldContent>
        </FormItem>
      )}
    />
  ) : staySignedInOffered === null ? (
    // Unknown until the branding answers: hold the box row's place, so
    // the box, when offered, does not push the button down as a click
    // lands on it. Nothing here is a control or a label.
    <Field
      orientation="horizontal"
      aria-hidden
      className="invisible"
      data-testid="stay-signed-in-placeholder"
    >
      <span className="size-4 shrink-0" />
      <FieldContent>
        <FieldTitle>{t("auth.staySignedIn")}</FieldTitle>
      </FieldContent>
    </Field>
  ) : null

  // The providers, which read the box when they sign in and hand a door's
  // "this account signs in with its passkey" to the page.
  const providerButtons = (
    <StaySignedInProvider value={readStaySignedIn}>
      <PasskeyRequiredProvider onPasskeyRequired={askForPasskey}>
        {providers}
      </PasskeyRequiredProvider>
    </StaySignedInProvider>
  )

  // A sign-out the server has not confirmed yet (OI-184): said first on both
  // screens, above the list of accounts too, until it is settled or somebody signs in.
  const signOutUnfinishedNote = signOutUnfinished ? (
    <Alert data-testid="sign-out-unfinished-note">
      <Info />
      <AlertTitle className="line-clamp-none">
        {t("auth.signOutUnfinishedTitle")}
      </AlertTitle>
      <AlertDescription>{t("auth.signOutUnfinishedBody")}</AlertDescription>
    </Alert>
  ) : null

  // The last session ended because the browser withheld the sign-in cookie: said
  // on the first screen and on the passkey screen, whose sign-in needs the same
  // cookie (REVIEW 159 F5).
  const cookiesBlockedNote = cookieBlocked ? (
    <Alert data-testid="cookies-blocked-note">
      <Info />
      <AlertDescription>{t("auth.cookiesBlockedNote")}</AlertDescription>
    </Alert>
  ) : null

  if (step.kind === "passkey") {
    // OI-280 (T-A7, T-A8): the passkey screen. The button uses the options the
    // page fetched on load, and the ceremony starts inside its click (T-C2); the
    // window also opens by itself once per arrival where the browser allows it
    // (PR B, T-B14), and nothing is sent or written before the person chooses.
    // Passkeys switched off since the answer: the button renders nothing, and
    // the list is shown without its link, so the screen is never empty (T-A10).
    const passkeyGone = passkey.phase === "unavailable"
    // Under `mfa_passkey` (`lostPasskeyOnly`) every other way would resume the
    // request into the application's refusal (D-152-2): the list holds the way
    // out alone.
    const email = step.email
    // The server refused this address's other ways after their own proof: none
    // is offered, neither the link nor the list.
    const onlyWay = step.onlyWay === true
    const listShown =
      !onlyWay && (otherWaysOpen || waysAfterWindow || passkeyGone)
    return (
      <AuthLayout
        title={t("auth.passkey.screenTitle")}
        subtitle={t("auth.passkey.screenSubtitle")}
        pageFooter={pageFooter}
        {...appHeader}
      >
        <Form {...form}>
          {/* A form, inert on this step, as on the other steps: the steps then share one
              FieldGroup, and the bot check's widget stays one widget across them (S13, D4). */}
          <form onSubmit={(event) => event.preventDefault()}>
            <FieldGroup>
              {signOutUnfinishedNote}
              {cookiesBlockedNote}
              {addressField}
              {staySignedInField}
              {/* The API's sentence stays on the screen, above the button: a
                  provider in the list answered that this account signs in with its
                  passkey, or the address's own password or code did (`onlyWay`),
                  which then also says what works on a device without it. */}
              {passkeyNotice ? (
                <Alert data-testid="passkey-required-note">
                  <KeyRound />
                  <AlertDescription>
                    <p>{passkeyNotice}</p>
                    {onlyWay ? (
                      // A browser that cannot use a passkey opens no window: it
                      // is told so, not shown the window's choices (REVIEW 185 F4).
                      <p>
                        {passkeyGone
                          ? t("auth.passkey.onlyWayBrowserCannot")
                          : t("auth.passkey.onlyWayHint")}
                      </p>
                    ) : null}
                  </AlertDescription>
                </Alert>
              ) : null}
              <PasskeyButton
                ceremony={passkeyHere}
                label={t("auth.passkey.signIn")}
                variant="default"
                buttonRef={passkeyScreenButtonRef}
              />
              {/* The link shows the other ways in place, and goes: the ways
                  themselves are what it promised, with no second line saying so
                  (D-S20-16, owner 2026-11-24). A window that ended without a sign-in
                  shows them in its place (OI-358). Without the button the ways are
                  all the screen offers, so they are shown. */}
              {listShown || onlyWay ? null : (
                <Button
                  type="button"
                  variant="link"
                  className="w-full text-muted-foreground"
                  data-testid="try-another-way"
                  onClick={() => {
                    focusOtherWaysOnOpen.current = true
                    setOtherWaysOpen(true)
                  }}
                >
                  {t("auth.passkey.tryAnotherWay")}
                </Button>
              )}
              {listShown ? (
                // Named for assistive technology only: on the screen the ways
                // speak for themselves.
                <FieldSet
                  ref={otherWaysRef}
                  id={OTHER_WAYS_ID}
                  aria-label={t("auth.passkey.otherWaysHeading")}
                  data-testid="other-ways"
                >
                  {lostPasskeyOnly ? (
                    // D-152-2's link, as in the reason's sentence: it drops the
                    // request, and the sign-in then lands on Profile › Security.
                    <Button asChild variant="outline" className="w-full">
                      <Link
                        to="/login"
                        replace
                        state={{ from: LOST_PASSKEY_DESTINATION }}
                        data-testid="passkey-lost-link"
                      >
                        {t("auth.passkey.lostIt")}
                      </Link>
                    </Button>
                  ) : (
                    // The same list for every account (D-S20-16): the
                    // deployment's options decide it, never the account.
                    <div ref={otherWaysListRef} className="flex flex-col gap-3">
                      {codeOffered ? (
                        <Button
                          type="button"
                          variant="outline"
                          className="w-full"
                          disabled={sendingFromList}
                          onClick={() => void sendCodeFromList(email)}
                        >
                          {sendingFromList ? (
                            <Spinner data-icon="inline-start" />
                          ) : null}
                          {sendingFromList
                            ? t("auth.sendingCode")
                            : t("auth.signInWithEmailCode")}
                        </Button>
                      ) : null}
                      <Button
                        type="button"
                        variant="outline"
                        className="w-full"
                        onClick={() => {
                          // The password, for this screen's address (P3 (b)).
                          setChoice({
                            method: "password",
                            address: sameAddressKey(email),
                          })
                          toPasswordStep(email)
                        }}
                      >
                        {t("auth.signInWithPasswordInstead")}
                      </Button>
                      {providerButtons}
                    </div>
                  )}
                </FieldSet>
              ) : null}
              {botCheck.field}
            </FieldGroup>
          </form>
        </Form>
      </AuthLayout>
    )
  }

  return (
    <AuthLayout
      title={
        passwordToFinish
          ? t("auth.passwordToFinishTitle")
          : accountsView
            ? t("auth.accounts.pickTitle")
            : codeFirst && options?.selfRegistrationOpen
            ? t("auth.signInOrCreateTitle")
            : t("auth.signInTitle")
      }
      subtitle={
        passwordToFinish
          ? t("auth.passwordToFinishSubtitle")
          : appBranding
            ? // The layout names the application under the title itself.
              undefined
            : (subtitle ?? t("auth.signInSubtitle"))
      }
      footer={codeFirst ? undefined : footer}
      pageFooter={pageFooter}
      {...appHeader}
    >
      <Form {...form}>
        <form onSubmit={form.handleSubmit(onSubmit)}>
          <FieldGroup>
            {signOutUnfinishedNote}
            {reason ? (
              // Why the application sent the person back (S23). The words
              // say what to do next; the server decides again on the resume.
              <Alert data-testid="sign-in-reason">
                <ShieldCheck />
                <AlertTitle>{t(REASON_TEXT[reason.reason].title)}</AlertTitle>
                <AlertDescription>
                  {t(REASON_TEXT[reason.reason].body)}
                  {/* The way out that sentence names (D-152-2): a sign-in here would
                      resume the request, and the server would end it at the
                      application, so the person would never see Profile. The link
                      drops the request; the guard and the completion both read `from`. */}
                  {reason.reason === "mfa_passkey" ? (
                    <Link
                      to="/login"
                      replace
                      state={{ from: LOST_PASSKEY_DESTINATION }}
                      className="underline underline-offset-4"
                      data-testid="passkey-lost-link"
                    >
                      {t("auth.passkey.lostIt")}
                    </Link>
                  ) : null}
                </AlertDescription>
              </Alert>
            ) : null}
            {cookiesBlockedNote}
            {passkeyNotice ? (
              <Alert data-testid="passkey-required-note">
                <KeyRound />
                <AlertDescription>{passkeyNotice}</AlertDescription>
              </Alert>
            ) : null}
            {/* The three passkey-first entries (T-A6): the "sign in again" of a
                passkey account, `mfa_passkey`, and a door, here or on another page.
                Each comes from the person's own session or the server, never from a
                typed address. There is no passkey button for every visitor (D-S20-11). */}
            {passkeyLeads && step.kind === "credentials" ? (
              <PasskeyButton
                ceremony={passkeyHere}
                label={t("auth.passkey.signIn")}
                variant="default"
                buttonRef={passkeyButtonRef}
              />
            ) : null}
            {addressField}
            {showPassword ? (
              <FormField
                control={form.control}
                name="password"
                render={({ field }) => (
                  <FormItem>
                    <div className="flex items-center justify-between">
                      <FormLabel>{t("auth.password")}</FormLabel>
                      {/* The pending authorize request rides along, so the
                          request page keeps the application's header, and so
                          does its sign-in reason; nothing else of the query
                          string does. */}
                      <Link
                        to={{
                          pathname: "/forgot-password",
                          search: toAccountsSearch(returnTo, reason),
                        }}
                        className="text-xs text-muted-foreground underline-offset-4 hover:underline"
                      >
                        {t("auth.forgotPassword")}
                      </Link>
                    </div>
                    <FormControl>
                      <Input
                        type="password"
                        autoComplete="current-password"
                        autoFocus={step.kind === "password"}
                        {...field}
                      />
                    </FormControl>
                    <FormMessage />
                  </FormItem>
                )}
              />
            ) : null}
            {passwordToFinish ? null : staySignedInField}
            {botCheck.field}
            {/* The list's rows are its "Continue": no button under them. On
                the address field opened from the list, "Back" sits under
                "Continue" (owner, 2026-11-22) and returns there. */}
            {accountsView ? null : (
              <Button
                type="submit"
                // The password step has no passkey above it: its button is the page's.
                variant={passkeyLeads && !passwordStep ? "secondary" : "default"}
                className="w-full"
                // One sign-in at a time: not while the passkey's window is open.
                disabled={
                  form.formState.isSubmitting ||
                  (passwordStep && passkey.phase === "busy")
                }
              >
                {form.formState.isSubmitting ? (
                  <>
                    <Spinner />
                    {showPassword
                      ? t("auth.signingIn")
                      : addressFirst
                        ? t("auth.continue")
                        : lookingUp
                          ? // Code mode while the question after the address is
                            // on its way: no code yet (REVIEW 159 F1).
                            t("auth.continueWithEmail")
                          : t("auth.sendingCode")}
                  </>
                ) : showPassword ? (
                  t("auth.signIn")
                ) : addressFirst ? (
                  t("auth.continue")
                ) : (
                  t("auth.continueWithEmail")
                )}
              </Button>
            )}
            {/* An account that holds a passkey, on a browser where another way
                worked last: the passkey, second (OI-358). One press opens the
                window over this step, which stays as it was when it closes. */}
            {step.kind === "password" &&
            !step.afterCode &&
            holdsPasskey(step.email) ? (
              <PasskeyButton
                ceremony={passkeyHere}
                label={t("auth.passkey.signIn")}
                disabled={form.formState.isSubmitting}
              />
            ) : null}
            {backToAccounts ? (
              <Button
                type="button"
                variant="outline"
                className="w-full"
                data-testid="back-to-accounts"
                onClick={() => navigate(-1)}
              >
                {t("common.back")}
              </Button>
            ) : null}
            {/* The other method, always a visible link (D-215-2). From the
                password step it sends the code for the address on that step,
                as the passkey screen's list does: the address is not asked
                about again. Not under the account list, where it would change
                nothing in sight: the step after a row offers the other method. */}
            {codeOffered && !passwordToFinish && !accountsView ? (
              <Button
                type="button"
                variant="link"
                className="text-muted-foreground"
                disabled={passwordStep && sendingFromList}
                onClick={() => {
                  form.clearErrors()
                  if (step.kind === "password") {
                    void sendCodeFromList(step.email)
                    return
                  }
                  // Chosen on the field, it holds for what the field holds.
                  setChoice({
                    method: codeFirst ? "password" : "code",
                    address: ANY_ADDRESS,
                  })
                }}
              >
                {codeFirst
                  ? t("auth.signInWithPasswordInstead")
                  : t("auth.signInWithEmailCode")}
              </Button>
            ) : null}
          </FieldGroup>
        </form>
      </Form>
      {step.kind === "credentials" ? providerButtons : null}
    </AuthLayout>
  )
}

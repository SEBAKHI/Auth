import { Check, Copy, Eye, EyeOff, WandSparkles } from "lucide-react"
import * as React from "react"
import {
  useFormContext,
  type Control,
  type FieldPath,
  type FieldValues,
  type PathValue,
} from "react-hook-form"
import { useTranslation } from "react-i18next"
import { toast } from "sonner"

import { generatePassword } from "@authsystem/api/password-generator"
import {
  evaluatePassword,
  usePasswordPolicy,
} from "@authsystem/api/password-policy"
import {
  FormControl,
  FormField,
  FormItem,
  FormLabel,
  FormMessage,
} from "@authsystem/ui/form"
import {
  InputGroup,
  InputGroupAddon,
  InputGroupButton,
  InputGroupInput,
} from "@authsystem/ui/input-group"
import { PasswordRequirements } from "@authsystem/ui/password-requirements"

interface PasswordFieldProps<
  TFieldValues extends FieldValues,
  TName extends FieldPath<TFieldValues>,
> {
  control: Control<TFieldValues>
  name: TName
  label: string
  autoFocus?: boolean
  className?: string
  /**
   * Offers a button that fills the field with a random password, shown at
   * once, and a button that copies it.
   */
  generate?: boolean
  /**
   * The form's confirmation field, filled with the same generated password:
   * nobody should have to retype twenty random characters.
   */
  confirmName?: FieldPath<TFieldValues>
  /** Starts with the value shown, for a password filled in before anyone typed. */
  defaultVisible?: boolean
}

/**
 * A new-password control with the live requirement list beneath it — the
 * whole field, so the six forms that take a new password compose one thing
 * and cannot drift from each other in what they show. The rules it enforces
 * on submit live beside it in `password-rules.ts`.
 *
 * The list appears only once the policy is known. Nothing is drawn from a
 * guess while it loads, and nothing at all when it cannot be fetched: the
 * schema then enforces the floor and the server's answer fills the message.
 * Order follows the Field contract — label, control, description, error — so
 * the list reads as the description of the control it sits under.
 *
 * A show/hide toggle replaces the confirm-password field the forms used to
 * carry. Retyping catches a typo only if the typo is not retyped, and a
 * person who can see what they wrote has no typo to catch; the toggle is the
 * cheaper check and the one that works with a password manager. The toggle
 * sits in the input group's addon, so the control keeps its id and the label
 * stays associated with the input rather than the button. It is a plain
 * action button whose name says what a press will do; no aria-pressed, which
 * beside a changing name announces the opposite of the visible state.
 *
 * With `generate`, two more actions join it: one fills the field with a random
 * password (`generatePassword`) and shows it, since nobody can check or keep a
 * password they cannot see; the other copies it. The server judges a
 * generated password exactly as a typed one.
 */
export function PasswordField<
  TFieldValues extends FieldValues,
  TName extends FieldPath<TFieldValues>,
>({
  control,
  name,
  label,
  autoFocus,
  className,
  generate = false,
  confirmName,
  defaultVisible = false,
}: PasswordFieldProps<TFieldValues, TName>) {
  const { t } = useTranslation()
  const { policy } = usePasswordPolicy()
  const form = useFormContext<TFieldValues>()
  const [visible, setVisible] = React.useState(defaultVisible)
  const [copied, setCopied] = React.useState(false)

  const fill = (onChange: (value: string) => void) => {
    const password = generatePassword(policy)
    onChange(password)
    if (confirmName) {
      form.setValue(
        confirmName,
        password as PathValue<TFieldValues, FieldPath<TFieldValues>>,
        { shouldDirty: true, shouldValidate: form.formState.isSubmitted }
      )
    }
    setVisible(true)
  }

  const copy = async (value: string) => {
    try {
      await navigator.clipboard.writeText(value)
      setCopied(true)
      toast.success(t("common.copied"))
      window.setTimeout(() => setCopied(false), 1500)
    } catch {
      // No clipboard (an insecure origin, a frame without the permission):
      // the password is on screen, so the person can still select it.
      toast.error(t("auth.copyPasswordFailed"))
    }
  }

  return (
    <FormField
      control={control}
      name={name}
      render={({ field, fieldState }) => {
        const value = typeof field.value === "string" ? field.value : ""
        return (
          <FormItem data-invalid={fieldState.invalid} className={className}>
            <FormLabel>{label}</FormLabel>
            <InputGroup>
              <FormControl>
                <InputGroupInput
                  // FormControl is a Slot and stamps its own data-slot on the
                  // child; the child's value wins the merge, and InputGroup's
                  // focus ring is keyed on this one. Without it the field has
                  // no visible keyboard focus.
                  data-slot="input-group-control"
                  // A shown password is read character by character, often
                  // aloud: in a right-to-left page a symbol at either end
                  // would swap sides ("&Abc23?" reads "?Abc23&"), so the
                  // control is left-to-right, like the email beside it.
                  dir="ltr"
                  type={visible ? "text" : "password"}
                  autoComplete="new-password"
                  autoFocus={autoFocus}
                  {...field}
                  value={value}
                />
              </FormControl>
              <InputGroupAddon align="inline-end">
                {generate ? (
                  // Secondary, not the addon's ghost: a word, unlike an icon,
                  // must meet text contrast, and the ghost inherits the
                  // addon's muted colour (4.23:1 on the field).
                  // The name says what is generated beside "Copy password",
                  // and keeps the visible word in it (WCAG 2.5.3).
                  <InputGroupButton
                    variant="secondary"
                    aria-label={t("auth.generatePasswordLabel")}
                    onClick={() => fill(field.onChange)}
                  >
                    <WandSparkles data-icon="inline-start" />
                    {t("auth.generatePassword")}
                  </InputGroupButton>
                ) : null}
                {generate && value.length > 0 ? (
                  <InputGroupButton
                    size="icon-xs"
                    aria-label={t("auth.copyPassword")}
                    onClick={() => void copy(value)}
                  >
                    {copied ? <Check /> : <Copy />}
                  </InputGroupButton>
                ) : null}
                <InputGroupButton
                  size="icon-xs"
                  aria-label={
                    visible ? t("auth.hidePassword") : t("auth.showPassword")
                  }
                  onClick={() => setVisible((current) => !current)}
                >
                  {visible ? <EyeOff /> : <Eye />}
                </InputGroupButton>
              </InputGroupAddon>
            </InputGroup>
            {policy ? (
              <PasswordRequirements rules={evaluatePassword(value, policy)} />
            ) : null}
            <FormMessage />
          </FormItem>
        )
      }}
    />
  )
}

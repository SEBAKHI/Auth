import { useQuery, useQueryClient } from "@tanstack/react-query"
import {
  ChevronDown,
  CircleAlert,
  MailX,
  Plus,
  RefreshCw,
  SlidersHorizontal,
  X,
} from "lucide-react"
import * as React from "react"
import { useTranslation } from "react-i18next"
import { Link, useSearchParams } from "react-router-dom"
import { toast } from "sonner"

import { api } from "@authsystem/api/client"
import { getErrorMessage, getErrorStatus } from "@authsystem/api/errors"
import { toNumber, unwrap } from "@authsystem/api/helpers"
import { generatePassword } from "@authsystem/api/password-generator"
import { usePasswordPolicy } from "@authsystem/api/password-policy"
import type { Schemas } from "@authsystem/api/types"
import { useAuth } from "@authsystem/auth/auth-context"
import { useRecentProof } from "@authsystem/auth/recent-proof"
import { Alert, AlertDescription, AlertTitle } from "@authsystem/ui/alert"
import { Badge } from "@authsystem/ui/badge"
import { Button } from "@authsystem/ui/button"
import {
  Card,
  CardContent,
  CardDescription,
  CardFooter,
  CardHeader,
  CardTitle,
} from "@authsystem/ui/card"
import { Checkbox } from "@authsystem/ui/checkbox"
import {
  Collapsible,
  CollapsibleContent,
  CollapsibleTrigger,
} from "@authsystem/ui/collapsible"
import { LanguageSelect } from "@authsystem/ui/common/language-select"
import { PageHeader } from "@authsystem/ui/common/page-header"
import { SearchableSelect } from "@authsystem/ui/common/searchable-select"
import { TimeZoneSelect } from "@authsystem/ui/common/timezone-select"
import { usePageBreadcrumb } from "@authsystem/ui/crumbs"
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@authsystem/ui/dialog"
import {
  Field,
  FieldContent,
  FieldDescription,
  FieldGroup,
  FieldLabel,
} from "@authsystem/ui/field"
import { Input } from "@authsystem/ui/input"
import {
  InputGroup,
  InputGroupAddon,
  InputGroupButton,
  InputGroupInput,
} from "@authsystem/ui/input-group"
import { Skeleton } from "@authsystem/ui/skeleton"
import { Spinner } from "@authsystem/ui/spinner"
import {
  Item,
  ItemActions,
  ItemContent,
  ItemDescription,
  ItemGroup,
  ItemTitle,
} from "@authsystem/ui/item"
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@authsystem/ui/tabs"
import { Textarea } from "@authsystem/ui/textarea"
import { ToggleGroup, ToggleGroupItem } from "@authsystem/ui/toggle-group"

import { PERMISSIONS } from "@/lib/constants"

import { ACCOUNT_TYPES, type AccountTypeKey } from "./account-type"
import { BulkPasswordsDialog } from "./bulk-passwords-dialog"
import {
  applyChecks,
  givesPlatformAuthority,
  MOST_BY_HAND,
  MOST_WITH_WELCOME,
  newKey,
  parseAddresses,
  readOutcome,
  toNewAccount,
  type AddressState,
  type ManualPerson,
  type PersonChoices,
  type SharedChoices,
  type WelcomePerson,
} from "./bulk-people"

type Way = "welcome" | "manual"

/**
 * A refusal the server gives before it adds anybody (a 4xx: the request's own
 * rules, the proof, the role). Anything else may have stopped part-way.
 */
const refusedBeforeAnything = (error: unknown) => {
  const status = getErrorStatus(error)
  return status !== undefined && status >= 400 && status < 500
}

/** The role option that means "no role", beside a person's "as for everyone". */
const NO_ROLE = "__none__"

const STATE_VARIANT: Record<
  AddressState,
  "secondary" | "outline" | "destructive"
> = {
  available: "secondary",
  unchecked: "outline",
  taken: "destructive",
  invalid: "destructive",
  duplicate: "destructive",
}

/**
 * Adds several people at once (owner, 2026-12-21): with a welcome message, which
 * leaves the password to them, or by manual entry, which hands one over. What
 * everyone gets sits above both ways; each person may differ. Nothing is added
 * while email sending is off, since every new account signs in the first time
 * with a code sent to its address.
 */
export function BulkCreatePage() {
  const { t, i18n } = useTranslation()
  const { hasPermission } = useAuth()
  const [searchParams] = useSearchParams()
  usePageBreadcrumb(t("users.bulkCreate.title"))

  const canGiveRoles = hasPermission(PERMISSIONS.users.manageRoles)
  const options = useQuery({
    queryKey: ["users", "creation-options"],
    queryFn: () => unwrap(api.GET("/api/v1/Users/creation-options")),
  })
  const rolesQuery = useQuery({
    queryKey: ["roles", "all"],
    enabled: canGiveRoles,
    queryFn: () => unwrap(api.GET("/api/v1/Roles", { params: { query: {} } })),
  })
  // Only what the server says this administrator may give.
  const roles = (rolesQuery.data ?? []).filter(
    (role) => Boolean(role.id) && role.canGrant !== false
  )

  const [way, setWay] = React.useState<Way>("welcome")
  const [shared, setShared] = React.useState<SharedChoices>(() => ({
    roleId: "",
    accountType: searchParams.get("type") === "user" ? "user" : "team",
    preferredLanguage: "",
  }))
  // A role over the platform is the manual entry's alone, and nobody's while
  // two-step verification is required of platform administrators: a new account
  // has none. A role it cannot take is dropped rather than sent to be refused.
  const atCreation = options.data?.platformRolesAtCreation !== false
  const withoutPlatform = roles.filter((role) => !givesPlatformAuthority(role))
  const manualRoles = atCreation ? roles : withoutPlatform
  const rolesForWay = way === "welcome" ? withoutPlatform : manualRoles
  const sharedRoleId = rolesForWay.some((role) => role.id === shared.roleId)
    ? shared.roleId
    : ""
  const everyone = {
    ...shared,
    roleId: sharedRoleId,
    preferredLanguage: shared.preferredLanguage || i18n.language,
  }

  const emailSending = options.data?.emailSending !== false
  const mostWithWelcome =
    toNumber(options.data?.mostWithWelcome) || MOST_WITH_WELCOME
  const mostByHand = toNumber(options.data?.mostByHand) || MOST_BY_HAND

  return (
    <div className="flex min-h-0 flex-1 flex-col gap-6">
      <PageHeader
        title={t("users.bulkCreate.title")}
        description={t("users.bulkCreate.description", {
          welcome: mostWithWelcome,
          manual: mostByHand,
        })}
      />

      {options.isPending ? (
        <Skeleton className="h-40 w-full max-w-[72rem]" />
      ) : !emailSending ? (
        <EmailOff />
      ) : (
        <div className="flex w-full max-w-[72rem] flex-col gap-6">
          <EveryoneCard
            shared={everyone}
            onChange={(change) => setShared((now) => ({ ...now, ...change }))}
            roles={canGiveRoles ? rolesForWay : null}
            rolesNote={
              !canGiveRoles
                ? undefined
                : !atCreation
                  ? t("users.bulkCreate.enforcementRolesNote")
                  : way === "welcome"
                    ? t("users.bulkCreate.welcomeRolesNote")
                    : undefined
            }
          />
          <Tabs
            value={way}
            onValueChange={(next) => setWay(next as Way)}
            className="gap-6"
          >
            <TabsList>
              <TabsTrigger value="welcome">
                {t("users.bulkCreate.welcomeTab")}
              </TabsTrigger>
              <TabsTrigger value="manual">
                {t("users.bulkCreate.manualTab")}
              </TabsTrigger>
            </TabsList>
            {/* Kept mounted: switching ways loses nothing typed or pasted. */}
            <TabsContent value="welcome" forceMount hidden={way !== "welcome"}>
              <WelcomeWay
                shared={everyone}
                roles={canGiveRoles ? rolesForWay : null}
                most={mostWithWelcome}
              />
            </TabsContent>
            <TabsContent value="manual" forceMount hidden={way !== "manual"}>
              <ManualWay
                shared={everyone}
                roles={canGiveRoles ? manualRoles : null}
                most={mostByHand}
              />
            </TabsContent>
          </Tabs>
        </div>
      )}
    </div>
  )
}

/** Says why nothing can be added, and where it is changed, for who may change it. */
function EmailOff() {
  const { t } = useTranslation()
  const { hasPermission } = useAuth()
  return (
    <Alert variant="destructive" className="max-w-[72rem]">
      <MailX />
      <AlertTitle>{t("users.bulkCreate.emailOffTitle")}</AlertTitle>
      <AlertDescription>
        <p>{t("users.bulkCreate.emailOffBody")}</p>
        {hasPermission(PERMISSIONS.systemSettings.manage) ? (
          <Button variant="outline" size="sm" asChild>
            <Link to="/admin/system-settings/Email">
              {t("users.bulkCreate.emailOffAction")}
            </Link>
          </Button>
        ) : null}
      </AlertDescription>
    </Alert>
  )
}

function EveryoneCard({
  shared,
  onChange,
  roles,
  rolesNote,
}: {
  shared: SharedChoices
  onChange: (change: Partial<SharedChoices>) => void
  roles: Schemas["RoleDto"][] | null
  rolesNote: string | undefined
}) {
  const { t } = useTranslation()
  return (
    <Card>
      <CardHeader>
        <CardTitle>{t("users.bulkCreate.everyoneTitle")}</CardTitle>
        <CardDescription>
          {t("users.bulkCreate.everyoneDescription")}
        </CardDescription>
      </CardHeader>
      <CardContent>
        <FieldGroup className="grid gap-7 md:grid-cols-3">
          {roles ? (
            <RoleField
              value={shared.roleId}
              onChange={(roleId) => onChange({ roleId })}
              roles={roles}
              description={rolesNote}
            />
          ) : null}
          <TypeField
            value={shared.accountType}
            onChange={(accountType) => onChange({ accountType })}
          />
          <Field>
            <FieldLabel>{t("users.preferredLanguage")}</FieldLabel>
            <LanguageSelect
              value={shared.preferredLanguage}
              onChange={(preferredLanguage) => onChange({ preferredLanguage })}
              className="w-full"
            />
            <FieldDescription>
              {t("users.bulkCreate.languageHint")}
            </FieldDescription>
          </Field>
        </FieldGroup>
      </CardContent>
    </Card>
  )
}

function RoleField({
  value,
  onChange,
  roles,
  description,
  placeholder,
}: {
  value: string | undefined
  onChange: (roleId: string) => void
  roles: Schemas["RoleDto"][]
  description?: string
  placeholder?: string
}) {
  const { t } = useTranslation()
  return (
    <Field>
      <FieldLabel htmlFor="bulk-role">{t("users.bulkCreate.role")}</FieldLabel>
      <SearchableSelect
        id="bulk-role"
        value={value || NO_ROLE}
        // Picking the chosen role again takes it back out.
        onChange={(id) => onChange(id === value || id === NO_ROLE ? "" : (id ?? ""))}
        options={[{ id: NO_ROLE, label: t("users.initialRolePlaceholder") }, ...roles.map((role) => ({
          id: role.id!,
          label: role.applicationName
            ? `${role.name} (${role.applicationName})`
            : (role.name ?? ""),
          description: role.description ?? undefined,
        }))]}
        placeholder={placeholder ?? t("users.initialRolePlaceholder")}
      />
      {description ? <FieldDescription>{description}</FieldDescription> : null}
    </Field>
  )
}

function TypeField({
  value,
  onChange,
}: {
  value: AccountTypeKey
  onChange: (type: AccountTypeKey) => void
}) {
  const { t } = useTranslation()
  return (
    <Field>
      <FieldLabel>{t("users.accountType")}</FieldLabel>
      <ToggleGroup
        type="single"
        spacing={0}
        variant="outline"
        aria-label={t("users.accountType")}
        value={value}
        onValueChange={(next) => next && onChange(next as AccountTypeKey)}
      >
        {ACCOUNT_TYPES.map((type) => (
          <ToggleGroupItem key={type} value={type}>
            {t(`users.accountTypes.${type}`)}
          </ToggleGroupItem>
        ))}
      </ToggleGroup>
    </Field>
  )
}

/** What the screen says after a save: who was added, and whose role did not follow. */
function useOutcomeNotice() {
  const { t } = useTranslation()
  const queryClient = useQueryClient()
  const [roleProblems, setRoleProblems] = React.useState<
    Array<{ email: string; reason: string }>
  >([])
  const report = (
    created: Array<{ person: { email: string }; roleProblem: string | null }>,
    refused: number,
    sentence: string
  ) => {
    if (created.length > 0) {
      void queryClient.invalidateQueries({ queryKey: ["users"] })
      toast.success(t(sentence, { count: created.length }))
    }
    if (refused > 0) toast.error(t("users.bulkCreate.refused", { count: refused }))
    setRoleProblems(
      created.flatMap(({ person, roleProblem }) =>
        roleProblem ? [{ email: person.email, reason: roleProblem }] : []
      )
    )
  }
  const notice =
    roleProblems.length > 0 ? (
      <Alert>
        <CircleAlert />
        <AlertTitle>{t("users.bulkCreate.roleNotGivenTitle")}</AlertTitle>
        <AlertDescription>
          <ul className="flex flex-col gap-1">
            {roleProblems.map(({ email, reason }) => (
              <li key={email}>
                <span dir="auto">{email}</span>: {reason}
              </li>
            ))}
          </ul>
        </AlertDescription>
      </Alert>
    ) : null
  return { report, notice }
}

function WelcomeWay({
  shared,
  roles,
  most,
}: {
  shared: SharedChoices
  roles: Schemas["RoleDto"][] | null
  most: number
}) {
  const { t } = useTranslation()
  const [text, setText] = React.useState("")
  const [checkedText, setCheckedText] = React.useState<string | null>(null)
  const [people, setPeople] = React.useState<WelcomePerson[]>([])
  const [checking, setChecking] = React.useState(false)
  const [saving, setSaving] = React.useState(false)
  const [editing, setEditing] = React.useState<WelcomePerson | null>(null)
  const { report, notice } = useOutcomeNotice()

  const ready = people.filter((person) => person.state === "available")
  const tooMany = parseAddresses(text).length > most

  const check = async (rows: WelcomePerson[]) => {
    if (rows.length === 0) return
    setChecking(true)
    try {
      const checks = await unwrap(
        api.POST("/api/v1/Users/bulk/check", {
          body: { emails: rows.map((person) => person.email) },
        })
      )
      setPeople(applyChecks(rows, checks ?? []))
    } catch (error) {
      toast.error(getErrorMessage(error))
    } finally {
      setChecking(false)
    }
  }

  const checkText = () => {
    // Choices made for a person stay with the address when the list is checked again.
    const before = new Map(people.map((person) => [person.email.toLowerCase(), person]))
    const rows = parseAddresses(text)
      .slice(0, most)
      .map((parsed): WelcomePerson => {
        const kept = before.get(parsed.email.toLowerCase())
        return {
          key: kept?.key ?? newKey(),
          ...parsed,
          firstName: kept?.firstName || parsed.firstName,
          lastName: kept?.lastName || parsed.lastName,
          roleId: kept?.roleId,
          accountType: kept?.accountType,
          preferredLanguage: kept?.preferredLanguage,
          state: "unchecked",
        }
      })
    setCheckedText(text)
    void check(rows)
  }

  const save = async () => {
    if (ready.length === 0 || saving) return
    setSaving(true)
    try {
      const response = await unwrap(
        api.POST("/api/v1/Users/bulk/welcome", {
          body: { people: ready.map((person) => toNewAccount(person, shared)) },
        })
      )
      const { created, refused } = readOutcome(ready, response)
      const refusedByKey = new Map(refused.map((person) => [person.key, person]))
      const createdKeys = new Set(created.map(({ person }) => person.key))
      setPeople((now) =>
        now
          .filter((person) => !createdKeys.has(person.key))
          .map((person) => refusedByKey.get(person.key) ?? person)
      )
      const createdAddresses = new Set(
        created.map(({ person }) => person.email.trim().toLowerCase())
      )
      setText((now) =>
        now
          .split(/\r?\n/)
          .filter((line) => {
            const [parsed] = parseAddresses(line)
            return !parsed || !createdAddresses.has(parsed.email.trim().toLowerCase())
          })
          .join("\n")
      )
      setCheckedText(null)
      report(created, refused.length, "users.bulkCreate.welcomed")
    } catch (error) {
      toast.error(getErrorMessage(error))
      // Stopped part-way, some may have been added: checked again, they read "Has an account".
      if (!refusedBeforeAnything(error)) void check(people)
    } finally {
      setSaving(false)
    }
  }

  return (
    <Card>
      <CardContent className="flex flex-col gap-6">
        <FieldGroup>
          <Field>
            <FieldLabel htmlFor="bulk-addresses">
              {t("users.bulkCreate.pasteLabel")}
            </FieldLabel>
            <Textarea
              id="bulk-addresses"
              dir="ltr"
              rows={6}
              value={text}
              onChange={(event) => setText(event.target.value)}
              placeholder={"rana@example.com Rana Haddad\nsami@example.com"}
            />
            <FieldDescription>
              {tooMany
                ? t("users.bulkCreate.tooMany", { count: most })
                : t("users.bulkCreate.pasteHint", { count: most })}
            </FieldDescription>
          </Field>
        </FieldGroup>
        <div className="flex flex-wrap gap-2">
          <Button
            variant="outline"
            disabled={checking || text.trim().length === 0}
            onClick={checkText}
          >
            {checking ? (
              <Spinner data-icon="inline-start" />
            ) : (
              <RefreshCw data-icon="inline-start" />
            )}
            {checkedText !== null && checkedText !== text
              ? t("users.bulkCreate.checkAgain")
              : t("users.bulkCreate.check")}
          </Button>
        </div>
        {notice}
        {people.length > 0 ? (
          <ItemGroup className="gap-2" role="list" aria-label={t("users.bulkCreate.pasteLabel")}>
            {people.map((person) => (
              <Item key={person.key} variant="outline" size="sm" role="listitem">
                <ItemContent className="min-w-0">
                  <ItemTitle className="wrap-anywhere">
                    <span dir="auto">{person.email}</span>
                  </ItemTitle>
                  <ItemDescription>
                    <span dir="auto">
                      {[person.firstName, person.lastName].filter(Boolean).join(" ") ||
                        t("users.bulkCreate.noName")}
                    </span>
                  </ItemDescription>
                  {person.refusal ? (
                    <ItemDescription className="text-destructive">{person.refusal}</ItemDescription>
                  ) : null}
                </ItemContent>
                <ItemActions>
                  <Badge variant={person.refusal ? "destructive" : STATE_VARIANT[person.state]}>
                    {person.refusal
                      ? t("users.bulkCreate.notAdded")
                      : t(`users.bulkCreate.states.${person.state}`)}
                  </Badge>
                  <Button
                    variant="ghost"
                    size="icon-sm"
                    aria-label={t("users.bulkCreate.detailsFor", { email: person.email })}
                    onClick={() => setEditing(person)}
                  >
                    <SlidersHorizontal />
                  </Button>
                  <Button
                    variant="ghost"
                    size="icon-sm"
                    aria-label={t("users.bulkCreate.removeFor", { email: person.email })}
                    onClick={() => setPeople((now) => now.filter((row) => row.key !== person.key))}
                  >
                    <X />
                  </Button>
                </ItemActions>
              </Item>
            ))}
          </ItemGroup>
        ) : null}
      </CardContent>
      {people.length > 0 ? (
        <CardFooter className="flex flex-wrap items-center justify-between gap-3">
          <span className="text-sm text-muted-foreground">
            {t("users.bulkCreate.readyCount", {
              ready: ready.length,
              count: people.length,
            })}
          </span>
          <Button disabled={ready.length === 0 || saving} onClick={() => void save()}>
            {saving ? <Spinner data-icon="inline-start" /> : null}
            {t("users.bulkCreate.createWelcome", { count: ready.length })}
          </Button>
        </CardFooter>
      ) : null}
      <PersonDialog
        person={editing}
        roles={roles}
        withNames
        onOpenChange={(open) => !open && setEditing(null)}
        onSave={(change) => {
          setPeople((now) =>
            now.map((row) => (row.key === editing?.key ? { ...row, ...change } : row))
          )
          setEditing(null)
        }}
      />
    </Card>
  )
}

/** One person's choices beside what everyone gets: the role, the type, the language, and the name. */
function PersonDialog({
  person,
  roles,
  withNames,
  onOpenChange,
  onSave,
}: {
  person: (PersonChoices & { email: string; firstName: string; lastName: string }) | null
  roles: Schemas["RoleDto"][] | null
  withNames?: boolean
  onOpenChange: (open: boolean) => void
  onSave: (change: PersonChoices & { firstName: string; lastName: string }) => void
}) {
  const { t } = useTranslation()
  return (
    <Dialog open={person !== null} onOpenChange={onOpenChange}>
      <DialogContent>
        {person ? (
          // Mounted per person, so what it holds starts from that person.
          <PersonForm
            key={person.email}
            person={person}
            roles={roles}
            withNames={withNames}
            onSave={onSave}
            onCancel={() => onOpenChange(false)}
          />
        ) : (
          <DialogHeader>
            <DialogTitle>{t("users.bulkCreate.detailsTitle")}</DialogTitle>
          </DialogHeader>
        )}
      </DialogContent>
    </Dialog>
  )
}

function PersonForm({
  person,
  roles,
  withNames,
  onSave,
  onCancel,
}: {
  person: PersonChoices & { email: string; firstName: string; lastName: string }
  roles: Schemas["RoleDto"][] | null
  withNames?: boolean
  onSave: (change: PersonChoices & { firstName: string; lastName: string }) => void
  onCancel: () => void
}) {
  const { t } = useTranslation()
  const [draft, setDraft] = React.useState({
    firstName: person.firstName,
    lastName: person.lastName,
    roleId: person.roleId,
    accountType: person.accountType,
    preferredLanguage: person.preferredLanguage,
  })
  const AS_EVERYONE = "__everyone__"
  return (
    <>
      <DialogHeader>
        <DialogTitle>{t("users.bulkCreate.detailsTitle")}</DialogTitle>
        <DialogDescription>
          <span dir="auto">{person.email}</span>
        </DialogDescription>
      </DialogHeader>
      <FieldGroup>
        {withNames ? (
          <div className="grid gap-7 sm:grid-cols-2">
            <Field>
              <FieldLabel htmlFor="bulk-person-first">{t("users.firstName")}</FieldLabel>
              <Input
                id="bulk-person-first"
                value={draft.firstName}
                onChange={(event) => setDraft({ ...draft, firstName: event.target.value })}
              />
            </Field>
            <Field>
              <FieldLabel htmlFor="bulk-person-last">{t("users.lastName")}</FieldLabel>
              <Input
                id="bulk-person-last"
                value={draft.lastName}
                onChange={(event) => setDraft({ ...draft, lastName: event.target.value })}
              />
            </Field>
          </div>
        ) : null}
        {roles ? (
          <Field>
            <FieldLabel htmlFor="bulk-person-role">{t("users.bulkCreate.role")}</FieldLabel>
            <SearchableSelect
              id="bulk-person-role"
              value={draft.roleId === undefined ? AS_EVERYONE : draft.roleId || NO_ROLE}
              onChange={(id) =>
                setDraft({ ...draft, roleId: id === AS_EVERYONE ? undefined : id === NO_ROLE ? "" : (id ?? "") })
              }
              options={[
                { id: AS_EVERYONE, label: t("users.bulkCreate.asEveryone") },
                { id: NO_ROLE, label: t("users.initialRolePlaceholder") },
                ...roles.map((role) => ({
                  id: role.id!,
                  label: role.applicationName
                    ? `${role.name} (${role.applicationName})`
                    : (role.name ?? ""),
                })),
              ]}
              placeholder={t("users.initialRolePlaceholder")}
            />
          </Field>
        ) : null}
        <Field>
          <FieldLabel>{t("users.accountType")}</FieldLabel>
          <ToggleGroup
            type="single"
            spacing={0}
            variant="outline"
            aria-label={t("users.accountType")}
            value={draft.accountType ?? AS_EVERYONE}
            onValueChange={(next) =>
              next &&
              setDraft({
                ...draft,
                accountType: next === AS_EVERYONE ? undefined : (next as AccountTypeKey),
              })
            }
          >
            <ToggleGroupItem value={AS_EVERYONE}>
              {t("users.bulkCreate.asEveryone")}
            </ToggleGroupItem>
            {ACCOUNT_TYPES.map((type) => (
              <ToggleGroupItem key={type} value={type}>
                {t(`users.accountTypes.${type}`)}
              </ToggleGroupItem>
            ))}
          </ToggleGroup>
        </Field>
        <Field>
          <FieldLabel>{t("users.preferredLanguage")}</FieldLabel>
          <LanguageSelect
            value={draft.preferredLanguage ?? ""}
            onChange={(preferredLanguage) => setDraft({ ...draft, preferredLanguage })}
            className="w-full"
          />
          <AsEveryoneLanguage
            chosen={Boolean(draft.preferredLanguage)}
            onReset={() => setDraft({ ...draft, preferredLanguage: undefined })}
          />
        </Field>
      </FieldGroup>
      <DialogFooter>
        <Button variant="outline" onClick={onCancel}>
          {t("common.cancel")}
        </Button>
        <Button onClick={() => onSave(draft)}>{t("common.save")}</Button>
      </DialogFooter>
    </>
  )
}

/** Says that the language left empty is everyone's, and once one is chosen, offers to go back to it. */
function AsEveryoneLanguage({ chosen, onReset }: { chosen: boolean; onReset: () => void }) {
  const { t } = useTranslation()
  return chosen ? (
    <Button type="button" variant="link" size="sm" className="h-auto self-start p-0" onClick={onReset}>
      {t("users.bulkCreate.asEveryone")}
    </Button>
  ) : (
    <FieldDescription>{t("users.bulkCreate.asEveryoneHint")}</FieldDescription>
  )
}

function blankPerson(policy: Parameters<typeof generatePassword>[0]): ManualPerson {
  return {
    key: newKey(),
    email: "",
    firstName: "",
    lastName: "",
    password: generatePassword(policy),
    phoneNumber: "",
    timeZone: "",
  }
}

function ManualWay({
  shared,
  roles,
  most,
}: {
  shared: SharedChoices
  roles: Schemas["RoleDto"][] | null
  most: number
}) {
  const { t } = useTranslation()
  const { policy } = usePasswordPolicy()
  const withRecentProof = useRecentProof()
  const [people, setPeople] = React.useState<ManualPerson[]>(() => [blankPerson(undefined)])
  const [requireChange, setRequireChange] = React.useState(true)
  const [saving, setSaving] = React.useState(false)
  const [handedOver, setHandedOver] = React.useState<Array<{ email: string; password: string }> | null>(null)
  const [stopped, setStopped] = React.useState(false)
  const { report, notice } = useOutcomeNotice()

  const change = (key: string, update: Partial<ManualPerson>) =>
    setPeople((now) =>
      now.map((person) =>
        person.key === key ? { ...person, ...update, refusal: undefined } : person
      )
    )

  const filled = people.filter((person) => person.email.trim().length > 0)

  const save = async () => {
    if (filled.length === 0 || saving) return
    setSaving(true)
    setStopped(false)
    const sent = filled
    const send = async () => {
      const { data, error } = await api.POST("/api/v1/Users/bulk", {
        body: {
          people: sent.map((person) => toNewAccount(person, shared)),
          requirePasswordChange: requireChange,
        },
      })
      if (error) throw error
      return data
    }
    try {
      // A role over the platform asks for a recent proof, before any account is added.
      const response = await withRecentProof(send)
      const { created, refused } = readOutcome(sent, response)
      const refusedByKey = new Map(refused.map((person) => [person.key, person]))
      const createdKeys = new Set(created.map(({ person }) => person.key))
      setPeople((now) => {
        const left = now
          .filter((person) => !createdKeys.has(person.key))
          .map((person) => refusedByKey.get(person.key) ?? person)
        return left.length > 0 ? left : [blankPerson(policy)]
      })
      // Shown once: the dialog holds the only copy of these passwords.
      if (created.length > 0) {
        setHandedOver(created.map(({ person }) => ({ email: person.email, password: person.password })))
      }
      report(created, refused.length, "users.bulkCreate.added")
    } catch (error) {
      toast.error(getErrorMessage(error))
      setStopped(!refusedBeforeAnything(error))
    } finally {
      setSaving(false)
    }
  }

  return (
    <Card>
      <CardContent className="flex flex-col gap-6">
        {notice}
        {stopped ? (
          <Alert variant="destructive">
            <CircleAlert />
            <AlertTitle>{t("users.bulkCreate.stoppedTitle")}</AlertTitle>
            <AlertDescription>{t("users.bulkCreate.stoppedBody")}</AlertDescription>
          </Alert>
        ) : null}
        {people.map((person, index) => (
          <ManualRow
            key={person.key}
            person={person}
            index={index}
            roles={roles}
            canRemove={people.length > 1}
            onChange={(update) => change(person.key, update)}
            onRemove={() => setPeople((now) => now.filter((row) => row.key !== person.key))}
            onNewPassword={() => change(person.key, { password: generatePassword(policy) })}
          />
        ))}
        <div className="flex flex-wrap gap-2">
          <Button
            variant="outline"
            disabled={people.length >= most}
            onClick={() => setPeople((now) => [...now, blankPerson(policy)])}
          >
            <Plus data-icon="inline-start" />
            {t("users.bulkCreate.addRow")}
          </Button>
        </div>
        <Field orientation="horizontal">
          <Checkbox
            id="bulk-require-change"
            checked={requireChange}
            onCheckedChange={(checked) => setRequireChange(checked === true)}
          />
          <FieldContent>
            <FieldLabel htmlFor="bulk-require-change" className="font-normal">
              {t("users.requirePasswordChange")}
            </FieldLabel>
            <FieldDescription>{t("users.requirePasswordChangeHint")}</FieldDescription>
          </FieldContent>
        </Field>
      </CardContent>
      <CardFooter className="flex flex-wrap items-center justify-between gap-3">
        <span className="text-sm text-muted-foreground">
          {t("users.bulkCreate.manualCount", { count: people.length, most })}
        </span>
        <Button disabled={filled.length === 0 || saving} onClick={() => void save()}>
          {saving ? <Spinner data-icon="inline-start" /> : null}
          {t("users.bulkCreate.createManual", { count: filled.length })}
        </Button>
      </CardFooter>
      {handedOver ? (
        <BulkPasswordsDialog accounts={handedOver} onClose={() => setHandedOver(null)} />
      ) : null}
    </Card>
  )
}

function ManualRow({
  person,
  index,
  roles,
  canRemove,
  onChange,
  onRemove,
  onNewPassword,
}: {
  person: ManualPerson
  index: number
  roles: Schemas["RoleDto"][] | null
  canRemove: boolean
  onChange: (update: Partial<ManualPerson>) => void
  onRemove: () => void
  onNewPassword: () => void
}) {
  const { t } = useTranslation()
  const [detailsOpen, setDetailsOpen] = React.useState(false)
  const id = (name: string) => `bulk-${person.key}-${name}`
  const AS_EVERYONE = "__everyone__"
  return (
    <fieldset className="flex flex-col gap-4 rounded-lg border p-4" aria-label={t("users.bulkCreate.personNumber", { number: index + 1 })}>
      <div className="flex items-center justify-between gap-2">
        <span className="text-sm font-medium">
          {t("users.bulkCreate.personNumber", { number: index + 1 })}
        </span>
        {canRemove ? (
          <Button
            variant="ghost"
            size="icon-sm"
            aria-label={t("users.bulkCreate.removePerson", { number: index + 1 })}
            onClick={onRemove}
          >
            <X />
          </Button>
        ) : null}
      </div>
      {person.refusal ? (
        <Alert variant="destructive">
          <CircleAlert />
          <AlertTitle>{t("users.bulkCreate.notAdded")}</AlertTitle>
          <AlertDescription>{person.refusal}</AlertDescription>
        </Alert>
      ) : null}
      <FieldGroup className="grid gap-7 md:grid-cols-2">
        <Field>
          <FieldLabel htmlFor={id("email")}>{t("common.email")}</FieldLabel>
          <Input
            id={id("email")}
            type="email"
            dir="ltr"
            placeholder="name@example.com"
            value={person.email}
            onChange={(event) => onChange({ email: event.target.value })}
          />
        </Field>
        <Field>
          <FieldLabel htmlFor={id("password")}>{t("users.password")}</FieldLabel>
          <InputGroup>
            <InputGroupInput
              id={id("password")}
              dir="ltr"
              autoComplete="off"
              spellCheck={false}
              value={person.password}
              onChange={(event) => onChange({ password: event.target.value })}
            />
            <InputGroupAddon align="inline-end">
              <InputGroupButton
                size="icon-xs"
                aria-label={t("auth.generatePasswordLabel")}
                onClick={onNewPassword}
              >
                <RefreshCw />
              </InputGroupButton>
            </InputGroupAddon>
          </InputGroup>
        </Field>
        <Field>
          <FieldLabel htmlFor={id("first")}>{t("users.firstName")}</FieldLabel>
          <Input
            id={id("first")}
            value={person.firstName}
            onChange={(event) => onChange({ firstName: event.target.value })}
          />
        </Field>
        <Field>
          <FieldLabel htmlFor={id("last")}>{t("users.lastName")}</FieldLabel>
          <Input
            id={id("last")}
            value={person.lastName}
            onChange={(event) => onChange({ lastName: event.target.value })}
          />
        </Field>
      </FieldGroup>
      <Collapsible open={detailsOpen} onOpenChange={setDetailsOpen}>
        <FieldGroup>
          <CollapsibleTrigger asChild>
            <Button type="button" variant="ghost" size="sm" className="group/details self-start">
              {t("users.moreDetails")}
              <ChevronDown
                data-icon="inline-end"
                className="transition-transform group-data-[state=open]/details:rotate-180"
              />
            </Button>
          </CollapsibleTrigger>
          <CollapsibleContent>
            <FieldGroup className="grid gap-7 md:grid-cols-2">
              <Field>
                <FieldLabel htmlFor={id("phone")}>{t("users.phoneNumber")}</FieldLabel>
                <Input
                  id={id("phone")}
                  dir="ltr"
                  placeholder="+966 50 000 0000"
                  value={person.phoneNumber}
                  onChange={(event) => onChange({ phoneNumber: event.target.value })}
                />
              </Field>
              <Field>
                <FieldLabel>{t("users.preferredLanguage")}</FieldLabel>
                <LanguageSelect
                  value={person.preferredLanguage ?? ""}
                  onChange={(preferredLanguage) => onChange({ preferredLanguage })}
                  className="w-full"
                />
                <AsEveryoneLanguage
                  chosen={Boolean(person.preferredLanguage)}
                  onReset={() => onChange({ preferredLanguage: undefined })}
                />
              </Field>
              <Field>
                <FieldLabel>{t("users.timeZone")}</FieldLabel>
                <TimeZoneSelect
                  value={person.timeZone}
                  onChange={(timeZone) => onChange({ timeZone })}
                />
              </Field>
              {roles ? (
                <Field>
                  <FieldLabel htmlFor={id("role")}>{t("users.bulkCreate.role")}</FieldLabel>
                  <SearchableSelect
                    id={id("role")}
                    value={person.roleId === undefined ? AS_EVERYONE : person.roleId || NO_ROLE}
                    onChange={(roleId) =>
                      onChange({ roleId: roleId === AS_EVERYONE ? undefined : roleId === NO_ROLE ? "" : (roleId ?? "") })
                    }
                    options={[
                      { id: AS_EVERYONE, label: t("users.bulkCreate.asEveryone") },
                      { id: NO_ROLE, label: t("users.initialRolePlaceholder") },
                      ...roles.map((role) => ({
                        id: role.id!,
                        label: role.applicationName
                          ? `${role.name} (${role.applicationName})`
                          : (role.name ?? ""),
                      })),
                    ]}
                    placeholder={t("users.initialRolePlaceholder")}
                  />
                </Field>
              ) : null}
              <Field className="md:col-span-2">
                <FieldLabel>{t("users.accountType")}</FieldLabel>
                <ToggleGroup
                  type="single"
                  spacing={0}
                  variant="outline"
                  aria-label={t("users.accountType")}
                  value={person.accountType ?? AS_EVERYONE}
                  onValueChange={(next) =>
                    next &&
                    onChange({
                      accountType: next === AS_EVERYONE ? undefined : (next as AccountTypeKey),
                    })
                  }
                >
                  <ToggleGroupItem value={AS_EVERYONE}>
                    {t("users.bulkCreate.asEveryone")}
                  </ToggleGroupItem>
                  {ACCOUNT_TYPES.map((type) => (
                    <ToggleGroupItem key={type} value={type}>
                      {t(`users.accountTypes.${type}`)}
                    </ToggleGroupItem>
                  ))}
                </ToggleGroup>
              </Field>
            </FieldGroup>
          </CollapsibleContent>
        </FieldGroup>
      </Collapsible>
    </fieldset>
  )
}

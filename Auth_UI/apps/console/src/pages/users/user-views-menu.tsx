import { zodResolver } from "@hookform/resolvers/zod"
import { Bookmark, ChevronDown } from "lucide-react"
import * as React from "react"
import { useForm } from "react-hook-form"
import { useTranslation } from "react-i18next"
import { toast } from "sonner"
import { z } from "zod"

import {
  getErrorCodes,
  getErrorMessage,
  getFieldErrors,
} from "@authsystem/api/errors"
import { Badge } from "@authsystem/ui/badge"
import { Button } from "@authsystem/ui/button"
import { ConfirmDialog } from "@authsystem/ui/common/confirm-dialog"
import { FormDialog } from "@authsystem/ui/common/form-dialog"
import { UnavailableMenuItem } from "@authsystem/ui/common/unavailable-menu-item"
import {
  DropdownMenu,
  DropdownMenuCheckboxItem,
  DropdownMenuContent,
  DropdownMenuGroup,
  DropdownMenuItem,
  DropdownMenuLabel,
  DropdownMenuPortal,
  DropdownMenuRadioGroup,
  DropdownMenuRadioItem,
  DropdownMenuSeparator,
  DropdownMenuSub,
  DropdownMenuSubContent,
  DropdownMenuSubTrigger,
  DropdownMenuTrigger,
} from "@authsystem/ui/dropdown-menu"
import {
  Field,
  FieldContent,
  FieldDescription,
  FieldLabel,
} from "@authsystem/ui/field"
import {
  FormControl,
  FormField,
  FormItem,
  FormLabel,
  FormMessage,
} from "@authsystem/ui/form"
import { Input } from "@authsystem/ui/input"
import { Switch } from "@authsystem/ui/switch"

import type { UserListView, UserListViews } from "./use-user-list-views"

/** The longest name the server takes (UserListView.MaxNameLength). */
const MAX_NAME_LENGTH = 80

/**
 * The saved views, in one button that names the one in force. It sits above the tabs' content,
 * since a view chooses the tab too.
 */
export function UserViewsMenu({ views }: { views: UserListViews }) {
  const { t } = useTranslation()
  /** The view whose name is being edited, or "new". */
  const [editing, setEditing] = React.useState<UserListView | "new" | null>(
    null
  )
  const [deleting, setDeleting] = React.useState<UserListView | null>(null)

  const { active, changed, query } = views
  const all = query.data ?? []

  return (
    <>
      <DropdownMenu>
        <DropdownMenuTrigger asChild>
          <Button variant="outline" className="max-w-full min-w-0">
            <Bookmark data-icon="inline-start" />
            {active ? (
              <>
                <span className="sr-only">{t("users.views.title")}: </span>
                <bdi className="truncate">{active.name}</bdi>
              </>
            ) : (
              t("users.views.title")
            )}
            {changed ? (
              <Badge variant="secondary">{t("users.views.changed")}</Badge>
            ) : null}
            <ChevronDown data-icon="inline-end" />
          </Button>
        </DropdownMenuTrigger>
        <DropdownMenuContent align="end" className="w-72">
          {/* Scrolls on its own, so many views never push what can be done with one out of sight. */}
          <div className="max-h-60 overflow-y-auto">
            {query.isError ? (
              <DropdownMenuGroup>
                <DropdownMenuLabel>
                  {t("users.views.loadFailed")}
                </DropdownMenuLabel>
                <DropdownMenuItem
                  onSelect={(event) => {
                    event.preventDefault()
                    void query.refetch()
                  }}
                >
                  {t("common.retry")}
                </DropdownMenuItem>
              </DropdownMenuGroup>
            ) : (
              <DropdownMenuRadioGroup value={active?.id ?? ""}>
                <DropdownMenuRadioItem
                  value=""
                  onSelect={() => views.show(null)}
                >
                  {t("users.views.none")}
                </DropdownMenuRadioItem>
              </DropdownMenuRadioGroup>
            )}
            <ViewGroup
              label={t("users.views.mine")}
              items={all.filter((view) => view.isMine)}
              views={views}
              onEdit={setEditing}
              onDelete={setDeleting}
            />
            <ViewGroup
              label={t("users.views.shared")}
              items={all.filter((view) => !view.isMine)}
              views={views}
              onEdit={setEditing}
              onDelete={setDeleting}
            />
          </div>
          <DropdownMenuSeparator />
          {active ? (
            <>
              <DropdownMenuGroup>
                {changed && active.isMine ? (
                  <DropdownMenuItem onSelect={() => views.saveChanges(active)}>
                    {t("users.views.saveChanges")}
                  </DropdownMenuItem>
                ) : null}
                {changed ? (
                  <DropdownMenuItem onSelect={() => views.show(active)}>
                    {t("users.views.discard")}
                  </DropdownMenuItem>
                ) : null}
                <DropdownMenuCheckboxItem
                  checked={views.opensOn === active.id}
                  onCheckedChange={(checked) =>
                    views.openOn.mutate(checked ? active : null, {
                      onSuccess: () =>
                        toast.success(
                          checked
                            ? t("users.views.opensOn", { name: active.name })
                            : t("users.views.opensOnNone")
                        ),
                    })
                  }
                >
                  {t("users.views.openOn")}
                </DropdownMenuCheckboxItem>
                <ManageItems
                  view={active}
                  views={views}
                  onEdit={setEditing}
                  onDelete={setDeleting}
                />
              </DropdownMenuGroup>
              <DropdownMenuSeparator />
            </>
          ) : null}
          <DropdownMenuGroup>
            <DropdownMenuItem onSelect={() => setEditing("new")}>
              {t("users.views.saveAs")}
            </DropdownMenuItem>
          </DropdownMenuGroup>
        </DropdownMenuContent>
      </DropdownMenu>

      {editing ? (
        <UserViewDialog
          view={editing === "new" ? undefined : editing}
          views={views}
          onClose={() => setEditing(null)}
        />
      ) : null}
      <ConfirmDialog
        open={Boolean(deleting)}
        onOpenChange={(open) => !open && setDeleting(null)}
        title={t("users.views.deleteTitle")}
        description={t(
          deleting?.isShared
            ? "users.views.deleteSharedBody"
            : "users.views.deleteBody",
          { name: deleting?.name }
        )}
        confirmLabel={t("common.delete")}
        destructive
        loading={views.remove.isPending}
        onConfirm={() =>
          deleting &&
          views.remove.mutate(deleting, { onSettled: () => setDeleting(null) })
        }
      />
    </>
  )
}

type Manage = {
  onEdit: (view: UserListView) => void
  onDelete: (view: UserListView) => void
}

function ManageItems({
  view,
  views,
  onEdit,
  onDelete,
}: Manage & { view: UserListView; views: UserListViews }) {
  const { t } = useTranslation()
  return (
    <>
      {view.isMine ? (
        <DropdownMenuItem onSelect={() => onEdit(view)}>
          {t("users.views.edit")}
        </DropdownMenuItem>
      ) : null}
      {views.canDelete(view) ? (
        <DropdownMenuItem variant="destructive" onSelect={() => onDelete(view)}>
          {t("users.views.delete")}
        </DropdownMenuItem>
      ) : null}
    </>
  )
}

function ViewGroup({
  label,
  items,
  views,
  ...manage
}: Manage & {
  label: string
  items: UserListView[]
  views: UserListViews
}) {
  const { t } = useTranslation()
  const labelId = React.useId()
  if (items.length === 0) return null

  /** Who sees one of the reader's own; who saved one of the others. */
  const detail = (view: UserListView) => {
    if (view.isMine) return view.isShared ? t("users.views.withAll") : null
    return view.ownerName
      ? t("users.views.by", { name: view.ownerName })
      : t("users.views.byDeleted")
  }

  return (
    <>
      <DropdownMenuSeparator />
      <DropdownMenuRadioGroup
        value={views.active?.id ?? ""}
        aria-labelledby={labelId}
      >
        <DropdownMenuLabel id={labelId}>{label}</DropdownMenuLabel>
        {items.map((view) =>
          views.canOpen(view) ? (
            <DropdownMenuRadioItem
              key={view.id}
              value={view.id}
              onSelect={() => views.show(view)}
            >
              <span className="flex min-w-0 flex-col items-start">
                <bdi className="max-w-full truncate">{view.name}</bdi>
                {detail(view) ? (
                  <span className="max-w-full truncate text-xs text-muted-foreground">
                    {detail(view)}
                  </span>
                ) : null}
              </span>
            </DropdownMenuRadioItem>
          ) : views.canDelete(view) ? (
            // It cannot be opened, and can still be deleted: without this it would stay for good.
            <DropdownMenuSub key={view.id}>
              <DropdownMenuSubTrigger>
                <span className="flex min-w-0 flex-col items-start">
                  <bdi className="max-w-full truncate">{view.name}</bdi>
                  <span className="text-xs text-muted-foreground">
                    {t("users.views.unavailable")}
                  </span>
                </span>
              </DropdownMenuSubTrigger>
              <DropdownMenuPortal>
                <DropdownMenuSubContent>
                  <DropdownMenuGroup>
                    <ManageItems view={view} views={views} {...manage} />
                  </DropdownMenuGroup>
                </DropdownMenuSubContent>
              </DropdownMenuPortal>
            </DropdownMenuSub>
          ) : (
            <UnavailableMenuItem
              key={view.id}
              reason={t("users.views.unavailable")}
            >
              <bdi className="truncate">{view.name}</bdi>
            </UnavailableMenuItem>
          )
        )}
      </DropdownMenuRadioGroup>
    </>
  )
}

function UserViewDialog({
  view,
  views,
  onClose,
}: {
  /** The view to edit; none to save the list as it is now. */
  view?: UserListView
  views: UserListViews
  onClose: () => void
}) {
  const { t } = useTranslation()
  const schema = z.object({
    name: z.string().trim().min(1, t("validation.required")),
    isShared: z.boolean(),
  })
  type Values = z.infer<typeof schema>
  const form = useForm<Values>({
    resolver: zodResolver(schema),
    defaultValues: {
      name: view?.name ?? "",
      isShared: view?.isShared ?? false,
    },
  })

  const save = (values: Values) =>
    views.save.mutate(view ? { view, changes: values } : { created: values }, {
      onSuccess: onClose,
      onError: (error) => {
        const refused =
          getFieldErrors(error).name ??
          (getErrorCodes(error).includes("UserListView.NameTaken")
            ? getErrorMessage(error)
            : undefined)
        if (!refused) {
          toast.error(getErrorMessage(error))
          return
        }
        form.setError("name", { type: "server", message: refused })
        form.setFocus("name")
      },
    })

  return (
    <FormDialog
      open
      onOpenChange={(open) => !open && onClose()}
      form={form}
      title={t(view ? "users.views.editTitle" : "users.views.createTitle")}
      description={view ? undefined : t("users.views.createHint")}
      formId="user-view-form"
      onSubmit={save}
      submitLabel={t("common.save")}
      pending={views.save.isPending}
    >
      <FormField
        control={form.control}
        name="name"
        render={({ field }) => (
          <FormItem>
            <FormLabel>{t("common.name")}</FormLabel>
            <FormControl>
              <Input
                maxLength={MAX_NAME_LENGTH}
                autoComplete="off"
                {...field}
              />
            </FormControl>
            <FormMessage />
          </FormItem>
        )}
      />
      <FormField
        control={form.control}
        name="isShared"
        render={({ field }) => (
          <Field orientation="horizontal">
            <FieldContent>
              <FieldLabel htmlFor="share-view">
                {t("users.views.share")}
              </FieldLabel>
              <FieldDescription id="share-view-hint">
                {t("users.views.shareHint")}
              </FieldDescription>
            </FieldContent>
            <Switch
              id="share-view"
              aria-describedby="share-view-hint"
              checked={field.value}
              onCheckedChange={field.onChange}
            />
          </Field>
        )}
      />
    </FormDialog>
  )
}

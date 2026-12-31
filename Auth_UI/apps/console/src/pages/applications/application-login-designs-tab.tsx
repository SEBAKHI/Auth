import { useMutation, useQueryClient } from "@tanstack/react-query"
import * as React from "react"
import { useTranslation } from "react-i18next"
import { toast } from "sonner"

import { api } from "@authsystem/api/client"
import { getErrorMessage } from "@authsystem/api/errors"
import type { Schemas } from "@authsystem/api/types"
import { Field, FieldContent, FieldDescription, FieldLabel } from "@authsystem/ui/field"
import { Switch } from "@authsystem/ui/switch"

import { LoginDesignsManager } from "@/components/login-designs/login-designs-manager"

type ApplicationDto = Schemas["ApplicationDto"]
type LoginPanel = { shown: boolean; platformLogoShown: boolean }

/**
 * The application's "Templates" tab: the designs of the panel half of its sign-in pages,
 * listed like email templates; each opens on its own page. Loaded when the tab is first
 * opened.
 *
 * Above the list, as on the platform's own tab, the switch that shows or hides the panel on
 * this application's pages; hidden, a second one decides the platform's logo, which a design
 * decides otherwise. Each is saved on the click, and alone: the other's value here may be older
 * than what another administrator saved since.
 */
export default function ApplicationLoginDesignsTab({
  application,
  canUpdate,
}: {
  application: ApplicationDto
  canUpdate: boolean
}) {
  const { t } = useTranslation()
  const queryClient = useQueryClient()
  const appId = String(application.id)
  const scope = React.useMemo(
    // The tab mounts only once the application is loaded, so its id is known.
    () => ({ kind: "application" as const, applicationId: appId }),
    [appId]
  )
  const stored: LoginPanel = {
    shown: application.loginPanelShown !== false,
    platformLogoShown: application.loginPlatformLogoShown !== false,
  }

  const save = useMutation({
    mutationFn: async (body: Partial<LoginPanel>) => {
      const { data, error } = await api.PUT("/api/v1/Applications/{id}/login-panel", {
        params: { path: { id: appId } },
        body,
      })
      if (error) throw error
      return data
    },
    onSuccess: (data) => {
      // The page's read of the application, at once, as the appearance's save does.
      queryClient.setQueryData<ApplicationDto>(["applications", appId], (old) =>
        old
          ? {
              ...old,
              loginPanelShown: data?.loginPanelShown ?? true,
              loginPlatformLogoShown: data?.loginPlatformLogoShown ?? true,
            }
          : old
      )
      void queryClient.invalidateQueries({ queryKey: ["applications"] })
      toast.success(t("applications.updated"))
    },
    onError: (error) => toast.error(getErrorMessage(error)),
  })
  const panel = save.isPending ? { ...stored, ...save.variables } : stored
  const locked = !canUpdate || save.isPending

  return (
    <div className="flex flex-col gap-4">
      <p className="text-sm text-muted-foreground">{t("loginDesigns.appDescription")}</p>
      <Field orientation="horizontal">
        <FieldContent>
          <FieldLabel htmlFor="app-login-panel-shown">{t("loginDesigns.panelShown")}</FieldLabel>
          <FieldDescription>{t("loginDesigns.appPanelShownHint")}</FieldDescription>
        </FieldContent>
        <Switch
          id="app-login-panel-shown"
          checked={panel.shown}
          disabled={locked}
          onCheckedChange={(shown) => save.mutate({ shown })}
        />
      </Field>
      {panel.shown ? null : (
        <Field orientation="horizontal">
          <FieldContent>
            <FieldLabel htmlFor="app-login-platform-logo-shown">
              {t("loginDesigns.showPlatformLogo")}
            </FieldLabel>
            <FieldDescription>{t("loginDesigns.noPanelPlatformLogoHint")}</FieldDescription>
          </FieldContent>
          <Switch
            id="app-login-platform-logo-shown"
            checked={panel.platformLogoShown}
            disabled={locked}
            onCheckedChange={(platformLogoShown) => save.mutate({ platformLogoShown })}
          />
        </Field>
      )}
      <LoginDesignsManager
        scope={scope}
        canManage={canUpdate}
        tableId="app-login-designs"
        urlNamespace="designs"
        hidesPanel={!stored.shown}
      />
    </div>
  )
}

import { rememberPanellessApplication } from "@authsystem/ui/panelless-applications"

import { themeScopeFor } from "./theme-scope"

// The server's word that the application this page is for hides the panel of its sign-in
// pages (LoginPanelQuery.cs), kept as a visit that saw it would have kept it: a first visit
// then draws one column from its first frame, as a return visit does. The application's
// answer still decides when it comes.
//
// A module of its own, imported by main.tsx beside capture-entry-hints: before the router,
// which may rewrite the address, and before the first render. The word stays in the address:
// the kept flow is recognised by a digest of the query (flow-hints.ts, boot-theme.ts).
const word = new URLSearchParams(window.location.search).get("login_panel")
const clientId = themeScopeFor(window.location)

if (clientId && (word === "hidden" || word === "hidden_no_logo")) {
  rememberPanellessApplication({ clientId, platformLogoShown: word === "hidden" })
}

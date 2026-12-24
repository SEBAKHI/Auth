import * as React from "react"
import { useLocation, useNavigate } from "react-router-dom"

/**
 * The token of an emailed link (an invitation, a password reset), taken out of
 * the page's address as soon as the page has read it.
 *
 * The link carries it after `#`, the part of an address a browser sends to no
 * server and in no Referer; `?token=` is the form of the links already in
 * mailboxes. The address is what people copy, what the browser's history keeps
 * and what scripts on a page report as a matter of course, so the token moves to
 * the state of this history entry, where a refresh and Back still find it. That
 * is no barrier against a script on the page that looks for the token.
 *
 * It follows the router's location, not the first render: two links to the same
 * page differ only after `#`, and for that a browser does not load the page
 * again, so a second link opened in this tab arrives as a change of location.
 *
 * Empty when the page was opened without a token.
 */
export function useLinkToken(): string {
  const location = useLocation()
  const navigate = useNavigate()

  const inAddress =
    new URLSearchParams(location.hash.slice(1)).get("token") ||
    new URLSearchParams(location.search).get("token") ||
    ""
  const kept = (location.state as { linkToken?: unknown } | null)?.linkToken

  React.useEffect(() => {
    if (!inAddress) return
    navigate(location.pathname, {
      replace: true,
      state: { linkToken: inAddress },
    })
  }, [inAddress, location.pathname, navigate])

  return inAddress || (typeof kept === "string" ? kept : "")
}

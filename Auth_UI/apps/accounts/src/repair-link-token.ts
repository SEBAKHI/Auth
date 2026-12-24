// Some mail systems rewrite the links they deliver, and hand the browser `%23`
// where an invitation's or a reset link had `#`, some `%3D` for its `=` as well.
// The address then names no page here, so both are put back, and nothing else is
// touched.
//
// A module of its own, imported by main.tsx before the app: the router reads the
// address when its module is evaluated.
const mangled =
  /^(\/(?:accept-invitation|reset-password))%23token(?:=|%3[Dd])(.+)$/.exec(
    window.location.pathname
  )
if (mangled) {
  window.history.replaceState(
    window.history.state,
    "",
    `${mangled[1]}${window.location.search}#token=${mangled[2]}`
  )
}

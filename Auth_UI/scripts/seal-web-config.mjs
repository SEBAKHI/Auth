// Runs after `vite build`, from the application directory. Two jobs, in order:
//
//   GATE - refuse to finish a build whose API origin is still the committed
//          placeholder, so an unconfigured artifact never becomes deployable.
//   SEAL - write the effective origin into dist/web.config's CSP, so the policy
//          cannot drift from the origin baked into the JavaScript bundle.
//
// Why this exists: VITE_API_BASE_URL is baked in at build time and the CSP lives
// in a separate static file. Nothing but a comment used to ask the two to agree,
// and on 2026-08-29 they did not: a build carrying the placeholder reached
// production and every API call failed. Prose asking for a step is not a step.
//
// Tests that genuinely do not need a real origin (the Playwright suites mock the
// API by pathname) opt out explicitly with `pnpm build:test`, which passes
// --allow-placeholder. The exception is named in package.json where a reader
// sees it, rather than hidden in an environment variable.
//
// --dist <dir> (default "dist") names the output folder, relative to the
// application. Only the browser harness passes it (dist-harness, through
// scripts/build-harness.mjs), so a test build never touches the deployable dist.
// Without the flag nothing changes.
//
// The post-conditions (card S02) also hold the CSP's style-src to what ships:
// every CSP header names the API origin where it must; a <location> that allows
// its script by hash matches the built file; every inline style text the CSP
// allows by hash is in the bundle; and the bundle has no <style> site that
// csp/bundle-style-sites.json does not count.
//
// SITE - the accounts app's web.config lets pages on the IAM site itself and on its
//        subdomains frame the account bar (<location path="embed">, frame-ancestors
//        https://example.com https://*.example.com). The seal writes VITE_IAM_SITE
//        into that pair, and refuses a value broader than one registrable domain - a
//        bare "*" or a public suffix such as co.uk or github.io would let any site on
//        the internet frame it - or one that holds neither the API nor the accounts
//        app.
//
// EMAIL IMAGES - the console's email preview (<location path="email-preview.html">)
//        shows pictures from the API only. An installation whose emails take pictures
//        from another host of its own names it in VITE_EMAIL_IMAGE_ORIGINS; the seal
//        adds it to that one policy's img-src, refuses anything that is not a plain
//        https origin, and then requires that the policy names no other host.

import { createHash } from "node:crypto"
import { existsSync, readFileSync, readdirSync, writeFileSync } from "node:fs"
import { join } from "node:path"
import { parse as parseDomain } from "tldts"
import { loadEnv } from "vite"

/** The origin committed to .env.production and public/web.config. RFC 2606 reserves
 *  example.com for documentation, so it resolves nowhere and cannot silently "work". */
const PLACEHOLDER_ORIGIN = "https://auth.example.com"

/** The frame-ancestors sources web.config commits for the account bar (<location path="embed">):
 *  the site itself, then its subdomains. Matched as the pair only, so no other "example.com"
 *  in the file (the API placeholder above among them) is touched. */
const FRAME_ANCESTORS_COMMITTED = "https://example.com https://*.example.com"

/** The page with the console's email preview, and the <location path> of its own policy. */
const EMAIL_PREVIEW = "email-preview.html"

/** The account bar's frame-ancestors for `site`, as the seal writes it and then requires it. */
const barAncestorsFor = (site) => `https://${site} https://*.${site}`

const allowPlaceholder = process.argv.includes("--allow-placeholder")
const distFlag = process.argv.indexOf("--dist")
const distName = distFlag === -1 ? "dist" : process.argv[distFlag + 1]
const appDir = process.cwd()
const appName = appDir.split(/[\\/]/).pop()
// One plain folder name inside the application, nothing else: "--dist=x" would
// otherwise be ignored silently, and "../x" would seal outside the app.
if (
  process.argv.some((arg) => arg.startsWith("--dist=")) ||
  !distName ||
  !/^[A-Za-z0-9._-]+$/.test(distName) ||
  distName.includes("..")
) {
  console.error(
    `\nseal-web-config [${appName}] BUILD REFUSED: --dist needs one folder name inside the app, as "--dist <name>"\n`,
  )
  process.exit(1)
}
const distDir = join(appDir, distName)
const webConfigPath = join(distDir, "web.config")

function refuse(headline, detail) {
  console.error(`\nseal-web-config [${appName}] BUILD REFUSED: ${headline}\n`)
  console.error(detail.trim())
  console.error("")
  process.exit(1)
}

const configuredOrigin = `  Set your own origin in a file git does not track:

    ${join(appDir, ".env.production.local")}
      VITE_API_BASE_URL=https://auth.yourdomain.com
      VITE_ACCOUNTS_URL=https://accounts.yourdomain.com

  Vite loads .env.production.local after .env.production, so it wins and the
  committed placeholder stays intact for anyone who forks this repository.

  A build that does not need a reachable API (the Playwright suites mock it)
  should run: pnpm build:test`

// ---------------------------------------------------------------- GATE

const env = loadEnv("production", appDir, "VITE_")
const raw = (env.VITE_API_BASE_URL ?? "").trim()

if (!raw) {
  refuse("VITE_API_BASE_URL is not set", configuredOrigin)
}

let origin
try {
  origin = new URL(raw).origin
} catch {
  refuse(
    `VITE_API_BASE_URL is not an absolute URL: ${raw}`,
    `  An empty or relative value makes new URL() throw inside the API client, which
  swallows it and treats the sign-in request as an authenticated one.\n\n${configuredOrigin}`,
  )
}

if (origin === PLACEHOLDER_ORIGIN && !allowPlaceholder) {
  refuse(
    `VITE_API_BASE_URL is still the placeholder ${PLACEHOLDER_ORIGIN}`,
    configuredOrigin,
  )
}

// ---------------------------------------------------------------- SEAL

if (!existsSync(webConfigPath)) {
  refuse(
    `${distName}/web.config is missing`,
    `  public/web.config is copied into ${distName} by Vite's publicDir. Without it IIS
  serves no CSP and no SPA fallback, so every deep link 404s.`,
  )
}

const withOrigin = readFileSync(webConfigPath, "utf8").split(PLACEHOLDER_ORIGIN).join(origin)

// ---------------------------------------------------------------- SITE

const withoutComments = (xml) => xml.replace(/<!--[\s\S]*?-->/g, (comment) => " ".repeat(comment.length))
// By the web.config's own <location> (whatever else the element carries) or by the built
// frames: either one alone engages every check below, so neither a respelt element nor a
// removed one ships the bar's pages unchecked.
const hasAccountBar =
  /<location\s+path="embed"[\s>]/.test(withoutComments(withOrigin)) ||
  existsSync(join(distDir, "embed", "v1", "bar.html"))

/**
 * Why `site` cannot be the IAM site the account bar is framed under, or null. One
 * registrable domain at most (a subdomain of one is narrower, and allowed), written as
 * a bare host name, holding every host in `hosts`.
 */
function iamSiteProblem(site, hosts) {
  if (!site) return "VITE_IAM_SITE is not set"
  const label = "[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?"
  if (site.length > 253 || !new RegExp(`^${label}(?:\\.${label})+$`).test(site)) {
    return `VITE_IAM_SITE must be a host name such as example.com (no scheme, port, path or "*"), found "${site}"`
  }
  // Private suffixes count as public ones: anyone can own a subdomain of github.io.
  const parsed = parseDomain(site, { allowPrivateDomains: true })
  if (parsed.isIp || !parsed.domain) {
    return `VITE_IAM_SITE "${site}" is a public suffix: every site under it could frame the account bar`
  }
  const outside = hosts.filter((host) => host !== site && !host.endsWith(`.${site}`))
  if (outside.length) {
    return `VITE_IAM_SITE "${site}" does not hold ${outside.join(" and ")}: the bar's frames and the API it reads must be on the IAM site`
  }
  return null
}

let iamSite = null
let sealed = withOrigin
if (hasAccountBar) {
  iamSite = (env.VITE_IAM_SITE ?? "").trim().toLowerCase()
  const hosts = [new URL(origin).hostname]
  try {
    if (env.VITE_ACCOUNTS_URL) hosts.push(new URL(env.VITE_ACCOUNTS_URL.trim()).hostname)
  } catch {
    refuse(`VITE_ACCOUNTS_URL is not an absolute URL: ${env.VITE_ACCOUNTS_URL}`, configuredOrigin)
  }
  const problem = iamSiteProblem(iamSite, hosts)
  if (problem) {
    refuse(
      problem,
      `  web.config lets pages on https://<VITE_IAM_SITE> and https://*.<VITE_IAM_SITE>
  frame the account bar (<location path="embed">). Set it beside VITE_API_BASE_URL:

    ${join(appDir, ".env.production.local")}
      VITE_IAM_SITE=yourdomain.com`
    )
  }
  sealed = withOrigin.split(FRAME_ANCESTORS_COMMITTED).join(barAncestorsFor(iamSite))
}

// -------------------------------------------------------- EMAIL IMAGES

/** An https scheme, a host and perhaps a port, and nothing else. new URL() alone would let
 *  "*", quotes and ";" through in the host name, and a policy gives each of them a meaning. */
const isHttpsOrigin = (text) =>
  /^https:\/\/[a-z0-9-]+(?:\.[a-z0-9-]+)*(?::\d+)?$/.test(text) && URL.canParse(text) && new URL(text).origin === text

// Only an app that ships the preview reads the setting: one shell may build both apps.
const emailImageOrigins = existsSync(join(distDir, EMAIL_PREVIEW))
  ? (env.VITE_EMAIL_IMAGE_ORIGINS ?? "").toLowerCase().split(/[\s,]+/).filter(Boolean)
  : []
if (emailImageOrigins.length > 0) {
  const wrong = emailImageOrigins.find((entry) => !isHttpsOrigin(entry))
  if (wrong !== undefined) {
    refuse(
      `VITE_EMAIL_IMAGE_ORIGINS must list https origins such as https://images.example.com (no "*", path, query, user name, quote or ";"), found "${wrong}"`,
      `  Each entry lets the console's email preview show pictures from that one host, so it names
  the host in full. Separate two with a space or a comma, and leave the setting empty if every
  picture comes from the API:

    ${join(appDir, ".env.production.local")}
      VITE_EMAIL_IMAGE_ORIGINS=https://images.yourdomain.com`
    )
  }
  const previewPolicies = cspHeaders(sealed).filter((header) => header.location === EMAIL_PREVIEW)
  if (previewPolicies.length === 0) {
    refuse(
      `<location path="${EMAIL_PREVIEW}"> has no Content-Security-Policy of its own`,
      "  VITE_EMAIL_IMAGE_ORIGINS is added to that policy and to no other, so it would change nothing."
    )
  }
  // By position, so that no other policy and no comment is touched; the last one first, so
  // that a change does not move the ones before it.
  for (const { policy, start } of previewPolicies.reverse()) {
    const at = sealed.indexOf(policy, start)
    const widened = policy.replace(/(?:^|;)\s*img-src\s[^;]*/, (images) => `${images.trimEnd()} ${emailImageOrigins.join(" ")}`)
    sealed = sealed.slice(0, at) + widened + sealed.slice(at + policy.length)
  }
}
writeFileSync(webConfigPath, sealed, "utf8")

// ------------------------------------------------- POST-CONDITIONS
//
// Every CSP header is checked, not only the first (card S02): the site-wide one
// (and a Report-Only header, should one be added) outside any <location>, and
// each <location>'s own (console's /email-preview.html). A header inside a
// <location> applies to that path only.

/** Every CSP and CSP-Report-Only header, with the <location path> it sits in (null: site-wide)
 *  and where its element starts in the file. */
function cspHeaders(xml) {
  // Comments blanked (same length, so positions hold): a commented-out <add> is not a header.
  const text = xml.replace(/<!--[\s\S]*?-->/g, (comment) => " ".repeat(comment.length))
  // Any other attribute on the element (inheritInChildApplications...) still makes it a
  // <location>: read as site-wide, its policy would escape every per-path rule below.
  const locations = [...text.matchAll(/<location\s+path="([^"]*)"[^>]*>([\s\S]*?)<\/location>/g)].map(
    (match) => ({ path: match[1], start: match.index, end: match.index + match[0].length }),
  )
  const attribute = (attributes, name) => new RegExp(`\\b${name}="([^"]*)"`).exec(attributes)?.[1]
  return [...text.matchAll(/<add\b([^>]*)>/g)]
    .map((match) => ({ match, name: attribute(match[1], "name"), policy: attribute(match[1], "value") }))
    .filter(({ name }) => name === "Content-Security-Policy" || name === "Content-Security-Policy-Report-Only")
    .map(({ match, name, policy }) => ({
      name,
      start: match.index,
      policy: policy ?? "",
      location: locations.find((range) => match.index > range.start && match.index < range.end)?.path ?? null,
    }))
}

/** A directive's sources, split on whitespace; null when the policy lacks it. */
function sourcesOf(policy, directive) {
  const value = new RegExp(`(?:^|;)\\s*${directive}(?:\\s+([^;]*))?(?:;|$)`).exec(policy)
  return value ? (value[1] ?? "").trim().split(/\s+/).filter(Boolean) : null
}

const headers = cspHeaders(sealed)
if (!headers.some((header) => header.name === "Content-Security-Policy" && header.location === null)) {
  refuse(
    `no Content-Security-Policy header found in ${distName}/web.config`,
    "  The seal cannot verify a policy it cannot parse.",
  )
}

// Stage B of card S02: the site-wide policy allows inline styles by hash only.
// 'unsafe-inline' or 'unsafe-hashes' in its style-src, or a style-src-elem or
// style-src-attr beside it (which would replace style-src for elements or
// attributes), undoes that on every page. A <location>'s own policy (the email
// preview, the sign-in page design frame) keeps its own rules.
for (const header of headers.filter((candidate) => candidate.location === null)) {
  const policy = header.policy.toLowerCase()
  const loose = (sourcesOf(policy, "style-src") ?? []).filter(
    (source) => source === "'unsafe-inline'" || source === "'unsafe-hashes'"
  )
  const split = ["style-src-elem", "style-src-attr"].filter((name) => sourcesOf(policy, name) !== null)
  if (loose.length > 0 || split.length > 0) {
    refuse(
      `the site-wide ${header.name} loosens style-src: ${[...loose, ...split].join(", ")}`,
      `  Card S02 stage B allows inline styles by hash only (csp/inline-styles.json). A third-party
  style gets a page and a policy of its own, never 'unsafe-inline'. If a page broke after a
  deployment, roll back by re-uploading the previous dist in full (assets, html, web.config last).`
    )
  }
}

for (const header of headers) {
  // A site-wide policy needs the API for fetch, images and the platform's fonts
  // (Platform settings > Fonts). A <location>'s own policy (the email preview, the
  // sign-in page design frame) fetches nothing, so only img-src names it there - by
  // origin, or, in the design frame, which shows images from any site (owner
  // decision Q9), by the scheme that covers it - and, in the design frame, font-src
  // by origin: the frame registers the platform's fonts itself. Emails use no
  // platform font (owner decision D7), so the email preview's does not.
  const required =
    header.location === null
      ? ["connect-src", "img-src", "font-src"]
      : header.location === "login-design-frame.html"
        ? ["img-src", "font-src"]
        : header.location === "embed"
          ? ["connect-src", "img-src", "font-src"]
          : ["img-src"]
  for (const directive of required) {
    const sources = sourcesOf(header.policy, directive) ?? []
    const covered =
      sources.includes(origin) ||
      (header.location !== null && header.location !== "embed" && sources.includes(`${new URL(origin).protocol}`))
    if (!covered) {
      const where = header.location === null ? "" : ` for ${header.location}`
      refuse(
        `${directive} of ${header.name}${where} does not allow ${origin}`,
        `  The browser would block the API there. Directive as sealed:\n    ${directive} ${sources.join(" ")}`,
      )
    }
  }
}

// The email preview's pictures (EMAIL IMAGES above) come from the API and the hosts the setting
// names. A host typed into web.config, or left there by an earlier seal, stops the build.
const previewImages = ["'self'", "data:", origin, ...emailImageOrigins]
for (const header of headers.filter((candidate) => candidate.location === EMAIL_PREVIEW)) {
  const unnamed = (sourcesOf(header.policy, "img-src") ?? []).filter((source) => !previewImages.includes(source))
  if (unnamed.length > 0) {
    refuse(
      `img-src of ${header.name} for ${EMAIL_PREVIEW} allows ${unnamed.join(" ")}, which VITE_EMAIL_IMAGE_ORIGINS does not name`,
      `  If public/web.config names it, take it out and name it in the setting, which is the only place for it:

    ${join(appDir, ".env.production.local")}
      VITE_EMAIL_IMAGE_ORIGINS=https://images.yourdomain.com

  If not, it is left from an earlier seal: run the whole build (pnpm build), which writes
  ${distName}/web.config anew.`
    )
  }
}

const assetsDir = join(distDir, "assets")
const bundle = existsSync(assetsDir)
  ? readdirSync(assetsDir)
      .filter((file) => file.endsWith(".js"))
      .map((file) => ({ file, text: readFileSync(join(assetsDir, file), "utf8") }))
  : []

// Proves the origin actually reached the bundle, not just the policy. Catches the
// case where .env.production.local exists but Vite never loaded it.
if (!bundle.some(({ text }) => text.includes(origin))) {
  refuse(
    `${origin} is not present in any ${distName}/assets/*.js`,
    `  The CSP allows it but no code calls it, so the environment did not reach the
  build. Rebuild after confirming .env.production.local sits beside package.json.`,
  )
}

// The account bar (SITE above): its frames are this app's own pages, so their
// script-src is 'self' and nothing more; they may be framed by the IAM site itself
// and its subdomains and by nothing else; every other page refuses framing; and no path
// under /embed falls back to the SPA, which would serve the whole app under the
// bar's frame policy.
if (hasAccountBar) {
  for (const header of headers.filter((candidate) => candidate.location === null)) {
    if ((sourcesOf(header.policy, "frame-ancestors") ?? []).join(" ") !== "'none'" &&
        header.name === "Content-Security-Policy") {
      refuse(
        "the site-wide Content-Security-Policy must keep frame-ancestors 'none'",
        '  Only /embed may be framed (<location path="embed">); every other page of this app refuses it.'
      )
    }
  }
  const embedPolicies = headers.filter((candidate) => candidate.location === "embed")
  if (!embedPolicies.some((header) => header.name === "Content-Security-Policy")) {
    refuse("<location path=\"embed\"> has no Content-Security-Policy of its own", "  The bar's frames would get the site policy, which refuses framing.")
  }
  for (const header of embedPolicies) {
    const scripts = (sourcesOf(header.policy, "script-src") ?? []).join(" ")
    const ancestors = (sourcesOf(header.policy, "frame-ancestors") ?? []).join(" ")
    if (scripts !== "'self'") {
      refuse(
        `script-src of ${header.name} for embed must be 'self' alone, found "${scripts}"`,
        "  The bar's frames run this app's bundle and nothing else."
      )
    }
    if (ancestors !== barAncestorsFor(iamSite)) {
      refuse(
        `frame-ancestors of ${header.name} for embed must be ${barAncestorsFor(iamSite)} alone, found "${ancestors}"`,
        `  Only the IAM site itself and its subdomains, over https, may frame the account bar.
  web.config commits the pair as "${FRAME_ANCESTORS_COMMITTED}"; the seal writes the site into it.`
      )
    }
  }
  if (!/<rule\s+name="Embed Unknown Path"/.test(withoutComments(sealed))) {
    refuse(
      'the "Embed Unknown Path" rewrite rule is missing from web.config',
      "  Without it the SPA fallback serves the whole app at /embed/anything, under the bar's frame policy."
    )
  }
}

// Framing, everywhere: no policy outside the account bar's may let another site frame a
// page of this app. 'none' (the site) and 'self' (the sign-in page design frame) only.
for (const header of headers.filter((candidate) => candidate.location !== "embed")) {
  const ancestors = sourcesOf(header.policy, "frame-ancestors")
  if (ancestors && !ancestors.every((source) => source === "'none'" || source === "'self'")) {
    refuse(
      `frame-ancestors of ${header.name}${header.location ? ` for ${header.location}` : ""} allows "${ancestors.join(" ")}"`,
      "  Only <location path=\"embed\"> (the account bar) may be framed by another site."
    )
  }
}

// Each <location> policy that allows scripts by hash allows exactly the inline
// scripts of the file it serves - recomputed here from the built file, so a
// checkout that rewrote its line endings cannot ship a hash that matches nothing.
// The account bar's (embed) is held above instead: it runs the bundle, not an inline script.
for (const header of headers.filter((candidate) => candidate.location !== null && candidate.location !== "embed")) {
  const scriptSources = sourcesOf(header.policy, "script-src") ?? []
  // A path-specific policy exists to be narrower, and the only one today frames
  // untrusted HTML (the email preview). Its script-src must name its own
  // scripts by hash and nothing else: 'self', a scheme, a host, 'unsafe-*', or
  // no script-src at all (default-src would then decide) is refused.
  const isHash = (source) => /^'sha256-[A-Za-z0-9+/]+={0,2}'$/.test(source)
  if (!scriptSources.length || !scriptSources.every(isHash)) {
    refuse(
      `script-src of ${header.name} for ${header.location} must be one or more 'sha256-…' sources only, found "${scriptSources.join(" ")}"`,
      "  That document is framed to show untrusted HTML; only its own script, by hash, may run.",
    )
  }
  const allowed = scriptSources
  const file = join(distDir, ...header.location.split("/"))
  if (!existsSync(file)) {
    refuse(
      `${distName}/${header.location} is missing`,
      `  web.config gives it a policy that allows its script by hash, but the build has no such file.`,
    )
  }
  const shipped = [...readFileSync(file, "utf8").matchAll(/<script>([\s\S]*?)<\/script>/g)].map(
    (match) => `'sha256-${createHash("sha256").update(match[1], "utf8").digest("base64")}'`,
  )
  if (shipped.length !== allowed.length || shipped.some((hash) => !allowed.includes(hash))) {
    refuse(
      `the script-src hash for ${header.location} does not match the file`,
      `  ${header.location} as built carries ${shipped.join(" ") || "no inline script"};
  web.config allows ${allowed.join(" ")}. Recompute the hash from public/${header.location}
  (LF line endings, .gitattributes) and update web.config.`,
    )
  }
}

// Inline styles (card S02). The style-src hashes stand for texts the libraries
// inject; each text must really be in the bundle, or the hash allows something
// that never ships while the real text goes unlisted.
const inventoryPath = join(appDir, "csp", "inline-styles.json")
if (!existsSync(inventoryPath)) {
  refuse(
    "csp/inline-styles.json is missing",
    "  It lists the inline <style> texts the bundle injects. Run pnpm csp:collect.",
  )
}
const inventory = JSON.parse(readFileSync(inventoryPath, "utf8"))
for (const style of inventory.styles) {
  if (!style.text) continue
  const forms = [style.text, JSON.stringify(style.text).slice(1, -1)]
  if (!bundle.some(({ text }) => forms.some((form) => text.includes(form)))) {
    refuse(
      `an inline style from csp/inline-styles.json (${style.sources.join(", ")}) is not in the bundle`,
      `  The CSP allows ${style.hash} for it, but no ${distName}/assets/*.js contains its text.
  A library changed, or the source list for this app is wrong. Run pnpm csp:collect.`,
    )
  }
}

// And nothing else creates a <style>: every place the bundle can make one is
// counted, and the count is pinned. A new library or component that injects
// styles changes it, and the build stops until someone decides how that style
// is allowed (a hash, or an adopted stylesheet). Counted: document's and
// React's createElement("style", …), and JSX <style> in any form (jsx, jsxs,
// jsxDEV), whatever its props. Not counted - a tripwire, not a proof: markup
// strings written through innerHTML, and a site removed in the same build that
// adds another. The browser harness (s02-csp-styles.spec.ts) covers those.
const STYLE_SITE = [
  /\bcreateElement\(\s*(["'`])style\1\s*[,)]/g,
  /\bjsx(?:s|DEV)?\)?\(\s*(["'`])style\1\s*,/g,
]
const sites = bundle
  .map(({ file, text }) => ({ file, count: STYLE_SITE.reduce((sum, pattern) => sum + (text.match(pattern)?.length ?? 0), 0) }))
  .filter((entry) => entry.count > 0)
const total = sites.reduce((sum, entry) => sum + entry.count, 0)
const sitesPath = join(appDir, "csp", "bundle-style-sites.json")
const pinned = existsSync(sitesPath) ? JSON.parse(readFileSync(sitesPath, "utf8")) : null
const pinnedTotal = pinned?.sites?.reduce((sum, site) => sum + site.count, 0)
if (!pinned || pinned.count !== pinnedTotal || pinned.count !== total) {
  refuse(
    `the bundle creates <style> elements in ${total} places; csp/bundle-style-sites.json pins ${pinned?.count ?? "nothing"}`,
    `  Per file:\n${sites.map((entry) => `    ${entry.count}  ${distName}/assets/${entry.file}`).join("\n")}
  Find the new site, decide how its style is allowed - a hash in csp/inline-styles.json
  (pnpm csp:collect) or an adopted stylesheet (packages/ui/src/hooks/use-adopted-style-sheet.ts) -
  and only then update the file, naming the site.`,
  )
}

const note = allowPlaceholder ? " (placeholder allowed: test build)" : ""
const framing = iamSite ? `, account bar framed by ${barAncestorsFor(iamSite)}` : ""
const pictures = emailImageOrigins.length > 0 ? `, email preview images also from ${emailImageOrigins.join(" ")}` : ""
console.log(`seal-web-config [${appName}] CSP sealed to ${origin}${framing}${pictures}${note}`)

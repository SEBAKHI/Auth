/**
 * Where the API takes each client address from (OI-332, S15), proved on a development machine against the
 * running API and API Gateway. Owner step [S15-O1]: run it by hand, on this machine only, never from CI.
 *
 * The API believes X-Forwarded-For only with the gateway's proof, and the gateway removes every other header
 * that names a client before it forwards. Each leg sends forged headers and reads what was recorded:
 *
 *   direct   a sign-in straight to the API with a forged X-Forwarded-For and no proof is recorded on the
 *            connection's address (LoginAttempts.IpAddress), never on the forged one.
 *   gateway  a sign-in through the gateway with a forged X-Forwarded-For and the five other headers, sent
 *            from 127.0.0.2, is recorded on 127.0.0.2: the client the gateway saw and proved, never a forged
 *            value. A proof that does not verify fails the leg, since the API then records the gateway's own
 *            address (127.0.0.1). Then 45 more requests through the gateway carry proxy headers, for the edge
 *            leg: enough that one of the gateway's five-minute windows holds at least 20 of them.
 *   limit    the API's LoginPermitLimit + 1 direct sign-ins, each with another forged X-Forwarded-For, meet a
 *            429: they are counted on one address, not on twenty-one.
 *   long     a signed X-Forwarded-For of 65 characters is no address: no 500, and the connection's address
 *            is recorded (needs PROBE_FORWARDING_KEY).
 *   edge     the gateway writes edge.forwarded-headers-seen at Warning within five minutes of the gateway
 *            leg's requests (EdgeTrust:Mode None, the shipped value). Waits up to six minutes.
 *   five     the gateway forwards none of X-Real-IP, CF-Connecting-IP, True-Client-IP, Forwarded and
 *            X-Forwarded-Prefix, and sets X-Forwarded-For itself, with its proof. Needs the gateway started
 *            with its destination at this script's echo listener, in a run of its own:
 *              ${env:ReverseProxy__Clusters__auth-cluster__Destinations__auth-api__Address} = "http://127.0.0.1:5099/"
 *            then restore the destination afterwards.
 *   legacy   only with the API started with Gateway__ForwardedForTrust=Legacy: the forged address IS recorded,
 *            which is what Legacy brings back until SUNSET(S15).
 *
 * Usage: node Tools/probes/client-ip-provenance.mjs [direct gateway limit long edge | five | legacy]
 *        (no argument: direct gateway limit long edge)
 * Env:   PROBE_API_URL (default https://localhost:5101), PROBE_GATEWAY_URL (default http://localhost:5034),
 *        PROBE_SQLCMD_SRV (default localhost\SQLEXPRESS01), PROBE_SQLCMD_DB (default AuthSystem),
 *        PROBE_LOGIN_LIMIT (default 20: the API's RateLimiting:LoginPermitLimit), PROBE_GATEWAY_LOGS
 *        (default Auth/API_Gateway/logs), PROBE_ECHO_PORT (default 5099), PROBE_FORWARDING_KEY (the long leg).
 *        Every URL must be this machine's. Reads the database, writes nothing but sign-in attempts of
 *        accounts that do not exist; prints no key.
 * Exit:  0 all PASS · 1 a FAIL · 4 an INCONCLUSIVE (no FAIL) · 3 setup aborted
 */
import { execFileSync } from "node:child_process"
import { randomBytes } from "node:crypto"
import { mkdtempSync, readdirSync, readFileSync, rmSync, statSync, writeFileSync } from "node:fs"
import { createServer, request as httpRequest } from "node:http"
import { request as httpsRequest } from "node:https"
import { tmpdir } from "node:os"
import { dirname, join, resolve } from "node:path"
import { fileURLToPath } from "node:url"

import { forwardedAs, PROOF_HEADER } from "./forwarded-for-proof.mjs"

const HERE = dirname(fileURLToPath(import.meta.url))
const API = process.env.PROBE_API_URL ?? "https://localhost:5101"
const GATEWAY = process.env.PROBE_GATEWAY_URL ?? "http://localhost:5034"
const SERVER = process.env.PROBE_SQLCMD_SRV ?? "localhost\\SQLEXPRESS01"
const DB = process.env.PROBE_SQLCMD_DB ?? "AuthSystem"
const LOGIN_LIMIT = Number(process.env.PROBE_LOGIN_LIMIT ?? 20)
const GATEWAY_LOGS = process.env.PROBE_GATEWAY_LOGS ?? resolve(HERE, "..", "..", "Auth", "API_Gateway", "logs")
const ECHO_PORT = Number(process.env.PROBE_ECHO_PORT ?? 5099)

// The five headers the gateway removes, each with a forged client from the documentation ranges.
const OTHER_CLIENT_HEADERS = {
  "X-Real-IP": "203.0.113.61",
  "CF-Connecting-IP": "203.0.113.62",
  "True-Client-IP": "203.0.113.63",
  Forwarded: "for=203.0.113.64",
  "X-Forwarded-Prefix": "/forged",
}
const LOOPBACK = new Set(["127.0.0.1", "::1", "::ffff:127.0.0.1"])
// A loopback address of this machine that is neither the gateway's nor the API's own: the gateway sees the
// gateway leg's sign-in from it and proves it, so the API records it only when the proof verifies.
const DISTINCT_CLIENT = "127.0.0.2"

// When the gateway leg began sending proxy headers: the edge leg reads the lines written since.
let edgeSince = Date.now()

class SetupError extends Error {}
class Inconclusive extends Error {}

for (const url of [API, GATEWAY]) {
  const host = new URL(url).hostname
  if (!["localhost", "127.0.0.1", "[::1]"].includes(host)) {
    console.error(`refused: ${url} is not this machine; this script sends forged headers to development hosts only`)
    process.exit(3)
  }
}
// The development certificate of a local API; set only after the URLs are known to be this machine's.
process.env.NODE_TLS_REJECT_UNAUTHORIZED = "0"

const results = []
const record = (leg, verdict, detail) => {
  results.push(verdict)
  console.log(`${verdict.padEnd(12)} ${leg}: ${detail}`)
}

const sleep = (ms) => new Promise((done) => setTimeout(done, ms))
const anAccount = () => `provenance-${randomBytes(6).toString("hex")}@example.com`

async function signIn(base, email, headers) {
  const response = await fetch(`${base}/api/v1/auth/login`, {
    method: "POST",
    headers: { "content-type": "application/json", ...headers },
    body: JSON.stringify({ email, password: "not the password" }),
  })
  await response.text()
  return response.status
}

// The same sign-in sent from `localAddress`, which fetch cannot choose: over IPv4, so a host named localhost is
// reached on 127.0.0.1.
function signInFrom(localAddress, base, email, headers) {
  const url = new URL("/api/v1/auth/login", base)
  const body = JSON.stringify({ email, password: "not the password" })
  const send = url.protocol === "https:" ? httpsRequest : httpRequest
  return new Promise((done, fail) => {
    const request = send(
      url,
      {
        method: "POST",
        family: 4,
        localAddress,
        headers: { "content-type": "application/json", "content-length": Buffer.byteLength(body), ...headers },
      },
      (response) => {
        response.resume()
        response.on("end", () => done(response.statusCode))
      })
    request.on("error", (error) =>
      fail(new SetupError(`cannot send from ${localAddress} to ${url.origin} over IPv4: ${error.message}`)))
    request.end(body)
  })
}

// The address the API recorded for an attempt on `email`, which this script made up (letters, digits, @ and .).
function recordedAddress(email) {
  if (!/^[a-z0-9.@-]+$/.test(email)) throw new SetupError("an account name this script did not make")
  const directory = mkdtempSync(join(tmpdir(), "client-ip-provenance-"))
  try {
    const file = join(directory, "query.sql")
    writeFileSync(file, `SET NOCOUNT ON; SELECT TOP 1 IpAddress FROM dbo.LoginAttempts WHERE Username = N'${email}' ORDER BY AttemptedAt DESC;`)
    const output = execFileSync("sqlcmd", ["-S", SERVER, "-d", DB, "-E", "-I", "-b", "-h", "-1", "-W", "-i", file], { encoding: "utf8" })
    return output.trim().split(/\r?\n/).filter(Boolean)[0] ?? null
  } catch (error) {
    throw new SetupError(`cannot read LoginAttempts with sqlcmd (PROBE_SQLCMD_SRV, PROBE_SQLCMD_DB): ${error.message.split("\n")[0]}`)
  } finally {
    rmSync(directory, { recursive: true, force: true })
  }
}

async function recordedAfter(email, send) {
  const status = await send(email)
  for (let attempt = 0; attempt < 10; attempt++) {
    const address = recordedAddress(email)
    if (address) return { status, address }
    await sleep(500)
  }
  throw new Inconclusive(`no LoginAttempts row for the attempt (answered ${status}); is the API on this database?`)
}

const legs = {
  async direct() {
    const forged = "203.0.113.50"
    const { status, address } = await recordedAfter(anAccount(), (email) => signIn(API, email, { "X-Forwarded-For": forged }))
    const pass = address !== forged && LOOPBACK.has(address)
    record("direct", pass ? "PASS" : "FAIL", `answered ${status}, recorded ${address} (forged ${forged})`)
  },

  async gateway() {
    const forged = "203.0.113.51"
    const headers = { "X-Forwarded-For": forged, ...OTHER_CLIENT_HEADERS }
    edgeSince = Date.now()
    const { status, address } = await recordedAfter(anAccount(), (email) =>
      signInFrom(DISTINCT_CLIENT, GATEWAY, email, headers))
    const pass = address === DISTINCT_CLIENT
    const why = pass ? "" : LOOPBACK.has(address) ? ": the gateway's own address, so its proof did not verify" : ""
    record("gateway", pass ? "PASS" : "FAIL",
      `sent from ${DISTINCT_CLIENT}, answered ${status}, recorded ${address}${why} (forged ${forged} and the five)`)
    for (let request = 0; request < 45; request++) {
      const response = await fetch(`${GATEWAY}/.well-known/openid-configuration`, { headers })
      await response.text()
    }
  },

  async limit() {
    const statuses = []
    for (let attempt = 0; attempt <= LOGIN_LIMIT; attempt++) {
      statuses.push(await signIn(API, anAccount(), { "X-Forwarded-For": `203.0.113.${100 + attempt}` }))
      if (statuses.at(-1) === 429) break
    }
    const pass = statuses.includes(429)
    record("limit", pass ? "PASS" : "FAIL",
      `${statuses.length} sign-ins, each with another forged address: ${pass ? "429 after " + (statuses.length - 1) : "never 429"}`)
  },

  async long() {
    const value = "198.51.100.1,".repeat(5)
    if (value.length !== 65) throw new SetupError("the long value is not 65 characters")
    const signed = forwardedAs(value)
    if (!signed) throw new Inconclusive("set PROBE_FORWARDING_KEY: an unsigned value is the direct leg again")
    const { status, address } = await recordedAfter(anAccount(), (email) => signIn(API, email, signed))
    const pass = status !== 500 && LOOPBACK.has(address)
    record("long", pass ? "PASS" : "FAIL", `answered ${status}, recorded ${address}`)
  },

  async edge() {
    let lines = []
    for (let waited = 0; waited <= 6 * 60_000; waited += 10_000) {
      lines = edgeLinesSince(edgeSince)
      const warning = lines.find((line) => line.includes("[WRN]"))
      if (warning) {
        record("edge", "PASS", warning.slice(0, 200))
        return
      }
      await sleep(10_000)
    }
    if (lines.length === 0) {
      throw new Inconclusive(`no edge.forwarded-headers-seen line in ${GATEWAY_LOGS} within six minutes`)
    }
    record("edge", "FAIL", `no Warning in six minutes; last: ${lines.at(-1).slice(0, 200)}`)
  },

  async five() {
    const received = []
    const echo = createServer((request, response) => {
      received.push(request.headers)
      response.writeHead(200, { "content-type": "application/json" })
      response.end("{}")
    })
    await new Promise((listening) => echo.listen(ECHO_PORT, "127.0.0.1", listening))
    try {
      const forged = "203.0.113.52"
      const response = await fetch(`${GATEWAY}/.well-known/openid-configuration`, {
        headers: { "X-Forwarded-For": forged, ...OTHER_CLIENT_HEADERS },
      })
      await response.text()
      for (let waited = 0; waited < 20 && !received.some((headers) => headers["x-forwarded-for"]); waited++) await sleep(250)
      const forwarded = received.find((headers) => headers["x-forwarded-for"])
      if (!forwarded) {
        throw new Inconclusive(`the echo listener on ${ECHO_PORT} received nothing: start the gateway with its destination there (see the header)`)
      }
      const kept = Object.keys(OTHER_CLIENT_HEADERS).filter((name) => name.toLowerCase() in forwarded)
      const client = forwarded["x-forwarded-for"]
      const pass = kept.length === 0 && LOOPBACK.has(client) && PROOF_HEADER.toLowerCase() in forwarded
      record("five", pass ? "PASS" : "FAIL",
        `kept [${kept.join(", ")}], X-Forwarded-For ${client} (forged ${forged}), proof ${PROOF_HEADER.toLowerCase() in forwarded ? "present" : "absent"}`)
    } finally {
      echo.close()
    }
  },

  async legacy() {
    const forged = "203.0.113.53"
    const { status, address } = await recordedAfter(anAccount(), (email) => signIn(API, email, { "X-Forwarded-For": forged }))
    record("legacy", address === forged ? "PASS" : "FAIL",
      `answered ${status}, recorded ${address}: under Legacy the forged ${forged} is recorded`)
  },
}

// The edge.forwarded-headers-seen lines written since `since`, in the gateway's newest log file.
function edgeLinesSince(since) {
  let files
  try {
    files = readdirSync(GATEWAY_LOGS).map((name) => join(GATEWAY_LOGS, name)).filter((file) => file.endsWith(".log"))
  } catch {
    throw new SetupError(`cannot read the gateway's logs at ${GATEWAY_LOGS} (PROBE_GATEWAY_LOGS)`)
  }
  const newest = files.sort((a, b) => statSync(b).mtimeMs - statSync(a).mtimeMs)[0]
  if (!newest || statSync(newest).mtimeMs < since) return []
  return readFileSync(newest, "utf8")
    .split(/\r?\n/)
    .filter((line) => line.includes("edge.forwarded-headers-seen"))
    .filter((line) => {
      // The file sink writes "yyyy-MM-dd HH:mm:ss.fff zzz" first.
      const stamp = /^(\d{4}-\d{2}-\d{2}) (\d{2}:\d{2}:\d{2}\.\d{3}) ([+-]\d{2}:\d{2})/.exec(line)
      return stamp !== null && Date.parse(`${stamp[1]}T${stamp[2]}${stamp[3]}`) >= since
    })
}

const asked = process.argv.slice(2)
const chosen = asked.length > 0 ? asked : ["direct", "gateway", "limit", "long", "edge"]
const unknown = chosen.filter((leg) => !(leg in legs))
if (unknown.length > 0) {
  console.error(`unknown leg(s): ${unknown.join(", ")}; the legs are ${Object.keys(legs).join(", ")}`)
  process.exit(3)
}

for (const leg of chosen) {
  try {
    await legs[leg]()
  } catch (error) {
    if (error instanceof SetupError) {
      console.error(`setup: ${error.message}`)
      process.exit(3)
    }
    if (error instanceof Inconclusive) {
      record(leg, "INCONCLUSIVE", error.message)
      continue
    }
    throw error
  }
}

process.exit(results.includes("FAIL") ? 1 : results.includes("INCONCLUSIVE") ? 4 : 0)

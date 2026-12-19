/**
 * Refuses key material in tracked settings files that the text-pattern step in
 * .github/workflows/ci.yml ("Refuse populated crown-jewel settings values")
 * cannot see.
 *
 * That step matches `"Name": "value"` on one line, which catches a scalar secret
 * but not a keyring: `"Keyring": { "Hmac": { "Keys": { "2": { "Material": … } } } }`
 * spreads over many lines and its key names are numbers. So this reads every
 * tracked appsettings*.json as JSON and fails when:
 *   - Keyring:Hmac or Keyring:Rsa, or anything under them, has a value (S11,
 *     S12), `false` and `0` included: those sections hold only key material and
 *     its state, and live in the encrypted secrets file, never in configuration;
 *   - Jwt:PrivateKeyPath, or any PrivateKeyPath, has a value: a path to a private
 *     key in a tracked file points every deployment at a key on disk;
 *   - a vendor-issued secret has a value: ExternalAuth:Google:ClientSecret (S02 PR D)
 *     or BotDefense:TurnstileSecret (S13), in either spelling, nested or flat. The
 *     text step catches `"ClientSecret": "…"` on one line, but not the flat
 *     `"ExternalAuth:Google:ClientSecret": "…"`, which .NET reads the same way;
 *   - a gateway secret has a value: Gateway:Token, Gateway:ExpectedToken,
 *     Gateway:ForwardingKey or Gateway:EdgeSecret (OI-334, OI-332). The text step cannot name the gateway's
 *     own key, `"Token"`, without refusing every unrelated "Token" in any JSON file.
 * Configuration keys are case-insensitive, so property names are compared that way;
 * colon-flattened names ("Keyring:Hmac:…") are read like nested ones, and a leading
 * byte-order mark is accepted, as .NET reads both.
 *
 * It reads every tracked launchSettings.json too: a launch profile's environment
 * variables are configuration, `Gateway__ForwardingKey` read as Gateway:ForwardingKey,
 * and neither step saw them (review of #232). So each variable's name has its
 * ASPNETCORE_ or DOTNET_ prefix taken off and `__` turned into `:`, as .NET does, and
 * goes through the same checks.
 *
 * Usage:
 *   node Tools/check-secret-json.mjs              # the repository's tracked files
 *   node Tools/check-secret-json.mjs --self-test  # proves the check fails on a bad fixture
 *
 * No dependencies: node's own modules and git only. Exit 0 clean, 1 on a finding.
 */
import { execFileSync } from "node:child_process";
import { readFileSync } from "node:fs";
import { dirname, join, resolve } from "node:path";
import { fileURLToPath } from "node:url";

const repositoryRoot = resolve(dirname(fileURLToPath(import.meta.url)), "..");

const KEYRING_SECTIONS = ["keyring:hmac", "keyring:rsa"];
const KEYRING_PREFIXES = KEYRING_SECTIONS.map((section) => `${section}:`);
/** Secrets a vendor issues (RequiredSecretsRegistry.VendorIssued, and Google's client secret). */
const VENDOR_SECRETS = ["externalauth:google:clientsecret", "botdefense:turnstilesecret"];
/** The gateway token under both its names, the forwarding key and the edge secret (GatewaySecretGuard.PlaintextRefusedKeys). */
const GATEWAY_SECRETS = ["gateway:token", "gateway:expectedtoken", "gateway:forwardingkey", "gateway:edgesecret"];

/**
 * The document as configuration sees it: every leaf with its full key, path
 * segments joined with ':'. A JSON property may itself be "Keyring:Hmac:…" (the
 * flat form .NET reads exactly like the nested one), so names are joined as they
 * are, never assumed to be single segments.
 */
function configurationLeaves(node, path = "") {
  if (node === null || node === undefined) return [];
  if (typeof node === "object") {
    return Object.entries(node).flatMap(([key, child]) => configurationLeaves(child, path ? `${path}:${key}` : key));
  }
  return [[path, node]];
}

/**
 * Whether a leaf holds something. Only null and a blank string are unset: the
 * keyring loader reads every other value, `false` and `0` included, so a key whose
 * only setting is `"Compromised": false` is a key without material, and the boot
 * stops on it.
 */
function hasValue(value) {
  if (typeof value === "string") return value.trim() !== "";
  return value !== null && value !== undefined;
}

/** A settings file as .NET reads it: a leading UTF-8 byte-order mark is allowed. */
export function parseSettings(text) {
  return JSON.parse(text.replace(/^\uFEFF/, ""));
}

/** The findings for one parsed settings document. Keys only, never values. */
export function findings(document) {
  const found = [];
  for (const [key, value] of configurationLeaves(document)) {
    if (!hasValue(value)) continue;
    const lower = key.toLowerCase();
    if (KEYRING_SECTIONS.includes(lower) || KEYRING_PREFIXES.some((prefix) => lower.startsWith(prefix))) {
      found.push(`${key} has a value; keyring material belongs in the encrypted secrets file`);
    } else if (lower.split(":").at(-1) === "privatekeypath") {
      found.push(`${key} has a value; a private key is never referenced from a tracked settings file`);
    } else if (VENDOR_SECRETS.includes(lower)) {
      found.push(`${key} has a value; a vendor's secret belongs in the encrypted secrets file`);
    } else if (GATEWAY_SECRETS.includes(lower)) {
      found.push(`${key} has a value; the gateway's secrets belong in the encrypted secrets file`);
    }
  }
  return found;
}

/** An environment variable's name as the configuration key .NET reads it from. */
export function environmentVariableKey(name) {
  return name.replace(/^(ASPNETCORE|DOTNET)_/i, "").replaceAll("__", ":");
}

/** The findings for one parsed launchSettings.json: every profile's environment variables, as configuration. */
export function launchSettingsFindings(document) {
  return Object.entries(document?.profiles ?? {}).flatMap(([profile, settings]) =>
    Object.entries(settings?.environmentVariables ?? {}).flatMap(([name, value]) =>
      findings({ [environmentVariableKey(name)]: value }).map(
        (finding) => `profile ${profile}, environment variable ${name}: ${finding}`,
      ),
    ),
  );
}

function trackedFiles(pattern) {
  const output = execFileSync("git", ["ls-files", "-z", "--", pattern], {
    cwd: repositoryRoot,
    encoding: "utf8",
  });
  return output.split("\0").filter(Boolean);
}

function checkRepository() {
  const files = trackedFiles("*appsettings*.json");
  if (files.length === 0) {
    // A check that finds nothing to read would pass forever without checking anything.
    console.error("check-secret-json: no tracked appsettings*.json files found; refusing to report clean");
    return 1;
  }
  const launchFiles = trackedFiles("*launchSettings.json");

  let failures = 0;
  for (const [file, check] of [
    ...files.map((file) => [file, findings]),
    ...launchFiles.map((file) => [file, launchSettingsFindings]),
  ]) {
    let document;
    try {
      document = parseSettings(readFileSync(join(repositoryRoot, file), "utf8"));
    } catch (error) {
      console.error(`::error file=${file}::not valid JSON (${error.message}); it cannot be checked for key material`);
      failures++;
      continue;
    }
    for (const finding of check(document)) {
      console.error(`::error file=${file}::${finding}`);
      failures++;
    }
  }

  console.log(
    `check-secret-json: ${files.length} tracked settings file(s) and ${launchFiles.length} launch settings file(s) read, ` +
      `${failures} finding(s)`,
  );
  return failures === 0 ? 0 : 1;
}

/** The check must fail on each kind of bad file, and pass on the shipped shapes. */
function selfTest() {
  const bad = [
    ["a staged HMAC key", { Keyring: { Hmac: { Keys: { 2: { Material: "AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=" } } } } }],
    ["a current key id", { keyring: { hmac: { CurrentKeyId: 2 } } }],
    ["a compromised flag", { Keyring: { Hmac: { Keys: { 1: { Compromised: true } } } } }],
    ["an RSA private key", { Keyring: { Rsa: { Keys: { abc: { PrivateKeyPem: "-----BEGIN PRIVATE KEY-----" } } } } }],
    ["a private key path", { Jwt: { PrivateKeyPath: "C:\\keys\\jwt.pem" } }],
    ["a flat staged key", { "Keyring:Hmac:Keys:2:Material": "AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=" }],
    ["a half-flat current key id", { Keyring: { "Hmac:CurrentKeyId": 2 } }],
    ["a flat private key path", { "Jwt:PrivateKeyPath": "C:\\keys\\jwt.pem" }],
    ["a key whose only value is false", { Keyring: { Hmac: { Keys: { 1: { Compromised: false } } } } }],
    ["a scalar at the keyring section itself", { Keyring: { Hmac: "a value where a section belongs" } }],
    ["a ring in a file that starts with a byte-order mark", parseSettings('\uFEFF{ "Keyring": { "Hmac": { "CurrentKeyId": 2 } } }')],
    ["a Turnstile secret", { BotDefense: { TurnstileSecret: "0x4AAAAAAAexample" } }],
    ["a flat Turnstile secret in another case", { "botdefense:turnstilesecret": "0x4AAAAAAAexample" }],
    ["a flat Google client secret", { "ExternalAuth:Google:ClientSecret": "a-filled-secret" }],
    ["a gateway token at the gateway", { Gateway: { Token: "a-filled-token" } }],
    ["a gateway token at the API", { Gateway: { ExpectedToken: "a-filled-token" } }],
    ["a forwarding key", { Gateway: { ForwardingKey: "a-filled-key" } }],
    ["an edge secret", { Gateway: { EdgeSecret: "a-filled-secret" } }],
    ["a flat gateway token in another case", { "gateway:token": "a-filled-token" }],
  ];
  const good = [
    ["the shipped Jwt section", { Jwt: { PrivateKeyPath: "", PrivateKeyPem: "" } }],
    ["an empty keyring", { Keyring: { Hmac: { Keys: {} }, Rsa: {} } }],
    ["the keyring setting", { Keyring: { IssueUnderPurposeKeys: false, Hmac: { Keys: { 1: { Material: "" } } } } }],
    ["the shipped bot check", { BotDefense: { Mode: "Off", SiteKey: "", TurnstileSecret: "" } }],
    ["a public sitekey", { BotDefense: { SiteKey: "0x4AAAAAAAexample" } }],
    ["the shipped gateway section", { Gateway: { ValidationEnabled: true, Token: "", ForwardingKey: " ", EdgeSecret: "" } }],
    ["a token somewhere else", { ExternalAuth: { Apple: { Token: "not-a-gateway-secret" } } }],
  ];
  /** Launch profiles: their environment variables are read as configuration. */
  const profile = (environmentVariables) => ({ profiles: { https: { commandName: "Project", environmentVariables } } });
  const badLaunch = [
    ["a gateway token in a launch profile", profile({ ASPNETCORE_ENVIRONMENT: "Development", Gateway__Token: "a-filled-token" })],
    ["a forwarding key in a launch profile", profile({ Gateway__ForwardingKey: "a-filled-key" })],
    ["an edge secret in a launch profile", profile({ Gateway__EdgeSecret: "a-filled-secret" })],
    ["a prefixed expected token in another case", profile({ aspnetcore_gateway__expectedtoken: "a-filled-token" })],
    ["a staged HMAC key in a launch profile", profile({ Keyring__Hmac__Keys__2__Material: "a-filled-key" })],
  ];
  const goodLaunch = [
    ["the shipped launch profile", profile({ ASPNETCORE_ENVIRONMENT: "Development" })],
    ["empty gateway variables", profile({ Gateway__Token: "", Gateway__ForwardingKey: " " })],
    ["a launch settings file without profiles", { $schema: "https://json.schemastore.org/launchsettings.json" }],
  ];

  const problems = [];
  for (const [kind, check, refused, accepted] of [
    ["settings", findings, bad, good],
    ["launch settings", launchSettingsFindings, badLaunch, goodLaunch],
  ]) {
    for (const [name, document] of refused) {
      if (check(document).length === 0) problems.push(`self-test (${kind}): "${name}" was not refused`);
    }
    for (const [name, document] of accepted) {
      const found = check(document);
      if (found.length > 0) problems.push(`self-test (${kind}): "${name}" was refused: ${found.join("; ")}`);
    }
  }

  if (problems.length > 0) {
    for (const problem of problems) console.error(`::error::${problem}`);
    return 1;
  }
  console.log(
    `check-secret-json self-test: ${bad.length + badLaunch.length} bad fixture(s) refused, ` +
      `${good.length + goodLaunch.length} good fixture(s) accepted`,
  );
  return 0;
}

process.exitCode = process.argv.includes("--self-test") ? selfTest() : checkRepository();

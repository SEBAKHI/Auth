# ADR 0008: Comparing each platform sign-in with the account's history (sign-in risk signals, measurement first)

## Status

Accepted — 2026-12-07 (S25, PR B: the measurement). Builds on S25 PR A, which made the new-device notice decide from the account's recorded previous sign-in and filled the device ledger whatever the notice setting. This record covers what PR B ships: the five signals, the IP data, the log lines, the posture line and the settings. Nobody is notified by it and nothing is refused. The notice to the account owner (`Risk:Mode = Notify`) is the next change; it is recorded here as a decision to be taken at the gate below, not as shipped behaviour.

## Context

Whoever holds a leaked password signs in from their own country, network and device. Before this change nothing compared the country or the network of a sign-in with the account's history, and the only notice was the new-device email, which an attacker on a browser the account had used, or on a look-alike user agent, did not raise. The person stayed in the account until its owner noticed by themselves.

The comparison must never become a way to fail or slow a sign-in, must not store where people sign in from, and must be measured before it emails anyone: a signal that fires on every phone or VPN teaches people to ignore the email that matters.

## Decision

### 1. What is compared, and when

Every platform sign-in (no application id) is compared once, after it succeeded and after all its rows, its device step and its new-device notice: the password, second-factor, provider, email-verification, registration, account-recovery, passkey and emailed-code exits. The code exchange is an application's sign-in and is never compared; it keeps its device step and notice. `LoginResponseBuilder` publishes `SignInSucceededEvent` with `CancellationToken.None` in its own guard; `SignInRiskEventHandler` is the isolation boundary.

### 2. The five signals

| Signal | Present when | Unknown when | Alone, unusual? |
|---|---|---|---|
| `NewDevice` | the device ledger did not know this browser (PR A's `DeviceNovelty.New`) | the ledger could not answer, or the account has no platform sign-in in the baseline window | no |
| `NewCountry` | this address's country is not among the countries of the account's usual public addresses | the address may not be compared (not stated by the gateway, not public), the data does not know it, or no usual address has a known country | yes |
| `NewNetwork` | this address's network (autonomous system, ASN) is not among those of the usual addresses | as for the country | no |
| `AfterFailures` | at least 3 refused passwords (wrong password, account locked, source locked) for the account after its last platform success, within the hour before this sign-in; or the account's rows in the window above the flood threshold (§4) | the rows were not read | yes |
| `Dormant` | the later of the previous sign-in (the account's creation when it never signed in) and the last activity of its other live sessions is older than the dormancy window | the previous sign-in is unknown (never read as "never"), the sessions were not read, or this sign-in's own attempt row is unknown | yes |

The notice rule (5-1): a sign-in is **unusual** when `NewCountry`, `AfterFailures` or `Dormant` is present, or `NewDevice` and `NewNetwork` are present together. A new network alone is a phone or a café; a new device alone is a cleared browser. Unknown never counts, either way: it earns no signal and no credit. No source address ever earns a risk credit (IP11).

The usual addresses are the distinct addresses of the latest 500 successful platform sign-ins in the baseline window, newest first, at most 200, never this sign-in's own row. The baseline window is `Risk:BaselineDays` (30–365, default 90), never longer than the sign-in history is kept (`AccountDeletion:LoginAttemptRetentionDays`): the smaller of the two applies at every evaluation. A baseline longer than the retention is refused at save; a retention lowered below the baseline is not refused, and the smaller value then applies while the console still shows the larger one. The dormancy window is `Risk:DormancyDays` (30–365, default 90), never longer than the baseline window. Session activity counts because a refresh moves a session's activity but writes no sign-in: a person kept signed in for months is active. Only live sessions are read, through the filtered index on `UserSessions.UserId` (the only index on the user leaves ended sessions out, and reading them too would scan a table that is never emptied, inside every sign-in's deadline). A session that has ended no longer counts, and the previous sign-in decides: one ended by sign-out, at the sign-in session's maximum lifetime (`IdentityProvider:IdpSessionLifetimeDays`), by expiry, or on a password change, an eviction or a lock. So this reading can only overstate dormancy, never hide it. With the defaults (a 7-day sign-in session, 90 days) the overstatement is at most a week. When the sign-in session's lifetime is set at or above `Risk:DormancyDays`, everyone who stays signed in until their session's maximum reads as dormant at their next sign-in. Under the measurement this is one log line; before the notice ships, the dormant count the measurement records decides whether to keep it, to refuse such a pair of settings at save, or to index ended sessions and read them. This sign-in's own session is never counted.

An address is compared only when the gateway stated it for the request and the caller passed that same address (provenance `Gateway`), after IPv4-mapped addresses are read as IPv4, and only when it is public: private (RFC 1918), shared (100.64.0.0/10), loopback, link-local, unique local (fc00::/7), unspecified, multicast and reserved addresses are unknown. Until the gateway's statement is verified on every hop, the first `X-Forwarded-For` entry is taken as stated; the gateway-token check refuses, in production, a request that did not come through the gateway. A stored row's provenance is not recorded (no schema change), so a row written by a caller that passed another address would enter later baselines; no current exit does, since every exit passes the resolver's address, and a source guard fails the build when a new read of the socket address appears in the API host.

### 3. Time and failure

Both reads share one deadline of 500 ms from the moment the sign-in is handed over, passed to the connection and the command, with no command timeout of their own; the handler also stops waiting for a read at the deadline, since a running command ends only when the server acknowledges its cancellation, which a broken connection may never do. The other sessions are read first and apart, so a read of the attempt rows that runs out of time leaves `Dormant` standing. The reverse does not hold: when the session read fails or runs out of time, the attempt rows are not read either (the deadline is spent or the database is failing), so every signal from the history is unknown, under one reason. What could not be read is unknown. Every way the history was not read writes exactly one `risk.evaluation-failed` Warning with the account id, the reason (`TimedOut`, `Failed`, `Flooded`, `NoAttemptRow`, `Faulted`) and the time spent; the sign-in succeeds and its new-device notice has already gone. Failure classification:

| Failure | Effect | Line |
|---|---|---|
| the reads exceed 500 ms (a lock, a slow plan, the dashboard's scans) | the attempt-row signals unknown, `Dormant` kept when its read finished | `risk.evaluation-failed` (`TimedOut`) |
| a read of the attempt rows throws | the same | `risk.evaluation-failed` (`Failed`) |
| the session read throws or exceeds the deadline | `Dormant` unknown, and the attempt rows are not read: every history signal unknown | `risk.evaluation-failed` (`Failed` or `TimedOut`) |
| the account's rows exceed the flood threshold | network signals unknown, `AfterFailures` present | `risk.evaluation-failed` (`Flooded`) and `risk.anomaly-detected` |
| the settled second-factor row was not found | every signal unknown | `risk.evaluation-failed` (`NoAttemptRow`) |
| no IP data, or data older than 40 days | country and network unknown | `risk.ip-data` Warning in the posture |
| the monthly download fails | the loaded pair stays until it ages out | `risk.ip-data-refresh-failed`, at most once a day |

### 4. The flood threshold

Before the rows are searched, the account's rows in the baseline window are counted from `IX_LoginAttempts_UserId` alone (its two keys, no lookup), capped one above the threshold. Above **250 rows per day of the window** (22,500 for the default 90 days) nothing else is read: the network signals are unknown, `AfterFailures` is raised and `risk.evaluation-failed` (`Flooded`) names the account. A person cannot reach it by honest mistakes: five wrong passwords lock the account for a while, a hundred in a row lock it until a reset, and their own sign-ins and applications add a few rows a day. The count includes every row, successes too, so it is reached by a flood of refused attempts from someone who knows the address, which is what the signal reports, or by any automated sign-in volume above 250 a day; such an account reads `Flooded` at every sign-in. Below the threshold a search may still run out of time; that is the deadline's case above.

### 5. What is written, and what is never stored

Under the measurement: an unusual sign-in writes one `risk.anomaly-detected` Warning with the account id, the signals present and unknown, and `Mode = Monitor`. Signals present that do not make a sign-in unusual write one Information line without an event code (the account id and the signals), so the measurement can count, for example, a new network alone without an event code at Information on every request. No signal, no line. No line, and no audit row, ever carries a country, a network, an address, an email address or a user agent. The country and network are derived in memory for the length of one comparison and are not stored anywhere.

### 6. The IP data

DB-IP's free Lite databases, country and ASN, in MaxMind's format, licensed CC BY 4.0, with no account and no key. Each server downloads the current month's pair from `https://download.db-ip.com/free/` into `Risk:DataDirectory` (a fixed host and name pattern; the folder is read-only in the console and set in the settings file): at start, every 24 hours and when the folder changes, never on a sign-in. From noon (UTC) on the first day of a month that month's pair is expected; a file not published yet is no failure before the third day. While nothing is loaded (a new folder), the month before is fetched in that case, so a server set up on the first two days of a month is not without data until the third: that pair is at most about 33 days old, inside the 40-day rule. A download is bounded (60 s for both attempts, one retry on a broken connection or a 5xx, 64 MB compressed, 128 MB decompressed), written under a name of its own, checked like a loaded file and only then renamed into place. A pair is accepted only when the country file's type contains `Country`, the ASN file's contains `GeoLite2-ASN`, the reader accepts both and neither was built in the future. The newest valid pair is copied into memory (`FileAccessMode.Memory`) and swapped in one reference write: a lookup never opens a file, reads both databases from one month, and answers unknown for data older than 40 days. A pair already serving the folder and the month is not read again, and a replaced pair is disposed at a later refresh, at least a minute after the swap (the library holds each copy outside the managed heap). Older months are removed once a newer pair is loaded. A file that cannot be read as a database (damaged metadata included) is refused alone, and the month before is tried; a folder the server cannot read or write is a failure, written and shown in the posture. An owner may also place the two files in the folder by hand, under the published names.

The posture line `risk.ip-data` states the loaded month, both database types and build dates, and is Weak (Warning) while the folder is empty in Production, while no valid pair is loaded from it, or while the pair is older than 40 days.

The licence asks for an attribution wherever the data is used: every page of the sign-in flow carries "IP Geolocation by DB-IP" linked to `https://db-ip.com` and "CC BY 4.0" linked to the licence, the names as published in every language.

### 7. Emptying the folder

`Risk:DataDirectory = ""` drops the data at the next comparison: the country and network are then unknown for everyone, and the posture warns in Production. It is a bounded damper, never a resting state: once the notice ships, setting it empty answers only a flood of false notices that switching the mode back cannot stop, the folder is restored within 7 days, and each setting and restoration is recorded in this file with its date.

## The measurement and its gate

The measurement runs at least 14 days from the deployment with the folder set. On day 14 the gate is read from the log file and the database:

- the share of accounts with a `risk.anomaly-detected` line among the accounts with a successful platform sign-in (excluding a monitoring account) is at most 5%;
- `risk.ip-data` was Ok every day, and `risk.evaluation-failed` appeared at most 5 times;
- the sample is at least 50 accounts;
- an effectiveness proxy is recorded: how many unusual sign-ins were followed within 7 days by a password reset or change, an administrator's lock or a session ended by its owner.

Passed: the notice is switched on. Failed: one re-measurement of 7 days with an adjusted window per failing signal (`Dormant`: raise both day counts; `NewCountry` and `NewNetwork`: raise the baseline window), then the same gate on day 21; failing again, an owner decision recorded here with its date (notify with the risk written down, or keep measuring until a dated re-run no later than day 31). On a deployment whose sample cannot reach 50, the gate becomes that dated owner decision on day 21, and the measurement is repeated where the sample exists.

Once the notice is on, the response to a flood of false notices (alert A132) is to switch the mode back to measurement, at once and without a restart, and to run the gate again.

## Assessments

These record what the plan asks of risk signals (NIST SP 800-63B on their use alongside authentication, and ASVS on documenting each signal, its threshold and its action, the table in §2):

- **Effectiveness and effect on users.** Recorded at the gate: the share of accounts affected, the evaluation failures and the effectiveness proxy above. Until then the effect on users is nil: nothing is shown, sent or refused.
- **Privacy.** The data read is what is already kept (the addresses of sign-in attempts, the device ledger, session activity); the country and network are derived in memory and not stored; the log lines carry account ids and signal names only. The privacy notice describes this before the deployment.
- **A signal never replaces a factor.** Nothing is refused and no authentication is skipped because of a signal or its absence; no address earns a credit.

## Consequences

- Every platform sign-in waits for its comparison: about 10 ms in the common case (two indexed reads and up to 201 in-memory lookups), at most the 500 ms deadline in the worst. A failing comparison never fails the sign-in.
- Each server downloads about 17 MB a month from a third-party host over HTTPS, sending nothing but the request; the server must reach that host, or have the files placed by hand.
- The data's accuracy is the publisher's; an attacker in the victim's country, on the victim's provider and with a look-alike browser raises nothing. These are limits of signals, accepted.
- A flood of refused attempts against one account makes its network signals unknown during the flood; the flood itself is reported.
- A partly completed sign-in (a correct password, a second factor never completed) is not compared: there is no completed sign-in to compare. Recorded for the decision on the notice.

## Alternatives considered

- **No country or network** (device, failures and dormancy only): blind to the plainest indicator of a stolen password used from elsewhere.
- **A city database and impossible travel**: more false positives from VPNs and carrier NAT, and a far larger file, for little more than the country adds.
- **MaxMind's own free databases**: an account and a secret licence key per deployment, and a licence that requires deleting old copies on a schedule.
- **New columns on the sign-in attempts, or a baseline table**: storage, a schema change and a purge to guard, for values that can be derived in memory from what is already kept.
- **Refusing, or asking for a second factor, on an unusual sign-in**: a false positive would lock an honest person out with no way back but an operator, and a holder of an authenticator app is already asked at every sign-in.

## References

- DB-IP Lite databases and licence: https://db-ip.com, https://creativecommons.org/licenses/by/4.0/
- MaxMind DB file format (the format DB-IP publishes in)
- NIST SP 800-63B, Digital Identity Guidelines: Authentication and Lifecycle Management
- OWASP ASVS

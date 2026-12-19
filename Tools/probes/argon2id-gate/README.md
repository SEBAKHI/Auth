# The Argon2id gate, measured (OI-329, T7)

A single-file program (`Argon2idGateProbe.cs`, run by `dotnet run` with no project file) that measures the API's Argon2id gate on one machine. It runs the real `Argon2PasswordHasher` at the API's parameters, the real `Argon2idGate` sized for the machine, and the real `Argon2idGateBehavior` and `PasswordBreachCheckBehavior`. It measures time, so it is not a test: CI neither builds nor runs it.

## Run it

1. Create a throwaway LocalDB database (`oi329_t7`):

   ```text
   sqlcmd -S "(localdb)\MSSQLLocalDB" -E -b -i setup.sql
   ```

2. Run each measurement in its own process, from this folder. Each one prints one line:

   ```text
   dotnet run -c Release Argon2idGateProbe.cs -- login nogate 64 20 "<connection string>"
   dotnet run -c Release Argon2idGateProbe.cs -- login gate 64 20 "<connection string>"
   dotnet run -c Release Argon2idGateProbe.cs -- breach before 64 64 20 "<connection string>"
   dotnet run -c Release Argon2idGateProbe.cs -- breach inside 64 64 20 "<connection string>"
   ```

   The file's first lines reference the API's project and pin .NET 10 and the server garbage collector, as the API runs.

   Use this connection string: `Server=(localdb)\MSSQLLocalDB;Database=oi329_t7;Integrated Security=true;TrustServerCertificate=true;Max Pool Size=300`

3. Drop the database afterwards:

   ```text
   ALTER DATABASE [oi329_t7] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [oi329_t7];
   ```

## The modes

- **`login <gate|nogate> <workers> <seconds>`**: each worker sends one sign-in-shaped request after another. A request makes three reads of the database (the account, its lock state, the source's recent failures), one Argon2id verification and one insert (the failure recorded). With `gate`, each request goes through `Argon2idGateBehavior`, so it holds its permit through the reads as well. Run `nogate` at several worker counts to find the uncapped plateau on the machine.
- **`breach <before|inside> <login workers> <breach workers> <seconds>`**: the same sign-in workers, through the gate, run beside workers that complete a registration with a right code and a breached password, against a breach service that takes 500 ms.
  - `before` asks the service the way the API does: `PasswordBreachCheckBehavior` first, then the gate.
  - `inside` asks it while holding the permit, which is how it ran before OI-329's fix F1.

A refused request waits for the second its `Retry-After` names before it sends again, as a client does. Each run lasts the given seconds, after three seconds of warm-up.

## A line's fields

- `checks/s`: Argon2id verifications completed per second in the window.
- `maxInFlight`: the most verifications that ever ran at once.
- `loginRefused`: the gate's refusals of sign-in requests.
- `p50ms`, `p95ms`, `p99ms`: the latency of the sign-ins that were let in, queue wait included.
- `breach/s`, `breachRefused`: registration completions answered, and refused.
- `serviceCalls`: the breach service's calls.
- `serviceCallsHoldingAPermit`: how many of those calls were made while their request held an Argon2id permit.
- `peakManagedMiB`, `peakWorkingSetMiB`: the most memory the process held.

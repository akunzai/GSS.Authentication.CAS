# Verification

How an agent exercises a change in this repo before it reaches review.
Human setup narrative lives in `CONTRIBUTING.md`; this file holds only
what an agent needs.

## Starting the environment

```sh
dotnet test --ignore-exit-code 8
```

There is no stack to start. This is a library, so the gate command is the
verification.

`--ignore-exit-code 8` covers a partial run. Microsoft.Testing.Platform
reports exit code 8 for `Zero tests ran` under its strict zero-tests
policy, so any `--filter` naming a class that lives in one test project
only makes the other projects exit 8 and fails the whole run. The
unfiltered gate reaches every project and exits 0 with or without the
flag; it is carried on every command so one form works in both cases.
Exit code 8 never means a test failed — that is exit code 2.

The cost of that flag is that a suite which collapsed to nothing would
also pass, so `.github/workflows/build.yml` adds
`--minimum-expected-tests 150`, a solution-wide floor that fails with exit
code 9. `--ignore-exit-code 8` does not mask exit code 9. Local runs skip
the floor; the summary line is right there to read.

<!-- drift:forge github -->
<!-- drift:entrypoint-cmd dotnet test --ignore-exit-code 8 -->

It never prompts. A step needing a human aborts non-zero naming the
prerequisite — see Human prerequisites below.

**Proof it ran**: the summary line reports `failed: 0` and a non-zero
`total`. A run that reports `total: 0` proves nothing; the filter or the
build is wrong.

## Checks

| What | Command |
| --- | --- |
| The gate | `dotnet test --ignore-exit-code 8` |
| One test class while iterating | `dotnet test --filter "Cas20ServiceTicketValidationTests" --ignore-exit-code 8` |
| Release build, zero warnings (`TreatWarningsAsErrors`) | `dotnet build -c Release` |
| Coverage report | `dotnet test --coverage --coverage-output-format cobertura --ignore-exit-code 8` |
| React sample client | `bun run lint && bun run build` in `samples/AspNetCoreReactSample/ClientApp` |
| E2E type check and lint | `bun run check && bun run lint` in `e2e` |
| OWIN targets (`net48`) | `cd owin && msbuild -noLogo -verbosity:minimal -restore` — Windows + MSBuild only |
| Browser E2E environment ready | `scripts/setup.sh --check` — non-interactive; lists what is missing and exits non-zero |
| Browser E2E | See Browser E2E below; the suite needs a CAS server and a sample app already listening |

`cd owin && msbuild -noLogo -verbosity:minimal -restore` runs only on Windows; run it on
a Windows machine or the `Build OWIN` CI job, not on whatever the
agent happens to be on.

**A flaky test gets its cause fixed.** A sleep, a retry until green, or a
skip only hides it. Where the cause cannot be found, delete the test and say
why in the request, so the gap is on the record rather than in the suite.

A public API change also needs `PublicAPI.Unshipped.txt` updated, per
target framework for `AspNetCore`; the approval test in the gate fails
until it is.

## Browser E2E

Playwright has no `webServer` block, so nothing starts the stack for you.
One Playwright project per sample, each expecting its own port. Run one
project at a time, in this order.

Start with `scripts/setup.sh --check`. It exits 0 only when the toolchain,
container engine, certificates, the CAS servers named by `CAS_E2E_SERVERS`
(in `mise.local.toml`; Keycloak when unset) and the Playwright install are
all in place, and otherwise names each missing piece. Only that output is
proof the environment is ready.

```sh
# once per machine, and after a Keycloak image rebuild
cd .devcontainer && ${CONTAINER_COMPOSE:-podman compose} up -d keycloak redis
curl -sk -o /dev/null -w '%{http_code}\n' https://auth.dev.localhost:8443/realms/demo   # want 200

# once per clone
cd e2e && bun install --frozen-lockfile && bun run playwright install chromium
cd samples/AspNetCoreReactSample/ClientApp && bun install --frozen-lockfile   # the react project only

# per project: start the sample, wait for it, then run that project alone
dotnet run --project samples/AspNetCoreSample --urls https://localhost:5001 &
cd e2e && bun run test --project=basic
```

`--with-deps` on `playwright install` is Linux-only; drop it elsewhere.

| Playwright project | Sample | URL |
| --- | --- | --- |
| `basic` | `samples/AspNetCoreSample` | `https://localhost:5001` |
| `mvc` | `samples/AspNetCoreMvcSample` | `https://localhost:5002` |
| `blazor` | `samples/BlazorSample` | `https://localhost:5003` |
| `identity` | `samples/AspNetCoreIdentitySample` | `https://localhost:5004` |
| `react` | `samples/AspNetCoreReactSample` | `https://localhost:5005` |
| `apereo` | `samples/AspNetCoreSample`, pointed at Apereo CAS | `https://app.dev.localhost:5001` |

### Apereo CAS

The `apereo` project runs the basic specs plus the `apereo*.spec.ts` files
against a native Apereo CAS server instead of Keycloak's CAS extension:

- `apereo.spec.ts`: the principal and the attribute claims each protocol
  version yields. CAS 1.0 carries none; CAS 2.0 and 3.0 carry `cn` and `email`.
- `apereo-proxy.spec.ts`: CAS delivers a PGT to the sample's proxy callback,
  and the sample's `/Proxy` page trades it for a proxy ticket that validates.
  Skipped on CAS 1.0, which has no proxy tickets.
- `apereo-slo.spec.ts`: logging out at CAS, not at the sample, ends the sample
  session through the back-channel `logoutRequest`.

The last two need CAS to call the sample back, so the sample serves
`https://app.dev.localhost:5001` with the dev certificate, which covers that
name and which CAS trusts. Compose maps `app.dev.localhost` to the host inside
the CAS container. Two traps:

- Give Kestrel the certificate as an absolute path. A relative one resolves
  against the sample's project directory, not the repository root.
- .NET 10 binds a `*.localhost` URL to loopback only
  ([localhost TLD](https://learn.microsoft.com/aspnet/core/test/localhost-tld)).
  That works with Podman on macOS, whose host gateway forwards to loopback. On
  Linux the host gateway is the bridge address, so listen on
  `--urls https://0.0.0.0:5001` instead, as CI does, and keep browsing
  `https://app.dev.localhost:5001`.

Run the project once per protocol version, with the sample and the spec told
the same version:

```sh
cd .devcontainer && ${CONTAINER_COMPOSE:-podman compose} --profile apereo up -d cas
curl -sk -o /dev/null -w '%{http_code}\n' https://cas.dev.localhost:8444/cas/login   # want 200; startup takes a minute or two

# per protocol version: 1, 2 or 3
CAS__ServerUrlBase=https://cas.dev.localhost:8444/cas CAS__ProtocolVersion=3 \
  CAS__SingleLogout=true CAS__ProxyCallbackPath=/proxy-callback-cas \
  ASPNETCORE_Kestrel__Certificates__Default__Path="$PWD/.devcontainer/.secrets/cert.pem" \
  ASPNETCORE_Kestrel__Certificates__Default__KeyPath="$PWD/.devcontainer/.secrets/key.pem" \
  dotnet run --project samples/AspNetCoreSample --urls https://app.dev.localhost:5001 &
cd e2e && CAS_PROTOCOL_VERSION=3 bun run test --project=apereo
```

Its configuration is `.devcontainer/cas/`: `cas.properties` and one service
definition admitting `https://localhost:*` and `https://app.dev.localhost:*`,
which may also proxy. A certificate issued before `app.dev.localhost` was
added fails `scripts/setup.sh --check`; reissue it and recreate the `cas`
container, which reads the certificate at startup. The `apereo` project and the
Keycloak `basic` project share port 5001, so stop one sample before
starting the other.

`.github/workflows/e2e-tests.yml` runs one matrix job per row and is the
reference when this drifts.

All six projects pass on macOS arm64 with rootless container engines (such as Podman) and Docker, so a failure
here is a signal, not an environment quirk. Where a machine lacks a container engine
or mkcert, say the suite did not run rather than claiming
a pass. `auth.dev.localhost` needs no `/etc/hosts` entry.

Test credentials come from `.devcontainer/README.md`, and they are fixture
accounts in a throwaway realm. Real credentials never enter this suite.

## Human prerequisites

Run once, by a person. The commands above fail until they are done.

- [ ] Install the toolchain: `mise install` (.NET 11 SDK, the net10.0
      ASP.NET Core runtime, Bun).
- [ ] Install a container engine (Podman recommended, or Docker) and mkcert, for the E2E suite.
- [ ] Issue the TLS certificate Keycloak and Apereo CAS mount, without `sudo`:
      `cd .devcontainer && mkdir -p .secrets && mkcert -cert-file .secrets/cert.pem -key-file .secrets/key.pem auth.dev.localhost cas.dev.localhost app.dev.localhost`.
      Trusting the CA is in `.devcontainer/README.md`. Neither name needs an `/etc/hosts` entry.
- [ ] Trust the ASP.NET Core dev certificate: `dotnet dev-certs https --trust`.
- [ ] For the OWIN targets outside Windows, install Mono. See
      `docs/agents/lessons-learned.md` first; `--filter` does not work
      under it, and one test fails on Apple Silicon on unmodified `main`.

`scripts/setup.sh` walks a person through this list and the E2E setup
below, and saves `CONTAINER_COMPOSE` and `CAS_E2E_SERVERS` to
`mise.local.toml`. It prompts, so an agent never runs it without
`--check`.

## Ports

Not applicable to the gate. The library has no listening service, so
several agents can run `dotnet test` in the same clone at once.

The dev container's Keycloak (8443), Apereo CAS (8444) and the sample apps
do listen, and their ports are fixed. `scripts/setup.sh --check` reports a
CAS server port held by another process. **Only one agent runs the E2E stack at a time.**

## Capturing evidence

- Test output: paste the summary block from the gate. It is the primary
  evidence for a library change.
- Recording: the `record-walkthrough` skill for a sample-app flow,
  `tcut` for a terminal session. Where neither is available, describe the
  steps and attach a screenshot.
- Screenshots: Playwright's own capture from `e2e/`, or the OS screenshot
  tool for a sample app.
- UI locale: **`en`**. Sample apps ship English only. Browser automation
  defaults to `en-US`, which matches. Captions follow English.

**This document is where the capture rules live**, and
`docs/agents/pull-request.md` points here rather than restating them. A
capture taken on the developer's own machine carries their account's data,
username, and home paths as readily as a shared environment does. CAS
tickets, service URLs, and Keycloak accounts appearing in a log or a frame
count as that data. Assert on the frame, a marker, or fixture data, and
crop or mask what the tool happened to be showing.

For a change behind a mode switch or feature flag, confirm the far end
received the call. A healthy container and a green build are not evidence
that an integration is wired up.

## Not verified

Say in the request which of these did not run, and why.

- `owin/GSS.Authentication.CAS.Owin.Tests` (`net48`): needs Windows with
  MSBuild, or Mono elsewhere. On Apple Silicon under Mono,
  `SingleSignOut_ShouldRedirectToCasServer` fails on unmodified `main` —
  see `docs/agents/lessons-learned.md` before reading a failure as a
  regression. Neither `mono` nor `msbuild` is on PATH here, so this is a
  missing dependency rather than a check nobody tried.

A gap you could have closed is not a gap. Run the check whose dependency
you have already seen running, and report a check you skipped as untried,
rather than recording it here as one this repo cannot run.

<!-- drift:file .devcontainer/devcontainer.json -->
<!-- drift:file .devcontainer/compose.yaml -->
<!-- drift:file e2e/playwright.config.ts -->
<!-- drift:file scripts/setup.sh -->

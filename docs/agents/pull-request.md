# Pull requests

**This file is English throughout**, sample blocks included, whatever
language the repo chose for its requests.

Write PR titles, descriptions, and comments in **English**, matching the
Language rule in `AGENTS.md`. **Git commit messages are English**,
imperative, subject under 72 characters — they live in history and get
searched by tooling.

This repo's `.github/PULL_REQUEST_TEMPLATE.md` is authoritative on
structure: Description, Type of Change, Checklist. What follows only adds
what it does not say.

## Preparing

- Work on a feature branch. Never prepare a request from `main`.
- Use a concise descriptive title with no Conventional Commit prefix,
  because one request may carry more than one kind of change. Release
  notes are grouped by label, not by title.
- Apply exactly one primary label. `.github/release-drafter.yml` puts each
  PR in the first matching group, and `label-check.yml` fails the request
  without one. The table in `CONTRIBUTING.md` says which label to pick.
- Link the issue in the Description with a closing keyword (`Fixes #123`).
- **Do not open a request, draft included, without the developer asking.**
- A request built on another one that has not merged yet targets that
  request's branch, says in its opening which request merges first, and is
  retargeted to the default branch once that one merges.

## Description shape

The native template dictates the structure. Its Description section holds the
opening and the visual; the `## Risk` and `## Verification` sections and the
trailer follow it, before Type of Change.

In this order, so a reviewer finds each part in the same place:

1. A plain-language opening, without a heading: what changed and why, as a reviewer who did
   not write it would need it.
2. A visual GitHub renders inline, chosen by what changed:

   | Change | Visual |
   | --- | --- |
   | CAS ticket flow, redirect, or single sign-out sequence | Mermaid `sequenceDiagram` |
   | Handler or middleware state transition | Mermaid `flowchart` / `stateDiagram` |
   | Sample app appearance | Before/after screenshots |
   | Library-only change | None; test output instead |
   | Build, packaging or dependencies | None; a before/after inventory of the built output instead |

   Most changes here are library-only and need no diagram. Pair before and
   after. At most one diagram unless it is such a pair.

   In a Mermaid label, write a path parameter as `:id`, not `{id}` — `{}`
   opens a rhombus node and fails the parse — and break lines with `<br/>`,
   not `\n`, which is not a line break inside a quoted label.

   Upload the file with the repeatable `--attach` flag —
   `gh pr create --attach './after.png#After'`. Alt text follows the path
   after `#`, and a path the body already references as
   `![alt](./after.png)` is rewritten to point at the uploaded asset. Only
   when capture is genuinely impossible, leave a named placeholder comment.

   After opening the request, read the description back and check that no
   local path is left.
3. `## Risk`: the risk tier and its reason, and for some changes what covers
   the risk (Risk section, below).
4. `## Verification`: what was verified and the result, in a few lines or one
   table, then what was not verified and why. The commands go in the trailer.
5. A collapsed technical trailer holding implementation notes, the commands
   behind the verification, and lessons learned. A recording or screenshot
   stays in the visual above, even when it is the verification evidence.
   Skip affected paths — the forge's own diff view already shows those.

**No personally identifiable information in any attachment**, whatever
you end up attaching. `verification.md`'s capture rules say what that
means here.

## Risk section

### Risk tier

Every request has a `## Risk` section. Its first line is the tier and the
reason, set by what the change touches, not by who wrote it, such as
`**Low** — fixes a typo in docs/agents/verification.md`. For most requests
that line is the whole section. With one
maintainer there is no second reviewer to give a higher tier a meaning.

| Tier | The change touches |
| --- | --- |
| Low | Documentation or tests only |
| Medium | Any other behaviour, any always-human path, or what a plain `git revert` would not undo, which also states what covers the risk when the part below asks for it |

**Always-human paths**: `.github/workflows/`, `.github/CODEOWNERS`, `.github/SECURITY.md`, `.github/release-drafter.yml`, and dependency versions (`Directory.Packages.props`, `e2e/bun.lock`, `samples/AspNetCoreReactSample/ClientApp/bun.lock`). A change touching one is
never Low.

**Enforced by the forge**: nothing yet. `CODEOWNERS` names the maintainer for
every path, but the default branch's rules block only deletion and
non-fast-forward pushes, so no review is required. The tier names the risk; it
does not add a required approval.

An agent's or bot's approval never counts as a person's. On a request an
agent wrote, the person who directed the agent is its accountable author.

### What covers the risk

Only when a plain `git revert` would not undo the change or an external
consumer is affected, add these three points under the tier line, not in a
section of their own. A known risk is mergeable when evidence and a
mitigation cover it:

- **Impact**: what could go wrong and who notices — which users, consumers, or
  downstream systems — and how soon.
- **Evidence**: the tests, CI jobs, smoke output, or staging check that
  exercise the risky path. Confirm a CI job actually ran on this change; a
  job skipped by a path filter is no evidence.
- **Mitigation**: what limits the damage — a backup and restore path, a
  feature flag, a staged rollout, or written confirmation from whoever runs
  an external dependency.

With neither evidence nor mitigation, say so and keep the request a draft.

## Tests land with the behaviour

- **Product logic**: `src/GSS.Authentication.CAS.Core/`,
  `src/GSS.Authentication.CAS.AspNetCore/`,
  `src/GSS.Authentication.CAS.Owin/`. A change here lands with its tests in
  the same request.
- **Public API surface**: a change to a public type or member also updates
  the matching `PublicAPI.Unshipped.txt`, per target framework for
  `AspNetCore`. The approval test fails otherwise, and the diff is what a
  reviewer reads to judge whether the change is breaking.
- **Exempt**: `docs/`, `.github/`, `*.md`, `mise.toml`, and dependency
  bumps with no behaviour change. `samples/` and `e2e/` are exempt from
  unit tests; a behaviour change reaching a sample is covered by the
  Playwright suite instead.
- **Structurally untestable** code — options classes, DI extension methods,
  all-static factories — is declared in the description, naming what covers
  it instead.

No coverage threshold. The reviewer judges whether the new behaviour is
actually exercised.

## Review readiness

Nothing unverified enters review. Verify locally per `verification.md`,
then open the request with the evidence. This repo publishes NuGet
packages and has no deployed environment to verify against, so there is no
draft-then-deploy path.

The description's `## Verification` section states which paths were verified and which were not,
with the reason. A change touching `samples/` or `e2e/` names which
Playwright projects were run. The OWIN `net48` tests are the one gate that
commonly cannot run on a given machine; `verification.md` says what to
write when they did not.

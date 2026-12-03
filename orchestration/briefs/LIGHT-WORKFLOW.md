# Light builder workflow (D-USR-20, 2026-10-19)

The user wants a **working system first**, cheaply. Supersedes the deep-review / PR gating in older briefs
(BUILDER-TEMPLATE, _COMMON review sections). Older briefs still define *what* to build; this file defines *how*.

## Principles
- Build the feature end to end so it actually works (API + persistence + wiring; UI if the WP is UI).
- Write a reasonable number of unit/integration tests for the main paths. Don't write exhaustive adversarial suites.
- Don't chase every edge case or finance-grade hardening. Fail closed on obviously dangerous input, leave a
  `// TODO(hardening):` note for the rest, and list them in your final report.
- Keep scope to your WP. Don't refactor unrelated code.
- No reviewer agents. You self-check.

## Setup
**Every git command after `worktree add` must run inside your own worktree** (`git -C <your worktree> ...`). If your worktree vanished, recreate it — never run merge/reset/checkout in the main checkout.

Repo: `C:/Users/Karl/Projects/coreinsurance/core-insurance-app`. **Never** touch the main checkout (it is on
branch `training-portal`, used by another session) and never touch `.claude/worktrees/orchestrator`.
Create your own worktree from origin/main:

```bash
cd C:/Users/Karl/Projects/coreinsurance/core-insurance-app
git fetch origin
git worktree add .claude/worktrees/b-<wp> -b wp/<wp> origin/main     # or from a salvage branch, see your task
cd .claude/worktrees/b-<wp>
```
If you need `infra/local/.env`, copy it from the orchestrator worktree.

## Quick checks (run before pushing)
- `dotnet build CoreIns.sln -c Release` (warnings are errors — fix them).
- If contracts changed: `dotnet run --project tools/CoreIns.ContractGen -c Release --no-build` then
  `python3 tools/CoreIns.ContractGen/validate_samples.py`; otherwise `... --no-build -- --check`.
- If contracts changed: also run `python3 contracts/openapi/validate.py` (must report 0 errors; CI does not run it). In YAML always
  quote refs: `$ref: '#/components/schemas/X'` — an unquoted `#` starts a comment and silently makes the ref null.
- If you serve a route listed in `tests/CoreIns.Host.Tests/RouteConformanceAllowList.txt`, delete that line and run
  `dotnet test --project tests/CoreIns.Host.Tests -c Release` before pushing.
- Your own tests: `dotnet test --project tests/<Project> -c Release --filter <YourClass>`.
  `tests/CoreIns.IntegrationTests` needs Docker (Testcontainers) — run only your filtered classes.
- `dotnet test --project tests/CoreIns.ArchitectureTests -c Release` if you added projects/references/modules.
- Web (if touched, in `web/`): `npm ci --no-audit` (once), `npm run lint`, `npm run typecheck`,
  `npx vitest run <your files>`, `npm run format` before commit.
- Do NOT run the e2e Docker stacks locally (`tests/e2e/run-*.sh`); CI does that.

## Integrate (you push straight to main — there are no PRs)
```bash
git add -A && git commit -m "<wp>: <summary>"      # end message with: Co-Authored-By: Claude Sonnet 5.5 <noreply@anthropic.com>
git fetch origin && git merge origin/main          # resolve conflicts keeping BOTH sides' intent
# re-run build (+ ContractGen if contracts/ changed, + web typecheck if web/ touched) after the merge
git push origin HEAD:main                          # if rejected (someone pushed first): fetch, merge, rebuild, push again
```
Hot shared files (`routes.tsx`, `ClaimsModule.cs`, module registration, `ci.yml`, i18n json, generated contracts,
migrations snapshots) WILL conflict with parallel builders — merge additively; for EF migrations, if two
migrations collide on the model snapshot, regenerate yours after merging.
Push working increments early (e.g. backend first, then extras) rather than one giant push at the end.
Never force-push. Never push a red build to main.
Never move the shared local `main` branch ref from your worktree (no `git pull ... HEAD:main`, `git fetch origin main:main`,
`git branch -f main`, `git checkout main`): it is checked out in the orchestrator worktree and moving it desyncs that checkout.
Push only with `git push origin HEAD:main`.
`/tmp` is shared by every builder: never write helper scripts or outputs there; use your own worktree or your scratchpad
(a stale `/tmp/edit_*.py` from another builder once ran against the wrong yaml). Run `npm ci` once per worktree, never twice at the same time.
Never `.gitignore`-match source files: before committing, run `git status --ignored -- src tests web/src` and make sure every
file you created is tracked (a bare `coverage/` rule once silently dropped `src/.../Services/Coverage/`).

## Final report (keep it short, <30 lines)
What works, commit SHA(s) pushed to main, tests added, known gaps / TODO(hardening) list, anything the next WP needs.
Then remove your worktree: `git worktree remove .claude/worktrees/b-<wp>` (from the repo root).

## Test-runner gotchas (2026-11-30)
- `dotnet test ... -m:2` makes discovery find **zero tests** (exit code 5). Build first, then `dotnet test --project <proj> -c Release --no-build --filter-namespace <ns>`; or run the test exe in `bin/Release/net10.0/` directly.
- Two `--filter-class` options are ANDed and select nothing; use one fully qualified class or `--filter-namespace`.
- Served a route? Delete its `CONTRACT_NOT_SERVED` line from `RouteConformanceAllowList.txt` — builders keep forgetting.
- The test exe's `-namespace <ns>` matches that namespace **exactly**; sub-namespaces are skipped. Example: `-namespace CoreIns.IntegrationTests.Rating` runs 132 tests, while `...Rating.Proration` alone holds another 72. Run each sub-namespace too, or pass `-class <FQN>`. The exe takes `-class`/`-namespace`; `--filter-class` only works with `dotnet test`.
- Integration tests in one class share a database. Scope row counts in assertions to your own test data (BO-BIL fix 69387286).
- Playwright screenshots with a mocked API: route only real API calls. `page.route('**/api/**')` also catches Vite's source modules under `/src/api/`, and the page renders blank. Inside the handler, call `route.continue()` unless `pathname.startsWith('/api/')`. Wait for content with `waitForSelector('main h1')`, not a fixed timeout, and open at least one screenshot to check it isn't blank.

# How we ship

One page for anyone new. A change reaches runners in three steps, and only the last one needs a person to press a button.

```mermaid
flowchart LR
    A[Your branch] -->|pull request| B[1 · Checks]
    B -->|merge| C[staging branch]
    C -->|automatic| D[2 · Deploy staging]
    D -->|you try it on the staging site| E[3 · Release to production]
    E -->|merges staging into main, deploys| F[taperday.run]
```

## The three steps

| Step | What you do | What runs (name in the Actions tab) | How long |
|---|---|---|---|
| 1 | Open a pull request into `staging` | **1 - Checks** and **1 - Secret scan** | About 10–15 minutes; Playwright runs in four parts side by side |
| 2 | Merge the pull request once the checks are green | **2 - Deploy staging** deploys the staging site and smoke-checks it | About 5 minutes |
| 3 | Try it on staging, then press the release button | **3 - Release to production** merges `staging` into `main`, deploys and smoke-checks taperday.run | About 5 minutes |

- **Staging site:** `https://icy-grass-0c32e680f-staging.eastus2.1.azurestaticapps.net`. It has its own empty database and no email, Strava or push settings, so nothing you do there reaches a real runner.
- **The release button:** Actions → **3 - Release to production** → Run workflow, on `main`. Enter the full tested staging SHA, a direct HTTPS acceptance-report/Page link (without account query parameters) and confirm that R01–R18, including real-provider and physical-device gates, passed for that SHA. CI alone is insufficient. The confirmation does not bypass the full CI or staging deployment checks; the staging-smoke override does not bypass acceptance.
- **Installing the acceptance guard:** this workflow change is proposed on staging. A workflow launched on `main` uses main's definition, so the first owner-approved promotion must still follow the [Release Readiness Page](https://chatgpt.com/space/page_4e0cdceb0e188191b8f7265ba9eb9f8e) manually. The new input guard is active once the workflow update is on main. Do not use that bootstrap fact to promote a HOLD candidate.
- **A paused free SQL database:** error 42119 means the monthly allowance is exhausted. The deployment stops without changing billing. The owner can wait for the stated renewal or explicitly approve additional usage in Azure; repeated deployment retries do not restore service.
- **Several changes can wait on staging together.** One release ships all of them.
- **A newer push to a pull request cancels its older checks run**, which could no longer be merged anyway. Pushes to `staging` and `main` are never cancelled.
- **A pull request that changes only Markdown files or `docs/`** skips the backend, end-to-end and connection suites; the end-to-end checks still report green so it can be merged. Any other file runs everything, and every push to `staging` and `main` runs everything.

## Rules

1. **Pull requests go to `staging`, never to `main`.**
2. **Merge only when every check is green:** `backend`, `frontend`, the four `end-to-end (Playwright n/4)` parts and `gitleaks`.
3. **Production changes only through the release button.** A push to `main` deploys nothing.
4. **Keep database migrations additive.** They run before the new API starts: add columns and tables now, drop old ones in a later release.

## When something goes red

| What failed | What to do |
|---|---|
| A check on your pull request | Open the failed job, read the first error, fix it on your branch and push. The checks run again by themselves. |
| A test you didn't touch | It may be flaky. Re-run the failed job once (Re-run failed jobs). If it fails again, it's real. |
| **2 - Deploy staging** | Staging is broken but production is untouched. Fix forward with a new pull request. |
| **3 - Release to production**, before the deploy | Nothing changed. Read the message: usually staging hasn't finished its own check yet, or `staging` and `main` conflict. |
| **3 - Release to production**, during or after the deploy | Open the run, copy the red step's name and error, and see [deploy.md](deploy.md#investigating-a-failed-deploy). |

**Urgent fix straight to `main`:** merge it, then run Actions → **Ops - Redeploy production** by hand. Merge `main` back into `staging` afterwards so the two don't drift.

## Everything in the Actions tab

The numbered ones are the pipeline. The rest keep the service running and never ship code by themselves.

| Name in Actions | File | When it runs | What it's for |
|---|---|---|---|
| 1 - Checks | `ci.yml` | Every pull request; pushes to `staging` and `main` | Backend tests, client lint, typecheck and tests, Playwright |
| 1 - Secret scan | `secret-scan.yml` | Every pull request; pushes to `main` | Stops passwords and keys being committed |
| 2 - Deploy staging | `deploy-staging-only.yml` | Every push to `staging` | Deploys and smoke-checks the staging site |
| 3 - Release to production | `release.yml` | By hand | The only road to production |
| Ops - Redeploy production | `deploy.yml` | By hand | Deploys `main` again, as it is |
| Ops - Release email | `announce.yml` | After a release | Switches on the queued "what's new" email, once ([email.md](email.md)) |
| Ops - Dependency doctor | `deps-doctor.yml` | Daily | Pins vulnerable packages and refreshes Dependabot's pull requests |
| Ops - Keep production API awake | `recap-wake.yml` | Every 10 minutes (GitHub often skips runs) | A free backup to the Azure ping test that keeps the production API loaded ([deploy.md](deploy.md#keeping-the-free-api-awake)) |
| Ops - Two-hour PWA push test | `push-test.yml` | By hand | Sets up a test notification for one account |
| Shared - Deploy one environment | `deploy-environment.yml` | Never by itself | The deploy recipe that steps 2 and 3 and the redeploy all call |

The file names are older than the names shown in Actions. They stay as they are because the release button finds the staging deploy by its file name.

## Not set up yet

- **Branch protection.** `main` and `staging` accept direct pushes today. Protecting them (Settings → Branches) would enforce rules 1 to 3 and let GitHub merge a pull request by itself when its checks pass.

More detail on accounts, settings and Azure: [deploy.md](deploy.md). Tests: [testing.md](testing.md).

## Provider validation

The read-only **Ops - Staging integration readiness** workflow reports provider configuration gaps and checks staging callbacks/test-preview isolation. It does not configure or deploy anything or establish actual provider delivery. Dedicated test identities and physical-device results belong to [the integration validation matrix](integration-validation.md); PR browser-engine results remain separate evidence.

# Deploying Taperday to Azure

Everything lives in one resource group, described by `infra/main.bicep`. The repository now defaults to paid
Basic SQL (5 DTUs, 2 GiB); applying the infrastructure creates or configures a billable database. The API and
website remain on their free tiers. Review Azure's regional price before applying infrastructure changes.

| Resource | Configured default | Upgrade option |
|---|---|---|
| Website | Static Web Apps, Free | same |
| API | App Service F1, free (sleeps when idle) | `apiSku=B1`, about $13/month |
| Database | `databaseTier=basic`: 5 DTUs, 2 GiB, no free monthly compute cutoff | Increase capacity when measured usage requires it |
| Logs | Log Analytics capped at 0.15 GB/day, inside the free 5 GB/month | same |

## Keep this away from work accounts

This laptop's Azure CLI is signed in to Kocho, with a client subscription as its default. **Always** use the
separate Taperday profile, and check the subscription before any command that changes anything:

```bash
export AZURE_CONFIG_DIR="$USERPROFILE/.azure-startline"
az account show --query "{name:name, user:user.name, tenant:tenantId}"
```

## Before the first deployment

1. **Budget alert** (portal): Cost Management + Billing → Budgets → Add. Set a small monthly amount in your
   billing currency (about $5 or R100) with an email alert at 50% and 100%. Pay-as-you-go has no spending limit.
2. **Resource providers** (free, one-off):
   ```bash
   for p in Microsoft.Web Microsoft.Sql Microsoft.OperationalInsights Microsoft.Insights; do az provider register -n $p; done
   ```
3. **Bicep CLI**: `az bicep install`.

## Deploy

```bash
az group create -n rg-taperday -l southafricanorth
az deployment group create -g rg-taperday -f infra/main.bicep \
  -p sqlAdminLogin="$(az ad signed-in-user show --query userPrincipalName -o tsv)" \
     sqlAdminObjectId="$(az ad signed-in-user show --query id -o tsv)"
```

Add `alertEmail=<your email>` to get production alerts by email (see [monitoring.md](monitoring.md)).

Add the External ID values once sign-in is set up (see `docs/accounts-setup.md`):
`externalIdInstance=https://<subdomain>.ciamlogin.com/ externalIdTenantId=<id> externalIdApiClientId=<id>`.

## After the first deployment: database

Your laptop can't reach the database until you let its IP through the firewall. Do that only for the job, then
remove it again. Connecting the first time also wakes the paused database, which takes up to a minute.

```bash
az sql server firewall-rule create -g rg-taperday -s <sqlServerName> -n temp-setup --start-ip-address <your-ip> --end-ip-address <your-ip>
# ...run the two SQL files below...
az sql server firewall-rule delete -g rg-taperday -s <sqlServerName> -n temp-setup
```

The SQL error message (40615) names the IP the server sees, which is the one to allow.

1. **Create the tables.** Generate the migrations as one SQL script and review it before it runs:
   ```bash
   dotnet ef migrations script --idempotent --project src/StartLine.Infrastructure      --startup-project src/StartLine.Infrastructure -o migrate.sql
   ```
2. **Give the API access**: `infra/grant-api-database-access.sql`, with `API_NAME` replaced by the `apiName` output.

Run both as yourself (the database's Entra admin) with a token from the Taperday CLI profile, for example
`az account get-access-token --resource https://database.windows.net/` passed to `SqlConnection.AccessToken`.

> Don't use `Authentication=Active Directory Default` on a laptop that also has a work account. It tries Visual
> Studio's signed-in account before the Azure CLI, so it can sign in to the database as the wrong person (or fail
> in a confusing way). An explicit token from the right CLI profile can't.

Both files are safe to run again.

## Automatic deploys

The pipeline on one page, with every workflow's name and job: [how-we-ship.md](how-we-ship.md).

Every change is checked in full **before it's merged**, by GitHub Actions on its pull request (**1 - Checks**, `ci.yml`):
the backend format, build and all .NET tests, then the client's lint, typecheck, tests and build, then the Playwright
end-to-end suite. **1 - Secret scan** runs beside it. The repository is public, so those minutes are free.
`scripts/check.sh` runs the same checks on a developer's machine, for when you want them before pushing.

A deploy (`deploy-environment.yml`, about 4 minutes) builds the API and the website (any build error or warning stops
it before the environment is touched), applies any new migrations, deploys the API, deploys the website, then waits
for `/health/ready`. Staging gets one on every push to `staging`; production gets one only from the release button.
A push to `main` by itself deploys nothing: to deploy `main` again by hand, run Actions → **Ops - Redeploy
production** (`deploy.yml`).

How it signs in, with no password stored anywhere:

- GitHub's `production` environment holds the settings as variables (app names, client IDs, the VITE_* values) plus
  one secret, the Static Web Apps deployment token.
- An app registration in your Azure tenant, **Taperday GitHub deploy**, trusts GitHub's OIDC tokens only for
  `repo:Menzi-Thami@43884343/start-line@1410876756:environment:production` (GitHub now puts the owner and repo
  IDs in the subject, so a deleted-and-recreated repo with the same name can't inherit the trust), and the
  environment only accepts runs from `main`.
- It holds **Website Contributor on the API app only**, plus **firewall rules on the SQL server only**: it can't
  change the database server's settings, the resource group or anything else in the subscription.
- The SQL firewall lets in only the API's outbound addresses (`infra/sql-firewall.bicep`, one `api-outbound-*` rule
  per address), not "Allow Azure services". Staging's API shares the plan, so the same rules cover it. Removing a rule
  from Bicep doesn't delete it from Azure, so after a plan change (new tier or region) redeploy `infra/main.bicep` and
  delete any `api-outbound-*` rule for an address the plan no longer lists.
- The firewall rights exist because GitHub's runners don't use the API's addresses (error 40615, first seen
  13 Nov 2026 from an AWS address), so nothing would let the migration in. Each deploy opens a rule for its own
  runner's address and removes it straight after migrating. The role is `infra/sql-firewall-deploy-role.json`; set it
  up once (one identity serves staging and production):
  ```bash
  az role definition create --role-definition infra/sql-firewall-deploy-role.json
  az role assignment create --assignee 7f076390-5180-4af6-b078-67c1661931e8 --role "Taperday deploy SQL firewall rules" --scope "$(az sql server show -g rg-taperday -n sql-taperday-3ghg5t --query id -o tsv)"
  ```
- In the database it is a user with `db_ddladmin` (to run migrations) plus read/write. The API itself still only
  has read/write.

Migrations run before the new API starts, so **keep them additive** (add columns and tables; drop old ones in a
later release, once nothing reads them).

If a setting changes (for example a new domain), update the environment's variables in GitHub (Settings →
Environments → production) and the CSP in `client/public/staticwebapp.config.json`.

## Staging, then production

Two long-lived branches, one per environment:

1. **`staging`**: open pull requests against `staging`. CI runs on the PR; each merge (or push) deploys to **staging**
   (`deploy-staging-only.yml`), then `scripts/smoke.sh` checks it: the website loads and may call its API, the API reaches
   its database, lists races and builds a plan, the email logo is there. Try the change on the staging site.
2. **`main`**: when staging looks right, press **Actions → 3 - Release to production → Run workflow** (`release.yml`, on `main`). It
   checks staging passed its smoke check for that exact commit, merges `staging` into `main`, deploys it to
   **production** and smoke-checks production. Nothing reaches production until it's pressed. (Merging a pull request
   into `main` by hand deploys nothing; run **Ops - Redeploy production**, `deploy.yml`, if that is what you want.)

All three call `deploy-environment.yml`. Production never deploys from `staging`, and staging never deploys from `main`. Staging costs nothing extra:

| Piece | Production | Staging |
|---|---|---|
| API | `app-taperday-api-3ghg5t` | `app-taperday-api-staging-3ghg5t`, on the same free F1 plan |
| Database | `sqldb-taperday`, Basic, always on | `sqldb-taperday-staging`, the free serverless offer; **pauses** when its monthly allowance runs out instead of billing |
| Website | `taperday.run` | Static Web Apps environment `staging`: `https://icy-grass-0c32e680f-staging.eastus2.1.azurestaticapps.net` |
| GitHub environment | `production` (branch `main` only; no reviewer) | `staging` (branch `staging` only) |

Staging has **no Strava, email or push-test settings**, so it can never reach a real runner, send an email, or touch
Strava's athlete limit. Its database starts empty; sign up on the staging site with a test account.

To release: run **release**. It refuses if staging's check hasn't passed for that commit (tick the override to go
anyway) or if `staging` and `main` conflict (merge `main` into `staging` first). A failed production check turns the run
red; fix forward on `staging` and release again.
To hold production for a risky change, add yourself as a required reviewer on the production environment for that
release and remove it after. Keep `staging` up to date with `main` (merge `main` into it) after any fix made straight on
`main`. Run the check yourself with `scripts/smoke.sh <site> <api>`.

### One-time setup (done by the owner; permission changes can't be automated here)

1. **Database access**, in the portal: SQL databases → `sqldb-taperday-staging` → Query editor, signed in as the Entra
   admin:
   ```sql
   CREATE USER [app-taperday-api-staging-3ghg5t] FROM EXTERNAL PROVIDER;
   ALTER ROLE db_datareader ADD MEMBER [app-taperday-api-staging-3ghg5t];
   ALTER ROLE db_datawriter ADD MEMBER [app-taperday-api-staging-3ghg5t];
   CREATE USER [Taperday GitHub deploy] FROM EXTERNAL PROVIDER;
   ALTER ROLE db_ddladmin ADD MEMBER [Taperday GitHub deploy];
   ALTER ROLE db_datareader ADD MEMBER [Taperday GitHub deploy];
   ALTER ROLE db_datawriter ADD MEMBER [Taperday GitHub deploy];
   ```
2. **Deploy permission on the staging API only**:
   ```bash
   az role assignment create --assignee 7f076390-5180-4af6-b078-67c1661931e8 --role "Website Contributor" --scope "$(az webapp show -g rg-taperday -n app-taperday-api-staging-3ghg5t --query id -o tsv)"
   ```
3. **Trust the staging environment** (Azure: app registration *Taperday GitHub deploy* → Certificates & secrets →
   Federated credentials), or:
   ```bash
   az ad app federated-credential create --id 7f076390-5180-4af6-b078-67c1661931e8 --parameters '{"name":"github-staging","issuer":"https://token.actions.githubusercontent.com","subject":"repo:Menzi-Thami@43884343/start-line@1410876756:environment:staging","audiences":["api://AzureADTokenExchange"]}'
   ```
4. **Website token for staging**: copy the `AZURE_STATIC_WEB_APPS_API_TOKEN` secret into the `staging` environment
   (Settings → Environments → staging → Add secret). The same token deploys every environment of the site.
5. **Sign-in redirect**: in the External ID tenant, app registration for the website → Authentication → Single-page
   application → add `https://icy-grass-0c32e680f-staging.eastus2.1.azurestaticapps.net` (and `/` variants as for
   production).
6. **No approval click**: Settings → Environments → production → Required reviewers left empty (removed 2 Nov 2026);
   the staging smoke check gates production instead.

## Investigating a failed deploy

Open the latest failed run under **Actions → 3 - Release to production** (or **2 - Deploy staging**), expand the red step, and copy its name and error message.
Check the commit shown on the run: rerunning an old run uses its old workflow, even after a fix has merged.
Use **Run workflow → main** to test the current workflow after resolving the cause.

| Failure | What to check |
|---|---|
| Job never starts; billing or minutes message | Repository owner's Actions usage and spending limit. This repository previously exhausted its included minutes. |
| Install .NET | Exact SDK download error. The current workflow uses Microsoft's current install script and an exact version to avoid the old storage URL. |
| Build API / Build website | First compiler or dependency error. Reproduce with `dotnet publish src/StartLine.API -c Release` or `cd client && npm ci && npm run build`. |
| Azure login | The `production` environment's Azure IDs and the app registration's federated credential subject described above. |
| Allow migration runner through SQL firewall | `AuthorizationFailed` on `firewallRules/write` means the deploy identity is missing the firewall role (see above). |
| Migrate database | SQL error code: 40613 means waking; 40615 means firewall; authentication or permission errors need the deploy identity's database access checked. |
| Database reports free monthly allowance exhausted | Wait for the portal's displayed allowance reset or explicitly choose a paid database tier. Retries and workflow changes cannot replenish the allowance. |
| Deploy API / Deploy website | Azure role assignment, correct app name, or the Static Web Apps deployment token, according to the error. |
| Smoke test | API startup/application logs and database connectivity; a successful upload alone does not establish a healthy API. |

A cloud coding environment reporting `api.github.com: Forbidden` is a separate network-access problem:
allow `api.github.com` in that environment's network settings, then save and publish the configuration.
It prevents reading Actions logs and opening PRs through the API; it does not explain a deploy failing on a GitHub runner.
Share the run URL and failed-step error, never deployment tokens or connection strings.

The 28 October 07:51 UTC website-build failure (`TS2769`, `Home.test.tsx`, unsupported `exact` in
`ByRoleOptions`) was fixed in commit `49f4882`, now merged into `main`. It was a TypeScript query-options
error, not an Azure database error. Build the latest `main` rather than rerunning that historical run.

The free database intentionally uses `freeLimitExhaustionBehavior: AutoPause` in `infra/main.bicep`.
In Azure Portal → SQL databases → the Taperday database, check the free-offer usage and reset date.
When the allowance is exhausted, account storage and migrations cannot work until service resumes.
Keep this setting to stay within the free offer; opting into continued use or switching to a paid tier is a billing
decision. Do not repeatedly deploy to try to wake a database that has exhausted its monthly allowance.
Once SQL is available again, run the current `main` deploy and check both migration success and `/health/ready`.

Reviewed failed runs on 28 October 2026:

| Run | Commit | Failed step | Status |
|---|---|---|---|
| [#87](https://github.com/Menzi-Thami/start-line/actions/runs/40652724346) | `15803d4` / PR #102 | Build website | Supplied log confirms TS2769; fixed by `49f4882` in PR #103. |
| [#88](https://github.com/Menzi-Thami/start-line/actions/runs/40654775545) | `85028cf` / PR #103 | Migrate database | Website build passed; migration failure is consistent with the owner's reported exhausted SQL free allowance. |
| [#89](https://github.com/Menzi-Thami/start-line/actions/runs/40658110835) | `54bff8c` / PR #104 | Migrate database | Same failed step; restore SQL availability before a new deploy. |

Failed-step names were verified from the GitHub website's job annotations. Detailed logs require signed-in
access and were unavailable to this environment; the quota diagnosis is based on the owner's Azure report.
Past red runs remain historical failures after their cause is fixed. A successful new run on current `main`
establishes recovery; rerunning the old build-failing revision does not include the fix.

## Deploying the code by hand

Only needed if the workflow is broken.

**API**: publish, zip, upload. (Use Windows' `tar`, not PowerShell's `Compress-Archive`, whose zips Linux unpacks badly.)

```bash
dotnet publish src/StartLine.API -c Release -o publish
(cd publish && tar -a -c -f ../api.zip *)
az webapp deploy -g rg-taperday -n <apiName> --src-path api.zip --type zip --restart true
```

The first request after a deploy (or after the free tier sleeps) takes 30 to 40 seconds.

**Website**: the sign-in settings are baked in at build time, so build with the production values and upload
with the Static Web Apps CLI. The deployment token is a secret: pass it through the environment, never print it.

```bash
cd client
VITE_SITE_URL=<webUrl> VITE_API_BASE_URL=<apiUrl> VITE_AUTH_CLIENT_ID=<web-client-id> VITE_AUTH_AUTHORITY=https://<subdomain>.ciamlogin.com/<tenant-id>/ VITE_AUTH_SCOPE=api://<api-client-id>/Plans.ReadWrite npm run build
export SWA_CLI_DEPLOYMENT_TOKEN=$(az staticwebapp secrets list -n <webName> -g rg-taperday --query properties.apiKey -o tsv)
npx @azure/static-web-apps-cli deploy ./dist --env production
```

`client/public/staticwebapp.config.json` sets the website's security headers. Its Content-Security-Policy names
the API and sign-in hosts; **update it when either changes** (for example when taperday.run goes live), or the
site will load but sign-in and saving will silently fail.

`VITE_SITE_URL` is the address link previews (Open Graph and Twitter cards) use for their image. It defaults to
https://taperday.run, which is live (registered at Spaceship, 20 Oct 2026), so it needn't be set. The image itself
is `client/public/og-image.png` (1200 x 630). The CSP needs no change for it: crawlers fetch it directly.

### Checking it worked

- `<apiUrl>/health/ready` says `Healthy` (the API reached the database with its managed identity).
- `<apiUrl>/api/v1/me` answers 401 with `WWW-Authenticate: Bearer` (real sign-in is switched on).
- On the website, **Sign in** opens the Taperday sign-in page. If nothing happens, check the browser console
  for `endpoints_resolution_error`: the authority is missing the tenant ID (see `docs/accounts-setup.md`).

## Basic database: storage and performance

Basic has no free monthly vCore-seconds allowance to preserve. Keeping it online does not itself fill its storage.
The 2 GiB limit is total stored data and indexes, not a monthly allowance that resets. Reaching it can prevent
new saves, even while the database is online. The API's free F1 tier can still sleep independently.

After changing the database tier in Azure Portal, verify its pricing tier and actual storage used. Run
[`infra/database-storage-report.sql`](../infra/database-storage-report.sql) in the database's Query editor
or an authorised SQL client for used/allocated/maximum data space and the largest tables. This report reads
metadata only; it does not delete user records or set up automatic monitoring. Database metadata permissions
are required. Do not run development or integration tests against the production database.

Recommended monitoring in Azure Portal → database → Monitoring → Metrics / Alerts:

- Track **Data space used percent**; configure warnings at 70% and urgent notifications at 85%, with an action
  group delivering to the operator. Review the alert cost before creating resources. No alert is installed by this template.
- Track **DTU percentage** for sustained processing pressure. Basic can become slow before its storage is full.
- Record storage growth weekly during the initial launch, then choose a review interval from the observed growth.
  Upgrade with headroom before the storage limit is reached. Keep actual user plans and running history intact;
  remove only data whose existing retention rules allow expiry.

Activity imports already discard original files and GPS recordings, retaining summaries, splits and best efforts.
Profile images are capped at 96 KiB. Strava copies have an existing seven-day cache lifetime. These controls help
limit storage but do not establish how many users fit; measure the real database before forecasting capacity.

Use `/health/live` for regular uptime checks; reserve `/health/ready` for deployment and dependency readiness.
This remains useful on Basic because routine probes need not spend its limited processing capacity on SQL.
Keep idle background workers asleep and deployments behind validation. Buying Basic removes the sleep/budget
constraint, not the need to protect production data or monitor performance.

The `free` database option remains available only by explicitly passing `databaseTier=free` for a suitable new
environment. The sleep and allowance guidance below applies to that option, not to the Basic production database.

## Keeping the free API awake

On F1, Azure unloads the API after about 20 minutes without a request, and F1 has no Always On. **Production** is kept
loaded for free by an Application Insights **URL ping test**, `keep-taperday-api-awake` ([infra/keep-awake.bicep](../infra/keep-awake.bicep)),
which calls `/health/live` every 5 minutes from one location. Staging is deliberately left to sleep (below), so its first
request after idle takes 30 to 40 seconds.

- **Why not only the GitHub schedule:** "Ops - Keep production API awake" (`.github/workflows/recap-wake.yml`) is set for
  every 10 minutes, but GitHub ran it only 1 to 4 times a day in November 2026, so the API slept and morning reminders
  went out late or not at all (telemetry on PR #340). The workflow stays as a free backup.
- **Keep it a ping test.** Ping tests are free on Azure Monitor pricing and supported until 30 September 2028. A
  *standard* test is billed per run (about $0.0008 in South Africa, roughly $7 a month at this frequency). Its results
  add about 0.02 GB a month of logs, well inside the workspace's 5 GB free allowance and 0.15 GB daily cap. No alert rule
  on it: those are billed. Before 2028, replace it with a free outside monitor (for example UptimeRobot's free plan).

- The ping goes to `<apiUrl>/health/live`.
- **`/health/live`, never `/health/ready`.** `live` runs no checks and never touches the database (`Program.cs`),
  so the pings cost almost no CPU: a second or two a day of F1's 60 CPU minutes. `ready` queries the database, and
  keeping the database awake would use up the free offer's 100,000 vCore-seconds in two or three days, after which it
  stays paused until the next month.
- The ping must come from outside Azure. A timer inside the API can't wake it: once F1 unloads the API, nothing in
  it runs.
- **A scheduled GitHub Action is free only while the repository is public.** Every run bills at least a minute, so
  pinging every 10 minutes is about 4,300 minutes a month, over a private repository's 2,000 free ones. If the
  repository goes private, delete the schedule and use an outside monitor (for example UptimeRobot's free plan).
- **Never staging.** Staging still uses the free serverless database, and the race calendar sync in a loaded API can
  wake it; kept awake, it would use up the month's allowance and pause.

**Production SQL Basic does not auto-pause.** The earlier 47 s wake measurement (23 Oct 2026) was from the
previous free serverless database, not the upgraded production tier. Staging still uses the free serverless option.
The production API remains on App Service F1 and may sleep independently of SQL. A returning runner's account
request can therefore be slow even when SQL is online. The account-loading UI (`SignInWait`) checks `live` then
`ready` and offers retries on slow loads; do not diagnose SQL auto-pause from a generic fetch timeout.

## Reminders (Web Push)

Runners can turn on a reminder of the day's run (and a Monday "new week" nudge) in Account. It's off until a VAPID key
pair is set; without one, Account doesn't offer it and nothing is ever sent. Web Push itself is free: the browsers'
push services (Google, Apple, Mozilla, Microsoft) carry the messages at no charge.

1. **Make a key pair, on your laptop.** Never commit it, paste it in a chat, or put it in `appsettings`:
   ```bash
   npx web-push generate-vapid-keys --json
   ```
   It prints `publicKey` (65 bytes, base64url) and `privateKey` (32 bytes, base64url).
2. **Set them in the API's App Service settings** (Taperday CLI profile, as above). Put the values in shell variables
   first, so they aren't typed into the command itself:
   ```bash
   az webapp config appsettings set -g rg-taperday -n <apiName> --settings \
     Push__PublicKey="$VAPID_PUBLIC" Push__PrivateKey="$VAPID_PRIVATE" Push__Subject="mailto:<contact email>"
   ```
   `Push__Subject` is how a push service can reach you about Taperday's pushes (a `mailto:` or `https:` address). The
   API checks all three at start and won't start with a malformed key.
3. **Data Protection must be wrapped by Key Vault** (`DataProtection__KeyVaultKeyUri`, already set for Strava): devices'
   push addresses are encrypted with the same key ring as Strava tokens, under their own purpose.

**What reminders say.** The day's run with its distance and pace range in the runner's units, then the plan's own words for
it; race day with the goal pace; and, for runners who tick it, a Monday note: the week number and phase, last week's
check-ins, this week's distance, key sessions and long run, and today's run. `Push__IncludeRunData=true` adds what comes
from runs: the coach's call (made on Monday morning if the runner hasn't opened the plan yet, so the plan page then shows
the same one), the plan as the coach has it, and last week's distance run. It's **off** until Strava confirms that
pushing a runner their own synced data to their own device is fine (`docs/strava-sync.md`).

Keep the key pair for good. A browser subscribes with the public key, so a new pair stops every existing device, and
each runner would have to turn reminders off and on again.

**Timing on the free plan.** A background worker sleeps until the next reminder is due. On F1 that only works while
the API is loaded, which is what the uptime ping on `/health/live` (above) is for. If the API slept anyway, reminders
still due that day go out as soon as it starts again (late, never twice); a day it slept through entirely is skipped.

**Database cost.** The worker never polls. It reads the database when the API starts, when a reminder is due, and when
a runner changes a plan, a time zone or a device, so the free database can still pause. Each wake keeps the database up
for its 60-minute pause delay: about 1,800 vCore-seconds at 0.5 vCore, under 2% of the monthly 100,000. Reminders at
the same time share a wake, and days with nothing in a runner's plan don't wake it. With a handful of runners who
mostly open Taperday after their reminder anyway, that's well inside the allowance; if many runners pick many
different times, watch the database's usage.

## Going live

The database defaults to Basic; buying it in the portal does not require a change to API hosting. If upgrading
API hosting as well, explicitly choose `-p apiSku=B1 databaseTier=basic` and review that additional cost first.
Check stored data fits within 2 GiB before converting to Basic, and retain the existing database rather than
deleting/recreating it. Changing the database tier moves the data with it; the free offer can't be switched back
on for the same database afterwards. After SQL is available, run the current `main` deploy and verify migrations
and `/health/ready`; old failed runs remain historical failures.

## Why things are set up this way

- **No passwords anywhere.** The database only accepts Entra sign-ins; the API uses its managed identity.
- **Health probes use `/health/live`**, which never touches the database. Probing `/health/ready` every minute
  would stop the free database from ever pausing and use up its monthly allowance in about two days.
- **`ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`**: App Service's front end forwards each runner's real IP, so rate
  limits apply per runner instead of to everyone at once.

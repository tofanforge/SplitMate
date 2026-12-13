# Nuvoro

A Splitwise-style app for sharing expenses with friends and groups, with live updates across devices.

- **Backend:** ASP.NET Core 10 Web API · EF Core + SQL Server · ASP.NET Core Identity · JWT + rotating refresh tokens · SignalR
- **Frontend:** Ionic 9 + Angular 22 (standalone, signals) — works as a mobile-friendly web app; can be packaged for Android/iOS with Capacitor
- **Hosting (all free):** Render (API, Docker) · Azure SQL Database free offer · Netlify (web) · Brevo SMTP (email, optional) · Google sign-in (optional)

## Features

| Area | What works |
|---|---|
| Accounts | Sign up / log in with email or with a **phone number and a code sent on WhatsApp** (SMS as a fallback), Google sign-in, forgot & reset password by email, change password, profile + default currency, logout everywhere on password reset, login lockout and rate limiting |
| Friends | Add by email (people without an account get an invite and a placeholder that they claim when they sign up), balances per friend with per-group breakdown, settle up, **settle all**, reminders, remove friend (only when settled) |
| Groups | Create (Home / Trip / Couple / Other), default currency, add/remove members, join by invite link, leave (only when settled), delete, **simplify debts** on/off, balances, suggested payments, totals, CSV export |
| Expenses | Split **equally, by exact amounts, percentages, shares or +/- adjustments**; one or **multiple payers**; group or non-group; categories; notes; date; **repeating expenses** (daily → yearly); comments; delete & restore |
| Editing | Anyone in the group (or the friends involved) can fix an expense: amount, currency, description, date, who paid, how it is split, and **who is in it** (including adding someone new by email, who is invited to the group). Payments can be edited too. Every edit is recorded in the expense's **History** and the activity feed with exactly what changed (e.g. "amount INR 900.00 → INR 1,200.00; added Carol to the split"), and balances update live for everyone |
| Payments | Record settle-up payments between any two group members, or with a friend |
| Activity | Feed of everything that affects you with "you owe / you get back" impact, unread badge, toasts |
| Real time | Every change is pushed over SignalR (WebSockets) to all affected users; open screens refresh automatically |
| Notifications | **Push** (Web Push: arrives even when the app is closed; browsers, installed web app on Android/Windows/Mac, iPhone from iOS 16.4 when added to the Home Screen; **Firebase Cloud Messaging in the Android app**; system notifications in the desktop app), **email** and **text messages (SMS)**. Each person chooses per channel which events reach them (new expenses, edits/deletions, payments, comments, groups & friends, reminders); phone numbers are verified with a code. Money notifications only go to the people involved. Sent in the background, so the app never waits for them |
| Money | Per-currency balances, exact cent rounding (largest-remainder), **currency conversion**: see everything in your own currency at today's rates, and convert a group's balances into one currency (recorded as payments everyone can see). Rates: open.er-api.com, falling back to Frankfurter (ECB); no API key |
| Receipts | **Scan a receipt** on the phone (on-device text recognition, free and offline): fills in the place, date, total and line items. **Itemized split**: tap who had each item; tax, tip and service charge are shared in proportion. **Receipt photos** attached to expenses (Cloudinary free tier, up to 10 per expense) |
| Insights | Spending charts by month, category and group (your share, what you paid, total cost), for this month / 3 / 12 months / all time, per currency or converted |
| Budgets | Monthly limits for all spending or one category, progress bars, and a notification at 80% and 100% |
| Search | Search every expense across groups and friends by description, note, item or group name, with category, date and expense/payment filters |
| Extras | Default split per group (e.g. 60/40), automatic category from the description or receipt, **UPI pay** on Settle up (opens any UPI app with the amount filled in, then records the payment), light/dark/system appearance, offline view of saved data |

## Project layout

```
src/
  SplitMate.Domain/          Entities, split calculator, balance/debt-simplification engine (pure, unit tested)
  SplitMate.Application/     DTOs, service interfaces, options, exceptions
  SplitMate.Infrastructure/  EF Core DbContext + migrations, Identity, services, SMTP, recurring-expense worker
  SplitMate.API/             Controllers, JWT auth, SignalR hub, rate limiting, error handling
tests/SplitMate.UnitTests/   Split and balance tests
client/                      Ionic Angular app
Dockerfile, render.yaml      API deployment (Render)
client/netlify.toml          Web deployment (Netlify)
```

## Run locally

Prerequisites: .NET 10 SDK, Node 24+, SQL Server Express (connection string in `src/SplitMate.API/appsettings.Development.json`).

```powershell
dotnet run --project src/SplitMate.API --launch-profile http     # API on http://localhost:5271 (Swagger at /swagger), migrates the DB on start
```

```powershell
cd client; npm install; npm start                                  # web app on http://localhost:4200
```

Run the tests:

```powershell
dotnet test
```

Without SMTP configured, emails (invites, password reset links, notifications) are written to the API log instead of being sent. In development, push uses the keys in `appsettings.Development.json` and SMS uses the `log` provider, so verification codes appear in the API log.

Push notifications need the service worker, which only runs in the production build. To try them locally: `cd client; $env:API_URL="http://localhost:5271"; npm run build:web; node scripts/serve-dist.mjs`, then open http://localhost:8100 and turn on push under **Account → Notifications**.

## Deploy for free

### 1. Database — Azure SQL Database (free offer)
1. In the Azure portal create an **Azure SQL Database** and choose **"Apply free offer"** (100,000 vCore-seconds + 32 GB per month, serverless; set it to *auto-pause* when the free limit is reached so you're never charged).
2. Under the server's **Networking**, allow **Azure services and resources to access this server** and add a firewall rule allowing Render's outbound IPs (or `0.0.0.0–255.255.255.255` if you accept that risk; the DB still requires a password).
3. Copy the **ADO.NET** connection string (SQL authentication).

### 2. API — Render
1. Push this repo to GitHub.
2. In Render: **New → Blueprint**, pick the repo; it reads `render.yaml`.
3. Fill in the prompted values:
   - `ConnectionStrings__DefaultConnection` — the Azure SQL string (add `Connection Timeout=60;` — the free DB pauses when idle).
   - `App__ClientUrl` and `App__AllowedOrigins__0` — your Netlify URL (e.g. `https://splitmate-7k3q.netlify.app`).
   - Optional email (Brevo free plan, 300 emails/day): `Email__Host=smtp-relay.brevo.com`, `Email__UserName`, `Email__Password` (SMTP key), `Email__FromEmail` (a verified sender).
   - Optional Google sign-in: `GoogleAuth__ClientId` (Google Cloud console → OAuth client ID → Web; add your Netlify URL as an authorized JavaScript origin).
   - Push notifications (free): run `dotnet run --project src/SplitMate.API -- --generate-vapid-keys` once and paste the two values into `Push__PublicKey` and `Push__PrivateKey`. Keep the pair forever: new keys make every device subscribe again. Optionally set `Push__Subject` to `mailto:you@example.com`.
   - Optional text messages: SMS is never truly free. With a [Twilio](https://www.twilio.com) trial (free credit; it can only text numbers you verify in Twilio) set `Sms__Provider=twilio`, `Sms__AccountSid`, `Sms__AuthToken` and `Sms__From` (your Twilio number). Leave `Sms__Provider` empty to hide SMS. Paid Twilio is about $0.008–0.08 per message depending on the country.
4. `Jwt__Key` is generated automatically. Migrations run on startup.
5. Render's own auto-deploy is off (`autoDeploy: false`); the CI/CD pipeline deploys only commits that passed the tests. Copy the service's **Settings → Deploy Hook** URL for the `RENDER_DEPLOY_HOOK_URL` secret (see [CI/CD](#cicd)), or click **Manual Deploy** yourself.

Free Render services sleep after ~15 minutes without traffic; the first request after that takes up to a minute. The app retries and reconnects automatically.

### 3. Web app — Netlify
With the CI/CD pipeline (recommended), GitHub Actions builds the site and uploads it to Netlify:
1. In Netlify: **Add new site → Deploy manually** and drop any folder (it's replaced by the first CI deploy). Rename it to a free name (e.g. `splitmate-7k3q` → `https://splitmate-7k3q.netlify.app`); short names such as `splitmate` are already taken.
2. Copy **Site configuration → Site ID** for the `NETLIFY_SITE_ID` secret, and create a token under **User settings → Applications → Personal access tokens** for `NETLIFY_AUTH_TOKEN`.
3. Make sure the Netlify URL is in the API's `App__AllowedOrigins__0` and `App__ClientUrl`.

Without CI/CD you can instead **Import from Git** with base directory `client` and an `API_URL` environment variable; `client/netlify.toml` holds the build settings.

## CI/CD

`.github/workflows/ci-cd.yml` runs on every pull request and every push to `master`:

```
pull request ─► API build + tests ─┐
                Web build ─────────┼─► (push to master only) Deploy API ─► Deploy web ─► Smoke test
                Docker build + run ┘     Render deploy hook,    Netlify API     /health, SPA route,
                                         waits for new commit    upload          env.js, headers
```

- **CI** compiles the API in Release mode, runs the unit tests (results uploaded as an artifact), builds the web app, and builds the API Docker image and starts it to check `/health`.
- **CD** happens only on `master` and only when every CI job is green. The API deploys first and the job waits until the API's root URL reports the new commit (`version`), then the exact web bundle CI built is published to Netlify, then a smoke test checks production.
- Concurrent pushes queue up; a production deploy is never cancelled half-way. Superseded PR runs are cancelled.
- Dependabot (`.github/dependabot.yml`) opens weekly grouped update PRs, which go through the same checks.
- Tags `v*` build the Android/iOS/Windows/macOS apps and attach them to a GitHub Release (`apps.yml`).

One-time setup in **GitHub → Settings → Secrets and variables → Actions**:

| Kind | Name | Value |
|---|---|---|
| Variable | `API_URL` | Render URL, e.g. `https://splitmate-api-zwf2.onrender.com` (Render adds a suffix when the name is taken) |
| Variable | `WEB_URL` | Netlify URL, e.g. `https://splitmate-7k3q.netlify.app` |
| Secret | `RENDER_DEPLOY_HOOK_URL` | Render service → Settings → Deploy Hook |
| Secret | `NETLIFY_AUTH_TOKEN` | Netlify personal access token |
| Secret | `NETLIFY_SITE_ID` | Netlify site ID |

Until the secrets exist, the deploy jobs are skipped with a notice and the pipeline stays green. Recommended: protect `master` (**Settings → Branches → Add rule**) and require the *API build & tests*, *Web build* and *Docker image & smoke test* checks, so nothing reaches production without passing.

To release the apps: `git tag v1.0.0; git push origin v1.0.0`.

## Apps for every platform

One codebase (`client/`) ships everywhere. Every version talks to the same API, so changes show up live on all devices.

| Platform | How it's packaged | Where to build it |
|---|---|---|
| Any browser | Web app on Netlify | anywhere |
| Windows, macOS, Android, iOS, ChromeOS | **Installable web app (PWA)**: open the site, then *Install app* (Chrome/Edge) or *Share → Add to Home Screen* (iPhone Safari) | nothing to build |
| Windows | Electron installer + portable `.exe` (`client/electron`) | Windows PC or GitHub Actions |
| macOS | Electron `.dmg` (Intel + Apple Silicon) | Mac or GitHub Actions |
| Android | Capacitor app (`client/android`) → `.apk` | Android Studio or GitHub Actions |
| iOS / iPadOS | Capacitor app (`client/ios`) | Mac with Xcode (signing needs an Apple account) |

All app builds need the URL of your deployed API (and optionally the web URL for invite links):

```powershell
$env:API_URL = "https://splitmate-api-zwf2.onrender.com"; $env:WEB_URL = "https://splitmate-7k3q.netlify.app"
```

**Windows desktop** (from `client/`): `npm run build:desktop`, then `cd electron; npm install; npm run dist:win` → `electron/release/SplitMate Setup 1.0.0.exe`. Use `npm run desktop` to run it without packaging.

**macOS desktop** (on a Mac): same as above with `npm run dist:mac` → `.dmg`. The build is unsigned, so the first time, right-click the app and choose **Open**.

**Android**: install Android Studio, then `npm run build:mobile` and `npm run android` and press ▶ to run on a phone or emulator. To get an installable `.apk` use *Build → Build APK(s)*. Publishing to Google Play needs a one-time $25 developer account.

**iOS**: on a Mac with Xcode, `npm run build:mobile` and `npm run ios`. With a free Apple ID you can install on your own iPhone (it must be re-installed every 7 days). Distributing through TestFlight or the App Store needs the paid Apple Developer Program ($99/year). The no-cost way to put Nuvoro on iPhones is the PWA (*Add to Home Screen*).

**Build everything in the cloud (free)**: push the repo to GitHub, set repository variables `API_URL` and `WEB_URL`, and run the **Build apps** workflow (`.github/workflows/apps.yml`) from the Actions tab. It produces the Android APK, Windows installer, macOS DMG and an iOS simulator build as downloadable artifacts. Pushing a tag like `v1.0.0` also attaches them to a GitHub Release.

Notes:
- Packaged apps need the API on **HTTPS** (Android blocks plain HTTP). Use the Render URL, not `localhost`.
- "Continue with Google" is only offered in the browser/PWA version, because Google blocks its sign-in inside embedded app windows. The apps use email and password.
- To change the logo, edit `client/scripts/make-icons.mjs` and run `npm run icons`.

## Configuration reference (API)

| Key | Purpose |
|---|---|
| `ConnectionStrings:DefaultConnection` | SQL Server / Azure SQL connection string |
| `Jwt:Key` | ≥ 32 character signing secret (required) |
| `Jwt:AccessTokenMinutes`, `Jwt:RefreshTokenDays` | Token lifetimes (30 min / 60 days) |
| `App:ClientUrl` | Web app URL used in email links |
| `App:AllowedOrigins` | CORS origins allowed to call the API |
| `App:ApplyMigrationsOnStartup` | Apply EF migrations when the API starts |
| `Email:*` | SMTP settings; leave `Host` empty to log emails instead |
| `GoogleAuth:ClientId` | Enables "Continue with Google" |
| `Push:PublicKey`, `Push:PrivateKey`, `Push:Subject` | Web Push (VAPID) keys; generate with `--generate-vapid-keys`. Empty = no push |
| `Sms:Provider` | `twilio`, `log` (development: SMS, including verification codes, are written to the API log) or empty (off) |
| `Sms:AccountSid`, `Sms:AuthToken`, `Sms:From` / `Sms:MessagingServiceSid` | Twilio credentials and sender |
| `WhatsApp:PhoneNumberId`, `WhatsApp:AccessToken` | WhatsApp Business Cloud API sender for login and verification codes. Empty = codes go by SMS (or nowhere) |
| `WhatsApp:OtpTemplate`, `WhatsApp:TemplateLanguage`, `WhatsApp:CodeButton`, `WhatsApp:ApiVersion` | Approved *Authentication* template name (`login_code`), its language (`en`), whether it has a "Copy code" button (`true`), Graph API version |
| `Firebase:ServiceAccountJson` | Firebase service account key (JSON) for push in the Android app. Empty = no app push |

### Phone login on WhatsApp (Meta)

1. In [Meta for Developers](https://developers.facebook.com) create an app of type **Business** and add **WhatsApp**. Add a phone number that is not already on WhatsApp (or use the free test number while testing; it can only message up to 5 numbers you add).
2. In **WhatsApp Manager → Message templates** create a template of category **Authentication** named `login_code` (language English) with the "Copy code" button, and wait for approval.
3. Create a **System user** in Business settings with a permanent token that has `whatsapp_business_messaging`, and copy the **Phone number ID**.
4. Set `WhatsApp__PhoneNumberId`, `WhatsApp__AccessToken` (and `WhatsApp__OtpTemplate` if you used another name) on the API. Meta charges per authentication message; see its WhatsApp pricing page.

People log in with **Continue with phone**; a new number is asked for a name (email optional). Existing users can add their number under **Notifications → Text** to log in with it too.

### Push in the Android app (Firebase)

1. In the [Firebase console](https://console.firebase.google.com) create a project and add an **Android app** with the package name from `client/capacitor.config.ts` (`appId`). Download `google-services.json` into `client/android/app/` (it is git-ignored) and, for CI builds, save its contents as the `GOOGLE_SERVICES_JSON` repository secret.
2. **Project settings → Service accounts → Generate new private key**, and set the whole JSON as `Firebase__ServiceAccountJson` on the API.
3. Rebuild the APK. In the app, **Notifications → Push notifications** turns it on for that phone.

## Known limitations

- Like Splitwise's free tier: no currency conversion, receipt photos or charts.
- Signing up with an email that someone invited takes over that invited (placeholder) account without first verifying the email address. Google sign-in and password reset do verify it.

# AGENTS.md

> **Where the plan lives:** [`docs/STATUS.md`](docs/STATUS.md) is the single
> forward-looking plan — what is done, what is left, in what order. Start there.
> [`docs/README.md`](docs/README.md) indexes everything else.
> Work is delegated to subagents; the rules for them are in [`docs/agenti.md`](docs/agenti.md).
>
> Documentation is organised per body of work: `docs/features/<name>/README.md`
> records a feature's brief, status and what was done, with `pruzkum.md` /
> `review.md` alongside it only when there is enough to warrant a separate file.
> Cross-cutting documents stay at the root of `docs/` (`testing-plan.md`,
> `nasazeni.md`, `notifications.md`) because they apply across features.
> A feature whose state no longer holds moves to `docs/features/archiv/`.
>
> **Records of finished work are not TODO lists.** Anything under a closed
> feature or `archiv/` describes what happened and why, including what was
> deliberately *not* done — read that before "fixing" something that is
> intentional.

## Scope and current source of truth
- Work primarily in `Demizon.Mvc` (Blazor Server + API in one host); this is the only web host. Flutter talks to it. There is no `Demizon.Api` project any more (removed in `71d9916`).
- Shared layers: `Demizon.Contracts` (DTOs), `Demizon.Core` (business services), `Demizon.Dal` (EF Core + SQLite), `Demizon.Common` (settings/exceptions/helpers).
- Mobile client: `demizon_flutter/`. Its predecessor `Demizon.Maui` was removed on 2027-01-02 (last present in `c7486aa`); Dart comments that name a MAUI file refer to that commit. See `docs/features/flutter-prepis/`.
- Tests: `Demizon.Tests.Unit` (fast logic, must not reference `Demizon.Mvc`), `Demizon.Tests.Web` (anything that needs the web host project, HTTP via `WebApplicationFactory`), `Demizon.Tests.Integration` (real SQLite), `Demizon.Tests.E2E` (Playwright against the running app; open pages with `OpenAsync` and pick files with `SelectFileAsync`, `NetworkIdle` alone does not wait for the circuit), `Demizon.Tests.Memory` (peak memory of the image pipeline, in no `.slnf`, own CI job).

## Architecture map (how data flows)
- UI/API entrypoint: `Demizon.Mvc/Program.cs` wires Razor, Blazor, JWT+cookie auth, hosted services, DB, migrations, WAL mode.
- Controllers in `Demizon.Mvc/Controllers/Api/*` call Core services, then map entities to DTOs via `Demizon.Mvc/Mapping/ContractMappingExtensions.cs`.
- Core DI is centralized in `Demizon.Core/Extensions/CoreServicesRegistrationExtension.cs`; add service registrations there.
- Persistence is centralized in `Demizon.Dal/DemizonContext.cs` + `Demizon.Dal/Extensions/DatabaseServiceConfigurationExtension.cs`.
- Flutter consumes API contracts via dio + retrofit (`demizon_flutter/lib/api/api_client.dart`).

## Project-specific patterns you must follow
- **Core write operations return `Result` / `Result<T>`, never `bool`.** `CreateAsync` and
  `CreateOrUpdateAsync` return `Result<int>` carrying the new key; `DeleteAsync` returns `Result`.
  `Result.ErrorKind` (`None`/`Failure`/`NotFound`/`Rejected`) is what controllers map to a status
  code via `Demizon.Mvc/Extensions/ResultHttpExtensions.cs` — do not parse the error text.
- **Never ignore the returned `Result`.** The compiler will not warn you (C# has no `[[nodiscard]]`,
  and CA1806 only covers `[Pure]` methods, which these are not). Every discarded result used to be a
  place that reported success on a failed write; that is the bug class the type exists to prevent.
  Show `Result.Error` to the user — for a `Rejected` result it is the only actionable information.
- **Core services never throw from write operations.** They swallow, clean the change tracker via
  `DiscardPendingChanges()`, and return a failure. Callers rely on that and wrap none of these calls
  in `try/catch`, so keep entity lookups *inside* the `try` and return `NotFound` for a missing row.
- **Permissions are roles in `MemberRoles`, several per member** (`UserRole`: `Admin`, `ContentManager`).
  A member with no role is an ordinary member, so "any logged-in user" is plain `[Authorize]`, never a
  role list. Use the constants in `Demizon.Mvc/Services/Authentication/RoleNames.cs`, not string literals,
  for new checks. `IsDancer` / `IsMusician` / `IsExternal` describe what someone does in the ensemble and
  are **not** roles. Details: `docs/features/role-clenu/`.
- **Costume store (`docs/features/krojarka/`): costume entities reference members by foreign key only, never by
  navigation.** A required navigation to the soft-deleted `Member` would make `Include` drop the rows of a former
  member who still holds a costume. Resolve names with `ICostumeCatalogService.GetMemberNamesAsync`. Transfer rules
  (who may create, confirm, cancel) live in `CostumeTransferService`; side effects (push) go through `CostumeWorkflow`.
  A write loads the transfer through `LoadFreshAsync` inside its transaction: the circuit context tracks old states and quantities.
  SQLite returns `DateTime` without `Kind` — mark UTC before serialising (`CostumeContractMapping`).
- **A MudBlazor dialog form must validate before closing.** `Required="true"` on a field only draws
  the marker; enforcing it needs a `MudForm` plus a validity check in the OK handler.
- Keep contract boundary strict: API returns `Demizon.Contracts.*` DTOs; do not expose EF entities directly.
- Attendance status contract is lowercase strings (`"yes"|"maybe"|"no"`), parsed in controllers (see `AttendancesController.ParseStatus`).
- Rehearsals are virtual: attendance rows with `EventId == null` and `Date` = midnight of the rehearsal day. **Which days are rehearsals is decided only by `IRehearsalService` / `RehearsalSchedule`** (Friday unless a non-cancelled event covers it, minus `RehearsalCancellation` ranges) — never recompute "is it Friday" elsewhere; it used to be copied five times and the copies drifted. Side effects of calendar changes (Google Calendar, push) go through `Demizon.Mvc/Services/Rehearsal/RehearsalWorkflow.cs`.
- **After updating an event call `EventWorkflow.SyncCalendarAsync`, and delete it only through `EventWorkflow.DeleteAsync`** (`Demizon.Mvc/Services/Events/`). `EventService` alone leaves the event in the members' Google calendars.
- **Event program rows (`EventProgramItems`) are read and written only through `EventProgramService`**, never tracked: the whole list is replaced on save and a stale tracked row in a Blazor circuit would break deleting the event or dance. `Version` is a hash of the stored rows; a mismatch is `ResultErrorKind.Conflict` (409).
- **Sheet music (`Dance.Notation`) is saved only through `DanceService.UpdateNotationAsync`**; the dance form does not know it and `UpdateAsync` leaves it alone. The text being edited lives only in the browser (`sheet-music.js`), never bind it to a Blazor field: a long notation exceeds the SignalR message limit. The app draws it from its own copy of abcjs and of the drawing options (`demizon_flutter/assets/sheet_music`); change both, `AppSheetMusicTests` compares them.
- **An announcement is created only through `AnnouncementWorkflow.CreateAsync`**, which sends the push in the background; `AnnouncementService.CreateAsync` alone notifies nobody. On the web go through `UnreadAnnouncements` when marking as read or counting: it has its own scope, because the menu and the page load at the same time on one circuit context. What is a link in the text is decided in `AnnouncementText.cs` and `text_links.dart`; change both.
- Who is expected to answer attendance (visible in attendance, not external) is `WhereAttendanceExpected()`; whether a member plays or dances is `EventLineupService.Plays`. Do not repeat either condition elsewhere.
- `Event.DateFrom`/`DateTo` are **local Prague wall-clock time**, not UTC (clients send them without offset; `UtcDateConvertExtension` is not applied). Do not convert them from UTC. `Event.MeetingAt` follows the same rule.
- "Today" is `timeProvider.GetEnsembleNow(calendarOptions.Value)`, never `DateTime.Today`: the server runs in UTC.
- `Member.Login` is unique regardless of letter case (`NOCASE`, ASCII only), deleted members included; signing in ignores the case too. Before changing a login call `MemberService.CheckLoginAsync`: `UpdateAsync` itself only fails on the index.
- **Find the signed-in member by `User.GetMemberId()`, never by the login in the cookie.** A cookie lives 30 days and its login may belong to someone else by now.
- Member soft delete is implemented by EF global query filter (`Member.DeletedAt == null`) in `DemizonContext`; avoid bypassing with raw SQL unless intentional.
- **Activity journal (`docs/features/denik-pilotu/`) never stores a password, token, body, query string or field value.**
  A secret in a route must not be a number nor a parameter named `code`, those are stored (`ActivityPath`). At `LogError` with an
  exception only the message template is stored, so put secrets neither into the template nor into `Exception.Message`.
  `ActivityMiddleware` stays outside `UseExceptionHandler`, `AddActivityJournal` stays before all other hosted services, and
  `ActivityRecorder` stays in `App.razor`, not in a layout.
- Audit logging is automatic through `AuditSaveChangesInterceptor`; `ICurrentUserAccessor` is expected to be available in web hosts.
- SQLite concurrency is intentional: app startup calls `EnableWalMode()` so the host and `sqlite3` backup can share the same file.
- `SqliteBusyTimeoutInterceptor` runs on every connection open: never add a PRAGMA there that takes the write lock.

## Auth and client integration details
- MVC host uses cookie auth as default (Blazor) and JWT bearer for `/api/*` (`MvcAuthenticationServicesRegistrationExtension.cs`).
- JWT member id is stored in `ClaimTypes.PrimarySid`; use `User.GetMemberId()` extension. Every role is its own `ClaimTypes.Role` claim; the token response carries them as `roles: string[]`.
- The cookie and the JWT also carry `PasswordFingerprint` (shortened SHA-256 of the stored `PasswordHash`). Sessions are re-checked against the DB (`MemberSessionValidator`): a cookie whose roles or fingerprint no longer match is signed out, a JWT gets 401 (the client refreshes into current roles). A missing fingerprint is invalid. A test that hand-crafts a JWT must therefore use a member that exists in the DB with exactly those roles and that `PasswordHash`; the simplest way is `TokenService.GenerateToken(member)`.
- **A password is changed only through `MemberService.UpdateAsync`**, which revokes the member's refresh tokens and deletes their `DeviceTokens` and `PushSubscriptions` in the same transaction. The device that stays signed in registers again: Flutter in `AuthController.changePassword`, the browser in `PushSubscriptionRestore.razor`. An empty `PasswordHash` in the passed member means "keep the stored one". New passwords go through `ValidationHelpers.ValidateNewPassword` (8 characters; the seed endpoint asks for 12); signing in never checks the length.
- A change that verified the current password goes through `MemberService.ChangePasswordAsync`, which calls `UpdateAsync` and is rejected when the stored hash has changed since. The web profile and the admin do not prove the current password, they call `UpdateAsync`.
- A member may be signed in on several devices: issuing a refresh token does not revoke the others, each one works once. Issue tokens through `TokenIssuer`, not `RefreshTokenService` directly.
- **Refresh token reuse:** a refresh stores `RefreshToken.RotatedAt`; using that token again within a minute only gets 401, later it revokes all refresh tokens of the member. `RotatedAt` is therefore set only by a refresh, never by a logout. Anything that ends all sessions of a member goes through `RefreshTokenService.RevokeAllAsync`, which clears `RotatedAt` so that an older token cannot trigger it again. The hourly cleanup keeps rotated tokens until they expire.
- A page for members needs only `[Authorize]`; what a visitor without access sees is `Shared/AccessDenied.razor`. A link to sign in that should return to a page is built by `SignInReturnUrl.LoginPage`, and the address is trusted only after `SignInReturnUrl.Validate` at the redirect.
- On the web link to `/SignOut`, not `/Logout`: the page first deletes the push subscription of the browser. In the app register and revoke the device token only through `device_registration.dart`.
- `POST /api/auth/logout` revokes only the refresh token it receives. It needs no JWT (it may have expired) and answers 204 even for an unknown token. The issued JWT stays valid until it expires.
- After changing their own password the member stays signed in on that device: the API returns a new `TokenResponse`, the web posts the new password to `/ProcessLogin` (`PasswordChangeSignIn`), because a Blazor circuit cannot write a cookie.
- Flutter token lifecycle: `TokenStorage` + `AuthInterceptor` (proactive refresh 5 min before expiry, fallback on 401). Change the password only via `AuthController.changePassword`, which holds other requests until the new tokens are stored. `AuthController.logout` signs the device out first and only then calls the server, so it works offline. Compare and replace stored tokens inside `AuthInterceptor.withStoredTokens`, and revoke a token pair that arrives too late to be stored (`revokeRefreshToken`).
- Flutter uses hierarchical `go_router` paths in `demizon_flutter/lib/core/routes.dart`. A screen with a record id in its path gets a `key` with that id in `router.dart`: otherwise tapping a notification swaps the record under the same state and an open confirmation dialog acts on the new one.
- Flutter colours: text and tinted backgrounds come from `context.palette` (`DemizonPalette` in `core/theme.dart`),
  never `DemizonColors.textPrimary` / `textSecondary` directly — those are light-theme values and vanish in dark mode.
- The Flutter theme gives `FilledButton` a full-width minimum size. Inside a `Row` override it
  (`FilledButton.styleFrom(minimumSize: const Size(0, 48))`), otherwise layout throws and the whole row disappears.

## Notifications and external integrations
- FCM mobile push: `Demizon.Mvc/Services/FcmService.cs`, device tokens in `DeviceTokens` table, endpoints in `Controllers/Api/NotificationsController.cs`.
- Web Push (browser): `Services/Notification/WebPushSender.cs` uses VAPID settings and `PushSubscriptions`; it is driven by `UnifiedNotificationService` (the only registered notification hosted service).
- **The web push permission is requested only in the native listener at the end of `push-notifications.js`** (`[data-push-toggle]`), never from Blazor: iOS refuses a request that comes after a SignalR round trip. `demizonPush.subscribe` only waits for the answer. MudSwitch handles the keyboard without a click, hence the `keydown` listener.
- Styles for the site opened from the home screen go under `.demi-installed` (set by `installed-app.js`) and use `--demi-inset-*`; a new bar stuck to the top or bottom needs them. Do not put `viewport-fit=cover` into `_Layout.cshtml`, it would change the site in a browser. Details: `docs/features/upozorneni-iphone/`.
- Google Calendar sync is triggered by attendance updates (`AttendancesController`) and OAuth endpoints (`/google/connect`, `/google/callback`) in `Program.cs`.

## Configuration, secrets, and local setup
- MVC config load order is `appsettings.Local.json` -> `appsettings.json` -> `appsettings.{Environment}.json` -> **environment variables** (see `Program.cs`). The trailing `AddEnvironmentVariables()` matters: without it the re-added json files sit after the defaults and silently win over `-e` from Docker.
- `Jwt__SecretKey` has no value in any `appsettings.json` and is required — the host will not start without it.
- The first admin is created through `POST /api/database/seed`, which is gated behind `Bootstrap__SeedToken` and refuses to run once any member exists. Procedure in `docs/nasazeni.md`.
- Use `Demizon.Mvc/appsettings.Local.json.example` as template; real local file is gitignored (`.gitignore`).

## Working commands (from repo root)
- Restore/build main solution: `dotnet restore Demizon.slnx` then `dotnet build Demizon.slnx`.
- The solution is the **XML `.slnx` format** (migrated 2026-09-02); there is no `Demizon.sln` any more.
  Keeping both would make every solution-discovering tool ambiguous (`MSB1011`).
- `dotnet build Demizon.slnx` builds everything. For tests use the filters:
  - `dotnet test Demizon.Backend.slnf` — unit + web + integration. The fast gate; no external dependency.
  - `dotnet test Demizon.E2E.slnf` — Playwright in a real browser. Needs Chromium once:
    `pwsh Demizon.Tests.E2E/bin/Release/net10.0/playwright.ps1 install chromium`.
  E2E is a separate filter on purpose, so the fast gate does not pull a 150 MB browser. CI runs them
  as separate jobs (`.github/workflows/test.yml`).
- Run primary host (UI + API): `dotnet run --project Demizon.Mvc/Demizon.Mvc.csproj` (ports from `Demizon.Mvc/Properties/launchSettings.json`).
- EF migrations: use MVC as startup host, e.g. `dotnet ef migrations add <Name> --project Demizon.Dal --startup-project Demizon.Mvc`.

## Environment traps worth knowing (each cost a debugging session)

- In `Development` **no exception handler is registered** and there is no developer exception page:
  an unhandled exception becomes HTTP 500 with an empty body and nothing in the log. Run the app for
  real and read the console when a test reports an unexplained 500.
- `dotnet run` takes its URL from `launchSettings.json` and ignores `ASPNETCORE_URLS`. Run the built
  dll directly when the port matters.
- Validation attributes on a `record` belong on the **primary constructor parameters**, not on the
  properties. .NET 10 throws while building action metadata for `[property: Required]`, which turns
  every request to that endpoint into a 500 regardless of input.
- The culture of a Blazor **circuit** comes from the request that establishes it (the WebSocket
  handshake on `/_blazor`), not from the `_Host` page request. Content rendered by the circuit
  therefore cannot be language-tested through Playwright, whose header overrides do not apply to that
  handshake. A real browser sends `Accept-Language` there, so users do get Czech.
- A running local host locks the built dlls; stop it before rebuilding.

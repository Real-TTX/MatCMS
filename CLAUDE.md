# CLAUDE.md

Guidance for working in this repository. Keep it in sync with the code — update it whenever
architecture, persistence, the cloud↔instance contract or major data flow change.

## What this repo is

A **monorepo** with two ASP.NET Core 10 applications that share a stack and are developed in
lockstep:

- **`src/MatCMS`** — the CMS. Block-based page editor, templates, plugins, forms, i18n.
  Image `ghcr.io/real-ttx/matcms`, host port 9101. See `src/MatCMS/README.md`.
- **`src/MatCMS.Cloud`** — the control plane for connected MatCMS instances: update watching,
  notifications, profile configuration rollout. Image `ghcr.io/real-ttx/matcms-cloud`, host port
  9100. **Its own `CLAUDE.md` lives in `src/MatCMS.Cloud/` and is the detailed one** — read it before
  touching anything cloud-side.

Both: Razor Pages, SQLite via EF Core with **EF migrations** applied at startup, cookie auth,
Docker-first, no SPA framework and no npm build step. A model change means
`dotnet ef migrations add <Name>` — never `docker compose down -v`, which on the CMS would throw away
the customer's content and on the cloud every instance link. Databases created by the older
`EnsureCreated()` are **baselined** on first start (history table written, the initial migration
recorded without running it) and upgrade normally from there.

## Why they live together

Four things genuinely span both applications, and keeping them in separate repos meant holding them
together by hand:

1. **The wire contract** — now **`src/MatCMS.Shared/CloudProtocol.cs`**, one definition referenced by
   both. It used to be two hand-kept copies with two version constants that had to be bumped
   together; there is nothing left to keep in step. The library is deliberately dependency-free (no
   EF, no ASP.NET): a DTO that needs a package has grown into something that belongs in one of the
   two applications.
2. **The plugin bundle format** — the container shape (manifest entry name, asset folder, the `files/`
   folder for the plugin's further script files and the rule for what path may go in it, size and
   count guards, allowed asset types) is `src/MatCMS.Shared/PluginBundle.cs`. A plugin's further
   script files travel as **one zip entry each under `files/`**, not as a field in the manifest —
   the cloud rewrites `plugin.json` field by field and would flatten a nested object to a string,
   while it copies every other entry byte for byte, so entries survive a cloud round trip untouched.
   The addition is detected by presence and needs no `Format` bump: an older reader skips everything
   outside `assets/` and imports the plugin with its entry file alone, a newer one finds no such
   entries in an old bundle and reads a single-file plugin.
   The manifest additionally carries `Mapping` — a plugin's **folder roles** (folder path → role, see
   `src/MatCMS/Services/PluginMapping.cs`) — as a **string containing JSON, not a nested object**, for
   exactly the reason above. Empty means "never written" and is read as the legacy default (the folder
   `assets` carries the role Assets), so an old bundle and an old backup import unchanged. Note that
   `assets/` remains the fixed folder name **inside the zip and on disk**
   (`appdata/plugin-assets/{Key}/`, served at `/plugin-assets/{Key}/…`); the role only frees the name
   the editor's tree shows for it, which is a label and not a path. The two READERS stay
   separate on purpose: the CMS imports into itself (EF, file system, plugin migration), while the
   cloud only stores and re-packs bundles and edits the manifest **field by field** so properties its
   editor does not surface survive a save. A shared typed manifest class would quietly drop exactly
   those — do not "finish the job" by adding one.
3. **The admin UI** — now **`src/MatCMS.Shared.Web`**, a Razor Class Library holding `site.css`,
   `admin.css`, `admin-list.js`, the CodeMirror and Tabler-Icons bundles, `_IconTrash.cshtml`,
   `_EmptyRow.cshtml` (the "no records" row), `_IconField.cshtml` (the icon picker), `_AboutCard.cshtml` (the "Über …" card
   behind the version at the foot of the sidebar — logo, version, release/nightly/local pill, website, copyright; Matmon's About),
   `_TemplateFiles.cshtml` (the template file editor) and `_ComponentEditor.cshtml` (the whole
   component editor: tabs, fields, field designer and live preview) **with its script,
   `js/component-editor.js`** — what the two applications differ in rides along as `data-`
   attributes on `#field-rows` (field types, the script's own wording, the preview's theme), never
   as a branch on which application is rendering. `_SiteStats.cshtml` renders the visitor statistics
   (tiles, SVG chart, top lists) for the CMS's Admin → Statistik and the cloud's view of a site alike,
   from a `StatsSummary` that `src/MatCMS.Shared/SiteStats.cs` computes once — so the two pages cannot
   disagree about a number (this is why `MatCMS.Shared.Web` references `MatCMS.Shared`).
   `js/file-editor-mobile.js` turns every file tree marked `data-fe` (template editor in CMS and cloud, plugin
   editor) into two steps on a phone — the list, then the open file full screen with back/save in its menu bar,
   wrapped lines and a key bar — as a LAYER over the editors: it only moves what is shown and asks nothing of their
   logic but `window.MatFE.noAutoFocus()` before they focus a just-opened file. Previews write their frame with
   `writeFrame` (detach, set srcdoc, re-insert): a srcdoc change on an attached frame is a history entry, and
   "back" used to step through old previews.
   The shared views take their **wording as strings, not `@T[…]`** — a shared view cannot reference
   either application's `Localizer` type — so each app keeps a thin adapter that looks the keys up
   (`_IconPicker.cshtml`, and the `@{ }` block of the pages using `_ComponentEditor`). The library
   has **no `_ViewImports.cshtml`, so tag helpers are OFF in its views**: `<partial …>` renders
   literally there (it did, once, and the icon field silently stopped being submitted). Use
   `@await Html.PartialAsync(…)`.
   They used to be byte-identical copies kept in step by hand and a `diff`. Both apps reach them at
   `~/_content/MatCMS.Shared.Web/…`; the partial resolves by name as usual. Product-specific assets
   stay put: `cloud.css` in the cloud, the CMS's public-site scripts in the CMS.
4. **The second factor (TOTP)** — the RFC 6238 algorithm is **`src/MatCMS.Shared/TwoFactor.cs`** (secret
   generation, code verification that also returns the matched 30-second step for one-time use, Base32,
   recovery-code hashing), dependency-free like the wire contract, so both apps share ONE implementation
   of security-sensitive crypto rather than two hand-kept copies. The enrolment QR is rendered
   **client-side** from a vendored `qrcode.min.js` in `src/MatCMS.Shared.Web/wwwroot/lib/qrcode/` — the
   cloud ships no image library, so a server-side encoder would have to be added to both. What each app
   keeps to itself: **where the secret lives** (DataProtection-encrypted on its own `User` row; recovery
   codes as SHA-256 hashes), the login challenge (`/login/2fa` + a short-lived encrypted pending cookie),
   the self-service enrolment page (`Admin/Account/TwoFactor`), and the "2FA erforderlich" policy
   (rollable instance setting `security.require2fa` on the CMS; a cloud-wide `CloudSetting` on the cloud,
   enforced by a forced-enrolment gate that also covers the cloud's `/oauth/authorize`). 2FA is per-user
   and **never rides the user rollout** (`ConfigUser` carries no 2FA field; instance users are add-only)
   — and a **restore is add-only for existing accounts**, so neither path can reset a password or strip
   an enrolled admin's second factor. A decrypt failure of the secret (cross-instance restore, lost keys)
   disables only the TOTP branch; the key-independent recovery codes still work, so an admin is never
   hard-locked out. (Known v1 gap: `/api/cloud/link` adoption still authenticates by password alone.)
   **The site's guest-area accounts (`SiteMember`) have their own second factor** on the same algorithm (`Services/MemberTwoFactorService.cs`:
   own encryption purpose, own cache keys, own pending cookie `matcms.m2fa` on path `/anmelden`): set up by the member at `/anmelden/sicherheit`
   (QR, recovery codes once; new codes or switching off only with a current code), asked for at `/anmelden/2fa`. **Every password sign-in of a
   member goes through `MemberService.SignInOrChallengeAsync`** (the sign-in form, the invitation link) — a new one must too, or it walks past the
   code; a plugin's `ctx.Members.SignInAsync` is refused for such an account. An administrator (Admin → Mitglieder) or a plugin
   (`ctx.Members.ResetTwoFactorAsync`) can only switch it OFF. Plugins see it as `PluginMember.TwoFactorEnabled` / `MemberAccount.TwoFactorEnabled`
   and link to `MemberPaths.Security` (`?returnUrl=…&pflicht=1` when their area requires it — the Verein plugin's setting `twoFactor`).

## Layout

```
MatCMS.slnx                      # dotnet build MatCMS.slnx builds everything (apps, libraries, tests)
.dockerignore                    # applies to BOTH images (context is the repo root)
.github/workflows/
  release.yml  dev.yml           # → matcms        (paths: src/MatCMS/** + src/MatCMS.Shared/**)
  cloud-release.yml  cloud-dev.yml  # → matcms-cloud (paths: src/MatCMS.Cloud/** + …Shared/**)
  hosting-module.yml             # tests the module for MatHosting against both apps (paths: src/**), publishes its package from main
Directory.Build.props            # promotes MSB9008 (missing ProjectReference) to an error
src/MatCMS.Shared/               # the cloud↔instance contract, referenced by both
src/MatCMS.Shared.Web/           # the shared admin shell (RCL): css, admin-list.js, vendor libs
src/MatCMS.Plugin.Abstractions/  # the API plugins are written against (CMS image only; no ASP.NET, no EF)
src/MatCMS.HostingModule/        # what MatHosting has to know to run both apps (a NuGet package, in neither image)
tests/MatCMS.Plugins.Tests/      # plugin system tests; tests/Fixtures/RefPlugin = the reference plugin (native)
tests/MatCMS.Cloud.Tests/        # cloud tests (profile inheritance, effective config, mail relay) — in-memory SQLite
tests/MatCMS.HostingModule.Tests/  # starts BOTH apps as programs with what stands in the module: booked, connected, signed in
tools/StoreSign/                 # signs MatCMS Store packages on the operator's machine (the private key never leaves it)
src/MatCMS/                      # each app keeps its own Dockerfile, compose,
src/MatCMS.Cloud/                #   run-*.ps1, VERSION and appdata/ volume
plugins/                         # plugin SOURCES (plugin.csx + meta.json each) + pack.ps1 → store bundle
```

**Every plugin is German AND English** (admin, public pages following `ctx.Locale`, settings labels/help, blocks, PDFs, store
texts): one `(key, De, En)` table registered with `Strings("de"/"en")` (model: `plugins/forum/ForumStrings.cs`) and a test that every
key the code uses has both. A plugin text written in German only is a bug. Setting keys and stored values never change for it.

**MatCMS ships no plugins.** The seeder used to create three (a todo demo, Bewertungen, Google
Bewertungen) and re-wrote the two review plugins' code on every start — a site could never keep its own
fix to one, and an improved version under the same key was silently reverted by the next restart. Their
sources now live in `plugins/` (see its README) and reach a site through the cloud's store or a bundle
import; rows already on existing instances are left untouched. Do not add a plugin back into the
seeder. `plugins/` is not in any workflow's `paths:` — it is not compiled into an image. Since Release B that includes the
shop and the AI bot (`plugins/shop`, `plugins/bot`): they reach a site as the MatCMS Store's signed native packages; only the blog is still built in.

**The seeder's starter content is offered ONCE per site** (the templates MatCMS Modern/MatBusiness/MatTech/MatArt/MatHandwerk and the
example component `cta-box`): remembered in the setting `seed.offered` (`SettingKeys.SeedOffered`, one `kind:name` per line). It
used to be "add when missing" on every start, so a site that deleted them got them back at the next restart. MatHandwerk (`Data/HandwerkTemplate.cs`) is GENERATED from `matcms-websites/_kit/modern.mjs` — regenerate, do not edit by hand; its menu style (Unterstrich/Schlicht/Pillen) is the template parameter `menuStyle`, carried as the header's `data-menu`. A restore MERGES the
marks of the site and of the backup (an old backup must not bring the deletions back). A new starter item gets a new mark.
**Aufräumen also lists stray files** of `appdata/uploads` (no media row owns them, no text names them — another site's pictures
that rode along in a backup from a shared workbench); a restore only ADDS files, so this is the way to get rid of them
(page, and the cloud's `apply_cleanup` with `strayFiles`).

`docker compose up -d --build` inside either app folder still works — but the **build context is the
repo root** (`context: ../..` + `dockerfile: src/<app>/Dockerfile`), because the image needs the two
shared projects next to the app. That is also why the `.dockerignore` lives at the root: a
per-project one no longer applies, and without it every build would upload `.git`, both `appdata`
volumes and all `bin/obj` trees as context.

The **`paths:` filters on the workflows** keep the monorepo cheap: a CMS change never rebuilds the
cloud image, and vice versa. `src/MatCMS.Shared/**` and `src/MatCMS.Shared.Web/**` are listed in
**all four** — both are compiled into both images, so a change there must rebuild both.

**A missing `ProjectReference` is only an MSBuild WARNING (MSB9008).** A Dockerfile that forgot to
copy `src/MatCMS.Shared.Web` therefore built "successfully" and produced an image whose admin had no
CSS at all — the app ran, every page was unstyled. `Directory.Build.props` promotes that warning to
an error; do not remove it. When a project is added, both `COPY` lines (csproj first for the restore
layer, then the folder) go into **both** Dockerfiles.

## The plugin system

Design, status and the traps found while building it: **`docs/plugin-system-v2.md`** — read it before touching
`Services/PluginRuntime.cs`, `Services/Plugins/` or `Services/PluginPackager.cs`.

**One plugin concept, two kinds, one API.** A plugin is a *script* (C#, `.csx`, editable, source in the database) or
*native* (compiled DLLs under `appdata/plugins/{key}/{version}/src/`, not editable). The admin treats them the same
(load/unload, export/import, configuration); both are written against `MatCMS.Plugin.Abstractions`: a script gets the
`IPluginBuilder` as the global `Plugin`, a native plugin implements `IPlugin.Configure`. The older `PluginContext`
members (`AddAdminMenu`, `AddBlock`, …) stay for the plugins already written and register into the same registry.
**Never give the new API a name an old script can see twice**: scripts import `MatCMS.Services`, which already has
`PluginRequest`, so the new request type is `RequestData`.

- **The registry is one slice per plugin** (`PluginRegistry.Begin/Publish/Remove`): a load builds a private slice and
  publishes it in one step, so ONE plugin can be reloaded or unloaded without touching the others. A load that throws
  publishes nothing; a failed reload keeps what ran before — **except** a withdrawn `plugins.allowNative`, which unloads
  ("off" must mean off). Do not go back to "reset everything and re-run all".
- **Plugin routes are not ASP.NET endpoints.** ASP.NET cannot remove an endpoint, so ONE dynamic endpoint
  (`PluginRouteTransformer`, order -100, in front of the CMS's `/{slug?}`) asks the registry. Public routes need a fixed
  first segment and may not claim `PluginRoutePattern.Reserved` (admin, api, login, uploads, …). Admin pages live at
  `/admin/p/{key}/…`.
- **Plugin bundles: scripts keep Format 1 exactly** — older instances and the cloud's store editor read them, and an
  older reader IGNORES `Format`, so a new shape would import there as an empty plugin. Only native bundles are new
  (`Kind: native`, `src/`, `Entry`, `Sha256`; `Code` carries a line that tells an older reader why it cannot run).
  New manifest fields are strings (the cloud rewrites `plugin.json` field by field). The container shape is in
  `MatCMS.Shared/PluginBundle.cs`; sizes are counted while reading, not from the zip's length field.
- **Native plugins are compiled code from outside running with every right of the process — there is no sandbox.**
  `plugins.allowNative` (default OFF, operator-set, live) is the gate; an import, a cloud rollout, a backup or an MCP
  `set_setting` can bring the files, never the permission — it is in `SettingKeys.Protected` (with the cloud link keys),
  which the restore, `CloudSyncService.ApplySettingsAsync` and `ContentOpApplier` all honour. A new outside path that
  writes settings must honour it too. The ONE outside way is a decision of its own: the cloud operator's "Native Plugins" switch
  (profile: allow | deny | leave alone; instance Details → Konfiguration overrides it for one site; REST
  `PUT /api/v1/instances/{id}/native-plugins`, MCP `set_instance_native_plugins`, profile field `nativePlugins`), carried as the
  wire field `InstanceConfig.NativePlugins` and applied by `CloudSyncService.ApplyNativePluginsAsync` (reloads the native plugins).
  Never as a free settings row (still refused), never by a backup. A plugin NEW to a site always arrives disabled; an UPDATE through an automated way (cloud profile rollout, cloud store, MatCMS Store — `ImportAsync(keepStateOnUpdate: true)`) keeps the site's on/off, a hand upload still switches it off (a rollout of Buchungen 0.14 once switched the plugin off on two live sites). Every path that imports must
  then `PluginRunner.ReloadAsync` the plugin — `ImportAsync` only writes; without the reload the old version keeps running until the next restart
  (Shop 2.2 via the profile rollout, `PluginRolloutReloadTests`). The DLL's SHA-256 is checked at import
  AND at every load. Backups carry native plugins with their files (`plugins-native/{key}/{version}/`), put down BEFORE
  the plugins are started.
- **Signed store code runs without the switch** (decision 2026-11-11, `docs/builtin-extraction.md`): a native package may carry `CodeSignature` (`keyid:signature`, made by `tools/StoreSign sign-code` with the store key) over `matcms-store-code-v1`, key, version and the TREE hash of EVERY file under `src/`. Stored on the row (`Plugin.CodeSignature`, backup field), never trusted as stored: `NativeTrust.IsSigned` re-hashes the files at EVERY load. Signed = loads without `plugins.allowNative`, may `Adopt` a core table, and may take the key of a built-in (`shop`/`bot`/`blog`: the row becomes native, on/off and settings stay; anything unsigned under those keys is refused). Admin shows "Signiert".
- **Unloading is real but depends on the plugin.** `NativePluginHost` releases the `AssemblyLoadContext` and checks with a
  `WeakReference`; a plugin that cannot be freed shows "Neustart nötig" instead of leaking silently. Known holders:
  reflection-based `System.Text.Json` over a plugin's own types (use a source-generated context or `JsonNode`) and EF —
  EF's static provider cache (cleared by `EfInternals`, the one reflection into EF) AND the provider shared with the
  host's own contexts (a plugin context needs its OWN service provider). `PluginSystemTests` unloads a real DLL with an
  EF context; if it fails after an EF update, that is the cause.
- **Nothing long-lived in the host may hold a plugin's object strongly** — a delegate is enough to keep the whole load context alive, and `gcroot`
  does not show that last step (a delegate's hold on its collectible method is runtime-internal). Two holders found with the forum: `AdminNav`'s badge
  cache kept the section (with its badge provider) in a singleton — now a `ConditionalWeakTable` keyed by the section; and the route match in
  `HttpContext.Items`, which `PluginPage` now removes as soon as it read it. `PluginHttpUnloadTests`/`ForumUnloadTests` serve pages, open the admin
  and switch the plugin off through Admin → Plugins (a request of its own, as on a site). In a test, unloading in the test's own code right after a
  request, or while holding an undisposed `HttpResponseMessage` of a plugin route, keeps the request alive and looks like a leak.
  A plugin's redirect cannot carry a `#fragment` (`PluginResults.SafeLocal` turns it into "/") — the forum jumps to a post with `?p=` instead.
- **Every plugin describes its content as OPERATIONS — script and native alike (rule, 27.11.2026; `docs/plugin-system-v2.md` §3.2a).**
  list/read/create/update/delete-or-switch-off per kind of content, each a `PluginOperationSpec` (German description an AI reads, example
  arguments, `Writes`, `PersonalData` for customers'/members'/guests' data, `Internal` for undo helpers only), every write answering with an
  `undo` that names an internal op of the same plugin. Agents know a plugin ONLY through them (site assistant, cloud MCP, the site's own MCP
  server). A plugin without own content is listed with its reason in `plugins/OPERATIONS.md`; `PluginOperationsRuleTests` fails for a plugin
  that is neither. **Names are qualified `{plugin}.{name}`** for every caller (`PluginContributions.FindOperation`: qualified first, a short
  name only while ONE plugin declares it — what the cloud's older tools send); the docs plugin's `page.read` was shadowed by the core content
  op `page.read` before. `RunOperationAsync` qualifies an answer's `undo` name itself. The ONE outside shape is
  `MatCMS.Shared.PluginOperationInfo` (`PluginContributions.Catalog()`, internal ones left out): the site sends it on the heartbeat when it
  changed (`HeartbeatRequest.PluginOperations`, additive — no protocol bump), the cloud keeps it on `Instance.PluginOperationsJson` and runs a
  listed name through the content-op channel (`PluginOperationService`: writes AND personal data need the restore right, a core kind is
  refused). Never rename a shipped op or change its arguments — add a new one.
- **Plugin API endpoints for other programs** (`IPluginBuilder.Api(method, pattern, handler, ApiRouteOptions)`, served by `Services/Plugins/PluginApiEndpoint.cs` at
  `/api/v1/{plugin}/{path}`; `GET /api/v1` lists them with `allowed` for the calling key). Auth is a **site API key** (`SiteApiKey`, Admin → API-Schlüssel,
  `SiteApiKeyService`): `msk_…`, shown ONCE, stored as SHA-256 only, Bearer or `X-Api-Key`, rights `{plugin}:{read|write|personal}` (write implies read,
  personal stands ALONE — orders/customer data; `core.{area}:{read|write}` for the site's MCP server, see "The site's own MCP server"), optional expiry, revoke. 600 calls/min per key, JSON body ≤ 4 MB (`RequestData.Json()`), answers `no-store`.
  The handler never sees the key — only its name (`RequestData.ApiCaller`), which goes into history as `api:{name}`. Antiforgery off, the route is exempt
  from maintenance mode (an ERP sync must keep running). Keys are **not in backups** (a restored copy elsewhere must not accept the live site's ERP).
  The shop's ERP endpoints: `plugins/shop/ShopApi.cs`, documented for customers in `docs/shop-api.md`.
- **Holiday homes** (`plugins/booking`, native, key `booking`; design `docs/booking-plugin.md`, built in phases B1–B6 — all done, 0.6): houses, units (a "whole house" unit
  CONTAINS others), seasons with a rank (the higher wins on overlap), rates per unit and season, fees and tourist tax, `GET /buchung/preis`. The request form's dates are ONE field: the site's own date picker (`src/MatCMS/wwwroot/js/mat-datepicker.js`, the form builder's "Anreise–Abreise") with
  `data-dp-busy-url` → `/buchung/belegung` (taken nights widened by the buffer days, the change-over day allowed as departure, least stay and arrival days of the
  ARRIVAL night's season) — general picker attributes (`data-dp-min/-max/-min-nights/-busy-url`), not a booking widget; MatUi's daterange picker cannot mark taken
  days yet, and the public site never loads MatUi anyway. Money in whole cents,
  the server prices (`Pricing.Calculate`, pure). **Availability is a table of nights** with a unique (`unit_id`, `night`) — a stay writes rows for itself and the
  units it CONTAINS, never for the units that contain it (an apartment written onto the house would make the neighbour apartment look taken).
  Every change of a booking's state goes through `BookingFlow.MoveAsync` (`BookingStatus.CanMove` is the only list of moves; freeing nights happens in the same
  transaction). Guest links are stored as hashes only (table `keys`, a fresh one per mail). German money/months/weekdays are written by hand (`B`): the image
  runs with invariant globalization, where "de-DE" silently formats English. iCal (`BookingIcal`): a portal's own export token leaves out the nights that portal sent;
  feeds are fetched ONLY over https to PUBLIC addresses, checked on the resolved IP inside `SocketsHttpHandler.ConnectCallback` (not before — DNS can change) — keep it
  that way for any new outgoing fetch; a feed's blocks are replaced in one transaction and never overwrite a night taken here (conflict note instead).
  Guest mails (`BookingGuestMails`) go at most once per booking: the key is written to `bookings.mails` BEFORE sending. The way in (code, Wi-Fi) is never shown or
  mailed before the day before arrival. Registration data (`travellers`) is deleted after the retention period; it reaches the guest card only when the guest ticks "merken".
  The federation ("Verbund", `BookingFederation`, B6 + B7a): one site is the CENTRAL site (role `lead`; B7a: its Verbund page lists the open requests and bookings of ALL houses from the mirror `remote_stays`, a house's booking opens in that house's own admin; a house pushes at once after every booking-changing POST through `BookingFederation.Pushing`, the job is the fallback) and LEADS (its guests behind `/api/v1/booking/guests` + `stays`, right `booking:personal`,
  any other role answers 409), others ATTACH with its address + key and keep a COPY. Every shared guest field has its own time stamp (`guests.stamps`) — a
  local write must go through `BookingFederation.StampLocal` or its change loses against an older one. The queue is "changed since the last SUCCESSFUL run"
  (`updated` on guests/bookings, watermark `fed.pushed`), so a merge taken FROM the leader must not touch `updated` on the attached site. Only stay summaries
  travel, never `travellers`. An erasure ("Daten löschen", 0.20, `BookingErase`) leaves a TOMBSTONE in `erased` that names the guest only by the
  SHA-256 of the address: a house sends it to the leader (`DELETE guests?hash=`), the leader hands it to the houses in `GET guests` (`erased`), and a card
  with a COMING stay is kept wherever it is; the leader does not take an erased card back unless a field changed after the erasure. Tests put two whole sites in one test (`FederationSites`) and route the attached one to the leader's TestServer through
  `BookingFederation.HandlerFactory`, set by reflection on every loaded copy of the DLL.
  **Portals (0.16, `docs/booking-plugin.md` §7a):** Booking.com and Airbnb take no new API partners, so directly there is only iCal; the lever is
  **Rentlio** (`BookingRentlio`, optional, a Secret setting `rentlio.key`): a Rentlio reservation becomes a REAL confirmed booking (`source` = `rentlio`,
  `ext_ref` = `rentlio:{id}`, `ext_channel`), by webhook `/buchung/rentlio/{token}` (secret in the path AND Rentlio's body token; only the id is used,
  the reservation is read back with the site's own key; always 200 — Rentlio suspends a webhook after 50 failures) and by a job over `modifiedAt` since
  the last SUCCESSFUL run. Rentlio's days are unix seconds read in the houses' time zone (midnight in Croatia is the evening before in UTC). Nights taken
  here go to Rentlio as a STOP-SELL (`availrates` `closed`, never stock), only the differences, and only days THIS site closed are ever opened again
  (`rentlio_map.closed`). A Rentlio stay is changed/cancelled in Rentlio — admin and `stay.move` refuse. A portal stay over a night taken here keeps its
  free nights and gets `conflict` (never silently dropped). iCal: `blocks.kind` (Airbnb "Reserved" vs "Not available"; Booking.com's "CLOSED - Not
  available" is both and stays unknown), an EMPTY answer of a calendar that had ≥ 3 coming stays is believed only on the second read (by the job no sooner than an hour after the first). A Rentlio stay with a `conflict` takes its missing nights as soon as they are free (`BookingRentlio.HealAsync`, before every push). Every outgoing call
  of the plugin takes `BookingNet.Handler()` (the public-address wall in the connect) — a new one must too. Test seams `BookingIcal.HandlerFactory`,
  `BookingRentlio.HandlerFactory` (`BookingChannelsTests`, a stand-in Rentlio built from its docs).
- **The MatCMS Store** (`plugins/matcms-store`, native, key `matcms-store`; design and stages `docs/official-store.md`) is the store SERVER and runs on matcms.de
  only: `/store` (a "Store" entry in the header menu), publishers are the site's member accounts with a publisher row (registration through `/store/registrieren`,
  independent of `members.selfRegistration`), every uploaded version waits in Admin → MatCMS Store → Prüfen and is published ONLY with a valid signature pasted from
  `tools/StoreSign` — the server never holds the private key. The signature scheme is `MatCMS.Shared/StoreSignature.cs` (`matcms-store-v1` + kind + key + version +
  SHA-256, ECDSA P-256, keys in `StoreKeys.Known` — a new key is a new MatCMS version); the plugin keeps its own copy and `MatcmsStoreTests` has it accept what the
  shared code signs. A key belongs to the publisher whose first version created it; reserved keys (built-ins, MATTHIX's) need a verified publisher; versions only go up.
  `/store/api/…` (catalogue in the shape of a cloud's `/api/public/store` plus hash, signature, key id and download per version) keeps answering in maintenance mode.
  Two route options came with it: `PublicRouteOptions.DuringMaintenance` (the maintenance middleware asks `PluginRouteTransformer.AnswersDuringMaintenance`) and
  `MaxBodyMegabytes` (members' forms only — the builder refuses it without `RequireMember` + `Antiforgery`; `PluginPage` raises Kestrel's and the form reader's
  limits after the member check, before the antiforgery check reads the body).
  Since S4 the store also carries **templates and components** (one JSON file each, see below) and **reviews** (`StoreReviews.cs`: one per account and
  entry, 1–5 stars + text, never the publisher's own entry; the publisher answers on the account page; anybody reports (`/store/{key}/melden`), the
  operator hides/deletes under Bewertungen — reported ones count into the section's badge; `rating` {average, count} in the catalogue; setting
  `reviews`; an erased account takes its reviews, an export lists them). Downloads count once per address, version and day (`download_marks`).
  The entry page carries the review forms, so its route has antiforgery on; a redirect never carries a `#fragment` (SafeLocal), so the answer
  to a review action is a notice at the TOP of the page (`StoreReviews.NoticeFor`).
  An entry may have **English texts** (`name_en/summary_en/description_en`, each falling back to the German one on its own): the pages answer
  under `/en/store…` too and keep the prefix in links and redirects (`StoreHtml.Localize`/`Go` — a new store link or redirect must go through
  them), the catalogue stays German and carries `translations.en` beside it, and a site whose admin is English shows those in its store dialog.
- **Sites install from the MatCMS Store themselves** (`Services/MatcmsStoreClient.cs`, docs/official-store.md S3): Admin → Plugins → "Weitere durchsuchen"
  gets a "MatCMS Store" tab next to the cloud's store (the dialog's tabs are links, `?browse=matcms`, so only the store looked at is asked; pictures are fetched
  and served by the SITE, `?handler=MatcmsImage`). Install = package only from the store server, `StoreSignature.VerifyPackage` against `StoreKeys.Known`
  of THIS image, the bundle's own manifest must name the same key and version, then `PluginPackager.ImportAsync` (arrives OFF). Who may: no cloud → the
  site's own switch `store.matcms` (on unless "0"); with a cloud → only `store.matcmsCloud` = "1", written by `CloudSyncService.ApplyMatcmsStoreAsync`
  from `InstanceConfig.MatcmsStore` (profile switch "Aus dem MatCMS Store laden" / instance override in the cloud; never written = not allowed). Both keys
  are in `SettingKeys.Protected`. A key the cloud's store also offers is installed from there (note instead of a button). A cloud package that came from
  the MatCMS Store (`CatalogPlugin.Origin = matcms` + signature) is checked by `CloudCatalogService` before import (`MatcmsStoreClient.CheckCloudPackage`).
  The profile ROLLOUT checks it too: `ConfigPlugin` carries `Origin/Signature/SignatureKeyId` and `CloudSyncService` refuses a bundle that does not fit
  (`MatcmsStoreClient.CheckSignedPackage`: the store's name without a signature, other bytes, another plugin's key — all refused).
  **Update hints:** `MatcmsStoreUpdateService` asks the store every 6 h (first after 3 min) into the singleton `MatcmsStoreUpdates` (every catalogue read
  refreshes it too; keys the cloud's store offers are left out); Admin → Plugins shows "Update x im MatCMS Store" + "Aktualisieren" and the dashboard's
  attention list a line — both from memory, never a remote call while a page waits.
  **Templates and components** come from the store too (Templates/Komponenten → "Weitere durchsuchen", same tabs via `Shared.StoreTabs`): ONE JSON file each —
  exactly what the editors' "Als JSON exportieren" writes — signed with kind `template`/`component`; the key follows from the content
  (`MatCMS.Shared/StoreItemPackage.Key`: a template's NAME, a component's TYPE), and `InstallDesignAsync` refuses a file whose name/type does not give
  the key the store named (it would overwrite another template here). Installed through `Services/DesignImport.cs` — the SAME importer as a pasted
  JSON (a template is never activated; its tuned parameter values survive an update; a paste still takes them). The store plugin keeps its own copy of
  the key rule; `MatcmsStoreTests` makes both agree.
  Test seams `MatcmsStoreClient.BaseUrl/HandlerFactory/KeysOverride` (`MatcmsStoreClientTests`).
- **The forum** (`plugins/forum`, native, key `forum`, see its README) is the store's first larger native plugin: boards with rights, threads,
  BBCode (`ForumMarkup`: encode first, only its own tags out), members = the site's accounts, moderation by a member role. `ForumTests` load its
  built DLL into the whole application. **Article discussions** (like Golem.de): with the forum setting `discussionBoard` (a board's slug) every
  blog post has ONE thread there (`threads.source` = `blog:{slug}` — the slug, not the id: a restore inserts the posts anew with new ids), started by the first comment at `/forum/artikel/blog-{slug}`; the post page shows the
  thread's posts under the article. Two event conventions carry it, so neither plugin knows the other: `content.discussion` {source, title, url} → {html}
  (the blog collects it under every post; drawn for a guest — an event knows no visitor, writing happens on the forum's page) and `content.item`
  {source} → {title, url} (the owner says whether the content exists and is public; the forum asks before it opens a thread). A shop could add
  product discussions with the same two events.
- **Docs / Wiki** (`plugins/docs`, native, key `docs`, see its README): a tree of pages per (language, version) at `/docs` (`/en/docs`, older versions
  `/docs/v/{name}`), Markdown through its OWN renderer `DocsMarkdown` (encode everything, only its own tags out, addresses checked by `SafeUrl`; `doc:path` links), the tree
  kept in memory and rebuilt when the `meta.rev` counter moves (every write calls `DocsStore.TouchAsync`). A page is named by its PATH for the API
  (`PUT /api/v1/docs/pages`, parents first, `translationOf` = the default language's path). Shown on its own domain with Domain routing (below).
  Since 1.3 the back office has a visual mode for Markdown pages that is only a VIEW of the Markdown: the server cuts the text into the renderer's own
  blocks (`DocsMarkdown.ToEditor`, raw + HTML each), an untouched block goes back as its raw text, only a touched one is written from its HTML
  (`DocsVisual`, C#) — keep it that way, a JS Markdown library would normalise every page on the first switch. Preview and import/export (ZIP of
  `<locale>/[v/<version>/]<path>.md`, optional front matter, dry run first, written through `DocsOps.UpsertAsync`) are in `DocsAdmin`/`DocsTransfer`.
  1.4: pictures — pasted/dropped into the editor go through `/admin/api/upload`; the ZIP carries them as `media/{name}` and an import puts them into
  the library and re-points the references (`DocsMedia`).
- **Ablage — documents and files** (`plugins/ablage`, native, key `ablage`, design `docs/ablage-plugin.md`): a folder tree with read/write rights per folder
  by member roles (empty = inherited; the top level without a setting is back office only — a new store is CLOSED; an own setting wins, also towards more
  open). Rights are pure functions (`AblageRights`, `FolderTree`); every change goes through `AblageActions` (member area, back office and operations alike).
  Files live in `ctx.Files` (`f/{fileId}/{version}-{random}{ext}`), NEVER under `/uploads`, and are served only by `/ablage/datei/{id}/download`, which asks
  the rights on every request (404 for who may not read, sign-in for who is signed out). Type by extension AND first bytes, never HTML/SVG. Re-uploading a
  name = next version; restoring an old version writes a NEW one. **Documents (0.2)** are ordinary `.md` files saved as versions (`AblageDocs`; the
  editor posts the version it started from — saving over somebody else's newer one is refused once, never silent); ONE parse (`AblageMarkdown`,
  encode everything + `SafeUrl`) drawn as HTML and as PDF (`AblagePrint`, letterhead from settings); templates = the `.md` files of folders flagged
  `templates`, offered only to who may read them (the plugin ships NO templates of its own since 0.3). The editor (0.3, `AblageEditor`) is ONE markup for
  member area and back office (MatUi classes there, the area's own look here); its live preview is the SERVER's rendering (`live=1` → JSON), never a JS
  Markdown renderer, and its script is embedded in the DLL and written into the page. **Roles from other plugins** come through the event convention `member.roles`
  {member_id} → {roles} (and `member.roles.list` for suggestions): the club plugin (1.23) answers with the person's club roles, `mitglied` and `vorstand` —
  neither plugin knows the other. Files and the log are `PersonalData` operations (folders are not). Tests: `AblageTests`, `AblageRightsTests`, `AblageOpsTests`.
- **Guest Guide — the guest folder of a holiday home** (`plugins/guestguide`, native, key `guestguide`, German UI "Gästemappe", design `docs/guestguide-plugin.md`):
  units (Wi-Fi, check-in/-out, access, appliances), sections as tiles by KIND (arrival, apartment, rules, help, places, closing, text) with entries, every
  text in every content language (table `texts`, field by field over the row's default-language text — never assume which languages a site has).
  Public at `/guide`, `/guide/{unit}`, `/guide/{unit}/{section}` (`info` = no unit), links always local so a domain of its own works through Domain
  routing; `noindex` (meta + `X-Robots-Tag`), no sitemap, no site search. Wi-Fi password and access show only with the card's QR key (`?k=` → cookie with a
  fingerprint, redirect to the clean address; a new key ends old cards) — and never in an answer of a non-`PersonalData` operation (`unit.secrets` /
  `unit.set_secrets` are). Cards (A6, tent) are server-made PDFs with the plugin's OWN QR encoder (checked module by module against `qrcode.min.js`).
  Units of the booking plugin come over the event `lodging.units` (booking 0.18) as copies. Slugs and PDF text fold accents through `GuideText.Plain` —
  `Normalize(FormD)` does nothing under the image's invariant globalization. Guests' labels ship in de/en + hr/sk/es/it/fr/nl/pl.
  0.2: setting `unitList` (all | own — with own a guest opens only the unit of the scanned card, `GuideAccess.MaySee`), the phone page "WLAN & Zugang",
  and NO language switch of its own: the site's switcher gets the same guide page per language through `WithAlternates`.
  0.3: setting `chrome` (site | app — app = `PluginResult.WithoutLayout()`, API 2.4: `_Layout` renders only `<main class="site-bare">` with the
  site's head; then the guide shows its own language chips), the remembered unit (cookie `last`, `/guide?choose=1`) and the host's name (`host_name`).
  Plugin page meta (`PluginResult.Page(meta:)`) is written as `name=` (robots, description) and only keys with a colon (`og:…`) as `property=`.
  0.4: **personal guest links** `/guide/g/{token}` ("Willkommen, Anna!" + onboarding steps; `GuideGuests`, tables `guests` + `guest_keys`): the token
  (192 bit) is stored ONLY as its SHA-256 and shown once (back office answers the POST itself, `guest.create` op); only the name the guest is greeted with (since 0.6 free: "Familie Muster"; column `first_name`), unit, dates,
  locale, arrival time are kept; a link ends `linkDays` (14) after departure and the job `guest-links` deletes it. Secrets only from the day before
  arrival to departure (`GuideGuests.SecretsOpen`, Europe/Berlin day) — then the visit sets cookie `guest` and `GuideAccess.Unlocked/MaySee` accept
  it for THAT unit. Wrong tokens share the QR-key limiter (`GuideAccess.Blocked/CountWrong`). Direct bookings: event `lodging.guide_link` (asked by
  booking 0.19: guest page button `/buchung/gast/{key}/mappe`, mail placeholder `{{gaestemappe}}`) and `lodging.checkin` (answered by booking; its
  key is `keys.via = guide`: it opens ONLY the check-in form to fill in — `IsGuideKeyAsync` refuses it on the guest page, PDF and `/mappe`, nothing entered or
  remembered is shown, one per booking) and `lodging.stay` (answered by booking, asked on every use: a cancelled stay's link does not open, moved dates follow).
  0.5 (`GuideChoices`, docs §19): NO silent default any more — WhatsApp (`host_whatsapp_mode` phone|own|none), emergency button (`emergency_mode`), route
  (`map_mode` address|own|none + setting `mapProvider`), times (`times_mode` house|own|none + settings `checkIn`/`checkOut`), quick bar, "Gilt für" (all |
  chosen), onboarding steps (order/on-off) and the guide's languages (table `options`). Rows of before get their old meaning written by `MigrateAsync`
  on every load AND the readers infer the same for an unmigrated row — keep both when adding a choice; a choice that needs a value refuses to save without it.
  0.6 (docs §20): back office reworked — overview start page, fields only when their choice needs them (`UiField.ShowWhen` through `GuideUi.When`;
  hidden = not posted = the stored value stays), guest links by status tabs with "opened" stamps (`opened_first/last`, never for an admin or the preview),
  a one-time form value against double links on reload (`once`), an admin-only preview `/guide/g/vorschau` (no token), a booking's name kept once the
  host changed it (`name_set`), translations text by text (optional AI suggestions that never see access texts or key handover).
  0.7 (docs §21, wishes of Villa Šogi): setting `notifyEmail` + mail template `guestguide.arrival.host` (the host is mailed when a guest tells or changes
  the arrival time; empty = no mail, never the booking plugin's address by default); the door code (`access`) stands in the onboarding step "Vor Ort"
  next to the Wi-Fi (the key handover shows it only while that step is off); a visitor of a personal link gets cookie `mine` (the unit's slug, no
  secret) and is offered no "Andere Unterkunft wählen" (`GuidePublic.BoundTo`: card key, guest cookie or `mine`); rule icons umbrella, wind, warning.
  0.8 (docs §22): a guest link may carry its OWN `access`/`wifi_name`/`wifi_pass` (a door code per stay); `GuideGuests.ForGuest` lays a filled field over
  the unit's, field by field, for that unit only — through `GuideView.LoadAsync(ctx, ct, link)` (the link's page) or the guest cookie (window only).
  With own values the link's page shows secrets only in the window, even for an `open` unit or a card key. Admin list says "Eigener Zugang", never the code.
  0.9 (docs §23): the host's OWN fields (`GuideFields`, tables `fields` + `field_values`, admin page `fields`): name, icon, secret; a value per unit and per
  guest link (the link's over the unit's). `GuideView.LoadAsync` puts them on `Unit.Extras` — a `Unit` read straight from the store has none. In forms and in
  `texts` (a unit's translated value) a field is named `field_{id}`; its values are secrets for every operation (`field.values`/`field.set_values` =
  PersonalData), so a unit's state and its undo leave them out.
- **The media library for plugins** (API 2.3, `IPluginSite.ReadMediaAsync/FindMediaAsync/AddMediaAsync`, implemented in `PluginSiteFacade`): read a stored
  `/uploads/{name}` file, find a byte-identical one, add one. ONE set of upload rules (`Services/MediaUpload.cs`: types, sizes, SafeSvg, random name, row,
  warmed thumbs) for the admin's `/admin/api/upload` and plugins — a plugin can never bring what an upload could not. `AddMediaAsync` reuses an identical
  file, so an import run twice does not copy.
- **The club** (`plugins/verein`, native, key `verein`, see its README; 1.18): the member area `/mitglied` is two BLOCK PAGES like the shop's —
  roles `area` (the frame of every signed-in page) and `signin` — whose starting layout is ONE `verein_slot` with `page_html`, the exact markup of
  before, so an untouched site looks the same; `head_html`/`content_html`/`form_html` are the pieces to lay out, forms stay whole, and the calls sit in
  `NoInlining` helpers (`VereinPages`) so the plugin still loads where plugin pages do not exist. The calendar view (`VereinCalendar`: Admin → Kalender
  = MatUi's `.mat-schedule` from JSON, `/mitglied/kalender` = a server-side grid, the public site has no MatUi) filters by type (events, meetings,
  birthdays, anniversaries of joining) and shows a member only what the member area shows them anyway; personal data (birthdays, names) never goes into
  an iCal feed (`/verein/termine.ics?art=` = public events of one kind; the member's secret feed `?typ=termine|sitzungen`).
- **Every MatCMS plugin is German AND English** (owner's rule): back office, block editor (names, fields, options as keys of the plugin's
  `Strings` tables) and what visitors see (the page's language). Texts an operator TYPED stay as typed; only an unchanged default follows the
  language — stored values are never rewritten. Older scripts on the `PluginContext` API do it too: `Plugin.Strings(...)` + a local lookup on
  `CultureInfo.CurrentUICulture`; a legacy `AddAdminMenu`/`AddBlock` label that is a key is translated by the host (sidebar, `/admin/plugin/{key}`
  title, editor). Site-wide HTML (`AddBodyHtml`) is built once at load, so it carries both tables and picks by `<html lang>` (cookie-consent).
  Logs stay German. Tests: `ScriptPluginLanguageTests` (every key in both languages; English page/admin).
- **Debug builds keep every temporary alive until the method ends**, which alone keeps a load context from being
  collected. Code and tests that check unloading hold nothing of the plugin in their own frame (`NoInlining` helpers).
- **Tests: `dotnet test tests/MatCMS.Plugins.Tests`.** They run on in-memory SQLite and temporary folders and never touch
  an `appdata`. The conformance test runs the SAME reference plugin as script and as native and compares registrations and
  answers — a feature only one kind has is a bug in the API, not a difference. Practical checks in the real image: own
  container, own volume, a port that is not 9101/9100, deleted afterwards.
- **`docker build -f src/MatCMS/Dockerfile .` needs every project the app references** (two COPY lines each, and the
  `paths:` filters of `dev.yml`/`release.yml`) — `MatCMS.Plugin.Abstractions` is in both. The cloud does not reference it.
- **"MatCMS ships no plugins" still holds for script plugins and the seeder.** What does ship is the *built-in* plugin
  (`Kind = builtin`, `Services/Plugins/BuiltInPlugins.cs`): compiled into the image, written against the same API, enabled on a
  new site, can be switched off, never deleted, exported or overwritten (a bundle or cloud rollout with its key is refused).
  **The AI bot, the shop and the blog LEFT the image (Release B, `docs/builtin-extraction.md`):** they are native packages of the MatCMS Store now —
  `plugins/bot/` and `plugins/shop/` (namespaces unchanged, only `MatCMS.Plugin.Abstractions`), code-signed by Matthias (`tools/StoreSign sign-code`), so
  they run without "Native Plugins erlauben" and the signed package TAKES OVER a site's old `builtin` row (on/off, settings, tables, pages, menu elements
  keep their names). Their keys stay reserved (`BuiltInPlugins.FormerKeys` = blog, shop, bot, `IsBuiltInKey` still true: an unsigned package under `shop`/`bot` is
  refused); a site whose row is still `builtin` after the update shows "Nicht mehr im Image" under Plugins (`BuiltInPlugins.IsGone`), runs nothing of
  it and keeps its data; a restore of an older backup puts on/off and settings onto that row (or the package's). Tests: `AppFactory` installs both
  signed and OFF (`tests/MatCMS.Plugins.Tests/StorePackages.cs`, test key `TestStoreKey`); the test project ALSO compiles against them, so a seam a
  test sets must not be a static field of the plugin (the shop's `HandlerFactory`/`MailSender` live in `AppContext`).
  **No built-in plugin is left** (`BuiltInPlugins.All` is empty; the machinery stays for leftover `builtin` rows).
- **The blog left the image (2026-11)** — `plugins/blog` (native, key `blog`, see its README), the MatCMS Store's CODE-SIGNED package: only
  signed code may *adopt* the core table `Posts`, and only a signed package may take a key of `BuiltInPlugins.FormerKeys` (blog, shop, bot —
  `IsBuiltInKey` = built in now OR formerly). **`Posts` stays a core table:** the seeder creates it and the backup reads/writes it ITSELF
  (`Services/PostsTable.cs`, same column list as the plugin's `BlogStore.Columns` — keep them equal; the cleanup books it before its corpus), so a
  site without the package keeps its posts through every backup and restore. A site whose `blog` row is still `builtin` after the image update
  keeps that row (`BuiltInPlugins.IsGone`): Admin → Plugins says "Nicht mehr im Image – aus dem Store installieren oder ein Paket importieren",
  nothing loads, data untouched; the signed package takes the row over with on/off and settings (a restore from an older backup recreates such a
  waiting row). **The blog is multilingual:** routes without `DefaultLanguageOnly` (`/en/blog`, `/en/blog/{slug}`; 404 for a language the site
  does not publish in), links via `IPluginSite.LocalePrefix` (API 2.2 — follows "Standardsprache unter /"; never build a prefix by hand), the
  default language's posts keep `/blog/{slug}`; translations share the new column `TranslationGroup`; `PluginResult.WithAlternates` (API 2.2)
  hands the post's translations to the site's language switcher (`SiteContext.LanguageLinks`, `AlternatesItemKey`). `SiteContext.CurrentLocale`
  reads the address's language prefix on a plugin page (the one dynamic endpoint has no `{culture}` route value). Forum source of a non-default
  post: `blog:{locale}_{slug}`. The template part `post` (`article.html`) stays a CORE part. Tests load the package signed with the run's test key
  (`TestStoreKey`, `BlogFixture` — import through the real `PluginPackager`, assets included).
- **Namespaces: `MatCMS.Plugin` is the API** (assembly `MatCMS.Plugin.Abstractions`), **`MatCMS.Plugin.{Name}` is a plugin's own
  code** (`MatCMS.Plugin.Blog`, later `MatCMS.Plugin.Shop`). Consequence: the entity is `MatCMS.Models.Plugin` and a bare
  `Plugin` in host code means the NAMESPACE — write `Models.Plugin` (the compiler says CS0118 where you forgot).
- **What the API offers** (design: `docs/plugin-system-v2.md` §3): `Route`, `Admin.Section/Page/Tile/RecentlyEdited/Attention`,
  `Block`, `Settings` (declared; the host draws the form, validates, encrypts secrets), `Data.Table` (declared; reconciled on load —
  never drops, renames or retypes; backed up, restored and cleaned up by the host), `Lifecycle` (OnInstall/OnUpdate/OnLoad), `On` +
  `ctx.Events` (name + JSON payload, never shared types), `Job`, `Strings` + `ctx.T` (and `strings/{culture}.json` files), `Sitemap`,
  `MediaReferences`, `Operation`. Screens are **component trees** (`Ui.*`, `MatCMS.Plugin` records), drawn by
  `MatCMS.Shared.Web/Ui/UiRenderer.cs` — the one place that knows classes and `data-ui-*` hooks; the rich fields' behaviour is
  `MatCMS.Shared.Web/wwwroot/js/ui-fields.js`. The renderer encodes everything, limits link targets, and adds the antiforgery token.
- **Data layer 1 safety rules** (`Services/Plugins/PluginData*.cs`): table/column names come from the plugin's *declaration*
  (validated, then looked up — never from a request), values are parameters, a plugin's tables are `p_{key}_{name}` and
  `__plugin_tables` records the owner; a restore recomputes the destination and never trusts a table name from the backup; only a
  built-in plugin may `Adopt` an existing table. The cleanup reads the text of ALL plugin tables, loaded or not.
- **Member accounts travel in backups WITH their numbers** (`BackupOptions.Members` / schedule `Members`, default ON, so cloud and scheduled
  backups carry them; `ContentTransferService`, tests `MemberBackupTests`). Plugin data refers to accounts by number (orders, a club's member
  area, forum posts, a guest area); before, a backup carried no accounts and, restored into ANOTHER site, those numbers pointed at whoever got
  them there next — a Moments guest opened another household's photos. Restore is ADD-ONLY: a missing account comes back under its old number
  (with roles, password hash, confirmation; never a one-time token); an existing account is never changed; a number that belongs to somebody
  else here, or the same person under another number, is NOT merged but reported in the restore summary; and the member sequence is raised
  above every number in the backup, so no account made later takes one. A backup from before (no `Members`) leaves accounts alone. Local
  build scripts (`matcms-websites/*/build/export.mjs`) untick `IncMembers` — a build container's test accounts must never reach a live site.
  A plugin that keeps its own account reference should still check it (Moments binds number AND the account's address).
- **A plugin's admin pages answer with the same headers and cookies as its public routes** (`PluginResults.Apply` in `Pages/Admin/P/Index` too — it was
  missing, so a PDF's `Content-Disposition` or a `Cache-Control` silently fell away in the back office).
- **`IPluginSite.LogoUrl`** is the site's own logo ("" while MatCMS's default is shown) — a DEFAULT interface member, so a plugin built against it still
  loads on an older host; the call sits in a `NoInlining` helper wrapped in `catch (MissingMethodException)` (the Verein plugin's letterhead does that).
- **A plugin's pages are inside the admin's own chrome:** the sidebar is the `AdminNav` registry (core entries and plugin entries
  ordered together by group + order, optional badge), plugin settings live at `/admin/p/{key}/_settings`.
- **The script editor** (`Pages/Admin/Plugins/Edit.cshtml` + `wwwroot/js/plugin-code-editor.js`) puts CodeMirror (C# mode, vendored with the other modes in
  `Shared.Web/wwwroot/lib/codemirror`) in front of its file textarea and takes over the textarea's `.value`/`focus`, so the page's own script is unchanged. It
  completes the plugin API from `/admin/plugins/edit/{id}?handler=Catalog` (`PluginApiCatalog`: reflection + the API's XML docs — never hand-written) and has
  "Prüfen" (`PluginRunner.Check`: compiles exactly as the loader does, never runs; the include prologue is taken out of the line numbers). New API surface needs
  nothing here: the catalogue follows the assembly. Editor blueprints (`PluginBlueprints`) are loaded for real by `BlueprintTests`.
- **Native bundles in the cloud are read-only:** the store and profile editors show entry, API, checksum and the `src/` files instead of a code editor, and
  `Repack` leaves a native bundle's `Code` (the note for older instances) alone (`MatCMS.Cloud/Services/NativeBundleInfo.cs`). The cloud still never loads one.
- **Store plugins have pictures** (`StorePluginImage`, cloud; up to 8 PNG/JPEG/WebP ≤ 3 MB, type read from the bytes — no SVG): NOT in the bundle (a screenshot has
  no business on a site's disk) and not part of a profile (no revision bump). `CatalogPlugin.Images` (ids + captions, additive) tells a site which exist; the site
  fetches each with its OWN instance credentials (`/api/store/{publicId}/image/{id}`, `CloudCatalogService.GetImageAsync`, an hour in memory) and serves it to its
  admin itself (`Plugins?handler=StoreImage`) — the address a site reaches its cloud by may be an internal Docker name the admin's browser cannot reach. The store
  dialog shows the first as the card's cover and all of them as a gallery (`.store-card-cover`, `.store-viewer`).
- **Customer accounts, visitor routes and the rest of what a shop needed** (all in `MatCMS.Plugin.Abstractions`, implemented in `Services/Plugins/PluginAccessParts.cs` and
  `PluginRequestContext.cs`): `ctx.Member` (the signed-in customer of the guest area — read from the DATABASE on every request, so a deleted or switched-off account stops being
  "the member" at once, cookie or not; since 1.13.420 the member cookie itself is checked on every request too — `MemberService.ValidatePrincipalAsync` rejects a switched-off or deleted account and a session whose `SessionStamp` claim is not the account's: every new password (reset, operator, own change) writes a new stamp and so ends the sessions opened before, the member's OWN change re-issues the cookie of the session it was made in; `MemberSessionTests`), `ctx.Members` (find / create / **invite** / **set password** (operator back office, no current password needed) / sign in / change password / delete — `InviteAsync` makes an account WITHOUT a password and WITHOUT the site's confirmation mail and returns a one-time link to `/anmelden/willkommen` (14 days, stored as a reset token): setting the password there confirms the address, signs in and leads to the plugin's local `returnUrl`; a never-confirmed account gets a fresh link, a confirmed one none — the account itself is `SiteMember`, now with `Email`, confirmation and
  reset tokens as SHA-256 hashes; the pages `/registrieren`, `/anmelden/vergessen`, `/anmelden/zuruecksetzen`, `/anmelden/bestaetigen`; self-registration is the setting
  `members.selfRegistration`, off by default, and does NOT bind a plugin that creates an account for its own purpose), `ctx.Mail` + `Plugin.MailTemplate` (templates land in
  Admin → Mailvorlagen, rows are never overwritten; a plugin sends only keys that start with its own; since 1.13.420 a template may have LANGUAGES — `MailTemplateSpec.Translations` (`MailText`), each its own row `{key}@{locale}` edited like the main one, sent by `ctx.Mail.SendAsync(key, locale, …)` (a default interface member: an older host sends the main template); the main row's switch decides for all languages, a switched-off language row falls back to the main text; the core's visitor mails `member.confirm`/`member.reset` have `@en` versions and go out in the request's language; `MailLanguageTests`), `ctx.Files` (`appdata/plugin-files/{key}`, validated names, in the backup
  on the plugin-uploads switch, deleted with the plugin), `IDataTable.IncrementAsync` + `NextNumberAsync` (atomic counters, gapless sequences inside a transaction).
  `PublicRouteOptions`: `RequireMember`/`RequiredRole` (sign-in redirect, handler never runs), `Antiforgery` (checked BEFORE the handler, answer `no-store`), `Webhook` (POST only,
  raw body ≤ 1 MB in `RequestData.Body`, own looser limit), `PostsPerMinute` (default 20 per address and plugin). A plugin's cookies are `{key}.`-prefixed on the wire,
  `HttpOnly`, `SameSite=Lax`. `PluginResult.RedirectExternal` accepts only an absolute https address. Host events for accounts: `host.member.registered/confirmed/deleted/export/erase`.
- **Block fields of a plugin**: besides text/select/image/list a field can be `MultiSelect`, can appear only while another field has a value (`ShowWhenField/Value`) and can draw its choices from
  a list the plugin registered with `IPluginBuilder.OptionsSource` (the host asks when the editor opens, via `PluginContributions.OptionsAsync` and `BlockSchema.LoadSourcesAsync`; the
  field's source is stored host-side as `plugin:{key}:{name}`). A block's texts (name, labels, option labels) are looked up in the plugin's own string tables: `Localizer` falls back to
  `PluginRegistry.TextOf` for keys the core does not have — a plugin key therefore contains a dot, and a plugin block that shows raw keys in the editor means this lookup broke.
- **A plugin in the site's navigation and in the back office's sidebar** (all general API, the shop is the first user): `IAdminSection.Link(label, path, icon, heading, badge, also…)` gives a section a MENU OF ITS OWN (the plugin decides by declaring links): the main sidebar keeps ONE line for it (with a chevron),
  and opening it REPLACES the whole sidebar with the section's menu — "Zurück" to the main menu, the section's name, its links with sub-headings — on every page of that plugin (`AdminNav.SubmenuAsync`, `_AdminNavSub.cshtml`, chosen in `_AdminLayout`).
  A section with links opens on its FIRST registered page (the shop: `dashboard`; `PluginRegistry.MatchAdminPage`), the bare section address counts as that link being active. An accordion under the line and a separate block with
  separators were both tried and rejected. No tab bar above such pages; `_settings?group=…` shows one group of the plugin's settings with a sub-menu (`Ui.Split` + `Ui.NavItem`; a group is named on its first setting and holds the ones after it, and a group
  form posts and saves only its own fields). `Ui.Columns` is the two-column editor layout. A `Ui.Table` with search, paging or a `Filter` is a LIST in the admin's own shape: the framed toolbar (search + filter select, rows name their values with `Tags`) sits in a page-head ABOVE the table, `Below` holds the "New …" button under it (`.list-actions`) — never a hand-made button row or a loose search box. Filtering a list by status is `Ui.Tabs`, not a row of buttons.
  A choice out of a list too long for a drop-down (events, customers, products) is `Ui.Lookup` = MatUi's select whose options come from the server (FORM-25):
  the renderer writes `.mat-picker[data-picker=select][data-source-url]` with the input and the current choice as an option, matui.js asks the plugin's source
  (`GET {source}?q=&page=` → `PluginResult.Lookup(items, more)`, which writes MatUi's `{items:[{value,name,description}],more}`; 30 a page, "show more" for the next).
  "None" is the `Placeholder` (a field that is not required can be cleared); `AutoSubmit` saves a row's own form at once (ui-fields.js) — no OK button. The first
  version (CMS 1.13.368) had its own drop-down and sent `skip`; the Verein plugin reads both. A native plugin that uses it builds the field in a `NoInlining`
  helper and catches `TypeLoadException`, falling back to a select, so it still loads on an older host.
  A field that only matters for one choice (an own number only with "own number") carries `UiField.ShowWhen` (API 2.5): the renderer marks its wrapper
  `data-ui-show-field/-values`, ui-fields.js hides it AND disables it while the other field of the same form has none of the values — so a hidden field
  posts NOTHING and the server keeps what it stored (never read a missing key as "cleared"); without the script every field shows, so the server accepts
  both. A native plugin sets it in a `NoInlining` helper catching `MissingMethodException`/`TypeLoadException` (the Gästemappe's `GuideUi.When`).
  On a phone a list row is a compact card (label column 30 %, tighter lines, figures three in a row); a column with `UiColumn.Phone = false` stays off it, and a
  button with an icon AND words (UiRenderer puts the words in `.btn-label`, the core's list rows too — the pencil of "Bearbeiten") shows the icon alone in a list row
  there, the words staying its tooltip and accessible name. A native plugin sets `Phone` in a `NoInlining` helper that catches `MissingMethodException`.
  A plugin's card in the admin is `.card.ui-flow`: its pieces get ONE gap (a plain `.card` left a row of buttons glued to the list below it); buttons and
  action forms keep their width, and a row's own form with a field and a button (an answer + OK) puts them side by side.
  On a phone the row editor (`Ui.RowEditor`, list settings) wraps each row like a small form: a switch carries its column's name beside the box, a row of a name and
  switches (roles, own fields) stays ONE line, longer rows put the further fields two by two. Its cells need `tr > td` to beat the bridge's table padding.
- **Template parts** (`IPluginBuilder.TemplatePart(TemplatePartSpec)`, `IPluginContext.RenderPart`): a plugin ships HTML files with a built-in default that the ACTIVE template may replace — the template
  editor lists them next to `body.html` (`{key}-{name}.html`, stored in `Template.PartsJson` under the dotted key `{key}.{name}`; blank or absent = the plugin's default). `Services/Plugins/PartRenderer.cs` fills them
  (`{{x}}` encoded unless declared HTML, `{{#if x}}`/`{{#unless x}}`, a value is never re-read), a plugin can only render its OWN parts. The template editor keeps stored keys of parts whose plugin is off (and the cloud's
  two template editors keep every dotted key they do not list). The shop's: `shop-card.html`, `shop-product.html`, `shop-catalog.html` (`ShopParts.cs`) — the cart form (`form_html`) is always the shop's own. `IPluginBuilder.Menu(provider)` adds entries to the PUBLIC menus (`header`, `footer`, `toolbar`, custom keys) — asked per page view with the request's context (member, the plugin's cookies),
  merged by `SiteContext.MenuItems` after the site's own items (negative ids, `MenuItem.Badge` for a counter, links only local or http(s), 400 ms budget, a failing plugin is skipped); `PluginRequestContext.FromBlockAsync` gives blocks the
  member, the cookies and the client address (pages are drawn per request, nothing is cached for everybody). The shop's own blocks: `shop_categories` (chips, list, tiles with picture; top level or the subcategories of one), `shop_search`, `shop_cart`, `shop_account`, the carousel layout and the "Meistverkauft" source of `shop_products`. The account IS the CMS's members area (`SiteMember`, `/anmelden`, roles, members-only pages).
- **Menu elements, link targets, dashboard cards** (plugin API, the shop and the blog are the users): `IPluginBuilder.MenuElement(spec, provider)` offers a piece for the site's menus that is more than a link — the shop's cart with its count, "Anmelden"/"Mein Konto", a search box,
  "Shop" with its categories as a dropdown. It is stored as an ORDINARY menu item with the address `plugin:{plugin}.{element}` (Admin → Menü; the link picker of the menu form offers "Plugin-Elemente"), so an editor moves, renames and deletes it like any other;
  `PluginContributions.ResolveElementsAsync` (called by `SiteContext.MenuItems`) turns it into what THIS visitor gets (label, address, counter, children, `MenuEntry.Html`) — an element that is gone, says nothing, fails or sends a bad address is dropped WITH what hangs under it (also a child listed before its parent),
  never drawn as "plugin:…"; in the back office such items are left out. `MenuElementSpec.DefaultMenu` makes the host add the element ONCE when the plugin is first loaded (`PluginMenuElements.SeedAsync`, for every content language, marker `menu.seeded.{plugin}.{element}` so deleting sticks and a reload never puts it back).
  The look is the template's: a link-like element goes through the template's menu markup (`{{icon}}`, `{{badge}}`), an element with `Html` (the search box) is drawn raw — build it with `ctx.RenderPart` so it is a template part (`shop-search.html`, default look = `.mat-search` in site.css, following the template's accent). `MenuItem.Element`/`Site.ElementKeys` put the shown elements on the page as `<body data-els>`,
  which lets the shop's small in-page bar step aside only while the cart element really is there. `IPluginBuilder.LinkTargets(group, provider)` adds a group to the link picker (`/admin/api/link-targets`, used by every URL field: menus, buttons, links in blocks): the shop offers its pages, categories (with path) and products, the blog its overview (`/blog`, new) and posts; at most 300 per group, only local or http(s) addresses.
  `Admin.DashboardCard(provider)` gives a plugin a card of its own on the dashboard ("Shop · Neueste Bestellungen") — `RecentlyEdited` is only for things an editor edits, orders are not that.
- **Menus are multi-level** (up to `MenuTree.MaxLevels` = 4): the renderer (`.mat-hassub > .mat-sub`, flyouts beside the dropdown, indented on a phone) always handled any depth; the editor now offers every item as a parent (`MenuTree.ParentChoices`: not itself or what hangs below it, and only where its own subtree still fits), and a plugin's `MenuEntry.Children` nest as deep as a menu goes (the shop's "Kategorien" element is the category tree, category > subcategory > …). The link picker (`openLinkPicker` in `media-picker.js`, `.lp-pop`) is a compact drop-down under the address field (`opts.anchor`): a search box on top, the targets grouped by where they come from (a sticky heading per group), one line each (title, address); arrow keys, Enter, Escape; its words follow `<html lang>`. It was a modal with a table once and was rejected — keep it a drop-down.
- **Menu entries have a visibility** (`MenuItem.Visibility`: "" everybody, "in" signed-in members, "out" visitors who are not signed in; migration `MenuItemVisibility`, backup field `Visibility`): `SiteContext.MenuItems` filters per request through `MenuVisibility.Filter` (pure; a hidden entry takes ALL its sub-entries along, a child may be narrower than its parent), the back office shows everything. So "Konto" (for members) with "Bestellungen" (/konto/bestellungen) and "Abmelden" (/anmelden, which shows the sign-out button to a signed-in member) below it and "Anmelden" (for guests) is plain menu content, no plugin element needed.
- **Setting kinds `Image` and `Color`** (`SettingKind`): a media-library picture (stored as local path or https address) and a `#rrggbb` colour (an empty post keeps the default). `IPluginSite.LoadImageAsync(url, maxWidth)` hands a plugin a library picture as a JPEG (transparency on white; never SVG, never from outside `/uploads/`) — what a PDF needs.
- **The dashboard is configurable per user** (`User.DashboardJson`; an admin may save his layout as everybody's default in the setting `dashboard.layout`): a layout is only an ORDER plus a set of HIDDEN ids (`Services/DashboardLayout.cs`, pure functions), never content, so a widget that
  disappears (a plugin off) is skipped and a new one (a plugin card) is added at the end, shown. The page is a list of widgets (`tiles`, `attention`, `website`, `recent`, `submissions`, `card:{plugin}`, `errors`, `quickstart`), each its own partial (`Pages/Admin/_Dash*.cshtml`),
  drawn in one `.dash-stack` column with one gap (wide widgets alone in a row, cards sharing a grid row); "Anpassen" opens the panel (`wwwroot/js/dash-customize.js`: tick, move up/down, posts the rows as they stand). New dashboard content = a new widget in `IndexModel.OnGetAsync`'s default list, not a
  hand-placed block in the view. The cloud's own dashboard is a separate page and not configurable yet.
- **A layout places a plugin element itself** with `{{element:shop.search}}` (a menu element drawn where the token stands, independent of any menu; what is placed is left out of `{{toolbar}}`/the floating strip); the template editor offers every loaded element as a placeholder chip and "Standard einfügen" (the starter body) now carries `{{toolbar}}` in a `.header-icons` div.
- **SQLite under concurrency — two traps found by the shop's race tests.** (1) `UPDATE … RETURNING` through Microsoft.Data.Sqlite: the driver waits for a busy database only on a
  statement's FIRST step, the commit of a RETURNING statement happens on a later one and failed with "database is locked" — counters are `UPDATE` + `SELECT` inside a
  `Serializable` (= `BEGIN IMMEDIATE`) transaction. Plugin transactions (`InTransactionAsync`) are `Serializable` too, and a transaction that reads before it writes should start with a
  write (`ShopStore.LockForWriteAsync`) so it queues instead of being refused. EF itself saves with `… RETURNING` too, so every connection of `AppDbContext` gets SQLite's NATIVE busy timeout (`Data/SqliteBusyTimeout.cs`, an interceptor added in `OnConfiguring`) — without it, an ordinary save that met another writer failed at once (the test suite failed a different 5–20 tests per run). (2) `UseStatusCodePagesWithReExecute` re-runs every EMPTY error response as the status page; for a POST
  that ends as a bare 400 — `PluginPage` therefore always gives an error answer to a POST a short body.
- **The plugin machinery tests don't start the built-ins** (`new Harness()`); the shop tests do (`new Harness(builtIns: true)`); the blog tests
  import its signed package (`BlogFixture.InstallAsync`).
  `BlueprintTests` load every editor blueprint for real. `AppFactory` + `BlogEndToEndTests` start the whole application in memory over a temp folder (own database, own keys) and drive the blog through HTTP: login, antiforgery, the public pages, switching the plugin off and on.

## The shop

A native plugin of the MatCMS Store (it was built in until Release B; off until switched on), written against the plugin API and nothing else — the core does not
know it. Read `docs/shop-plugin.md` before touching `plugins/shop/`. The rules that are easy to break:

- **Money is whole cents, prices are GROSS, and the server prices everything** (`ShopOrders.PriceAsync`); nothing a form sends as a price or total is read. An order and its lines
  are a **snapshot** (title, price, tax) — later product edits never touch them; the invoice is written ONCE when the order is paid and stored as HTML.
- **Every status change goes through `ShopOrders`** (`OrderStatus.CanMove` is the only list of allowed moves; `ShopStore.SetStatusAsync` is called by nobody else). Each move does
  its whole job in one transaction — stock, invoice number, downloads, history — and sends mails/events after the commit. Paying is idempotent; a payment that arrives for a
  cancelled order revives it (stock is taken again, a warning is written if there was none).
- **Stripe:** Checkout only (`StripeClient` is plain REST, no SDK). The order is paid by the signed WEBHOOK, never by the browser's return; the return page asks Stripe about the
  ORDER'S OWN session (never a session id from the address). Amount and currency of the session must equal the order's. Events are applied idempotently (absolute refunded totals, an
  event id table, a status check inside the lock). `StripeClient.HandlerFactory` is the test seam (`FakeStripe` in the tests).
- **Stock** is taken atomically (`IncrementAsync` with a floor of 0) inside the order transaction; a lost race throws `SoldOutException` and the whole transaction is undone.
  Order and invoice numbers come from gapless sequences taken inside that transaction.
- **Customer data:** orders belong to an account by `member_id`; a guest's earlier orders join the account only when its address is CONFIRMED (`host.member.confirmed`). Deleting an
  account (`host.member.erase`) removes addresses and carts and unlinks the orders — orders and invoices stay (retention duty).
- **Categories are a tree** (`categories.parent_id`, `image`, `description`; `ShopCategories` = pure tree functions, tolerant of orphans and loops): a product sits in ONE category (any node), "in this category" always means the category AND everything below it
  (`FindProductsAsync` filter, `FacetsAsync` counts rolled up, a coupon's category scope), deleting a category moves its children, products and coupons up one level, and `SaveCategoryAsync` writes a loop-making or missing parent as top level.
  **Attributes (EAV)** — `attributes` (slug, name, kind choice|text|number|bool, options, unit, filterable, category scope, sort) and `product_attrs` (product, attribute, value; a choice holds several rows). `ShopAttributes` = the pure rules (clean values — no commas —, read a form, `AppliesTo` a category, read/match/count filters), `ShopStore` partial in the same file; admin: Eigenschaften (list, edit, delete takes the values with it), the product form has a field per applicable attribute (it names the ones it showed in `attrs`, only those are written). Public: a filter box on the catalogue (`filters_html`; `?a.farbe=Rot,Blau` = any of these, `?a.gewicht.min=1&a.gewicht.max=5`; counted over the page WITHOUT the filters), a table on the product page (`attributes_html`). **Catalogue switches** (settings group "Katalog und Suche": search box, sorting, category chips, keyword row, attribute filters; what a search looks at: title | text | all; the categories page: keyword links, counts, text, subcategories) are `ShopConfig` flags the pages honour. **Pages of the catalogue:** `/shop/categories` (the top level as tiles; `?tag=Neuware` = the categories — at any level — that carry that keyword, which a category gets in its own edit page; template part `categories`/`shop-categories.html` with `tiles_html`, `list_html` for the nested list, `tags_html`), `/shop/tags` (all keywords of the products; part `tags`). Menu elements `shop.categories` (the whole tree as a multi-level dropdown) and `shop.tags`; link groups "Shop – Kategorien nach Schlagwort" and "Shop – Schlagwörter". **The cart** is a two-column page (lines with picture, quantity and "Entfernen" | summary with one big checkout button and the coupon box); an EMPTY cart shows a message, the way back, the top categories and a few products (`EmptyCartAsync`). **An order's next steps** (paid, ship, complete, cancel) are buttons in the order page's head — "paid" and "complete" ask once, "shipped" opens a dialog for the tracking number, "cancel" one for notifying the customer — the rarer actions (refund, mails, note) sit in the side column. The orders list filters by status with a drop-down in its toolbar (`UiListFilter.Selected` lets a link such as `?status=paid` land on a filtered list) and every row has a traffic light (red = paid and waiting to be shipped — the row is tinted, amber = waiting for money, green = on its way or done); the customer's order page shows a step bar (ordered, paid, shipped, completed), the items with pictures and a side column. **Invoice and credit note** carry the seller's logo (`seller.logo`, shown top left; embedded in the PDF as a JPEG) and accent colour (`seller.accent`: heading, rules, total). **Addresses live in `ShopUrls`** (never assemble one by hand): a category is `/shop/categories/{slug}`, a product `/shop/{slug}` (`categories` is a reserved product slug), keyword/search/sort/page stay a query; the old `/shop?cat=…` answers with a permanent redirect (`PluginResult.RedirectPermanent`, 301), an unknown category slug is a 404, the sitemap lists the categories that hold products. Admin: the list is a tree (indented rows, picture, "add subcategory"), one category is edited on its own page `categories/{id}`; the slug is fixed after creation (products refer to it). Public: the catalogue page of a category shows breadcrumbs, picture, text and
  its subcategories as tiles (catalog part placeholders `crumbs_html`, `category_image_html`, `category_description`, `subcategories_html`), the block `shop_categories` has "tiles" and "subcategories of …".
- **Public shop pages are theme-able, always:** a page is a template part with placeholders (old placeholders stay filled), the CSS is `var(--shop-x, var(--accent|--line|--bg|--font-head, …))` — the SITE's variables stand behind the shop's own, so the shop follows a site's CI by itself. **Catalogue page** (`ShopCatalogUi.cs`, `CatalogState`): search field on top, a side column (category list with the open branch, price range + attribute filters as collapsible groups, keywords; a checkbox hack folds it behind a "Filter" button on a phone), a toolbar (count, sort), chips for what is switched on (`active_html`, each with its own ×); price range `?price.min=&price.max=` in euros. **Tracking link:** `orders.carrier` + `tracking`; `ShopTracking.Url` builds the address ONLY from a fixed https template with the escaped number (or an https number as it is, or the operator's own https template `track.url` containing `{n}`); ship dialog and order page have a carrier drop-down, the customer gets a "Sendung verfolgen" button (order page, account cards) and the link in the shipping mail's `{{tracking}}`. **Customer area:** template part `account` (frame with initials, navigation, sign-out) around order cards with a progress bar, address cards, profile cards (`ShopAccount.cs`).
- **Variants** are editable rows (`Ui.RowEditor`, a general toolkit component: posts `name.count` + `name.{i}.id/key`, renumbered in screen order on submit) with the options (name + chips) above that make every combination ("Kombinationen erzeugen"); a row is its variant by **id** (rename keeps stock and order history), a removed row is switched off, never deleted (`ShopVariants.cs`). Tax rates are drop-downs (`ShopTaxChoices`). A customer has a back-office page (`ShopAdminCustomers`, key = e-mail in a route-safe form).
- **The shop's pages are block pages (CMS 1.13):** a plugin declares **pages** (`IPluginBuilder.PageRole` → `PageRoleSpec`: role, variables, starting layout, an example to preview with) that the editors lay out in the block editor; they are `Page` rows with `OwnerPlugin`/`PluginRole` (slug `_shop-product`, no address of their own — the plugin's route answers and calls `ctx.RenderPageAsync(role, PageScope)`, which draws the page's blocks with the request's **variables** `{{product.title}}` (`Content/BlockScope.cs`: encoding by field kind, `{{#if}}`, `_showIf`); `null` = no such page / switched off → the route draws its template part as before). `PluginPageService` creates them for every content language on load, `shop_slot` places a piece the shop built (`*_html` variables; the forms stay whole), the editor lists the variables (`plugin-page-vars.js`), the page list locks them, backups carry the owner, sitemap/link pickers/cloud list skip them. A site whose template already had its own part for a role gets that page created switched off. Rules: never serve a plugin page at its own slug, never put a value into a raw-HTML field unencoded, keep money forms whole. See docs/shop-plugin.md.
- **Choosing products:** one category per product plus free **keywords** (`ShopTags`: kept as typed, compared without case, never a comma) and a `featured` flag; every list of products goes through
  `ShopStore.FindProductsAsync(ProductQuery)` (catalogue, the two page blocks `shop_products`/`shop_product` in `ShopBlocks.cs`, related products). A keyword is matched in memory after a
  database `Contains` (a longer word must not match), everything else in the database. The blocks' CSS is `ShopHtml.CardCss` (also inside the page's stylesheet) and the markup sits in
  `section.section > .container` like the other blocks.
- **Coupons, tax by country, documents** (the chain every price goes through, in this order): `ShopOrders.PriceAsync` (gross lines, stock) → `ShopTax.Apply` (the country of DELIVERY for goods, of the BILLING address
  for downloads; with "oss" on: another EU country's rate, outside the EU no VAT and the net price; shipping gets a `ShipTax`) → `ShopCoupons.Resolve/Apply` (discount on the goods only, shared over the lines with
  `Money.Allocate` so every line's VAT is the VAT of what is paid; `free shipping` is a flag) → `ShippingOptions` → `Compute` (total = subtotal − discount + shipping). `PlaceAsync` runs the whole chain AGAIN inside its
  transaction (a coupon is checked, and its use counted, under the same write lock — two buyers against `MaxUses=1` cannot both win; a coupon that fell away since the cart is a refusal with the reason, never a silent full
  price). An order stores the discount, the coupon code, the tax note ("", "oss", "export") and the shipping rate it was charged with. **Invoice and credit note** are drawn from ONE `InvoiceDoc`
  (`ShopInvoice.Build/BuildCredit`) into HTML (`ShopInvoice.Html`) and PDF (`ShopPdf`, a hand-written PDF 1.4 writer — no library; WinAnsi text, Helvetica) and stored once (`invoices` rows, `kind` invoice|credit,
  PDF as base64). `ShopOrders.ApplyRefundAsync` writes a credit note (gapless `credit` sequence) inside the refund's transaction. The invoice page's own PDF link is a marker (`ShopInvoice.PdfMarker`) the route
  replaces — the stored page never contains the order's key.
- **PayPal** (`Payments/PayPalClient.cs`, `PayPalPayments.cs`; `PayPalClient.HandlerFactory` is the test seam, `FakePayPal` the stand-in): the order is paid by what PayPal says about the order's OWN PayPal order (`payment_ref`),
  when amount, currency and `custom_id` match; a notification is verified BY PayPal (`verify-webhook-signature`; the certificate address must be `*.paypal.com`); a refund counts exactly once, gated by its id in
  `webhook_events` (`refund:{id}`) whoever reports it first, and `ApplyRefundAsync(isIncrease: true)` adds to what the transaction reads.
- **Catalogue depth and data tools** (details: `docs/shop-plugin.md` "Catalogue depth, data tools and storefront comforts"). A product has one main category plus further ones and a category may have a **rule**; which category holds
  which product is decided ONLY by `ShopMembership` (never a second query). Product and category texts have **translations** that overlay the main language (`ShopStore.Public(ctx)`; an order keeps the title the customer saw);
  a changed slug is remembered in `slug_redirects` (301). The product page's **variant picker** is derived from `var_options` + the variants' "A / B" names (no new data; anything that does not fit keeps the plain list), the
  cart has a **shipping estimate** (`?ship=CC`, same rules as the checkout), **direct-pay links** (`?pay=…` preselects, NOT a wallet checkout) and an opt-in **reminder** (off by default, one mail per ask, 14-day limit, address
  deleted with the cart). **Search suggestions** are `/shop/suggest` + a script that builds its list from text nodes only. **CSV** is written by `ShopCsv` only (formula guard: a leading `= + - @` gets a quote); the product
  **import** has a dry run and never writes in it. The **sales report** counts from the day of payment minus refunds. Cloud/MCP **operations** for orders, variants and attributes live in `ShopOps.cs` (a READ answers with `data`);
  orders hold personal data, so their tools need the restore right.
- **ERP API** (`ShopApi.cs` + the `ShopStore` partial in `ShopStoreApi.cs` — a store file name keeps the text-key scan off it): the ERP's key is the **SKU** of a
  product OR a variant (`sku` indexed on both tables, new `gtin` beside it). `PUT products/{sku}` is an upsert that changes only the fields sent (201 new / 200 changed,
  a variant SKU sent as a product SKU is 409), `DELETE` only deactivates, `POST stock` / `POST prices` are batches (≤ 5000) answering per line (`add` is an
  atomic `IncrementAsync`, never below 0; `stock: null` = not counted), categories by slug, orders through `ShopOps` with the PersonalData right
  (the `by` argument names the key). Prices stay gross cents; a variant's price is written as its delta.
- **"Nur Abholung"**: a product flag `pickup_only` and a rate flag `pickup`; a cart with such a product gets ONLY pickup rates (`ShopOrders.ShippingOptions`), `Pick` preselects
  a delivery over a free pickup, and collected goods are taxed in the home country (`ShopOrders.TaxCountry` — checkout and `PlaceAsync` re-run the tax/coupon chain once when the
  chosen rate is a pickup). See docs/shop-plugin.md "Collection only".
- **Brands ("Marken")**: a table `brands` (logo, picture, short text, details shown ONLY on the brand's page, website, SEO) and `products.brand` (slug); `/shop/brands` and
  `/shop/brands/{slug}` (block pages `brands`/`brand`, JSON-LD `Brand` + breadcrumbs, sitemap), `?brand=` filter, block `shop_brands` (logo wall / cards / carousel), menu element,
  CSV/ERP/ops by NAME through `ShopStore.ResolveBrandAsync`. An attribute "Marke" is taken over by one button (Shop → Marken). See docs/shop-plugin.md "Brands".
- **Pictures**: a list, card or tile never loads an original — `ShopImages.Url/Style` (→ `IPluginSite.ImageUrl`, the stored WebP copies) with a crop focus: the product's
  `image_focus` → the media library's focal point (`IPluginSite.ImageFocus`) → the shop default `images.focus`. Links, lightbox, share tags and JSON-LD keep the original.
  See docs/shop-plugin.md "Pictures".
- **Catalogue filters**: `?tag=a,b` = ALL keywords (brands and attribute values stay ANY); `catalog.filterLimit` cuts every filter group to N entries with "Weitere …",
  whose dialog fetches `/shop/filters?group=…` (one group's entries, `CatalogViewAsync(group:)`) only when opened; `?more=group` is the no-script fallback.
  What the search looks at is `catalog.searchFields` (`ShopSearchFields`: sku/GTIN, summary, description, tags, category, brand, attributes — the last three by NAME);
  the name always.
- **EU notice on the legal guarantee (mandatory since 27.09.2026, shop 2.2)**: `ShopGuarantee` — the Commission's own SVG (`plugins/shop/Resources/`,
  unchanged, served sandboxed at `/shop/gewaehrleistung/notice/{de|en}`), opened by "Ihre gesetzlichen Gewährleistungsrechte" on product pages of goods, at the
  checkout with goods, in the Placed/Paid mails (on `{{payment_info}}`/`{{downloads}}`) and as a footer element; switch `legal.guaranteeNotice` (on). Never
  redraw or edit the notice. See docs "EU notice on the legal guarantee".
- **"Vertrag widerrufen" (§ 356a BGB, mandatory since 19.06.2026)**: `/shop/widerrufen` (`ShopWithdrawals`): form → review → "Widerruf bestätigen" → stored in `withdrawals`
  (every declaration, matched or not) + the receipt mail at once (content, date, time). A member picks HIS order in a dialog (`/shop/widerrufen/orders`, RequireMember);
  a guest sees items only with the order's key. Footer menu element seeded once; Shop → Widerrufe follows the return, the refund stays the order's. See docs "Withdrawal".
- **Brands can be marked**: highlighted brands get a frame, the shop's badge (`brands.featuredBadge`, "Premium-Partner") and their own section on /shop/brands
  (`brands.featuredHeading`); a brand may carry its own badge (`brands.badge`).
- **Plugin settings can be a list** (`SettingKind.List`, `ISettingsBuilder.List`): rows edited in a row editor (add, remove, move), stored ONE ROW PER LINE —
  exactly what a text area with "one entry per line" stored, so a setting can switch from TextArea to List without its value changing. With
  `SettingSpec.Columns` (`SettingColumn`: text, number or check with `On`/`Off` values) a row's cells are joined by `" | "`; a cell loses "|" and line
  breaks, empty rows are dropped, an unticked check keeps its separator (`"Mitglied | "`) so "new format" stays recognisable. A group page that does not
  carry the list's editor keeps the stored value.
- **Plugin settings can be a multiple choice** (`SettingKind.MultiChoice`): drawn as the toolkit's `UiCheckList` (boxes post `{name}~{index}`, by POSITION), stored as
  the declared values comma-separated — a posted value is never stored, so an option value may not hold a comma (`PluginBuilder` refuses it).
- **Downloads** are private files streamed by `ShopDownloads.ServeAsync`: paid order, the order's secret key (or the owner, or the admin), a download row that is not revoked or
  expired, a count that is taken atomically.
- Texts: `ShopStrings.All` (key, German, English in one row); a test checks that every key used in the code has both.

## The AI assistant

Admin → KI-Assistent (`Pages/Admin/Ai/`, `Services/Assistant/`). It replaced the one-shot generators ("KI: Seite generieren",
"KI: Website generieren", "Block verbessern" and their `AiPreview` page) — those could only fill TEXT fields, append or add-only, and showed
nothing of the way there. The narrow helpers that work stay: meta description / teaser (`_AiSeoDialog`) and the theme suggestion
(`Templates/Customize`). Only where AI is on for the site (`ai.transport`, rolled out by the cloud profile); every model call still goes
through the cloud relay — the key never lives on the site.

- **A run is a loop, written down as it happens.** The editor's message starts a run (`AssistantService.SendAsync` → `AssistantRunner`, a
  hosted queue, ≤ 3 conversations at once, each stoppable); `AssistantAgent` calls the model, executes the actions it asks for, hands the
  results back, until the model says `done` (≤ 30 calls, ≤ 8 actions per answer). Every message, every action (tool, arguments, result,
  warnings), every error is an `AiStep` the page polls (`?handler=Steps`) — that IS the "see what the AI does". A restart marks a running
  conversation idle with a line saying so.
- **The protocol is a JSON object per answer** (`{"message","actions":[{"tool","args"}],"done"}`), not a provider's native tool calling:
  it works through the one plain relay request with every model the cloud may use (DeepSeek, OpenAI, a ChatGPT account). `AiRequest.Json`
  asks for JSON mode where the provider has it; `AssistantAgent.Parse` reads leniently (fences, prose around it, `name`/`arguments`
  spellings) and asks again twice before showing a non-protocol answer as text.
- **The tools** (`AssistantTools`, list in `Catalog`): reads (site_overview, read_page, list_media, read_theme) and writes (create_page incl.
  `translationOf` and `addToMenu`, update_page, set_page_blocks, add_blocks, update_block = a PATCH that keeps unnamed fields and clears on
  null, move_block, delete_block, delete_page — never the home page —, set_menu — keeps the plugin elements —, update_theme, update_settings
  for four whitelisted keys). Plugin pages are read-only. They write the same tables the editor writes.
- **The trusted boundary is `AssistantBlocks`**: the catalogue the model is told (EVERY field of every block — pictures, lists, choices, the
  layout fields `_width/_spaceTop/_spaceBottom/_hidden/_css`) and the validation of what comes back, per field kind: a choice must be one of
  its options (dynamic sources resolved), a picture must be in the media library or https, a link is never `javascript:`/`data:`/`//`, rich
  text goes through `SafeHtml`, `_css` loses every `<`. **Blocks with a raw-HTML field (the HTML block) are not offered at all** — an
  attached document could steer the model into writing markup onto a live page. What does not fit is dropped WITH a warning that goes back to
  the model, so it corrects itself. `BlockGenerator` stays for the cloud's MCP content ops.
- **Forms** (`AssistantToolsForms.cs`): `read_form`, `create_form`, `update_form` write the builder's definition through the builder's own clean-up (`FormDefinition.Sanitize`, shared with Admin → Formulare; `ContentOpApplier.NormalizeFormFields` puts a model's words for types right — "message" → textarea). The assistant NEVER sets where submissions go (the notification), a form's slug or deletes a form: a document could otherwise steer it into mailing every visitor's message elsewhere. Undo removes a created form unless it already has submissions.
- **Beyond pages** (`AssistantToolsMore.cs`): `plugin_action` runs the operations plugins DESCRIBE (`IPluginBuilder.Operation(PluginOperationSpec, …)`: name,
  description, example arguments, `Writes`, `PersonalData`, `Internal`) — the blog's `post.list/read/create/update/delete` (`BlogOps`), the shop's
  `product.list/read/create/update`, `category.list/create/update`, coupons, variants, attributes (`ShopAiOps`). The prompt lists them under
  „Plugin-Aktionen“. Never offered: undescribed ops, `PersonalData` (orders — every answer goes to an outside model) and `Internal` ones
  (only the host runs them: `RunOperationAsync(allowInternal: true)`; the cloud's content ops get a refusal). A write answers with `undo`
  ({name, args}, usually an internal `*.restore`/`*.remove`), journalled as kind `op` and run OUTSIDE the undo transaction (the plugin has its
  own connection; SQLite's write lock would make it wait). Components (create/update, the registry is reset so the new type is a block at once),
  templates (files body/styles/login/article/maintenance/plugin parts; `script.js` is never written; create a copy, activate) and script plugins
  (compiled with `PluginRunner.Check` first; a new one is saved OFF, a running one whose code changed is switched OFF until the admin looks).
  Markup for layouts and components is REFUSED, not cleaned, when anything in it runs (`AssistantMarkup`: script/iframe/object/base/meta/link,
  `on*`, `srcdoc`, `javascript:`/`data:` addresses, CSS expressions) — the refusal names it so the model rewrites it.
- **Plugins, plans and attachments** (`AssistantToolsPlugins.cs`): `plugin_action` (one op), `plugin_batch` (the same op for ≤ 50 entries per
  call, every entry its own status line and its own undo journal row — one "Rückgängig" takes back a whole import), `propose_plan` (title,
  steps, count, a preview table; the run then ENDS with state `plan`, the page draws the plan as a card with "Plan ausführen" / "Ändern …")
  and `read_attachment` (a kept attachment text, ≤ 400 lines per call). The gate is code: more than `MaxWritesWithoutPlan` (5) plugin writes
  in a run are refused until the PREVIOUS run ended with a plan (the editor has seen it and answered); after `propose_plan` nothing else is
  written in that run. The prompt lists the ops grouped by plugin with qualified names, the switched-on/-off plugins, and fixed rules for big
  jobs (plan first, batches, read the rest of a table). **Tables**: `.xlsx` is read by `SpreadsheetText` (zip + XML, NO library — nothing to
  licence; shared strings, inline strings, cached formula results, dates by number format, ≤ 20 000 rows), `.csv/.tsv` by
  `AssistantFiles.ReadDelimited` (separator guessed, quotes, Windows-1252 fallback); both become "Zeile n: a | b | c" lines, are NOT put in the
  media library, ride the message only with their first `MaxInlineTableChars` (12 000) and are kept whole in `ai-files/{conversation}` for
  `read_attachment` (documents and text files are kept too). Tests: `AssistantImportTests`.
- **A run always finishes visibly**: an answer that only ANNOUNCES ("done": false, no actions) is told to go on (twice, then "stalled"), a
  question to the user ends it as "waiting", a busy/slow provider is asked again (2×, growing pause), the limit is 50 calls. The LAST step of
  every run is kind `end` with `state` done|waiting|limit|stalled|error|cancelled — the page draws it as a status line, with "Weitermachen"
  (sends "Mach weiter.") where it makes sense. The runner's start-up reset only touches runs older than its start (a run begun in the
  first second used to be marked idle while it went on).
- **Undo is per run** (`AiChange`, `AssistantUndo`): the first time a run touches a page / menu (menu+locale) / template / setting, its state
  is journalled; created things are journalled as null. Undo restores blocks and menu entries WITH THEIR OLD IDS (SQLite never reuses one)
  and only the newest run with changes may be undone, then the one before — a run may build on the previous one. A tool that fails half-way
  detaches everything unsaved (`AssistantTools.Discard`), or the next log line's save would write the half-change.
- **Scope**: opened from the page editor (sparkles in the top bar = this page, on a block = that block), with
  `?pageId=&blockId=` — NOT `page`, which Razor Pages keeps as a route name (the query value never arrived). "Nur hier ändern" makes the
  tools refuse writes outside the page/block; reading stays allowed. The editor saves unsaved work before it hands over.
- **The prompt** = the site's layers (below) → the assistant's own basic instruction (`assistant.prompt`, edited in the Grundanweisung tab;
  empty = `AssistantPrompt.Default`; NOT under `ai.`, which is the cloud's group) → the fixed part nobody edits (protocol, tools, catalogue)
  → the situation. "Vollständige Anweisung anzeigen" shows the exact text.
- **Three layers, the same for EVERY use of AI on a site** (`AiService.PreambleText` — the one place; assistant, SEO/theme helpers and every
  plugin's `AskAiAsync` get it): the cloud operator's `ai.instruction` → the site's own **"Über diese Website"** (`site.aiContext`,
  Einstellungen → KI; works without a cloud, travels in backups) → the operator's guide for THIS use from `ai.actionGuides`
  (`assistant`, `seo`, `theme`, `plugin:{key}` — the bot is `plugin:bot`; the old `pagegen`/`sitegen` are dropped on the next profile save).
  After them comes the user's own text: how ONE helper works (assistant's basic instruction, the bot's rules + its setting). Instructions
  are NOT part of an AI profile — a profile is the connection, swapped freely; the brand must not change with the model. A plugin cannot
  leave the layers out (the host puts them in front of its messages); a plugin's instruction is an ordinary setting of its own. The KI tab
  pre-fills "Über diese Website" with a hand-written basic instruction while it was never saved, but stores it only on save (copied
  silently, the assistant would read it twice).
- **Attachments** (`AssistantFiles`, ≤ 6 per message): pictures go into the media library (tag `KI-Anhang`, usable on a page at once) and a
  ≤ 1600 px JPEG copy rides as `AiAttachment` on THIS run's user message (`appdata/ai-files/{conversation}`, deleted with it); PDF (PdfPig)
  and DOCX go into the library and their TEXT into the message; txt/md/csv/json/html are read only. The cloud drops pictures for a model
  that refuses them and says so (`AiResponse.Note`).
- **Cloud side** (`MatCMS.Cloud/Services/AiService.cs`): completion cap 16 000 and 280 s — a reasoning model spends the cap on thinking and
  came back EMPTY with the old 60/220/500-token caps, which is why the old actions "did not work"; an empty answer is now an error that says
  why. Refusals naming `max_tokens`, `temperature`, `response_format` or a picture are retried without it. `CloudProtocol.Version` 18 (19 since page edits by block id).
- **The site's OWN AI connection** (Einstellungen → KI, `Services/OwnAi.cs`) — MatCMS must work without a cloud: an API key (OpenAI or any
  compatible server, e.g. DeepSeek) or a signed-in ChatGPT account (device code, like Codex). `SiteAiTransport` (the one `IAiTransport`)
  uses it when set up, else the cloud relay; `AiService.Enabled` = own connection configured OR `ai.transport=cloud`. The provider code is
  ONE implementation in `MatCMS.Shared/Ai/` (`ChatCompletionsClient`, `ChatGptAccount` + `IChatGptTokenStore`), used by the cloud too —
  each app only stores the tokens its way. The keys (`SettingKeys.AiOwn`, `assistant.provider/apiBaseUrl/apiModel/apiKey/chatgptModel/
  chatgptTokens`) are NOT under `ai.` (the cloud's group would overwrite them), key and sign-in are DataProtection-encrypted (purpose
  `MatCMS.AiSecrets`), they are in `SettingKeys.Protected` (no rollout, content op or restore writes them) and **never in a backup**
  (`ContentTransferService` leaves them out): a ChatGPT refresh token ROTATES and may be used once — a copy elsewhere kills the sign-in here.
- **AI profiles** (Einstellungen → KI, `Pages/Admin/Settings/AiProfile`): several own connections side by side ("DeepSeek Flash",
  "OpenRouter kostenlos"), ONE active — `assistant.profiles` (JSON list, each key encrypted on its own) + `assistant.activeProfile`
  (empty = the cloud's relay); both in `SettingKeys.AiOwn`, so protected and in no backup. `OwnAi.GetAsync` returns the ACTIVE profile,
  so `SiteAiTransport` did not change. A site from before profiles has no `assistant.profiles` row: `OwnAi.Read` presents its loose
  keys as the profile (active if it was in use) and the first save writes the list and clears them. All ChatGPT profiles share the one
  sign-in — NO: every ChatGPT profile has its OWN sign-in (`assistant.chatgptTokens.{profile}`, `SiteChatGptAccounts.For(id)`, one
  `ChatGptLoginState` per account from the singleton `ChatGptLoginStates`), started on the profile page; the old single sign-in is MOVED to the
  first ChatGPT profile that reads it (never copied — a refresh token may be used once). `SettingKeys.IsAiOwn/IsProtected` cover the prefix.
  "Modelle laden" = `ChatCompletionsClient.ListModelsAsync` (the provider's `GET /models`; free = OpenRouter's prices "0" or
  `:free`, never guessed). The assistant switches the active profile from its compose bar (site-wide, like the KI tab).
- **SVG** is allowed now (upload, assistant attachments, the assistant's own `create_svg` for logos/icons, `update_settings` logo +
  favicon): `Services/SafeSvg.cs` REBUILDS the file from an allow-list (drawing elements and presentation attributes; script,
  `foreignObject`, `image`, animation elements and every `on…` dropped; an unknown wrapper like `<a>` is unwrapped; references only `#id`;
  no DTD), and `/uploads/*.svg` is served with `Content-Security-Policy: default-src 'none'; …; sandbox` as a second wall. An SVG is
  never scaled (`ThumbnailService`) or read as a bitmap (`LoadImageAsync`, the shop's invoice logo stays a raster picture).
- Tests: `AssistantTests` (the whole app in memory, `FakeAi` in place of the relay), `OwnAiTests` (shared provider clients, the KI tab,
  encryption, backup exclusion).

## The site's own MCP server (`/mcp`)

An AI client (Claude Code, Claude Desktop, Cursor …) works on a site WITHOUT a cloud and at once — the cloud's MCP reaches a site only through
queued content ops (`ContentOpApplier`, a minute late, add-only, default language, nested blocks lost). `Services/Mcp/SiteMcpServer.cs` +
`SiteMcpCatalog.cs`, package `ModelContextProtocol.AspNetCore` (the cloud's), **stateless** streamable HTTP (no session in memory: works behind
the edge and across restarts).
- **Off until the site's admin switches it on** (`mcp.enabled`, Admin → API-Schlüssel → "MCP-Server"; in `SettingKeys.Protected` AND
  `NotInBackup` — no free settings row, content op or restore opens it, a restored copy starts closed). The ONE outside way is the cloud
  operator's own decision, built like "Native Plugins": wire field `InstanceConfig.SiteMcp` (allow | deny | none), applied by
  `CloudSyncService.ApplySiteMcpAsync`. **The cloud can also make site keys** (`InstanceConfig.SiteApiKeys`, `MatCMS.Shared/SiteApiKeys.cs`):
  it makes the key, shows it once and sends only hash + prefix + rights; `ApplySiteApiKeysAsync` matches by `SiteApiKey.CloudKeyId` — adds,
  updates name/rights/expiry, revokes a cloud key no longer listed, never revives one the site's admin revoked, never touches the site's own
  keys (`CloudKeyId` null), refuses a bad hash or a changed hash under a known id. A cloud key can only be revoked in the admin (badge
  "Cloud"; deleted, the next apply would bring it back). Key shape and rights live once in `SiteKeyRights` (shared). Tests: `SiteMcpCloudTests`. Off = `/mcp` answers 404 (with a body: an EMPTY
  error answer to a POST is re-executed as the status page and ends as a bare 400). `mcp` is in `DomainRoutes.SystemSegments` and
  `PluginRoutePattern.Reserved`, and exempt from maintenance mode.
- **Auth = the site API keys** (`SiteApiKey`, Bearer `msk_…`), checked on EVERY request by the middleware in `SiteMcpServer.Map`, the key handed
  to the handlers in `HttpContext.Items`; the per-minute counter is `/api/v1`'s (`PluginApiEndpoint.CountCall`, one counter per key). Core rights
  sit beside the plugin rights: `core.{pages|media|forms|design|settings}:{read|write}` (`SiteApiKeyService.CoreAreas`; the dot keeps them
  apart from plugin keys, which are slugs). `tools/list` shows only what the key may call (`WithListToolsHandler`), and a call is checked again.
- **One write path: the assistant's tools.** Every tool forwards to `AssistantTools.RunAsync` with the assistant's argument names (`run_plugin_operation`
  → `plugin_action`), so `AssistantBlocks` stays THE boundary (every field kind, nested blocks, all languages, SafeHtml/SafeSvg/AssistantMarkup).
  Never route MCP writes through `ContentOpApplier`/`BlockGenerator`. New: `block_catalog` (= `AssistantBlocks.CatalogText`) and `upload_media`
  (base64, `AssistantTools.UploadMediaAsync` → `MediaUpload`, an identical file is reused and then not journalled). Not offered (v1): plugin code,
  form submissions, members, backups. Descriptions are English, answers keep the assistant's German texts. Every tool carries
  readOnly/destructive/idempotent hints; the server instructions name the site (`ConfigureSessionOptions`, per request).
- **Undo and log:** `AiChange` has a foreign key to `AiConversation`, so every key gets a conversation of its own (`AiConversation.Source` = "mcp",
  `ApiKeyId`; a new one after 2 h without a call). Every WRITE call is one run with an `action` step (the assistant's shape, `via: "mcp"`), written
  one after another (`WriteGate`). The admin reads it in KI-Assistent → Verlauf (badge "MCP"), the compose box is off there and
  `AssistantService.SendAsync` refuses such a conversation (it would hand an outside client's history to the assistant); "Rückgängig" works as
  for a run. The client has `undo_last_change` (the key's newest undoable run).
- **Plugin operations** (`list_plugin_operations`, `run_plugin_operation`): the described, non-internal ones (`PluginContributions.ExternalOperations`),
  each by the plugin's right — reading `{plugin}:read`, writing `{plugin}:write`, customers' data `{plugin}:personal` (+ write when it writes;
  `SiteMcpServer.MayRun`). The assistant itself keeps its narrower set (`AssistantTools.OperationFilter` null = `AssistantOperations`). A
  personal answer is never copied into the log; a personal READ is logged without it.
- Still open: OAuth (the web connectors of claude.ai/ChatGPT take no fixed key), plugin code over MCP.
- Tests: `SiteMcpTests` (the SDK's own client against `AppFactory`).

## The AI bot (plugin `bot`)

A chat assistant for a site's VISITORS (not the editors' assistant above): `plugins/bot/` — a native package of the MatCMS Store since Release B (built in
before; key, settings and tables unchanged), its widget the package's assets `assets/ai-bot.js` + `assets/ai-bot.css`, served at `/plugin-assets/bot/`.
**Off until switched on.** Name, greeting, avatar, colour (template accent by default), bubble on/off + position,
basic instruction, fallback, sources, customer data, limits and history are its settings (`BotConfig`).

- **What it needed became general plugin API** (on `IPluginSite`, one implementation in `PluginSiteFacade`): `AiEnabled` + `AskAiAsync(PluginAiCall)` —
  the site's active AI connection, a plugin never holds a key — and `SearchPagesAsync` (`Services/SiteSearch.cs`: published pages, never plugin-owned
  ones, hidden blocks or unpublished pages; members-only pages only for a visitor who may open them; texts cached a minute per language). Two event
  conventions: **`site.search`** `{q,max,locale}` → `{items:[{title,url,text,score,kind}]}` (the blog answers with posts, the shop with products) and
  **`member.data`** `{member_id}` → `{title,text,url}` (the shop: the account's LINKED orders, as the customer sees them — no payment refs, no keys).
- **The boundary is code, not prompt** (`BotAsk`): the member id comes from `ctx.Member` only, there is no tool or field naming a customer, so "show me
  customer 17's orders" has nothing to work with. Customer data only with the operator's switch `memberData` (off by default — it goes to the AI
  provider). The browser's history is the visitor's own words: only `user`/`assistant` roles, cut, last six turns.
- **Limits before the model is asked**: per visitor and day (questions, tokens) and per site and month (tokens), in table `usage`. A visitor is a hash of
  address + browser + DAY (`BotStore.VisitorKey`), deleted after two days. Conversations (`chats`) only while `keepDays` > 0, cleaned by a job.
  A member's turns are personal data: `host.member.erase` deletes them AND the guest turns of the same conversations (asked in that tab before signing in),
  `host.member.export` answers with the turns that carry the member's number ONLY — the conversation id comes from the browser, so another member's turn
  under the same id must never come out in this export, nor be deleted with it.
- **Consent before the first question** (settings group Einwilligung, off by default): the operator ticks it and picks a text template — provider in the EU / USA under the Data Privacy Framework / third country without an adequacy decision (e.g. China, Art. 49(1)(a)) / own text, with `{provider}`, `{country}`, `{privacy}` filled in (`BotConfig.ConsentFor`). The widget shows the text and one button where the input will be; `/ai-bot/ask` CHECKS it too (`consent` must equal `BotConfig.ConsentVersion`, a hash of the text) — a request that skips the window reaches no model, and a changed text asks again. Not legal advice; the templates say so in the admin.
- The widget renders everything as DOM text; from an answer only `**bold**`, lists and links to `/local` or `https://` addresses become markup. The
  conversation lives in `sessionStorage` (this tab). A site that switches the bot on needs a paragraph in its privacy statement.
- Tests: `BotTests` (whole app, `FakeAi`, shop on: own orders yes, another customer's no, members-only page, limits, history roles, chats).

## The Mat platform on a site: MatSMTP and MatIdentity (optional)

A site installed by **MatOS** (broker, `../Mattiverse`) may consume `mail.smtp` and `identity.oidc` directly — what the cloud already
does (`src/MatCMS.Cloud/Platform/`). **Rule no. 1: standalone.** Every variable is optional; without them the site is byte for byte the
old one (`MatPlatformSiteTests.Without_the_variables_nothing_changes`). The variables are the broker's runtime injection under the
platform contract (MatDesign `docs/PLATFORM.md`), like `Services/CloudBinding.cs` — not site settings: no `MatCms:*` key, nothing in
the database, so no backup, restore or rollout carries or overwrites them.
- **`src/MatCMS/MatPlatform/` is a second COPY** of MatDesign's `src/MatPlatform` (the cloud has the first), byte-identical, never
  edited here: `node tools/matplatform-copy.js <app folder>` in MatDesign refreshes it — refresh BOTH copies together. Only two parts are
  used: `MatSmtpSettings` and `AddMatIdentitySignIn` (+ the back-channel logout). The platform's `/api` is NOT mapped (`AddMatPlatform`/
  `MapMatPlatform` are not called): it would collide with the site's own `/api/…`, and MatOS's catalog entry describes MatCMS instead.
- **MatSMTP** (`MATSMTP_*`, `EmailService`): order cloud relay → MatSMTP → own `smtp.*`. MatSMTP allows ONE sender (`MATSMTP_FROM`), so
  the From is that address with the site's sender NAME (falling back to the site name), and the site's own `smtp.fromEmail` becomes the
  Reply-To (`SmtpConfig.ReplyTo`; a caller's Reply-To — a form's visitor — wins). Every sender ends in `SendCoreAsync` (forms, members,
  `ctx.Mail`, the shop), so there is no second place to fix. Settings → SMTP and the setup wizard show the connection as fixed and save
  only sender name / own address / site-name switch — the fixed fields post nothing, and writing them would wipe the site's own
  connection, which applies again the day the variables are gone.
- **MatIdentity** (`MATIDENTITY_AUTHORITY`, client id default `matcms` = the catalog id) is for **back-office admins only**; `SiteMember`
  stays local. `Services/SiteIdentityUsers.cs`: by `User.ExternalSubject` (`sub`, unique); an unlinked account with the same e-mail /
  user name is NEVER entered by the address — `LinkRequired` → `/login?local=1&link=1`, linked after its own password AND second factor
  (`TakeLinkAsync` in `Login` and `Login2fa`); else a new Admin. One back-office role: no role claim or `admin` = in, any other role =
  refused. The cookie keeps `mat_sub`/`mat_sid`/`mat_id_token`/`mat_issued`; `AuthService.ValidatePrincipalAsync` (the admin cookie's
  `OnValidatePrincipal`) ends it after a back-channel logout (`sid` in memory, `User.IdentitySignedOutAt` for `sub`) and touches nothing
  for a local or cloud-SSO session. `/login` challenges MatIdentity unless `?local=1|signedOut|ssoError|denied|link`, `twofa` or `sso`; an
  unreachable MatIdentity shows the local form with a note. Logout ends the MatIdentity session too and lands on `/login?signedOut=1`.
  The "2FA erforderlich" gate lets a MatIdentity session through (its own second step), like `amr=sso`. `ExternalSubject` is NOT in
  backups (a link is a fact of this site and its MatIdentity). `signin-oidc`, `signout-callback-oidc`, `signout-backchannel` are system
  segments (`DomainRoutes`, `PluginRoutePattern.Reserved`) and exempt from maintenance mode.
- **Cloud SSO** (`/sso/callback`) is unchanged in trust (the cloud checked the address), but finds the account through
  `AuthService.FindByLoginAsync` — e-mail, then user name, case-insensitive. It was `Username == email` exactly and made a second admin for
  "Max@Example.de" next to "max@example.de".
- Tests: `MatPlatformSiteTests` (no variables; MatSMTP against a fake SMTP server; the SMTP tab; MatIdentity down; sign-in by `sub`, link
  only after the password, back-channel by `sid` and `sub`, a foreign role refused; the case-insensitive lookup).

## Run by a hoster: start values, health, the module for MatHosting

**MatHosting** (own private repo) runs MatCMS for companies: they book a cloud and websites, it makes container, address and password. What it has to
know stands HERE, in `src/MatCMS.HostingModule/MatCmsModule.cs` — a description, no code that runs in either app.
- **What whoever runs the container may tell a NEW site** (`Data/DbSeeder.cs`, read only while there is no account): `MATCMS_ADMIN_PASSWORD` (else
  "admin"; taken as it is, blanks included, but only blanks are none) and `MATCMS_SITE_NAME` (site name + footer; else "MatCMS"). A site a hoster starts is on the internet at
  once: with the well-known password it would belong to whoever comes first. The cloud's twin is `MATCMSCLOUD_ADMIN_PASSWORD`.
  The footer made from the name is nobody's own text (mark `footer:…` in `seed.offered`, `DbSeeder.IsStartFooter`): a cloud profile that only fills in
  what is missing puts the company's in its place. A site restored into one with a start password keeps that password, and the restore's answer says so.
- **`GET|HEAD /api/health`** (`Services/SiteHealth.cs`) says whether the site answers and its database can be READ (200/503, form of the platform
  contract). It is a middleware right behind the forwarded headers, not an endpoint: everything after it reads the settings on every request (with a
  broken database a bare 500, never the 503 with its reason), a site in maintenance is alive (answered with 503 its container would be restarted for
  ever), and the checks stay out of the request log and the statistics (and out of the container's log: it asks the database past EF, which logs every
  command and every failure). Open to everybody, so it names NO version and not what exactly went wrong.
  The rest of the platform's `/api` is still not mapped on a site.
- **What stands in MatHosting's database never changes**: the ids of module and blueprints, the names of volumes, settings, secrets and connections,
  and that of the container the other services ask.
- **When an app learns something a server must know** (a new variable, another port, more memory), raise its `VERSION` and add a SECOND blueprint with the
  same id and `FromVersion` = that version. The first stays for the services that still run the older app; MatHosting refuses a version no blueprint fits.
- **The contract `MatHosting.Modules` lies in `contract/` as the package it is**, because its repository is private and everybody must be able to
  build this one. A newer contract is a second file beside it, never the same version with other contents.
- **The package has its own version** (`<Version>` in the csproj, SemVer). A push to `main` publishes it (GitHub Packages, tag
  `MatCMS.HostingModule/v…`); published ones never change, so the workflow fails for a changed module without a new version.
- `dotnet test tests/MatCMS.HostingModule.Tests` — run it after touching a start value, `/api/health`, `CloudBinding` or the cloud's bindings.

## Domain routing (one site, several domains)

Settings → Domains (`site.domainRoutes`, `Services/DomainRoutes.cs`, middleware in `Program.cs` right after the https-proxy one): a further domain shows
ONE part of the site — `docs.matmon.eu | /docs | umleiten`. On that domain the request is rewritten BEFORE static files, localization and routing
(`/x` → `/docs/x`, `/en/x` → `/en/docs/x`), so plugin routes and pages work unchanged; the HTML that comes back has its `href`/`action` written for the
domain (`/docs/x` → `/x`, the rest of the site → the canonical main address, absolute main-site addresses below the prefix → the domain) and so does a
`Location` header; a GET of the long form there is a redirect to the short one. At the main address a mapping with `umleiten` sends the part to its domain
(302, like the language redirects: a cached 301 would outlive taking a mapping back) — not for a request carrying the admin cookie, whose session lives on the main address. The host's own areas (`DomainRoutes.SystemSegments`:
admin, login, uploads, thumbs, plugin assets, static folders, sitemap, robots …) are never rewritten. Each host's sitemap/robots name its own
addresses only. Needs the canonical URL for links back to the main site, and the domain must reach the instance (DNS, the cloud's domain/edge).
Behind the cloud's EDGE the Host is rewritten to the node's host address (and the node's proxy overwrites X-Forwarded-Host), so the edge route of
an ALIAS domain carries the domain in `CloudProtocol.EdgeHostHeader` (`X-MatCMS-Host`) and the site matches a mapping by Host OR that header
(`DomainRoutes.ForRequest`) — publish such a domain in the cloud as "alias". Only HTML answers on a mapped domain are buffered; a new top-level static folder or host area must be added to `SystemSegments`. Tests: `DomainRoutingTests`.

## Fonts are served by this server (LocalFonts)

No page may send a visitor's browser to Google: `MatCMS.Shared.Web/LocalFonts.cs` maps `/fonts/css2` (+ `/fonts/css`, `/fonts/f/{file}`) in
BOTH apps; the first request fetches Google's stylesheet and font files server-side into `appdata/fonts`, every later one is served
from there. Layouts link `/fonts/css2?…` (same query as Google). User-written template code (CSS `@import`, layout, head code, login
and maintenance pages) goes through `LocalFonts.Rewrite` when rendered. If Google is unreachable on that first fetch the answer is an
empty, uncached stylesheet (system fonts) — never a link to Google. A new place that emits template/user HTML must call `Rewrite` too.
Trap: a minimal-API lambda taking ONLY `HttpContext` and returning a Task binds to `RequestDelegate` and drops its IResult (empty 200).

**The GA4 field waits for consent** (`analytics.ga4`, Settings → Code; `_Layout.cshtml`): both scripts are written as `type="text/plain"
data-consent="statistik"` — the browser fetches nothing from Google until a consent manager starts them, in document order, once
"Statistik" is granted (the Cookie-Banner plugin does; `AnalyticsConsentTests` pins that contract). It used to be a live script ahead
of every plugin's head HTML, so gtag.js loaded before any banner could ask. Without a banner on the site GA4 never runs — the field's
help text says so. Code pasted into the head-code fields is the operator's own and is not touched.

## Maintenance mode and its PIN

Settings → Wartung may set a PIN/password (`maintenance.pinHash`, PBKDF2 hash only, in `SettingKeys.Protected` and in no backup —
`SettingKeys.NotInBackup`): whoever enters it on the maintenance page (form posted to the address shown, antiforgery, token
`{{maint_unlock}}` — a template's own `maintenance.html` without it gets the form before `</body>`) gets a 12-hour DataProtection pass
cookie `matcms.maint` bound to a fingerprint of the hash (a new PIN ends all passes); 3 wrong entries lock that address for 15 minutes,
the right PIN included (`Services/MaintenanceAccess.cs`, in memory). Tests: `MaintenanceAccessTests`.
The operator picks a password OR a PIN of 4, 6 or 8 digits; the kind is stored IN the value (`pin6:` + hash, a bare hash = password,
`MaintenanceAccess.PinDigits`), so the page can never draw boxes for a password, and changing the kind needs a new value. A PIN is entered
in code boxes (MatUi FORM-19 look, drawn by the page's own small script in `MaintenancePage` — the public site never loads matui.js;
the real field stays the posted one and works without the script).
**A note for the admins and "somebody else changed it"** (`Services/MaintenanceNotice.cs`): Settings → Wartung has a note (`maintenance.note`,
back office only — the dashboard's maintenance line shows it, it travels in backups). Every back-office user keeps the state they last saw
(`User.MaintenanceSeen`: on/off, title, text, note, a fingerprint of the PIN hash); the admin layout asks `CheckAsync` on every page and shows a
dialog only "Gesehen" closes when the state differs and this user did not make it. Who made it is known only for the settings page
(`RecordAsync` → `maintenance.lastChange`, in NO backup); any other writer (cloud rollout, restore, content op) leaves a state that does not
match that record and reads as "from outside" — so no writer has to call anything. The first look ever only records. A confirmation names the
state's fingerprint; changed meanwhile, the dialog comes again. Tests: `MaintenanceNoticeTests`.

## License and pricing

The repository is **source-available under `LICENSE.md` (MatCMS License)**, not open source: personal and non-profit use free, commercial use
9 €/month or 99 €/year per production instance (Kleinunternehmer, § 19 UStG — never write "zzgl. USt."), the cloud free for managing own sites,
hosting for others by separate agreement. Prices live in THREE places that must agree: `LICENSE.md` §4, the README's "Pricing & license" and
matcms.de/preise. A new third-party dependency must allow this: **SixLabors.ImageSharp stays on 2.1.x** (Apache 2.0) — 3.x is under the Six Labors
Split License, which needs a paid licence for commercial users above $1M revenue; check any new package's licence the same way.

## Conventions

Code, identifiers and comments in **English**; user-facing strings in **German**, via `@T["key"]`
against `Resources/<culture>.json`. Comments explain the *why* and the trap, not the *what*.

**Two language lists, and they are not the same thing.** `Localizer.AdminUiCultures` (de/en) is what
the back-office switcher offers and what `/set-language` accepts — the language of the *admin*.
`Localizer.SupportedCultures` is the *content* universe: the public `/{culture}/…` routes, the
`i18n.languages` setting, every page and menu locale. They used to be one list, so "offer fewer admin
languages" would have taken a live site's `/hr/` and `/sk/` pages off the air. Narrow the first one,
never the second. `Resources/hr.json`/`sk.json` stay on disk (19 of ~1180 keys) so re-offering a
language is a finished translation plus one entry in `AdminUiCultures`; `tools/i18n-audit.js` audits
exactly the languages that are offered.

**Standardsprache and Standardroute are two settings.** `i18n.default` (which language is the default; read at
startup, a change needs a restart) and `i18n.rootRoute` ("Standardsprache unter „/“", Settings → Sprachen; empty/"1"
= on, the behaviour every site had): on, the default language has the prefix-less URLs and `/de/…` redirects there;
off, it lives under its own prefix like the others (`/de`, `/de/kontakt`) and `/`, `/kontakt` redirect there. The
`/{culture}/{slug?}` route exists for EVERY supported culture so the switch needs no restart (the settings page sets
`Localizer.SetDefaultAtRoot` live; restore/cloud op take effect at the next start). The redirects are 302 on purpose
— a cached 301 would outlive switching back. Every public page URL goes through `Localizer.PrefixFor` /
`SiteContext.LocalizedUrl` — never write `locale == DefaultCulture ? "" : "/" + locale` by hand again (there were
three copies). Plugin routes accept the default language's prefix only while the Standardroute is off.

Razor Pages use the `Index/Create/Edit` triple with `OnGetAsync` / `OnPost<Action>Async` and PRG via
`TempData["Flash"]` / `TempData["FlashError"]`.

The cloud's admin must look and behave exactly like the CMS's — the class-by-class table for that is
in `src/MatCMS.Cloud/CLAUDE.md`. Never invent a parallel CSS class for something the admin already
ships.

**Both back offices run on MatUi.** MatDesign's toolkit is COPIED (CODE-03) into
`MatCMS.Shared.Web/wwwroot/lib/matui/matui.css` (version in its first line; update by copying `/ui/matui.css` of a MatDesign
release again). The CMS's `_AdminLayout` is MatUi's shell (`mat-app`, `mat-nav` with group headings, `mat-topbar` with the
breadcrumb, the user and the theme button at the foot, `mat-page`); `<html data-app="matcms" data-density="compact" data-look="airy">`.
`css/admin-matui.css` is the bridge, loaded last: the compact density is MatUi's own since 0.11 (`data-density="compact"`; the bridge
wrote it first and keeps only the two table-padding properties its `table.data` reads), every admin variable (`--surface`, `--line`, `--accent`, the status tints …) READING a `--mat-*` token, and the
admin's own classes (`.btn`, `.card`, `table.data`, `.tabs`, `.form-field`) in MatUi's look until the pages move to `mat-*`
classes. The plugin toolkit's own classes belong in it too — `UiRenderer` draws admin fields as `.field` and sub-menus as `.ui-subnav`; left out,
every plugin's forms (forum, shop, blog) stood 46 px tall and square beside the core's 35 px ones and read as "not MatCMS". **`matui.js` is loaded** (copied with `matui-icons.svg` from the same release; `<html data-mat-sprite>` names the sprite, `data-dlg-*` give its dialogs their German
titles). The shell stays `js/admin-shell.js`'s (it uses its own `data-admin-*` hooks, so matui.js does not handle them a second time). `mat-dialogs.js` steps aside
once MatUi is there: `MatDialog.*` hands over to `MatUi.confirm/alert/prompt` and `data-confirm` is answered by matui.js ALONE (with both listening, every question
was asked twice — the second time after OK, when the form went out again); it only marks a `.btn-danger` question `data-confirm-danger`, which MatUi reads.
**Every native field is a MatUi field** (`js/admin-fields.js`, loaded after matui.js in both layouts): a `<select>` becomes the select picker, date/time/colour their
pickers, `datetime-local` a date and a time picker side by side joined into the original field, a number MatUi's stepper (not in tables). The native field stays in
the form as the picker's input — same name, value, events — and a script that sets `.value`, refills a select or disables/hides it is followed (property override +
MutationObserver; new fields in dialogs, row-editor rows and fragments too). `data-native` keeps a field native, `select[multiple]` stays. Two bridge traps: the
field rule's `.mat-input` also hit the search box INSIDE a picker's panel (it lives in the .field) — excluded with `:not(.mat-picker__panel *)` — and admin.css's
`.field input[type=search]` outweighs MatUi's padding there (put back in the bridge). A field in a row's own form has its label visually hidden (the column names
it; MatUi takes the panel's title from it). `js/admin-shell.js` does the shell (drawer, user menu, theme → `Account?handler=Theme`). Icons stay Tabler
(plugins name Tabler icons). The cloud's `_AdminLayout` is the same shell (groups Betrieb / Verwaltung); its instance
switcher (`_ContextPicker`) is MatUi's menu switcher under the logo (`mat-nav__switch` > `mat-switcher`), showing a small
live picture of the CURRENT site (one frame, desktop only, after load — `context-picker.js`); the bar has the breadcrumb
(cloud / site / page). The admin bar over the public site (`_AdminBar`, `.mat-adminbar` in site.css) has the same look with
the MatUi values set as its OWN variables — the public site never loads matui.css (it would restyle the customer's template).
**The Cloud | Website | Admin switch sits on the SAME pixels in all three views** (site bar, CMS admin, cloud): it is always
the LAST element of its bar (other actions go to its left), its size is fixed px in site.css (never `--mat-control-h`), the
bar's right padding is the compact content padding in steps (28/24/16 px — never `vw`, which shrinks where the window keeps
a scrollbar gutter), and both keep a thin scrollbar's room always (`.mat-main` and, while the bar is shown,
`html:has(> body.has-adminbar)`: `scrollbar-gutter: stable`). Measured with real scrollbars (Playwright hides them unless
`--hide-scrollbars` is dropped); change one of these and measure again.
A cloud-connected site's admin has the cloud's menu switcher on the SAME pixels under its logo, offering only THIS site and
"Zurück zur Cloud" (to this site's page on the cloud) — never the other sites. A template's own sticky header below the
site's bar uses `top: var(--mat-adminbar-h, 0)`, never the pixels (FEUSYS had copied the old `top: 67px`: a 15px gap once the
bar became 52; site.css's `html body.has-adminbar .site-header` outweighs such a copy).
Live site pictures in tile views (`.instance-tile-shot`, `.payload-tile-shot`) are scaled to the tile's real width by
`admin-shell.js` (`--shot-scale`), never by a fixed factor. The sign-in, 2FA, OAuth and error
pages (`body.login-page.login-matui`) are MatUi's auth card through the same bridge. A state is a tint behind the WHOLE item
plus icon and words (MatUi COLOR-04/08) — never a coloured bar on one side: the bridge turns the old bars of the attention
rows, the dashboard tiles and the assistant's steps into that; do not add a new one. The page editor (own full-screen layout) and the
cloud's self-update screen load `matui.css` + the bridge like every other back-office page (2026-11-27); `editor-v2.css` only lays the
editor out and reads MatUi's tokens. Since 2026-11-28 the page editor also loads `matui.js` + `admin-fields.js` (its selects are pickers, its
questions MatUi's dialogs). Because matui.js answers a click ANYWHERE inside a `[data-confirm]` element, never put `data-confirm` on a container
to carry wording for a script — the page switcher's is `data-ps-ask*` (it used to ask "unsaved?" on every click into the form editor's
switcher). A label names its field with `for` (MatUi's picker takes its panel title from it; without, the panel was headed "Meta.Access").
**One scale for every control** (bridge section 3f, "Kraut und Rüben" pass 2026-11-27): every control — a button of any size, a
field, a picker, a segmented switch, an icon button — has `--mat-radius` (`--mat-btn-radius` is set to it, so MatUi's own small
button too); cards, dialogs and tables `--mat-radius-lg`; pills and chips are round. A field is exactly as tall as the button beside
it (`--mat-control-h`, padding 0 — 6 px of padding made fields 35 px against 34 px buttons); a button says its words in 14 px
(small 13), never in capitals; a `.badge` is `.mat-pill`'s 24 px; a checkbox MatUi's 18 px; a label over a group (`.form-section`,
`.ui-subnav-label` …) is MatUi's group heading in sentence case. The list view switch (`.view-toggle`/`.vt-btn`) and the period/level
filters (`.gallery-filter`) are drawn as `.mat-seg`. `admin-fields.js` makes a picker small ONLY in a table row or beside a `.btn-sm`
(a list toolbar is normal size), and leaves `.color-field`/`.optcolor` alone (they are one field already). Measured with
Playwright before and after over ~120 pages: one height per size, one radius, one font size per size. A new control with a size
or a corner of its own is a regression.

**The family look and the page rules (2026-12-22).** Both back offices carry MatUi's airy look (`data-look="airy"` in EVERY layout, the sign-in, 2FA, OAuth, error,
update and editor pages too; the copy is a build of 0.18.1 that knows airy together with compact — replace it with the next release, never with an older one).
What a page looks like, in both apps:
- **A visible head**: one `<h1>` per page in a `.page-head` above tabs and toolbar (the breadcrumb no longer replaces it); a sub-page of Hosting gets it from
  `_HostingTabs`. A plugin's page gets its title from `Admin/P/Index` (`Title()`: above the plugin's tabs, or into a head that only carries actions; a plugin
  with an h1 of its own keeps that one). An introduction is one sentence, `.page-lead`.
- **The breadcrumb's parent** (also the way back on a phone, so it is never hidden there) comes from the page's folder (`crumbParent`/`crumbUrl` in both `_AdminLayout`s); a page whose parent is something else sets
  `ViewData["CrumbParent"]`/`["CrumbParentUrl"]` (a profile's sub-pages name the profile).
- **A message in page code** is `_t["key", …]` (de + en), never a German literal: `TempData`, `Error`, a JSON `error`, a label put into a list. `node tools/i18n-audit.js` finds a missing
  key. Still German, because API, MCP and the event log use them too: what a SERVICE answers (`r.Message`) and stored history.
- **A redirect's message** is `FlashMessage.Render(TempData["Flash"], TempData["FlashError"])` (MatCMS.Shared.Web): a short "done" is a toast, a long report and
  every error an alert at the top. Never a success alert of one's own.
- **Lists**: search and filters in the toolbar above, "Anlegen"/"Hinzufügen" in `.list-actions` BELOW, the record's title is the link that opens it
  (`a.row-title`), delete last in the row. The members list is one partial (`Members/_List`) for its own page and the tab of Benutzer.
- **Times** go through `ToDisplayTime()` (`MatCMS.Shared.Web/DisplayTime.cs`: German time, or the container's `TZ`) with `dd.MM.yyyy HH:mm` — never `ToLocalTime()`: the images have
  no time zone, so it shows UTC there while it looks right on a PC. Never `ToString("g")` either (invariant globalization writes it the American way).
- **A checkbox is a handler parameter** (`name="behindHttpsProxy" value="true"`), named like the parameter and not like the setting key: under the key nothing
  bound it, and every save of Einstellungen → Allgemein switched "Hinter einem HTTPS-Proxy" off. Test: `BackOfficePagesTests`.
- Two-line options (name over slug) of a picker: a hover rule that sets `color` on everything hides the muted second line; style the row's background only.

**On a phone a record table is a stack of cards** (MatUi TABLE-02): `admin-shell.js` writes each cell's column name as `data-label`
(from the table head) and adds `.has-labels`; `admin-matui.css` (≤ 600 px) draws title, label/value rows and actions. Left as they
are: tables one types into (inputs, selects, row editors) and the ones with a phone layout of their own (attention, cleanup,
notification matrix) — they scroll sideways. A new table needs nothing for this; a new special one is added to that exception list.
A field inside its OWN form in a cell (a row's "assign" select + OK) does not count as typing into the table — such a list becomes cards too. Empty
cells are left out of a card (`is-empty`). Inside a `.card` the rows are lines, not cards in a card. Plugin tables (`UiRenderer`, `data-stack`) also match admin.css's OLDER card rules; the bridge neutralises
them (its flex gap turned into a row gap over the label's 20 grid rows = a hole under every line, its upper-case capped label broke "ROLLE/N").

**Both back offices are installable apps (PWA)** — `MatCMS.Shared.Web/Pwa.cs` (+ `js/pwa.js`, icons in `wwwroot/pwa/`, rendered
from MatUi's logo tile with the registry glyph: `template` for the CMS, `cloud` for the cloud). `/pwa/manifest.webmanifest`,
`/pwa/sw.js` (scope `/`, `Service-Worker-Allowed: /`), `/pwa/offline`; `Pwa.Head(theme, shortName, icon)` in every admin layout and
sign-in page writes manifest, `theme-color` (= the top bar's colour, per the user's scheme), iOS's home-screen meta and the
`apple-touch-icon`. The CMS's maintenance mode lets `/pwa/` through. **The worker never caches a page**: back-office pages are
signed in, hold antiforgery tokens and personal data — static files are cached (versioned cache-first, the rest
stale-while-revalidate), a failed back-office navigation gets the offline page (it reconnects by itself), and on a SITE the worker
answers only `/admin` and `/login` navigations — the public site is the visitors' and stays untouched. `pwa.js`: a bar when the
connection drops, a form is not sent while offline (its input stays), and back online a page without unsaved input reloads
(no stale lists). On a touch screen fields are 16 px (iOS zooms into smaller ones); zoom itself stays allowed. Tests: `PwaTests`.

**The MatCMS logo is "Blöcke"** — an accent tile (#2563eb, rx 11/48) with a header bar and columns, the block editor as a picture,
next to the word mark "Mat**CMS**" (system font 800, `textLength` pins its width so any font fits the box). Files: CMS
`wwwroot/img/logo.svg` + `logo-dark.svg` + `favicon.svg` (the mark alone), cloud the same with "CLOUD" under the word mark and
the SAME mark as tab icon (it once had a cloud glyph there — it did not match the logo); only its installed-app icon
(`pwa/cloud-*`) keeps the cloud glyph, so the two apps differ on a home screen. App icons `MatCMS.Shared.Web/wwwroot/pwa/`. A site with MatCMS's own logo (`SiteContext.UsesDefaultLogo`)
shows the dark twin in a dark back office and the mark as favicon. A site with a logo of its own may name its dark twin in
`LogoDarkUrl` (Einstellungen → Allgemein, rollable) — `SiteContext.LogoDarkUrl` = that, else MatCMS's dark logo while MatCMS's logo is in
use, else none (the one logo in both schemes). Only the back office's sidebar uses it; the public site has no dark scheme.

**Colours in the back office only through variables** — light/dark/system is a per-user choice (`User.Theme`
in both apps, account page → Darstellung) that the admin layouts write into `<html data-theme>`. The variables
(`--surface`, `--surface-2`, `--sidebar`, `--hover`, `--border-strong`, `--text-2`, `--text-muted`, `--on-ink`,
the `--ok/err/info/warn-*` tints, plus site.css's `--black/--ink/--line/--bg`) are defined at the top of
`admin.css`, with the dark set written twice (`[data-theme=dark]` and `[data-theme=system]` under
`prefers-color-scheme`). A hard-coded `#fff` or grey in admin CSS is a bug that shows up as a white block in
dark mode. The public site never carries `data-theme`; previews of site content (iframes, mail preview, the 2FA
QR code) stay white on purpose. The back office is also **emoji-free**: icons are Tabler classes (`ti ti-…`),
plugin menu icons are Tabler names (`ti-star`).

**No browser dialogs.** `window.confirm/alert/prompt` are never used — `MatDialog.confirm/alert/prompt` (on a page with matui.js these are MatUi's dialogs) from
`MatCMS.Shared.Web/wwwroot/js/mat-dialogs.js` (loaded in the <head> of every admin layout, button wording from
`<html data-dlg-ok/-cancel>`) returns a Promise. A form asks with `data-confirm="…"` (a `.btn-danger` submit or
`data-confirm-danger` makes OK red); never `onsubmit="return confirm(…)"`. Plugin action buttons (`ActionButton(confirm:)`)
render `data-confirm` too.

## The site's picture of itself (SitePreview)

The admin's site switcher and the cloud's instance tiles, site picker and top-bar switcher used to load every site LIVE in an iframe
(the switcher's on every single admin page). Now a site keeps a picture of its home page: `appdata/site-preview.webp`, served
public at **`/_preview.webp`** (no-cache + ETag, so a new picture is seen at once and an unchanged one costs a 304).
- **Taken in the admin's browser, not on the server** (no browser in the image): `Services/SitePreview.cs` decides when one is due
  (none yet, a content fingerprint changed — published pages' last change, active template, header menu, site name/logo — or older
  than 7 days; never twice within 10 min) and `_AdminLayout` then renders `[data-site-shot-due]`; `admin-shell.js` loads `/` into an
  off-screen same-origin frame, loads the vendored `wwwroot/lib/modern-screenshot` (MIT) INTO that frame and draws the frame's own
  document, posts the WebP to `POST /admin/api/site-preview` (Admin + antiforgery header), the server re-encodes it with ImageSharp
  (top cut-out, 800×500). Only on sites connected to a cloud (they are the ones showing it), desktop only.
- Traps found on the way: the library waits for EVERY `<img>` of the page — lazy ones below the fold never load in a hidden frame, so
  without `timeout: 3000` it waits its default 30 s; Git Bash rewrites a CDP navigate path "/admin" into a Windows path (test with
  `MSYS_NO_PATHCONV=1`).
- **Where it is shown:** `img.site-shot[data-fallback]` (CSS in `admin-matui.css`). A site without a picture (or an older version
  without the endpoint) answers 404 and `admin-shell.js` swaps in the live frame it always had (never on a phone for the small ones).
  The instance Details page keeps its live frame on purpose.

## A backup is a file, never bytes in memory

`ContentTransferService.ExportAsync(Stream, …)` writes the ZIP while it builds it, `ImportAsync`/`InspectAsync` read it from an open, seekable file;
`BackupManager` owns the files (`appdata/backups`): a run writes `{name}.zip.{random}.part` and renames it when it is complete, a direct download is
a `.part` that deletes itself when the response closes it, and leftovers of a killed process go with the next backup. There is **no `byte[]` way in the
application and none may come back** (`BackupStreamingTests` refuses the signature; the tests have their own in `BackupBytes`): it cost 4.5 times the
backup's size and the process kept it until its restart — 300 MB of pictures = 1.4 GB, now 11 MB — and 44 sites asked for a backup at once took their server down
(22.12.2026). Old backups go AFTER the new one is complete; only on a nearly full disk before it — and then the new one is packed into nothing first
(`MakeRoomAsync`), so none is given up for one that fails or would not fit anyway. A direct download is refused when it would fill the disk. The format did
not change: `content.json` is UTF-8 with a BOM and indented (`docs/api/README.md`).

## The page editor (one, formerly "editor v2")

`Pages/Admin/Pages/Editor` (`/admin/pages/editor/{id}`, own full-screen layout, `wwwroot/js/editor-v2.js` + `css/editor-v2.css`,
design `docs/editor-v2.md`) is the ONLY page editor. The classic two-pane editor was removed on 2026-11-11; its address
`/admin/pages/edit/{id}` (bookmarks, old cloud links) is a stub (`Pages/Edit`) that redirects (302) to the editor, `?block=` included —
the editor opens with that block selected. Every handler lives on `EditorModel`: `Meta` (page settings, `back=json`), `SaveAll`,
`RenderPreview`, `ResetPlugin` (plugin pages), `CreateTranslation`, `LinkTranslation`, `AutoTranslate`, `AiMetaDescription` (the
`_AiSeoDialog` under the meta description). The language comparison (`Pages/Diff`) reads and saves one block itself
(`?handler=Block` / `SaveBlock`) for its translation dialog (`diff-edit.js`). Never link to `/admin/pages/edit/` again; a new place that
opens a page links `/admin/pages/editor/{id}` (`asp-page="/Admin/Pages/Editor"`). Tests: `PageEditorTests`.

## The media library ("Bild bearbeiten")

A click on an item opens an INFO dialog (preview, kind, dimensions, size, focal point, URL, alt, tags, "Verwendet auf" from
`MediaEditor.UsesAsync`); editing is a separate dialog (`Pages/Admin/Media`, `wwwroot/js/media-library.js`, Cropper.js in the browser).
- **"Übernehmen" edits IN PLACE — the URL stays**, so every page that uses the picture shows the edit. The first edit sets the original
  aside (`Media.OriginalUrl`, deleted with the item and by the cleanup); every later edit starts from the original with the stored settings
  (`Media.CropJson`), "Auf Original zurücksetzen" copies it back. "Als neues Bild" makes a copy row (`SourceMediaId`). The server re-encodes
  whatever the browser sends (`MediaEditor`, ImageSharp — metadata stripped, size limits); the browser's file is never stored as it came.
- **Thumbnail widths are a closed list** (`ThumbnailService.Widths` = 320/640/1200/1920): a caller asks `Url(src, w)` for the width it NEEDS and gets the
  next stored one at or above it (`Snap`) — the image blocks asked for 240/480/800/1400 while only 320/1200 existed and silently served every original.
  An upload stores the two small widths at once (`Warm`); the rest are made on the first ask. Plugins reach it as `IPluginSite.ImageUrl`.
- **Thumbnail URLs carry a version** (`/thumb/{w}/{name}?v=…`, thumbs are served immutable): `ThumbnailService.Invalidate` deletes the scaled
  copies and bumps the version — never just "forget" it (two edits within one tick would keep the old URL). `/uploads` is `no-cache`, since an
  address no longer means one content forever.
- **SVG is code, not pixels:** "SVG bearbeiten" (text + live preview, saved through `SafeSvg`) and a focal point — no crop/resize. GIF gets
  only the focal point (re-encoding would lose the animation). "Datei ersetzen" keeps the address too (raster re-encoded into the item's format).
- **Focal point in blocks** is `style="@(x == null ? null : "object-position:" + x)"` — Razor drops a null attribute. A whole `style="…"`
  written as a string is HTML-ENCODED and silently does nothing (it did, in Hero/Gallery/ImageText/Slider, for a long time).
- **Backups carry** focal point, edit settings, original, width/height and the copy's source (by URL); an `OriginalUrl` from a backup must be
  a plain `/uploads/` path.

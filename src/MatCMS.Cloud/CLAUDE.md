# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

Keep it in sync with the code — update it whenever architecture, persistence, the cloud↔instance
contract or major data flow change.

## What MatCMS.Cloud is

The **control plane for MatCMS instances**. A self-hosted MatCMS connects itself to the cloud; the
cloud then

1. **watches versions** — one central GHCR poll for all instances instead of every instance checking
   for itself, and surfaces "update available" per instance,
2. **notifies** — e-mail on update-available / instance offline / errors,
3. **deploys & keeps settings in sync** — plugins, users, SMTP, components (later templates/blocks)
   pushed from the cloud to one or many instances,
4. **executes updates where it can** — see *Local vs. remote instances* below,
5. **(backlog) provisions new MatCMS instances** together with **MatOS** / **Matcad**.

**Status: working control plane, verified end to end against real containers.** Admin shell
(Übersicht, Instanzen, Profile, Einstellungen, Benutzer); enrollment in **both** directions (join
code and cloud-initiated adoption) with an approval gate; the heartbeat API; the central GHCR release
poll; local/remote classification; cloud-side container updates with rollback; the offline/update
notification watchdog; and the **profile sync engine** rolling out settings, users, plugins,
components and templates. The instance side lives in `../MatCMS` — see *Instance side* below.

**Not built yet:** nothing on the sync path — see the backlog at the end for what is left. `docker-compose.prod.yml` still declares an `external` network `main` that does not exist on
every host.

When extending it, copy the sibling repo's patterns rather than inventing new ones.

### Instance side (lives in `../MatCMS`, changed in lockstep)

- The wire contract is **not** here any more: it lives once in `../MatCMS.Shared/CloudProtocol.cs`,
  referenced by both applications. One `CloudProtocol.Version` to bump;
  `InstanceService.CurrentProtocolVersion` is only an alias for it.
- `Services/CloudService.cs` — settings (token stored DataProtection-encrypted under `cloud.*` keys),
  `SendHeartbeatAsync`, `DisconnectAsync`, plus `CloudState` (singleton, what the admin UI reads) and
  `CloudConnectionService` (60 s worker; re-reads settings each cycle so connect/disconnect is live).
- `Services/CloudBinding.cs` — the binding `cms.cloud` a broker (MatOS) made: `MAT_CMS_CLOUD_URL`, `_INTERNAL_URL`, `_KEY`.
  `CloudService.EnsureBindingAsync` (before every heartbeat) enrols with the key at `/api/provides/cms.cloud/register` while the
  site is not linked to that cloud, marks the link in `cloud.binding`, and forgets a bound link the cloud answers 401 for.
- `Services/ContainerIdentity.cs` — reads the instance's own container id from `/proc/self/cgroup`
  and `/proc/self/mountinfo` (64-hex), falling back to the hostname **only when it looks like a
  12-hex short id** — otherwise a real host name like `web-01` would be reported as a container id.
  Null outside a container, which correctly makes the instance remote.
- `Services/CloudSyncService.cs` — applies the configuration; owns the three safety rules above and
  persists the applied revision in `cloud.appliedRevision` (persisted, not in-memory, so a container
  restart does not re-apply everything).
- `POST /api/cloud/link` in `Program.cs` — the adoption endpoint. Anonymous by necessity, verified
  against the local user table (**Admin role required**), rate-limited at 5/min per IP like `/login`.
- UI: a **Cloud tab** on *Admin → Einstellungen* (`Pages/Admin/Settings/Index.cshtml` +
  `OnPostCloudConnect` (join code) / `CloudManual` / `CloudSync` / `CloudTest` / `CloudDisconnect`).
  Connecting sends a heartbeat immediately so the operator gets a verdict instead of waiting a minute.

### MatOS and the platform contract (`Platform/`, `MatPlatform/`)

The cloud is an app of MatDesign's platform contract (`docs/PLATFORM.md`, contract 2) so that MatOS installs and connects it without
code that knows it. `MatPlatform/` is a **copy** of MatDesign's `src/MatPlatform` (`node tools/matplatform-copy.js` there; never edit it
here). Every variable is optional: without them the cloud is exactly the app described below.

- `Platform/CloudPlatform.cs` — the definition of `/api` (id `matcmscloud`, roles `admin`/`operator`, a few tiles, links), the
  values of `/api/state` and `/api/health`, and what it provides: **`cms.cloud`** (a key capability; MatPlatform's generic key handler
  keeps the keys in `appdata/matplatform/bindings.json`, hashes only).
- `Platform/BindingRegistration.cs` — `POST /api/provides/cms.cloud/register`: a site bound by a broker enrols with the key as bearer
  token (MatPlatform's `MatBindingAccess`) into the **default** profile (`InstanceService.RegisterBoundAsync`); body and answer are those of
  `/api/instances/register`. The instance side is `../MatCMS/Services/CloudBinding.cs` + `CloudService.EnsureBindingAsync`.
- `Platform/CloudIdentityUsers.cs` + `Services/IdentityAccounts.cs` — the sign-in through MatIdentity: by `sub` (`User.ExternalSubject`);
  an account with the same address only after its own password and second factor (`LoginModel.TakeLinkAsync`, also from `Login2fa`);
  else a new account (MatIdentity's `role`, else Admin for the first person through MatIdentity, Operator after). The cookie keeps
  `mat_sub`/`mat_sid`/`mat_id_token`; `AuthService.ValidatePrincipalAsync` ends it after a back-channel logout (`sid` in memory,
  `User.IdentitySignedOutAt` for `sub`). The 2FA policy does not apply to such a session (MatIdentity has its own second step) —
  in BOTH gates: the `/admin` middleware and `/oauth/authorize` (`GateEnrolmentAsync`; it once lacked it, so opening a site
  sent a MatIdentity session to the cloud's enrolment). A new 2FA gate needs the same `AuthService.IsIdentitySession` exemption.
- `EmailService` — with `MATSMTP_*` every mail goes through MatSMTP (`MatSmtpSettings`), the SMTP tab shows it as fixed.
  A profile's mail source "global" then means the RELAY (`MailSources.Delivered`, used by `ProfileService.BuildConfigAsync`,
  `MailSpool` and the pages): MatSMTP's relay user may send only as the cloud's one sender and is reachable only on MatOS's Docker
  network, so it is never rolled out — and the stored SMTP rows it used to roll out are not what the cloud sends with any more.
  Without MatSMTP "global" rolls those rows out as before. Tests: `MatOsBindingTests`.
- `DbSeeder` — `MATCMSCLOUD_ADMIN_PASSWORD` is the password of `admin` in an empty database, taken as it is (blanks included, but only blanks are none).
- `CloudContext.PublicUrl` — where people open this cloud: the operator's setting, else `MAT_PUBLIC_URL` from whoever runs the container, else null.
  Everything that hands the address on (heartbeat answer, nodes, new containers, edge fallback) asks THIS and never
  `SettingKeys.CanonicalUrl` itself: a cloud started by MatOS or MatHosting has nothing in the setting, and its sites sent "Mit der Cloud anmelden" to
  the address inside the Docker network. Tests: `PublicAddressTests`.
- **MatHosting** runs the cloud from `src/MatCMS.HostingModule` (root `CLAUDE.md`, "Run by a hoster"): the variables above, `/api/health`, the
  `cms.cloud` bindings and `pending` in `/api/state` are what it lives on; `tests/MatCMS.HostingModule.Tests` starts the real app with them.

### Schema changes: migrations, not a wipe

The cloud uses **EF migrations** (`Data/Migrations/`, `db.Database.Migrate()` at startup) — it was
switched over after `EnsureCreated()` forced `docker compose down -v` four times, each of which
**dropped every instance link** and made connected instances re-enroll. A model change here means
`dotnet ef migrations add <Name>` and nothing else. Check what EF generated before committing: for the
sync-mode change it guessed a column rename that would have cross-wired AND inverted four columns.
MatCMS went the same way (see its `EnsureSchemaCurrentAsync` for the baseline of pre-migrations
databases, and `DbSeeder.PatchLegacySchemaAsync` for the frozen ALTER-TABLE patcher that makes that
baseline safe).

## Sibling repositories (same parent folder `C:\Users\Matthias\Desktop\Development`)

| Repo | Role | Port |
| --- | --- | --- |
| **`MatCMS`** | the managed product; **the stack + style template for this repo** | 9101 |
| **`MatCMS.Cloud`** | this repo — control plane | **9100** |
| **`MatOS`** | browser desktop / Docker app manager (Docker.DotNet on a mounted socket, app install engine) | 4333 |
| **`Matcad`** | Caddy reverse-proxy manager; consumes `matcad.*` container labels | 4433 |
| **`Matmon.Cloud`** | the **closest working precedent** for the cloud↔instance protocol (claim, instance tokens, heartbeat, cloud backups, accounts/orgs) — read it before designing endpoints. Note it uses PostgreSQL; **we do not** (see below). | 8055 |

## Stack — mirror MatCMS exactly

Non-negotiable: same stack, same layout, same versioning as `../MatCMS`. Do not import
Matmon.Cloud's `src/`-layout or PostgreSQL.

- **ASP.NET Core 10 Razor Pages**, C#, `net10.0`, `Nullable`/`ImplicitUsings` enabled,
  `InvariantGlobalization=true` + `PredefinedCulturesOnly=false`.
- **Flat repo root project**: `MatCMS.Cloud.csproj` at the root (no `src/`), `RootNamespace`
  `MatCMS.Cloud`, folders `Program.cs`, `Data/`, `Models/`, `Services/`, `Pages/`, `Resources/`,
  `wwwroot/`.
- **SQLite via EF Core**, one file at `appdata/matcmscloud.db`, plus a `DbSeeder` at startup. This
  is the one place the cloud deliberately diverges from MatCMS: it runs **EF migrations**
  (`db.Database.Migrate()`), because losing every instance link on each model change was untenable.
- **Cookie auth** (`matcmscloud.auth`, 7 days sliding), login only via `/login`, `Admin` policy,
  `AuthorizeFolder("/Admin", "Admin")`, DataProtection keys persisted to `appdata/keys`, per-IP
  rate limit on `/login` (10/min) — copy the `Program.cs` blocks from MatCMS.
- **Two-factor (TOTP)** mirrors the CMS (shared algorithm in `MatCMS.Shared/TwoFactor.cs`, QR from the
  shared `qrcode.min.js`). Cloud-specific: `Services/TwoFactorService.cs` (secret DataProtection-encrypted
  on the `User` row, recovery codes hashed, per-user replay/lockout state in `IMemoryCache`), the login
  challenge (`/login/2fa` + `matcmscloud.2fa` pending cookie), self-service `Admin/Account/TwoFactor`
  (linked in the sidebar for Operators too), and a cloud-wide "2FA erforderlich" toggle
  (`CloudSetting security.require2fa`, Einstellungen → Sicherheit). A forced-enrolment gate covers
  `/admin` **and** `/oauth/authorize` — the latter matters because the instance's `/sso/callback`
  exempts `amr=sso` sessions from its own 2FA gate, trusting the cloud to have enforced the factor, so an
  un-enrolled account must not be able to mint an SSO code. The catalog additionally offers the INSTANCE
  key `security.require2fa` (`InstanceSettingCatalog`) for rollout to sites — a different setting from
  the cloud's own, kept apart. 2FA never rides `ConfigUser` (it has no such field; users are add-only).
- **NuGet floats on `10.0.*`** ("immer aktuell"): `Microsoft.EntityFrameworkCore.Sqlite`,
  `Microsoft.Extensions.Identity.Core`, `MailKit 4.*` (SMTP, implicit SSL *and* STARTTLS),
  `SQLitePCLRaw.bundle_e_sqlite3 3.0.*`. Add `Docker.DotNet` for the local-host update executor.
- **i18n**: `Services/Localizer.cs` + flat `Resources/<culture>.json` maps, used as `@T["key"]` in
  views. Copy the class verbatim; the admin UI is authored in **German** (`de.json` is the fallback
  culture).
- **UI**: `_AdminLayout.cshtml` = MatUi's shell, the SAME as the CMS's (`lib/matui/matui.css`, `css/admin-matui.css`,
  `js/admin-shell.js` from MatCMS.Shared.Web; see the root CLAUDE.md), Tabler-Icons, the system font,
  hand-written vanilla JS — **no** SPA framework, no Bootstrap, no npm build step.

### The admin must look and work exactly like MatCMS's

These files live **once**, in `../MatCMS.Shared.Web` (a Razor Class Library both apps reference):
`css/site.css`, `css/admin.css`, `js/admin-list.js`, the CodeMirror and Tabler-Icons bundles and
`Pages/Shared/_IconTrash.cshtml`. They are referenced as `~/_content/MatCMS.Shared.Web/…`; the
partial resolves by name. They used to be byte-identical copies kept in step by hand.
Cloud-only rules go in `cloud.css`, and only for things the admin genuinely does not have yet.

**Use the admin's own classes. Do not invent parallel ones** (this was got wrong once and had to be
unpicked: `table.list`, `table.kv`, `.row-actions`, `.badge.is-ok` were all re-inventions of
something that already existed):

| Need | Use |
| --- | --- |
| Record table | `table.data` |
| Row buttons | `<td><div class="actions">…` with `.inline-form` around a POST form, `.btn-icon` + `<partial name="_IconTrash" />` for delete |
| Read-only facts | `.kv` > `.kv-label` + `.kv-value` (a flex row, **not** a table) |
| Field hint | `<div class="help">` (not a muted paragraph) |
| Status pill | `.badge` + `badge-on` / `badge-off` / `badge-err` / `badge-new` |
| Grouped page | `.tabs` > `.tab[data-tab]` + `.tab-panel[data-panel]`, with `?tab=<name>` deep-linking and every handler redirecting back to its own tab |
| Form layout | `.form-grid`, `.form-row`, `.form-field`, `.form-section`, `.checkbox-row` |

**Every list follows one shape**: a `[data-list]` wrapper, a **toolbar above** in the `.page-head`
(`.list-search` for search, `[data-list-filter]` for filtering, `.view-toggle` where a tile view
helps), `table.data[data-list-table]` in the middle, `.list-empty[data-list-empty]` and
`.list-pager[data-list-pager]` after it — and the **create action below** in `.list-actions`.
`admin-list.js` drives all of it markup-only; no per-page JavaScript.

**An empty list still shows its header.** The "no records" message is a ROW inside the table
(`_EmptyRow.cshtml` in `MatCMS.Shared.Web`, italic and muted), never a lone sentence where the table
would be: a list you cannot see the columns of tells you nothing about what belongs in it. The row
uses `colspan="99"` on purpose, so the partial never needs to know how wide the table is and adding
a column cannot break the empty state. `[data-list-empty]` stays separate — that one is the
*search found nothing* message, which is a different thing.

**Creating a record happens on its own page**, reached by the button in `.list-actions` — never an
inline form in the list. The create page asks only for what is needed to exist; everything else is
edited on the record afterwards.

For the tile half of that, use the two shared partials instead of hand-rolling a grid:
`_ViewToggle.cshtml` in the toolbar (the wrapper then needs `data-list-key="<page>-<payload>"` so the
choice is remembered, and `class="list-view-table"` for the default before JS runs) and
`_PayloadTiles.cshtml` right after the table, fed a `List<PayloadTile>` built from **the same
sources in the same order** as the table rows. Tiles are for scanning — clicking one opens the
editor; row actions like *Aus Profil entfernen* stay in the table view. `.payload-tile*` lives in
`cloud.css`: the admin ships `.tpl-card` (template previews) and `.instance-tile` (live homepages),
neither of which is a plain name+meta card, so this one grid is its own rather than a misused copy.

**Per-record settings belong on the record's own page**, not as a row action in the list (which is
why "make default" lives on the profile's General tab).

**Tabs, and sub-pages when a tab still gets long.** Settings and the instance detail page are tabbed.
A payload item with a real editor gets its OWN page, exactly as MatCMS splits Templates/Index from
Templates/Edit: `Profiles/Template/{profileId}/{id?}` (tabs Designer / Layout & Code / Parameter),
`Profiles/Component/{profileId}/{id?}` (field designer + preview), `Profiles/Plugin/{profileId}/{id}`.
The profile's own tabs then hold nothing but a list plus its create action.

Shared page furniture lives in partials so it cannot drift: `_CodeEditorAssets` (CodeMirror bundle,
token chips, colour pickers), `_TabsScript`, `_IconTrash`.
- **Code fields** use CodeMirror (same bundle and version as MatCMS). Never hand-roll another editor:
  add `data-code="html|css|js|json"` to a `<textarea>` and `wwwroot/js/code-editor.js` upgrades it,
  keeping the textarea as the posted value (so plain form posts still work without JS) and validating
  JSON live. Pair it with `.code-toolbar` + `.token-chip` buttons (`data-insert` / `data-target`) when
  a field has placeholders worth discovering.

### Editors: port MatCMS's, don't invent new ones

Payloads are authored **blind** here — without the site they will land on — so every editor needs to
show the result, not just the values.

- The component editor's **view is shared**: `MatCMS.Shared.Web/Pages/Shared/_ComponentEditor.cshtml`
  renders the three tabs (Allgemein / Felder / HTML-Vorlage), the field designer and the live
  preview for the CMS's `Components/Edit`, `Profiles/Component` and `Store/Component` alike. It
  stood three times almost identically; whoever touched one left the others behind. The pages differ
  only in what their fields post as (`ComponentEditorNames`, same idea as `TemplateFiles.FieldName`)
  and in four switches on the model: the type is fixed on an instance and entered here,
  CodeMirror is on only where the bundle is loaded, and the icon goes through each application's OWN
  `_IconPicker` (the CMS resolves legacy names via `MenuIcons`, the cloud must not).
  The `<form>`, the card and the action row stay in the page — the cloud's form carries route values
  and its save button lives outside it. **Everything the partial renders is inside that form**: a
  field outside it is not submitted at all and would arrive empty.
  The preview sits in the admin's own two-column build (`.pf-tree` > `.pf-side` / `.pf-main`, the
  plugin editor's): left the sample fields, right the frame that follows every keystroke.
- The editor's **script is shared too**: `MatCMS.Shared.Web/wwwroot/js/component-editor.js`, loaded
  as `~/_content/MatCMS.Shared.Web/js/component-editor.js`. It was two files
  (`MatCMS/wwwroot/js/admin-component-editor.js` and `MatCMS.Cloud/wwwroot/js/component-editor.js`)
  that had to be kept in sync by hand; there is nothing left to keep in step.
  **What differs travels as `data-` attributes on `#field-rows`**, never as a branch on which
  application is rendering: `data-field-types` (the translated field types — needed even where no
  dropdown is ever seen, because the type decides escaping), `data-labels` (the wording the script
  itself writes: the trash button's title and the debug rows) and `data-preview-theme` (the CMS
  shows its admin's palette, the cloud borrows the theme of the template its profile activates).
  `ComponentEditorJson` builds all three; a page without the shared partial — the component
  thumbnail `Admin/ComponentPreview` — writes the same attributes by hand and therefore runs the
  same renderer.
  **CodeMirror is deliberately NOT a switch**: the script asks the DOM whether an editor hangs on
  the template field and reads through it when there is one. The hook is retried on
  `DOMContentLoaded`/`load` rather than set in a `setTimeout(0)`, because `code-editor.js` builds the
  editor later than that and the hook was silently never attached.
  **A preview is for looking at: every rendered frame is sandboxed.** Both renderers set
  `sandbox=""` on their frame and write `<base target="_blank">` into the document — the frame's
  `srcdoc` inherits the EDITOR PAGE's address as its base, so every `href`, every `action` and even a
  bare `#` pointed into the admin: a click loaded the whole site into the preview, and a
  `target="_top"` carried the editor page away with everything unsaved. The sandbox stops what the
  content does by itself (scripts, `location = …`, `<meta refresh>`, forms, popups, navigating the
  editor window), the `<base>` turns a plain link click into a popup the sandbox then refuses, and a
  `load` watchdog re-renders the preview if the frame ever ends up somewhere else anyway
  (`target="_self"`). It is set in the SCRIPT, not the markup, because the thumbnail pages
  (`Admin/ComponentPreview`, `Admin/TemplatePreview`) write their frames by hand and would forget it.
  Two prices, both accepted: a `<script>` in a component template does not run in the preview, and
  Ctrl-click / middle-click still open a new tab because the BROWSER does that, not the document —
  everything that would stop it (rewriting `href`, `pointer-events: none`) costs exactly the fidelity
  the preview exists for. The same treatment is on the mail-template previews, which render
  server-side; the CMS's page/form builder previews are deliberately the other kind — you interact
  with them, and they intercept navigation in their own script instead.
  One rule carried over deliberately: an existing field keeps its `id` when its label is renamed,
  because the id is what `{{placeholder}}` refers to and re-slugging it would break blocks already
  placed on live sites.
  And the one that must survive every rebuild: **the field list is written into the posted field on
  every keystroke**, not only on submit — otherwise every other way out of the page loses it.
- The template editor's **files tab is shared**: `MatCMS.Shared.Web/Pages/Shared/_TemplateFiles.cshtml`
  renders the pseudo-files (`body.html`, `article.html`, `styles.css`, `script.js`,
  `maintenance.html`) as a **tree** — one root (the template), its files below it, the open file on
  the right with a slim menu bar, node actions on right-click / "…" / the context-menu key — for the
  CMS and the cloud alike. Same build and the same admin classes as the plugin editor
  (`.pf-tree`/`.pf-side`/`.pf-list`/`.pf-file`/`.pf-menu`/`.pf-ctx`); the badge *angepasst / leer*
  hangs on every row, because which file is overridden and which still comes from the theme is the
  one thing a prettier tree must not lose. The pages differ only in what their files post as, which
  is why `FieldName` is on the model. The partial takes its wording as strings, not `@T[…]`: a shared
  view cannot reference either application's `Localizer` type, though the resource keys
  (`tplfiles.*`) are identical in both.
  **It writes into the posted field on every keystroke.** It used to be a list of cards plus a
  CodeMirror *modal* whose "Übernehmen" was the only path from the editor into the form field —
  Abbrechen, Escape, a click on the overlay, a tab switch or a click on *Speichern* while the dialog
  was open all threw the work away without asking. The raw field of the open file stays reachable
  ("Rohform"), and without JavaScript all of them stand there labelled and editable.
- `wwwroot/js/template-preview.js` has no MatCMS counterpart (its designer shows values, not the
  result). It renders a sample page — header, hero, buttons, cards — from the form's current values,
  uses the template's own `LayoutHtml` when it contains `{{content}}`, and marks unresolved `{{token}}`s
  in red so a broken layout is visible here rather than on a customer's homepage. Menus are filled
  with **sample entries** for both forms the CMS renders (`{{menu:slot}}` and the
  `{{#menu:slot}}…{{/menu:slot}}` loop) — deterministic per slot, not random, because a preview that
  reshuffles on every keystroke is unusable.
- **Template thumbnails** in the tile views come from `Pages/Admin/TemplatePreview.cshtml`: a bare,
  layout-less page that feeds a STORED template's values to that same script. Deliberately not a
  second renderer — the tile and the editor could otherwise disagree about what a template looks
  like. The frame renders at desktop width and is scaled down, so the thumbnail shows the desktop
  layout rather than the mobile one a narrow frame would trigger.
- The component preview borrows the theme of the template the profile activates
  (`CLOUD_PREVIEW_THEME`), so a block is judged in the design it will actually live in.
- **Instance address** (`Instance.PreviewUrl`) feeds the two *Website öffnen* / *Verwaltung öffnen*
  buttons of the Cloud | Website | Admin switch in the bar (opened first-party — there is no iframe view any more,
  see below) and the switcher's live thumbnails. Two sources feed it, in order:
  the URL the instance reports, and — for a local instance — `Instance.LocalPort`, read from the
  container's published port. The second is flagged as guessed in the UI because it only resolves
  when the operator's browser is on the Docker host. On the instance side, `CloudState.ObservedBaseUrl`
  (an in-memory value set by a middleware in MatCMS's `Program.cs`) reports where the site was last
  actually reached, so a site with no canonical URL configured still has an address here.
- **A native plugin bundle (`Kind: native`, compiled assemblies under `src/`) is shown read-only** in the store and profile plugin editors
  (`Services/NativeBundleInfo.cs`: entry, API, SHA-256, the files) and re-packed with its `Code` untouched — there is no source to edit and the manifest's
  `Code` is only the note an older instance shows. Upload limit 90 MB (a native plugin may bring 60 MB of assemblies). `plugins.allowNative` is never rolled out as a SETTING (the sites refuse the key in free rows); the operator decides it with the
  dedicated "Native Plugins" switch — `Profile.NativePlugins` ("" = leave each site alone, "allow", "deny") and `Instance.NativePlugins`
  (null = the profile's, overrides it for one site; set through `ProfileOpsService.SetNativePluginsAsync`, which requests a resync) —
  merged in the `/config` endpoint into `InstanceConfig.NativePlugins`. The MatCMS Store switch is built the same way: `Profile.MatcmsStore` /
  `Instance.MatcmsStore` (same values, inherited like it) → `InstanceConfig.MatcmsStore`; profile General tab "Aus dem MatCMS Store laden", instance
  Details → Konfiguration, REST `PUT /api/v1/instances/{id}/matcms-store` + PATCH profile `matcmsStore`, MCP `set_instance_matcms_store` / `update_profile`.
  **The site's own MCP server** (`/mcp` on the site, where an AI client works on it directly) is the third switch built that way: `Profile.SiteMcp` /
  `Instance.SiteMcp` → `InstanceConfig.SiteMcp` (profile General tab, instance Details → Konfiguration "MCP-Server", REST
  `PUT /api/v1/instances/{id}/site-mcp` + PATCH profile `siteMcp`, MCP `set_instance_site_mcp` / `update_profile`). On opens nothing by itself — a
  client needs a **site key**, which the cloud can make for ONE instance (`InstanceSiteKey`, `Services/SiteKeyService.cs`; the same card, REST
  `GET|POST /api/v1/instances/{id}/site-keys` + `DELETE …/{keyId}`, MCP `list_/create_/revoke_instance_site_key`; making one needs the profile
  AND the restore right — the key can change content). The key in clear is in the answer ONCE (the page: TempData) and stored nowhere: the row
  and the wire (`InstanceConfig.SiteApiKeys`, built in `BuildConfigForAsync`, always a list = revoked ones disappear) carry the SHA-256 only.
  Making or revoking requests a resync (a key is per instance, the revision is the profile's). Only for an instance WITH a profile — without
  one there is no configuration to carry it.
  "allow" lets the site install from matcms.de itself (signed packages only); no word = it installs only from this cloud's store.
- Plugins are edited **in place**: the bundle is unpacked, `plugin.json` rewritten, every other entry
  copied byte for byte (`Repack` in `Pages/Admin/Profiles/Plugin.cshtml.cs`, second copy for the store
  in `Pages/Admin/Store/Plugin.cshtml.cs`). Repacking rather than
  storing code separately keeps ONE format on the wire — the instance still receives the exact ZIP
  its own importer expects. Verified end to end: edit here → roll out → MatCMS imports it with the
  new code and version.

### Code conventions (as found in MatCMS)

- Code, identifiers and comments in **English**; user-facing strings in **German** (via `@T[…]`).
- Comments explain the *why* / the trap, not the *what* — they are frequent and paragraph-shaped
  above non-obvious blocks (see `Program.cs`, `Localizer.cs`). Match that density.
- Razor Pages use the `Index/Create/Edit.cshtml(.cs)` triple per area, constructor-injected
  `AppDbContext`, `OnGetAsync` / `OnPost<Action>Async` handlers, PRG with
  `TempData["Flash"]` / `TempData["FlashError"]`.
- Settings live as key/value rows in a `SiteSettings`-style table with the keys centralised in
  `Services/SettingKeys.cs` as `const string`.

## Build / run / verify

Host port is **9100** → container **8080** (the ASP.NET base-image default; never change the
internal port).

```bash
docker compose up -d --build     # → http://localhost:9100   (admin login /login, admin/admin)
./run-docker.ps1                 # same, with the friendly output
docker compose logs -f
docker compose down              # stop, keep the volume
docker compose down -v           # RESET (drops DB, keys, uploads) — NOT needed for a model change any more
```

Local hot-reload loop (.NET SDK 10 required):

```bash
./run-dev.ps1                    # sets ASPNETCORE_HTTP_PORTS=9100 + dotnet restore + dotnet watch run
```

`docker-compose.yml` sets `build.pull: true` (always repull `sdk:10.0` / `aspnet:10.0`), image
`matcms-cloud:latest`, container `matcms-cloud`, volume `matcms-cloud-data:/app/appdata`,
`restart: unless-stopped`. `docker-compose.prod.yml` pulls
`ghcr.io/real-ttx/matcms-cloud:latest` with `pull_policy: always` on the external `main` network.
`docker-compose.full.yaml` is the whole hosting platform in one stack: cloud + Matcad + Matcad's Caddy on
the fixed-name network `matcms-hosting` (the cloud's proxy "Netzwerk" setting and the network every site
container is attached to). Matcad's API key is written straight into the file (`Matcad__ApiKey=CHANGE-ME`) — one plain
compose file, no `.env`; Matcad reads the key only from configuration, it has no UI for it. The cloud's
proxy settings stay in its DB (set once in the UI or via `PUT /api/v1/hosting/proxy`). The Caddy service
MUST be named `caddy` — Matcad's admin address `http://caddy:2019` is hard-wired.

Tests: `dotnet test tests/MatCMS.Cloud.Tests` (in-memory SQLite, no web host) — profile inheritance, the effective
configuration and the mail relay. Start a new cloud test there; it needs no running cloud.

## CI/CD & versioning — identical scheme

`VERSION` at the repo root holds `MAJOR.MINOR` (start at `1.0`). Two workflows push to GHCR
`ghcr.io/real-ttx/matcms-cloud` (owner lowercased), logging in with `github.actor` +
`secrets.GITHUB_TOKEN` and `permissions: packages: write`:

| Branch | Workflow | Tag | `:latest` |
| --- | --- | --- | :-: |
| `main` | `.github/workflows/release.yml` | `MAJOR.MINOR.<run_number>-<utc yyyyMMddHHmmss>` | yes |
| `dev` | `.github/workflows/dev.yml` | `nightly-<run_number>-<utc yyyyMMddHHmmss>` | no |
| local | Dockerfile default | `local` / `local-<datetime>` via `--build-arg APP_VERSION=` | – |

The computed version is passed as build-arg `APP_VERSION` and baked in with
`/p:InformationalVersion=` (free-form string, so non-numeric tags never break the build). A
`Services/VersionService` reads it back via `AssemblyInformationalVersionAttribute`.

## Architecture (target)

### Cloud ↔ instance contract

The instance always connects **outbound** (works behind NAT/firewall); the cloud never needs to
reach in. Per instance the cloud stores an id + a bearer **instance token** (encrypted at rest via
DataProtection), sent as an `X-MatCMS-Instance-Token` header.

- **Enrollment — two directions, both implemented.**
  1. **Join code (instance → cloud).** Every *profile* carries a rotatable, human-typeable
     `JoinCode` (`ProfileService.NewJoinCode`, alphabet without 0/O/1/I because these get read off
     one screen and typed into another machine). The instance posts it to
     `POST /api/instances/register` and receives `{instanceId, token}`. The code hanging off the
     **profile** rather than the cloud is what makes rollout work: an instance lands in the right
     profile with no assignment step. An unknown code is refused outright — knowing the cloud URL
     alone creates nothing. Compared with `FixedTimeEquals` over the tiny profile set.
  2. **Adoption (cloud → instance).** `AdoptionService` takes an existing instance's URL plus one of
     **its own** admin accounts, mints credentials and pushes them to the instance's
     `POST /api/cloud/link`, which verifies the account against its own user table before accepting.
     The credentials are used once and never stored; a failed handover deletes the record again so
     an instance that never accepted does not linger looking merely offline. This is the only
     inbound call in the whole design — everything after it is outbound.
- **Approval gate.** `InstanceStatus` is `Pending` / `Approved` / `Rejected`; `Profile.AutoApprove`
  decides which one enrollment lands in. Pending instances are recorded (so the operator can see what
  is asking to join) but get `ConfigRevision = 0` and a 403 from `/config`. Rejected ones get a 403
  on the heartbeat so they stop asking instead of timing out.
- Tokens are stored as SHA-256 only, verified with `FixedTimeEquals`, and shown exactly once.
- **Heartbeat** (~60 s) — *implemented*: `POST /api/instances/{publicId}/heartbeat`, contract in
  `../MatCMS.Shared/CloudProtocol.cs`. Carries app version, protocol version, host name, container id,
  image ref and content counts; the response carries the latest release, `UpdateAvailable`,
  `CloudCanUpdate`, a `PendingRestore` and a `PendingBackup`. The last two are mirrors of each
  other: the cloud only ever ASKS, and the instance fetches or produces the file itself. An instance
  counts as **offline**
  after `InstanceService.OfflineAfter` (150 s ≈ 2.5 missed beats). Bump
  `InstanceService.CurrentProtocolVersion` whenever the contract changes — older instances are
  badged *veraltet*. `POST /api/instances/{publicId}/disconnect` marks an instance offline at once
  and suppresses the outage mail.
- **Pull-based sync**: the heartbeat response tells the instance what is pending; the instance then
  fetches and applies it. Nothing is pushed into an instance over an inbound connection.

**Treat `MatCMS` and `MatCMS.Cloud` as one change set.** The link (settings UI, connection worker,
container identity) is in place on both sides; the **sync applier** on the instance still has to be
written when the sync engine lands here.

### A settings group has to be switched on

`Profile.SyncSmtp` gates the whole SMTP block: off, the fields are hidden and the keys are left out
of the rolled-out settings — including the global ones — so an instance keeps its own mail
configuration. **The stored values survive an untick**; only the rollout stops, and the save handler
skips writing them precisely because hidden inputs still post (empty), which would otherwise wipe
what the operator only meant to stop sending.

That is the pattern for any settings GROUP added later: a checkbox that reveals its fields, nothing
rolled out until it is ticked. Free key/value settings need none — each row is already an explicit,
individually deletable decision.

There are now four groups, each with its own page and its own switch: **SMTP** (`smtp.*` +
`MailSource`), **translation** (`translate.*`), **mail templates**, and **backup** (`backup.*`,
`Profile.SyncBackup` → `Profiles/Backup.cshtml`). The backup group rolls out the schedule as the ONE
key the instance's own `BackupManager` reads (`backup.schedule`, its JSON format verbatim — two
models of one format would drift, and the site's backup page and the profile have to mean the same
thing), plus `backup.toCloud`. The granular lists inside that format (which pages, which forms) are
written **empty** on purpose: they name items that exist on one site and nowhere else, so
distributing them would leave every other instance backing up nothing, silently.

**The backup QUOTA is not part of that group and is not rolled out.** `Profile.BackupQuotaGb` (a
column, empty = the DEFAULT PROFILE's value, then the built-in 2 GB) is what the CLOUD grants each
instance in the profile, so one customer can be given more room than another. An instance neither
needs nor should be told the number: it decides which of its uploads get pushed out again, and that
belongs to the side holding the disk. It lives with the profile's policy fields rather than on the
backup group's page for a practical reason too — opening that page switches the rollout ON, so an
operator who only wanted to grant more space would have started backing up their sites.
`BackupStore.QuotaBytesAsync(instanceId)` resolves profile → default profile → built-in; an instance with no
profile falls back to the default profile, which is a real state (pending, or profile deleted) and must never mean
"no quota". The quota is a **fractional GB `double`** (0.1 = 100 MB) — `BackupStore.ParseGb` accepts a
comma or a dot so a German-entered "0,1" and "0.1" mean the same, and it is stored invariant.

**There is no cloud-wide backup default any more** (the Einstellungen tab is gone; `?tab=backup` redirects to the
default profile). Backup policy is a profile matter: the default profile is the fallback for every profile and for
instances without one. `DbSeeder.MoveBackupDefaultsIntoProfileAsync` moved the old `backup.*` CloudSettings into the
default profile once — only into fields it did not set — and deleted the rows.

**Recommended profile settings** (`InstanceSettingCatalog.Entry.Recommended`: `sso.enabled`, `antispam.level`,
`sitemap.enabled`): a new profile starts with them as ordinary rows (deletable); an existing profile shows "N
empfohlene Einstellungen fehlen — Ergänzen" (`ProfileService.AddRecommendedAsync`, never touches an existing row;
REST `GET|POST /api/v1/profiles/{id}/settings/recommended`). Nothing address-dependent is recommended:
`site.canonicalUrl`/`site.behindHttpsProxy` are pushed per instance when hosting publishes a domain or host address.

**Retention is separate from — and layered on top of — the quota.** `BackupStore.EnforceRetentionAsync`
(run after every upload and by `InstanceMonitorService`'s ~hourly sweep) first applies a classic
**GFS** over the site's own scheduled (`origin == "auto"`) backups — keep the newest per day for
`KeepDaily` days, per ISO week for `KeepWeekly` weeks, per month for `KeepMonthly` months, capped at
`MaxCount` — then the disk quota drops the oldest surviving AUTO backups until it fits. Two invariants:
**manual/API uploads are never auto-deleted** (only `auto` backups are ever pruned), and the very
newest auto backup and the last backup overall are always kept. The numbers live per profile
(`Profile.BackupKeep*`/`BackupMaxCount`, null = fall back) to the DEFAULT PROFILE's values, else off;
**all zero = retention off, quota only** — which is exactly the old behaviour, so nothing prunes by
surprise until an operator sets a tier.

`ProfileService.IsGroupKey` is what keeps the two kinds apart. A free key/value row carrying a group
key would be skipped by the rollout unless that group happened to be on — it would sit in the list
looking active and never arrive — so `Profiles/Setting` refuses one outright.

**Free settings are picked, not typed.** `Services/InstanceSettingCatalog.cs` lists the keys an
instance understands, grouped as the CMS's own settings page groups them, and the editor offers them
as a dropdown (plus "own key" for anything not listed, and minus what the profile already has, which
would only collide with the unique index). It is a **suggestion list, not a contract**: the strings
are a copy of the CMS's `SettingKeys` and a stale entry costs a wrong suggestion, nothing more.
Typing was the wrong shape of question — a typo produced a row that looked perfect here and did
nothing on the site, because neither side rejects an unknown key.

### Global vs. profile-local — the rule

**A profile consists of global information and may additionally have its own.** There are two
different kinds of "global", and conflating them was a mistake that had to be corrected:

| Global thing | Where it lives | Assignable to a profile | In the instance-facing catalogue |
| --- | --- | --- | --- |
| **Templates, plugins, components** | the **Store** (`Store*` tables, *Admin → Store*) | yes | **yes** — this is what "Weiter durchsuchen…" browses |
| **Users** | the cloud's **existing** `Users` table (*Admin → Benutzer*) | yes | **never** |
| **SMTP / settings** | the cloud's **existing** `CloudSettings` (*Admin → Einstellungen → SMTP*) | yes | **never** |

The store is a **catalogue**: things you shop for and install. Users and SMTP are shared
configuration — you assign them, you do not browse them. That is why they must never appear in the
catalogue API an instance can query, and why they need no store tables of their own.

On the instance, "Weiter durchsuchen…" opens that catalogue as a **store dialog**
(`MatCMS/Pages/Shared/_StoreDialog.cshtml`): a card grid with its own search and an install button
per entry, not a card appended under the list — browsing what you *could* install is a different
activity from managing what you already have, and hanging it below made it read as inventory. One
partial serves plugins, templates and components; they differ only in the route parameter their
`InstallFromCloud` handler expects. Closing it strips `?browse=true` from the URL so a reload does
not reopen it.

**A store plugin has pictures** (screenshots; `StorePluginImage`, migration `StorePluginImages`; the "Bilder" card of
`Store/Plugin`, REST `GET|POST /api/v1/store/plugins/{key}/images`, `GET|PATCH|DELETE …/images/{id}` — raw bytes like the bundle,
so REST only, not MCP; all through `StoreService`). Up to 8, PNG/JPEG/WebP ≤ 3 MB, the type SNIFFED from the bytes (the cloud
has no image library, so they are stored as they came; no SVG). They are kept out of the bundle and out of the profile
revision. The catalogue names them (`CatalogPlugin.Images`), a site fetches each through `/api/store/{publicId}/image/{id}`
(instance auth, nosniff, sandbox CSP) and serves it to its own admin. Not yet in the cloud's configuration backup.

**A store plugin has a publisher** ("Herausgeber": `StorePlugin.Publisher` + `PublisherUrl`, migration `StorePluginPublisher`; card on `Store/Plugin`,
REST `PUT /api/v1/store/plugins/{key}/publisher`, MCP `set_store_plugin_publisher`, all through `StoreService.SetPluginPublisherAsync`). It belongs to the
STORE ENTRY, not the bundle: a new bundle keeps it; a bundle's manifest `Publisher`/`PublisherUrl` only fills an EMPTY entry (the first upload of
somebody else's plugin — the way in for later submissions). `CleanPublisher` keeps the name to one line (≤ 80) and the address only as absolute
http(s) — it is rendered as a link on public websites. Not rolled out, no revision bump. The instances' catalogue carries it
(`CatalogPlugin.Publisher/PublisherUrl`, additive), the site's store dialog shows it.

**Plugins can be taken over from the MatCMS Store** (the store server on matcms.de, `docs/official-store.md` S2; `Services/MatcmsStoreService.cs`,
Store tab "MatCMS Store", REST `GET /api/v1/store/matcms` + `POST …/{key}/take-over`, MCP `list_matcms_store`/`take_over_from_matcms_store`). A take-over
downloads the package (only paths ON the store server — addresses come from a catalogue), checks the signature against `StoreKeys.Known` of THIS image,
then goes through `UpsertPluginAsync` like an upload, with publisher and pictures (replaced). The row keeps `Origin = "matcms"`, `Signature`,
`SignatureKeyId` (passed on in `CatalogPlugin`, additive) and is NOT repacked on the Plugin page — that would change the signed bytes; an own upload
clears the origin. The three fields also ride the rollout (`ConfigPlugin.Origin/Signature/SignatureKeyId`), so a site checks a store plugin that
reaches it through a profile exactly as one it installs itself. **Templates and components** are taken over too (same tab, `?kind=template|component` on REST,
`kind` on MCP): the JSON file signed with kind template/component, its name/type must give the store key (`StoreItemPackage`), then `StoreService`'s own
upsert; `StoreTemplate/StoreComponent.Origin` + `OriginVersion` (migration `StoreDesignOrigin`) drive the list's state. Unlike a plugin they stay
editable here — every own save (page, REST, MCP, JSON import) clears the origin, so the next take-over asks ("Ersetzen") instead of overwriting the
edit. Sites check no signature for these: they trust their cloud for templates like for its own; the check is where they enter the cloud. An OWN entry with the same key is replaced only on an explicit request ("Ersetzen" with a confirmation, REST `?replaceOwn=true`, MCP `replaceOwn`) — the same key may be another plugin; the row stays, so profile selections survive. No mirror, no polling: the tab reads the catalogue (cached 5 min) when opened.
Store address = CloudSetting `store.matcms.url` (empty = https://matcms.de). Test seams `HandlerFactory`/`KeysOverride` (`MatcmsStoreTakeOverTests`).

**The PUBLIC catalogue shows pictures too** (`GET /api/public/store`: per plugin `publisher`, `publisherUrl` and `images` = id, caption and the
public address `/api/public/store/plugins/{key}/image/{id}`). That endpoint is anonymous like the catalogue but answers a picture only for the
plugin it belongs to (`GetPublicPluginImageAsync` matches key AND id), with nosniff, a sandbox CSP and a day of public caching. A template carries its
LOOK (accent, secondary, heading/text/background/alt colours, header colours, fonts, button style and radius — what every site using it shows anyway, never
its layout, CSS or script) and a component its Tabler icon, so a showcase can draw a template as a small page in its own colours. The "Store-Einblick"
plugin (1.2) validates every one of those values before it puts them into a style attribute, and never links the picture address for visitors: it passes each picture through the website (`/store-einblick/bild/{key}/{id}`, checked against the
catalogue, bounded memory cache), so a visitor's browser talks to the website alone.

**The store's starter set is offered ONCE per entry** (`Data/StoreSeeder.cs`, remembered in the CloudSetting `store.seeded`: `component:{type}`,
`template:{name}`, `plugin:{key}`, one per line; not in the configuration backup). It used to be "add when missing", which put every deleted
starter entry back on the next start — the test plugin "Wartungsfenster" returned with each cloud update. A new starter entry in a later version
still reaches existing clouds once; what an operator changed or deleted stays that way (`StoreSeederTests`).

There is **no separate "Global" tab** on a profile. The operator thinks in "templates this profile
rolls out", not in where a row is stored, so each payload tab shows **one list** containing both the
profile's own items and the ones it takes from the store, with a *Global* / *eigenes* badge in the
Herkunft column. Below the list, next to *Erstellen* / *Importieren*, sits **Aus Global hinzufügen**,
which opens `_StorePicker.cshtml` (the admin's own `.modal-overlay`) listing only what is not in the
profile yet. Adding is **additive** (`OnPostAddFromStore`), removing is the row action
(`OnPostRemoveFromStore`) — never a full-replace form, which would silently drop selections when a
form is posted without the operator ever having opened that section.

### Profiles and the sync engine

A **profile** is a configuration bundle plus the policy for every instance assigned to it
(`Models/Profile.cs`, `Services/ProfileService.cs`). Payloads live in their own tables —
`ProfileSetting`, `ProfileUser`, `ProfilePlugin`, `ProfileComponent` — each with the identity that
the *instance* uses: setting key, username, plugin `Key`, component `Type`.

**`Profile.Revision` is the entire sync mechanism.** It is bumped on every change
(`ProfileService.TouchAsync`), rides on the heartbeat response as `ConfigRevision`, and an instance
whose `AppliedRevision` differs pulls `/api/instances/{id}/config` and applies it. Every handler
that changes a payload MUST call `TouchAsync` — **a change that does not bump the revision is a
change that silently never arrives.** The instance reports the applied revision (and any error) back
on its next beat, which is what drives the *synchron / abweichend / Fehler* badge.

The revision number is the INSTANCE's memory, not the cloud's — so two things re-apply a profile
without a bump. **"Neu synchronisieren"** (Details button, `/api/v1/instances/{id}/sync`,
`resync_instance`) sets `Instance.ResyncRequestedAt`; the heartbeat answers `ResyncRequested = true`
until the instance reports a NEW run (`RecordSyncRunAsync` clears it), and the instance does
`CloudSyncService.ResetAsync` + pull. Resetting `AppliedRevision` on the cloud side, as it once did,
was a no-op: the next beat overwrites it with the instance's unchanged number. Assigning a different
profile requests a re-sync too — two profiles can stand at the same revision. And a **restore with
settings** writes `cloud.appliedRevision = 0` on the instance: it replaced every profile-delivered
setting with the backup's, and keeping the number would have left a site built by restore without
its profile forever (every newer instance was).

Plugin bundles are deliberately **not** inlined in the config JSON: `ConfigPlugin` carries key + name
+ version only, and the instance fetches `/api/instances/{id}/plugin/{key}` when its installed
version differs. Otherwise a profile with a dozen plugins turns every revision bump into a
multi-megabyte download.

Payload formats reuse what MatCMS already ships — do not invent new ones:

| Payload | Format / identity | Conflict strategy |
| --- | --- | --- |
| **Settings** | key/value against `SettingKeys` (SMTP block + free-form keys) | `keep` / `add` / `once` |
| **Users** | username + **password hash** (hashed once in the cloud, plaintext never stored) | **add-only, always** — only `add` / `once` |
| **Plugins** | the exact `PluginPackager.Export` ZIP; `Plugin.Key` is the identity, a same-key import updates in place and runs the plugin's `Migrate` | `keep` / `add` / `once` |
| **Components** | `Type` is the identity | `keep` / `add` / `once` |
| **Templates** | `Name` is the identity (same as MatCMS's backup/restore); the JSON that MatCMS's template editor exports (`?handler=ExportJson`) imports straight into a profile | `keep` / `add` / `once` |

Two things templates do **not** do, on purpose. `Profile.ActivateTemplateName` names the one template
that becomes the live design — empty means "roll them out, the site decides", because switching a
running customer site's design must be a decision, not a side effect of a config sync. And
`ParamValuesJson` (what a site's own admin tuned on the published template parameters) is only taken
over when the template is **new** on that instance; overwriting it would throw away per-site
customisation on every revision bump.

Three rules hold on the instance side (`MatCMS/Services/CloudSyncService.cs`) and are the difference
between a sync you can trust and one that eats a customer's site:

1. **Users are add-only.** Never updated, never deleted — an operator must not be able to lock
   themselves out of their own site through a cloud setting.
2. **Nothing is deleted** because the profile no longer lists it. Removing a plugin from a profile
   stops future rollouts; it does not rip it out of running sites.
3. **A null section is untouched.** "Profile doesn't sync this" and "profile syncs an empty list"
   must never look the same — hence nullable lists in `InstanceConfig`.

Three guards worth keeping: the instance refuses pushed settings whose key is in `SettingKeys.Cloud`
(otherwise one profile could rewrite an instance's cloud link); a **restore** preserves those same
keys rather than taking them from the backup (`ContentTransferService.ImportAsync` — a backup carries
the connection as it was when taken, so restoring one used to rewind the token and drop the site off
the cloud seconds after a restore the cloud itself had triggered, and a foreign ZIP restored by hand
would have handed this container another instance's identity); and imported plugins stay **disabled**
because plugin code runs server-side.

### Profile inheritance ("Erbt von")

A profile may inherit from another (`Profile.ParentId`, General tab "Vererbung", REST `PATCH /api/v1/profiles/{id}`
`parentId` (0 = none), MCP `update_profile parentId`). The rule: **a child adds and overrides, it never takes away** —
everything the parent rolls out reaches the child's instances, and the child's own items win per identity. The rules live
in ONE place, `Services/ProfileInheritance.cs` (`Effective` folds the chain into a detached profile), and
`ProfileService.BuildConfigAsync` gathers every payload over the chain, root first. Load-bearing details:

- **Per layer, the layer's own switch.** A profile's rows count only while ITS switch for that group is on — a parent's
  stored-but-off SMTP never leaks into a child. Group switches are on when on anywhere in the chain.
- **Mail**: the nearest profile with the mail group decides the source (relay / global / own) and "Name der Website als
  Absender". Own SMTP below own or global SMTP only overrides what it fills in (an empty field = "not mine to say"), so a
  child that needs only another sender address enters only that; a profile WITHOUT a parent still rolls out exactly what
  it stores, empty fields included. The SSL box on such a child starts from the inherited value.
- **Everything that reads a profile reads the EFFECTIVE one**: the relay (`MailSpool`), the AI relay and its budget
  (`AiService`), backup-before-AI (`InstanceService`), backup quota and retention (`BackupStore`: child → parent →
  default profile), the plugin bundle download (`FindPluginBundleAsync`, nearest first), the instance page. A new reader
  must do the same, or a child silently behaves as if it had no parent.
- **`TouchAsync` bumps every descendant too** — instances compare only their own profile's revision.
- Guards: no loop, not itself, at most `MaxDepth` (5) profiles in a chain (`ParentProblem`); a profile with children
  cannot be deleted (page, REST, MCP); the configuration backup carries the parent by NAME and sets it after all
  profiles exist. Not inherited: name, join code, approval, default flag, notifications, auto-update.
- "Wirksam" tab on the profile page and `GET /api/v1/profiles/{id}/effective` (MCP `get_profile_effective`): what the
  instances get, each item with the profile it comes from — built by the same `BuildConfigAsync` (origins dictionary).

### Sender name per site

The address stays the profile's (or the cloud's, for the relay); the NAME can be the site's own: `Profile.MailFromSiteName`
(mail page, REST `PUT …/smtp` `fromSiteName`, MCP `set_profile_smtp fromSiteName`) and, for one instance,
`Instance.MailFromName` (Details → Konfiguration "Absendername", REST `PUT /api/v1/instances/{id}/mail-sender`, MCP
`set_instance_mail_sender`; requests a resync). Relay: the cloud decides the name when the mail is QUEUED
(`ProfileInheritance.SenderName`: instance name → site name the request offers in `MailRequest.SiteName` → the
instance's name) and stores it on `SpooledMail.FromName`; the request never sets it directly. Rolled-out SMTP: the
setting `smtp.fromSiteName` (the CMS's own switch too, Einstellungen → SMTP) or, with an instance name, `smtp.fromName`
overwritten per instance in `BuildConfigForAsync` (the /config endpoint). Line breaks are stripped — it ends up in a header.
The relay now also keeps `IsHtml` (`SpooledMail.IsHtml`): HTML mails used to go out as plain text, tags and all.

### Sync modes and the report back

`Profile` carries one `SyncMode` per payload (`SettingsMode`, `UsersMode`, `PluginsMode`,
`ComponentsMode`, `TemplatesMode`) instead of the old `Overwrite*` booleans:

| Mode | Wire value | Meaning | What the instance does |
| --- | --- | --- | --- |
| **Synchron halten** | `keep` | keep in line with the profile | applies every revision, overwriting |
| **Nur ergänzen** | `add` | create what is missing | applies every revision, add-only |
| **Einmalig übernehmen** | `once` | seed once, never touch again | first apply is a FULL rollout, every later one does nothing |

Modes travel as **strings**, not as the enum's numbers: an instance that predates a mode falls back to
`add` (the cautious end) instead of misreading a number and overwriting a live site. `SyncMode.Keep`
is deliberately `0` so profiles migrated from `Overwrite* = true` behave exactly as before. Users
never offer `keep` — add-only is unconditional, so the UI must not promise something the instance
refuses to do.

*Einmalig* is the only mode that needs memory, and it lives **on the instance**: whether something was
already seeded here is a fact about this site, not about the profile. `cloud.seeded` holds
`<profileId>|settings,users,…`. The profile id is part of the value on purpose — moving a site to
another profile must let that profile seed once as well. The mark is only written **after** the whole
apply succeeded, so a payload that threw is allowed to seed again on the next attempt instead of
freezing forever. `CloudSyncService.ResetAsync` clears it along with the applied revision.

The first *einmalig* apply overwrites: seeding a site with half a configuration because something
happened to exist there already would be useless.

**The report is what makes this usable.** Every beat carries `SyncReport` — a `SyncItemReport` per
item, produced by the instance while applying:

```
kind: setting|user|component|template|plugin
outcome: installed | updated | skipped-exists | skipped-once | failed
```

The cloud stores it verbatim in `Instance.LastSyncReportJson` and renders it on the instance detail
page (Konfiguration tab); the instance shows the same table on its own Einstellungen → Cloud tab. The
cloud **computes nothing**: only the instance knows whether a component already existed or a plugin
import failed. That is also why this scales — adding a payload type later needs no cloud-side logic,
only another line in the report. A skipped *einmalig* payload reports every item it would have
contained as `skipped-once`, so the operator can tell it apart from a broken sync. Failures are
reported **before** the exception is thrown, which is what names the plugin that broke a rollout.

### Applying part of a preview

The preview table has a checkbox per item that would actually change (skipped items get none —
ticking one would promise an action that does nothing). *Ausgewählte übernehmen* posts those
`kind:id` keys, `CloudService.ApplySelectionAsync` narrows the fetched `InstanceConfig` down to them
and hands it to the SAME applier, so every item is still decided by the one piece of code that
decides it everywhere else. A payload nobody picked from becomes null — "don't touch this".

Two rules make this coherent rather than confusing:

- **The applied revision does not move.** Only a subset arrived, so the instance stays *abweichend*
  and the next heartbeat brings the remainder. Claiming the revision would strand the rest forever.
- **Nothing is marked as seeded.** A `once` payload applied in part must not be frozen, or the items
  left out would never arrive.

The run still writes its report and run stamp, so a partial apply appears in the history like any
other — logged as "Selected items of revision N applied".

### Apply history

`InstanceSyncRun` keeps one row per completed apply (time as the INSTANCE reported it, revision,
error, the full report JSON, plus denormalised counts so a listing does not parse 50 blobs). It is
appended **only when `HeartbeatRequest.SyncRunAt` differs from `Instance.LastSyncRunAt`** — the same
report rides on every beat until the next apply, so appending on "the report changed" would both
duplicate runs and miss a re-apply whose outcome happened to be identical. Pruned to
`InstanceSyncRun.KeepPerInstance` (50) on write, because that is the only moment the table grows.
An instance older than protocol 5 sends no timestamp and contributes no history rather than a wrong
one.

### Preview before applying

The instance offers **Vorschau** next to *Konfiguration jetzt anwenden* (Einstellungen → Cloud). It
fetches the config and runs `CloudSyncService.PreviewAsync`, which is **the same code as the real
apply** with every write suppressed (`_dryRun`) — a second "what would change" implementation would
drift from the one that actually changes things, and a preview that lies is worse than none. Plugin
bundles are not downloaded for it: the decision only needs the two version strings. Two details that
only matter in a dry run: the change tracker is cleared afterwards so nothing modified leaks into the
next save on that scoped `DbContext`, and a template named for activation counts as present when
**this same run** would install it, otherwise the preview would report a spurious failure.

`ConfigRevision` alone no longer means "in sync", so the badge reads the report too:
`InstanceService.Summarise` counts the outcomes, and a `failed` item shows as *Fehler* even when the
revision matches and nothing threw — a template named for activation that never arrived fails on its
own without aborting the apply. Skipped items are not an error (that is what `add`/`once` are for)
but are shown next to *synchron*, so it never reads as "everything from the profile is here".

### SSO behind the edge

The edge forwards a customer domain to the host address with the Host REWRITTEN, so an instance cannot tell from the request
where the browser is. `/sso/start` therefore runs the flow on the instance's canonical address (`site.canonicalUrl`, pushed when a
domain is published): it first sends the browser there (`?here=1` stops the loop the rewrite would cause), so the flow cookie and the
callback are on the same address. The cloud's `SsoRedirectAllowed` accepts the callback on any address IT knows for the instance
(reported URL, `ProxyDomain`, `HostDomain`, further domains; published ones over https only) — never one the request brings.
Before, only the reported address counted and the instance sent its host address: "Die Rücksprungadresse passt nicht zur Instanz".

### Behind a reverse proxy

`UseForwardedHeaders` is enabled in **both** apps, and it has to be configured to do anything in
Docker: ASP.NET only trusts loopback by default, and a proxy in another container is not loopback.
Name it with `MatCms:Proxy:Known` / `MatCmsCloud:Proxy:Known` (a comma-separated list of addresses),
or set `…:Proxy:TrustAll` for a container reachable **only** through its proxy. Trust-all anywhere
else lets a client set the headers itself and claim any address it likes.

Without it three things go quietly wrong, and the third is the one that gets reported as a bug: the
login rate limit counts every visitor as one client; `Request.Scheme` is `http`, so the base URL an
instance reports about itself (`CloudState.ObservedBaseUrl`) comes out as `http://…`; and the cloud
then stores, links to and **frames** that address — which an https admin refuses as mixed content and
leaves as a blank rectangle with no explanation anywhere.

`Services/MixedContent.cs` is the second half of that: every place embedding a live instance asks it
first and says so in words instead of rendering a frame the browser will refuse. It stays useful even
with the headers configured, because a site may genuinely be http-only.

**Logging into an instance INSIDE the cloud's iframe** needs one more thing on the instance side.
Framing already works (MatCMS suppresses `X-Frame-Options` and sets `frame-ancestors 'self' <cloud>`),
but the login sits in a CROSS-ORIGIN frame where a `SameSite=Lax` cookie is never set — the form
submits into the void and the frame stays blank (the console's "Blocked autofocusing … cross-origin
subframe" is only a red herring). The instance opts in with **`MatCms:EmbedAuth=true`**, which switches
its auth AND antiforgery cookies to `SameSite=None; Secure`. It REQUIRES the instance to be served over
HTTPS (a `None` cookie without `Secure` is rejected), so it is off by default — turning it on for a
plain-http site breaks login instead of fixing it. Note the modern-browser caveat: with third-party
cookies fully disabled, even `SameSite=None` can be blocked; CHIPS/`Partitioned` is the follow-up if
that bites.

**The cloud opens an instance FIRST-PARTY in a NEW TAB — there is no iframe view.** An earlier version
embedded the instance in an `<iframe>` (`Instances/Site.cshtml`, with a cloud/site toggle) — both since
removed. The consent step runs the cloud's own `/login`/`/oauth/authorize`, whose `SameSite=Lax` cookies
drop in a cross-site frame (the 400 in Brave); making them work in-frame was tried with
`SameSite=None; Secure; Partitioned` (CHIPS) on both apps and STILL failed in Brave — the browser blocks
the cookies regardless, and there is no reliable server-side fix (that whole `security.embedAuth` /
cookie-rewrite / frame-conditional path, and the iframe view itself, were removed). So the context
switcher (`_ContextPicker`) offers two buttons — **Website öffnen** (`/sso/start?returnUrl=/`) and
**Verwaltung öffnen** (`/sso/start?returnUrl=/admin`) — and the instance's own SSO button
(`Pages/Login.cshtml`) all use **`target="_blank"`**: the flow runs first-party in a new tab, where the
operator's cloud session is recognised (no re-login) and it works in every browser incl. Brave — and the
instance's own **admin bar** (over its public site and back-office) then carries the chrome and the way
back to the cloud. That is why the switcher's links carry **`&via=cloud`**: the instance keeps it through
the SSO flow and puts a `via=cloud` claim on the session, and such a session ALWAYS shows the admin bar —
even where the site (`site.adminBar = 0`, rollable) or the user (`User.AdminBar = off`, own account page)
switched it off. Order in `SiteContext.ShowAdminBar`: via=cloud → user choice → site setting (default on). The `frame-buster` on the cloud `/login`/`/oauth/authorize` stays as a defensive guard
against an unintended embed. The only way to get a working *in-iframe* session would have been same-origin
(a host/subdomain reverse proxy) — assessed and rejected as too much infra for the gain (path-prefix
proxying is worse: MatCMS emits absolute URLs everywhere incl. stored content). The instance's own
**`site.embedAuth`** (above) is a separate, still-supported opt-in for framing the instance's OWN password
login same-site; it is not used by this flow.

### Update checks & notifications

- `GhcrClient` lists all tags of a public GHCR package. It follows the `Link: …; rel="next"`
  pagination header — GHCR returns tags in **creation order**, so reading only the first page yields
  a stale "latest" and the check silently reports "up to date". `ReleaseVersion` parses/compares the
  `MAJOR.MINOR.BUILD-<utc>` scheme; non-numeric tags (nightly/local) never count as an update.
- `ReleaseWatcher` is a **singleton cache** refreshed by `ReleaseWatcherService` every 30 min. One
  poll serves every instance, every page render and the notifier — instances stop checking for
  themselves. `VersionService` is the separate check for the cloud's *own* image.
- `InstanceMonitorService` (60 s) is the watchdog: offline dead-man switch, update notice, and the
  opt-in auto-update. Both mails are idempotent — `Instance.OfflineNotified` fires once per outage,
  `Instance.UpdateNotifiedVersion` once per release. Mail goes out through `EmailService` (MailKit,
  same as MatCMS: implicit SSL on 465, STARTTLS otherwise).
  **A restart the cloud does itself is not an outage:** `HostingActionsService.UpdateAsync`/`PowerAsync` (start, restart) set
  `Instance.RestartExpectedUntil` (now + `InstanceService.RestartGrace`, 10 min, cleared by the next beat), and right after the cloud's
  OWN start (`InstanceService.StartedUtc`) every site that beat in the 15 min before gets one window. Meanwhile `IsOnline` is true and the
  badge says "startet neu" (`IsRestarting`). Before, every update reported the whole fleet offline: 41 containers recreated one after
  another start slower than the 150 s window. Tests: `InstanceRestartGraceTests`.
  **The offline check reads the heartbeat times AGAIN** (`InstanceMonitorService.RefreshLivenessAsync`, right before its own pass, which runs
  before the auto-updates): the tick loads its list first and then talks to Docker (reclassification, disks), which on a busy host took
  minutes — and judged by that old reading, cloud2 mailed half its fleet offline every eight minutes while every site beat (14.12.2026).
  The refresh sets the values as ORIGINAL values too, so the tick's save never writes an older beat back. Tests: `InstanceMonitorLivenessTests`.
  **Classification on the beat and in the watchdog shares ONE container listing** (`InstanceService.ClassifyListingMaxAge`, 20 s, one request
  in flight; "not found" is re-asked live, so a recreated container is never missed): one `docker ps -a` per beat kept dockerd at several
  cores with 40+ sites. A listing that FAILS (`DockerHostService.LookupContainerAsync` → `Answered` false) leaves the classification as it
  was — read as "not here" it made a cloud-run site remote and dropped its `CloudManaged`. Pages and actions still ask live.
- **Who is told is the notification MATRIX** (`Services/NotificationService.cs`, page *Benachrichtigungen*,
  `/api/v1/notifications`, MCP `get_/set_notifications`; stored as `CloudSetting notify.matrix`): rows =
  `g:admins`, `g:operators`, `u:<id>`, `e:<address>`; columns = `NotifyEvents` (offline, update, updateFailed,
  migration, nodeOffline, removal). It is the ONLY place an event becomes addresses — `EmailService` no longer
  resolves recipients (its old "list, else EVERY user" fallback would have mailed Operators about foreign sites).
  The load-bearing rule: an Operator — group row or single-user row — hears only about instances in its
  `UserInstance` scope and NEVER about fleet events (`NotifyEvents.FleetOnly`), enforced in `RecipientsAsync`,
  not only hidden in the UI (tested with a smuggled cell). The update summary is grouped per recipient's
  instance set, so an Operator's summary names only its own sites. Profiles keep `NotifyOffline/NotifyUpdate`
  as "this profile's sites raise it at all" and `NotifyRecipients` as ADDITIONAL addresses (was: replacement).
  Before the matrix is first saved it is derived from the legacy `notify.*` keys, so nobody silently loses mail.
  Node outages notify once per outage (`Node.OfflineNotified`, re-armed by the next beat).
- **Visitor statistics** (protocol 17): the SITE counts (`MatCMS/Services/StatsCollector.cs` — in memory, flushed
  per minute into `StatCounters`, cookie-less, visitors via a daily in-memory salt, no address stored) and sends
  daily counters (`StatDayReport`, generic `day × kind × key → count`, `MatCMS.Shared/SiteStats.cs`) on the beat —
  only to a cloud answering `StatsAccepted`, from the day before `StatsHaveUntil` (a day may have been sent before
  it was over), 14 days per beat while backfilling, every 10 min once caught up, top 50 keys per kind and day. The
  cloud REPLACES each received day (`InstanceStats`, cascade with the instance, 400 days) and moves
  `Instance.StatsHaveUntil` — a column, not MAX(Day), so an empty day still advances the backfill (the site always
  sends the window's last day, even empty). Shown by the SHARED `_SiteStats` view from the shared `StatsSummary`,
  so the site's Admin → Statistik and the cloud's figures cannot disagree: instance Details → tab **Statistik**,
  sidebar **Statistik** (all visible sites side by side, sum on top via `Compact`; Operators scoped), REST
  `/api/v1/stats` + `/api/v1/instances/{id}/stats`, MCP `get_stats` — all through `Services/StatsService.cs`.
  `stats.enabled`/`stats.retentionDays` and the `log.*` keys are rollable (catalog group "Protokoll & Statistik").
  Log/statistics SETTINGS live under Einstellungen (tab Protokoll here, "Protokoll & Statistik" on the site); the
  log and statistics pages only show.
- **Dashboard cards** (both apps, shared CSS `.dash-card`): the cards of a row have ONE fixed height (530 px, auto on a
  phone), show `CardRows` (6) one-line rows and end in "Alle anzeigen (N)". A long list links to its page, already
  filtered — `admin-list.js` takes `?filter=<tag>` and `?q=` from the address for a `[data-list]` page, so tiles link
  to e.g. `Instances?filter=offline`; a short list opens in place (`[data-dash-expand]`, extra rows carry the CLASS
  `dash-extra` — Razor renders a `data-` attribute even when its value is null). Pages behind the cards: cloud
  **Admin/Attention** (all of `AttentionService` — shared with the card, `/api/v1/attention`, MCP `get_attention`; every
  line carries `Detail` — what it comes down to — and, for a site, `LastError`, its newest reported error; the CMS has the
  same page over its own `Services/AttentionService.cs`) and
  **Admin/Syncs** (`SyncHistoryService`, `/api/v1/syncs`, MCP `list_sync_runs`); CMS **Forms/Inbox** (every form's
  submissions, filter unread/read/form). Neither is in the sidebar; they are where the dashboard leads.
- **Admin navigation**: **Hosting is ONE sidebar item, the first** (Admin-only), and everything about hosts,
  containers, images and domains lives in its TABS — link-tabs (`_HostingTabs.cshtml`, `a.tab`, scrollable on phones),
  each its own page: **Übersicht** = the module's dashboard (tiles, the Hosts table with a stacked CPU/RAM "Ressourcen"
  column, and the Updates card: cloud version + self-update, and WHAT needs an update — instances behind the release,
  node agents behind the cloud — linking to **Hosting → Updates**, the one page that RUNS instance updates: a checkbox
  per candidate, all ticked, select-all toggle, partial runs, progress via `_BulkProgress`; selection and start live
  in `InstanceUpdatesService`, also `/api/v1/hosting/updates` + MCP `start_instance_updates`), **Hosts** (the list, "Dieser Host" first),
  **Instanzen** (every MatCMS container on every host with state, CPU, RAM, domain, version — containers without a
  record are listed as "nicht verbunden"; the table is `_HostSites`, shared with a host's Container tab), **Domains**,
  **Edge-Proxy** (the one proxy concern spanning hosts) and **Einstellungen** (module switch `hosting.enabled`,
  auto-update). The switch hides Domains, Edge-Proxy, adding nodes and provisioning.
  **Everything that belongs to ONE machine is on that host's page** — `Hosting/Nodes/Details`, no id = "Dieser Host"
  (virtual, configured as cloud settings), else the node (configured on its row); same tabs, same partials, handlers
  branch on `id`: Übersicht (state, size, load, Docker/agent version, agent update), Container (`_HostSites`),
  **Docker** (the images with the cleanup, fetched when the tab opens — `?handler=Images`, because for a node it is a
  round trip to its agent, jobs `images.list`/`images.prune`; an older agent answers "unknown job" and the tab says
  to update it), Proxy (`_ProxyFields`, automatic addresses + wildcard, a node's edge address), Einstellungen (ports,
  "Dieser Host"'s name pattern and NAME; a node's name, token, revoke, delete) and a node's Aufträge. Image versions come from
  `HostImagesService` for every host: the `matcms.version` label both Dockerfiles bake in, else the release tag GHCR
  has under the image's digest (`GhcrClient.ResolveDigestsAsync`, newest 30 releases, cached per digest), else what a
  container on it reports; "lokal gebaut" when no digest names a registry host. The old `Hosting/Docker` redirects
  to "Dieser Host"'s Docker tab. `_TabsScript` binds only `.tab[data-tab]`, because a host page carries the link-tabs
  of Hosting above its own. Data for dashboard
  and Instanzen is ONE service, `HostingOverviewService` (this host live via `DockerHostService.StatsAsync` — ~1 s per
  sample, cached 15 s; nodes from the inventory, whose agent samples usage at most once a minute and reports host size,
  `Node.Cpus/MemTotal`, migration `AddNodeResources`), also `/api/v1/hosting/overview` + MCP `get_hosting_overview`;
  images via `/api/v1/hosting/images(/prune)?node=<id>` + MCP `list_images`/`prune_images` (`nodeId`, absent = this host).
  **Disk space per host** (`Services/DiskSpace.cs`: `DiskSpace` = pure rules, `HostDiskService` = the one reader): a statfs
  (`DriveInfo`), NO Docker call — inside a container `/` is the overlay, whose statfs answers for the file system holding
  Docker's data root, where every site's appdata volume lives (Docker's `/system/df` adds up sizes but cannot say what is
  LEFT); the cloud also measures its appdata folder, and the same file system measured twice is folded into one entry
  (same size, nearly the same room — .NET gives no device id). Used share = used / (used + available), as `df` prints it.
  This host is measured on demand (cached 10 s; `DockerRootDir` from `/info` only labels it); a node's agent measures about
  once a minute, even while its daemon is down, and sends `Disks` on the heartbeat (additive — an older agent sends none
  and the bar says "—", update the agent) → `Node.DisksJson/DisksAt` (migration `AddNodeDisks`), cleaned by
  `DiskSpace.Clean` before it is stored. Shown as a "Disk" bar under CPU/RAM (`_HostDiskBars`, `UsageBar.Disk`: amber from
  85 %, red from 95 % or < 2 GB free — FIXED thresholds, no setting), a tile with the fullest disk on Hosting → Übersicht and
  a detail row on the host's page. Warned about on the attention list (kind `diskLow`, fleet scope; an OFFLINE node's
  figures are stale and left out) and by mail: event `diskFull` (fleet-only), sent by the monitor once per RISE of the
  level (`DiskSpace.Transition`; remembered on `Node.DiskNotified` / setting `hosting.diskNotified`, bookkeeping outside
  the config backup). A matrix saved before the event existed gets it on every row that has `nodeOffline`
  (`NotificationService.Upgrade`, `NotifyMatrix.Known` records what a save saw — a box unticked later stays unticked).
  `/api/v1/hosting/disks?node=` + MCP `get_disk_space` (`nodeId`; absent = every host, `local` = this one); the overview's
  hosts carry `disks`/`diskLevel` too.
  *Einstellungen* holds only the cloud's own configuration (Allgemein incl. Sicherheit, SMTP, KI, Backups, API); its old
  `?tab=hosting`/`?tab=docker` redirect into Hosting. *About* shows the version read-only.
  **No "also via API/MCP" footers and no narrating page intros; no icons inside action buttons.**
- **Cloud self-update screen**: starting the self-update (dashboard) opens `Pages/Admin/CloudUpdate` — layout-less,
  full screen, spinner + the helper's log, polling `?handler=State` (failed polls = "startet neu"; a 5 s abort bound,
  because a request to a stopping container can hang). While `SelfUpdateState` is in flight, a middleware in
  `Program.cs` redirects EVERY /admin request there (`SelfUpdateLock`, file read at most every 2 s, never longer than
  15 min so a dead helper cannot close the admin). Success reloads into Hosting; failure/rollback stays readable.
  `CloudUpdaterService.BusyWithAsync` refuses to start while a bulk update runs, a move is running, or a node job is
  pending/running (within the node service's own expiry windows) — on every surface, since UI/API/MCP all call
  `StartAsync`; the bulk start in turn refuses while the cloud updates itself.
- **Local** — `DockerHostService.UpdateContainerAsync`: pull the configured image, and if the digest
  actually changed, stop the container, park it under `<name>-matcmscloud-old`, recreate it from its
  own inspected config (env, volumes, ports, labels, network aliases) and start it. Any failure
  **rolls back**: remove the half-built container, rename the old one back, start it. Compose labels
  travel with the config, so `docker compose` still recognises the container afterwards.
  Two guards, both load-bearing: the socket mount is **opt-in** at the compose level, and
  `LooksLikeMatCms` refuses any container whose image (or compose project) doesn't name MatCMS.
  **The socket needs no `group_add` / `DOCKER_GID`.** The image runs the app as non-root `app`,
  which cannot read the root-owned `660` socket — the old symptom was `SocketException(13)
  "Permission denied"` and every instance silently staying *remote*. `docker-entrypoint.sh` now
  starts PID 1 as root, reads the mounted socket's own gid and `exec gosu app:<gid>` — the app
  drops to `app` with the socket's group as its primary group, so it is unprivileged **and** can
  read the socket. Mounting the socket is therefore all that is needed (as with Portainer & co.),
  and `docker-compose*.yml` carry no group/user override. No socket → plain `gosu app`, unchanged.
- **Remote** — notify only, plus the exact command (`docker compose pull && docker compose up -d`).
  A guided/agent-driven remote update is backlog.

### Hosting module, Hosting tab and the cloud self-update

Design and increments: `docs/hosting-platform.md`. Increments 1–4 are built:

- **One service per capability, three surfaces** (UI, `/api/v1`, MCP — the API-first rule):
  `Services/HostingActionsService.cs` (container status/start/stop/restart/update/logs of an instance on
  this daemon), `Services/CloudUpdaterService.cs` (the cloud's own update), REST `Api/HostingApi.cs`, MCP
  `Mcp/HostingTools.cs`. The Details page handlers only translate outcomes into flashes. Key right
  **`CanManageHosting`**; the cloud-WIDE actions (module switch, self-update) additionally require an
  all-instances key.
- **The Hosting tab** (instance Details) exists for every LOCAL instance **regardless of the module
  switch** `hosting.enabled` — these actions predate the module, and hiding them behind it would have
  taken restart/update away from anyone with the module off. The switch governs the **Hosting menu**
  (`Pages/Admin/Hosting`, Admin-only) and provisioning. Container logs are fetched on demand
  (`OnGetLogsAsync`) — read frame by frame from the multiplexed stream so stdout/stderr keep their order.
- **The self-update** cannot run inside the cloud (stopping its own container kills the process
  half-way). `DockerHostService.SpawnSelfUpdateHelperAsync` starts a one-shot **helper container** (the
  RUNNING image by id, socket + data volume mounted, label `matcmscloud.updater`, same networks);
  `Program.cs` sees `--self-update <id>` and runs `SelfUpdateRunner` **before the web app is built** — the
  helper must never migrate, start hosted services or open the database. `SelfUpdateAsync` = pull (or the
  newer LOCAL image when the tag has no registry) → stop → **snapshot the SQLite file** (after the stop,
  so it is consistent) → park → recreate (`RecreateParams`, shared with the instance update) → **health
  check** (running AND HTTP < 500 on :8080 within 120 s; redirects NOT followed, so "HTTPS erzwingen"
  does not fail it) → remove the old one. On failure it rolls back the container AND restores the DB
  snapshot — deleting a WAL/SHM the new version wrote, which would otherwise be replayed into the old
  schema. Progress goes to `appdata/self-update.json` (`SelfUpdateState`), a FILE on the shared volume
  because three processes write it and the helper must not touch the DB. Refused when `/app/appdata` is
  not a mount (recreating would lose every instance link) or no socket is mounted.
- `SelfContainer` finds the cloud's own container id (the CMS's `ContainerIdentity` logic, plus the
  `MatCmsCloud__SelfContainerId` override). `RecreateParams` drops a Docker-auto-assigned hostname (= the
  OLD short id) so the recreated container reports its own — for instance updates too.
- Fleet-wide pages are folder-locked to `Admin` in `Program.cs` (`/Admin/Cleanup`, `/Admin/Logs`,
  `/Admin/Hosting`): `/Admin` itself is `AdminOrOperator`, and hiding a nav link does not stop an
  Operator typing the URL. Any NEW fleet-wide page needs the same line.
- **Configuration backup & restore of the CLOUD itself** (`CloudConfigBackupService`; Einstellungen → Sicherung; REST
  `/api/v1/cloud/config-backups`, `/api/v1/cloud/settings`; MCP `*_cloud_config_backup`, `get_/set_cloud_settings`): one
  zip (`cloud-config.json`) under `appdata/config-backups` with sections general/smtp/ai/backup (setting keys,
  WHITELISTED per section — runtime state like pending routes never travels), store, profiles (entities serialized
  as-is, children + store links by key + global users by name), users, notifications (`u:<id>` rewritten to
  `u:@username` and back — ids differ between clouds), assignments (instance → profile by public id, else name) and
  hosting (server-specific, OFF by default on restore). Traps: secrets are encrypted with THIS installation's key ring
  (`SecretProtector`, the 2FA protector) — they are decrypted on export and travel ONLY inside a passphrase box
  (PBKDF2-SHA256 310k + AES-GCM), else they are left out and the restore keeps the target's; users are ADD-ONLY
  (never touch an existing account — same rule as the rollout and the instance restore) and a user whose 2FA secret is
  missing comes back WITHOUT 2FA rather than locked out; a restored profile keeps its target id, gets revision+1 so
  the sites resync, keeps the join code unless taken, and the cloud never ends up without a default profile. Cloud
  settings that had no API (SMTP, KI, general, backup defaults; the profile backup group) now have one
  (`SetSettingsAsync`: secrets only set by a non-empty value, cleared only via `clear`).
- **Reverse proxy is OPTIONAL** (`Services/Proxy/`): provider `none` (default — sites on their host port, a
  domain is only recorded) / `matcad` (Matcad's REST API, `X-Api-Key`) / `caddy` (Caddy admin API).
  `ProxyService` is the one place that publishes/moves/unpublishes a domain — UI (Hosting → Proxy,
  the Domain card on the Hosting tab, provisioning), REST `/api/v1/hosting/proxy`, `/api/v1/instances/{id}/domain`
  and the MCP proxy/domain tools all call it. Traps: **route first, record second** (unpublish deletes the
  route before clearing `Instance.Proxy*`, so a proxy that is down never leaves an orphan the cloud forgot);
  **Caddy is edited surgically** — only `@id` `matcms-…` routes via `/id/…`, never `/load` (it would replace
  everyone else's config); **no `matcad.*` labels** on provisioned containers any more (Matcad with label
  discovery on would build a second, unremovable route for the same host). Upstream `network` attaches the
  container live to the proxy's Docker network; `hostport` goes via `upstreamHost:<published port>`.
  Provisioning parks the route under `hosting.pendingRoute:<container>`; `InstanceService.ClassifyAsync`
  adopts it on the first beat. `pushCanonical` sends `site.canonicalUrl` + `site.behindHttpsProxy` as
  `setting.set` content ops (Approved instances only). The cloud-wide settings are "Dieser Host"'s; every
  node carries its own copy (`Node.ProxyKind…`), edited through the SAME partial `_ProxyFields.cshtml`.
- **Two optional address layers (both off by default, `ProxyService`):**
  - **Automatische Adressen, per host** (`hosting.autoDomain.*` for "Dieser Host", `Node.AutoDomainEnabled/AutoDomainBase`
    per node): every instance gets `name.<base>` at THAT host's proxy (`Instance.HostDomain/HostRouteId/HostProvider`,
    route key `host-<publicId>`). The name comes from the CONTAINER (`HostingService.SlugFromStack`), not the site
    name the instance reports (often just "MatCMS"). Created at provisioning (`ProvisionRoutesAsync` → PendingRoute,
    adopted on the first beat) or later (instance card, "Adressen für N bestehende Instanzen anlegen", API/MCP).
    Needs a wildcard DNS record `*.<base>` to the host.
  - **Edge-Proxy for customer domains, cloud-wide** (`hosting.edge.*`; default: the SAME proxy "Dieser Host" uses):
    `PublishAsync` routes the customer domain at the edge (`Instance.ProxyVia = "edge"`, key `edge-<publicId>`,
    in-process — the edge sits on the cloud's host) instead of the site's host. Target, in order: the host address
    over https with the Host header rewritten (Caddy only — Matcad forwards the visitor's Host unchanged and REFUSES
    `rewriteHost`), a site on this host derived from its container, a node site at `Node.Address:port`. A move
    re-points the edge route (no DNS change); the host address is deleted on the old host and recreated under the new
    host's base. Switching the edge never moves existing domains silently: `MoveCustomerDomainsToCurrentWayAsync`
    ("N Kundendomains umstellen", confirm) removes each old route first. Removing or recreating a host address
    re-points an edge route that depends on it. Teardown (`InstanceRemovalService`) now deletes all routes after
    the container (best effort, failures reported) — before, routes outlived their site.
  - Hosting → Domains lists EVERY address (host addresses + customer domains + further domains, with their way and
    target + pending), GROUPED by instance: a header row per instance (`data-list-group`), its addresses below
    (`data-list-in`). admin-list.js treats header rows as non-items and shows one only while a row of its group is
    visible — any table can group this way. "Alle prüfen" checks further domains too (`ExtraRouteExistsAsync`).
  - **Further domains** (`InstanceDomain`, migration `AddInstanceDomains`): an instance has ONE main customer domain
    (`Instance.ProxyDomain`) and any number of further ones — `www.<domain>`, old domains — each `redirect` (301 to
    https://main, path kept; the default) or `alias` (same site). Invariant: a further domain lives exactly where the
    main domain lives (`Via` edge/host) and is re-published by `SyncExtraDomainsAsync` at the end of every successful
    `PublishAsync` — so a changed main name re-targets the redirects, a switched edge or a host move re-places them
    (`MoveRouteAsync` deletes the host-way ones on the OLD host first). No main domain, no further domains: adding
    one needs it, `UnpublishAsync` removes them (routes first), teardown deletes their routes (rows cascade).
    Redirects are their own proxy op `redirect` (`IProxyProvider.UpsertRedirectAsync`: Matcad target "redirect",
    permanent — and without an id Matcad UPDATES a route that already has the host, so www routes set up by hand are
    taken over; Caddy a `static_response` 301 with `{http.request.uri}`) — a node agent older than this image answers
    "unbekannte Proxy-Operation" until updated. Uniqueness (`DomainOwnerAsync`) spans main domains, host addresses and
    further domains, also for free host-address names. Publishing with `addWww`/`www: true` adds `www.<domain>`.
  - **Matcad of "Dieser Host" maintained from the cloud** (`MatcadAdminService`; tab "Matcad" on Hosting → Hosts →
    Dieser Host, loaded on demand; REST `/api/v1/hosting/matcad/…`; MCP `get_matcad`, `set_matcad_settings`,
    `save_/delete_matcad_provider`, `save_/delete_matcad_route`): Matcad's base domain + ACME e-mail, its DNS providers
    (per-type fields from Matcad's `/provider-types`) and every route it serves. Only this host — a node's Matcad
    answers only on the node, and its key travels only inside node jobs. Traps: Matcad's `/providers` returns
    credentials **in clear** — the cloud blanks every secret field (unknown type = all secret) and an empty secret on
    save keeps the stored one; a route the cloud created for an instance (host address, customer domain, pending,
    wildcard — matched by route id, ids are per Matcad so only routes known to live HERE count) is listed with
    `managedBy` and refused for edit/delete, or the instance would keep an id pointing at nothing; an edit keeps the
    route fields the cloud's form does not carry (basic auth, own ACME e-mail) from `/routes/manual`, and port-bound
    routes are not editable here at all. Matcad's own base domain is NOT a setting of its own any more: it FOLLOWS
    the instance-address domain (`hosting.autoDomain.base`) via `MatcadAdminService.SyncBaseDomainAsync`, called by
    every writer of that domain (host page, `PUT /api/v1/hosting/auto-domain`, MCP `set_auto_domain`); the Matcad
    tab only shows it. Three "Basis-Domain"-ish fields side by side (cloud address, instance domain, Matcad's)
    were unreadable — keep it to the two that mean something, labelled "Adresse dieser Cloud" and "Domain für
    Instanz-Adressen" (examples `sites.example.de` / `server2.example.de`, never `cloud.example.de`, which read as
    "the cloud's address").
  - **"Adressen dieses Servers"** (top of the Proxy tab of Dieser Host): the cloud's name, the instance addresses and
    the wildcard certificate, each RESOLVED on every visit (`Dns.GetHostAddressesAsync`, 3 s; the instance addresses
    through a probe name `matcms-dns-check.<base>` that only the wildcard record can answer) and compared with the
    cloud's own IP. A missing or mistyped record (`*.cloude2`) looked like "nothing happens"; now it says so.
  - The **Edge-Proxy tab** only shows with a node (or while the edge is still on, so it can be switched off): with
    one server it is the same proxy under another name, and operators switched it on not knowing what it was. Its
    page opens with what it is for.
  - **Wildcard certificate per host** (`hosting.wildcard.*` / `Node.Wildcard*`, `ProxyService.SetWildcardAsync`, op
    `wildcard` run ON the host): one certificate for `*.<base>` via DNS-01 instead of one per instance (Let's
    Encrypt ~50/week/domain). Caddy: an automation policy (`@id matcms-wildcard-…`) with the DNS module + the
    credentials the operator enters as key=value lines (field names are the MODULE's — hetzner: auth_api_token;
    encrypted, never shown again), the wildcard on `certificates.automate`, and `prefer_wildcard` where the Caddy
    still has that switch (2.8/2.9; newer ones use the wildcard on their own and answer "unknown field", which is not
    an error). The module must be in that Caddy (`caddy add-package github.com/caddy-dns/<name>`), else a clear
    message. Levels of the tls app are only created when the PATH is missing — a refused content is reported as is.
    Matcad: a wildcard route `*.<base>` with the DNS provider named as in Matcad (redirect to the cloud URL for
    unknown names); its credentials stay in Matcad. Tested against Caddy 2.11 with the hetzner module, and against
    Matcad 0.6 with netcup (provider created, wildcard route applied by its Caddy). For "Dieser Host" with Matcad the
    wildcard fields CHOOSE from Matcad's providers or create one inline with its type's fields (`WildcardFieldsView`) —
    the old free-text name + key=value credentials did nothing with Matcad (it only takes the name of a provider it
    has) and was the reason "netcup does not work". Slow DNS (netcup) needs Matcad's propagation delay (~600 s),
    settable on the Matcad tab.
  - **Visitor IP through two proxies:** the edge's source IPs (`hosting.edge.trustedIps`) are set as
    `trusted_proxies` on every Caddy host (on edge save, node address save, and after a host route may have created
    the server); Matcad cannot be set from outside. The CMS takes TWO hops under `MatCms:Proxy:TrustAll`
    (`ForwardLimit = 2`): the host proxy forwards "visitor, edge" and resets an X-Forwarded-For from anybody it does
    not trust.
- **Nodes (increment 4, `Services/Nodes/`)** — further Docker hosts. The node-agent is **this image** in
  `--node-agent` mode (`Program.cs` leaves before the web app is built, like `--self-update`): no DB, only
  the engine, its daemon and an OUTBOUND long poll to `POST /api/nodes/{id}/heartbeat` (`X-MatCMS-Node-Token`,
  SHA-256 stored, shown once). The protocol is cloud-internal (`NodeProtocol`, not `MatCMS.Shared`) — instances
  never see it, `CloudProtocol.Version` does not move. "Dieser Host" is **virtual** (`Instance.NodeId` null; its NAME is the setting `hosting.localName`, shown everywhere through `HostLabels` with the badge "Dieser Host" behind it — never write `T["nodes.thisHost"]` for a host name again; unique against the node names); a
  site found in a node's inventory is `InstanceHosting.Node` — kept apart from `Local` so everything that talks
  to the cloud's OWN daemon (removal, bulk/auto update, the `localhost:<port>` preview guess) cannot silently
  hit another machine. Callers keep one shape: `HostingActionsService`, `ProxyService`, `HostingService` call
  `NodeService.RunAsync` (enqueue → the long poll wakes the agent via `NodeSignal` → wait for the report,
  "läuft noch" past the timeout). The agent executes through the same engine (`NodeJobExecutor` →
  `DockerHostService`, `ProxyEngine`), so the guards run ON the node. Traps: a job is handed out ONCE (a lost
  report is a failed job, never a second container); a pending job expires after 2 min so a "stop" never fires
  late; the `proxy` payload carries the node's Matcad key → encrypted at rest, blanked when finished; pending
  provisioning routes are keyed per node (`InstanceService.PendingRouteKey`) because container names are only
  unique per host. Provisioning is ONE service call for UI/REST/MCP: `HostingService.ProvisionAsync`.
  Bulk and auto-update run through `HostingActionsService.UpdateAsync` for this host AND nodes. **Agent
  self-update** (`agent.update` job → `DockerHostService.SpawnContainerUpdateHelperAsync` → helper container
  `--update-container <id>` from the agent's own image, with its socket bind / endpoint env and networks, label
  `matcmscloud.agentupdater`): `UpdateContainerAsync(…, mustStayUp: 20 s)` rolls back when the new agent keeps
  restarting or exits — an agent that does not come up would take its whole node out of reach. A tag no registry
  knows falls back to a different local image under that tag (like the cloud self-update). The node page badges
  an agent whose version differs from the cloud's (`NodeService.AgentOutdated`). Docker.DotNet 3.125 HANGS on `tcp://` endpoints —
  `DockerHostService` translates them to `http://`; the agent uses a fresh Docker client per beat and per job
  (a client once got stuck after an archive extract) and bounds its daemon calls.
- **The node's page shows the agent and its start command** (overview tab, `Details.cshtml`): status, agent version, and `NodeService.AgentCommand(n)` with a `<TOKEN>` placeholder — the token is stored as a hash and exists in plain text only right after creating or rotating ("Neuer Token" there goes back to the overview and shows the whole command once). There are TWO composes, both EMBEDDED RESOURCES and both shown on the same card: `docker-compose.node-agent.yaml` (the agent alone — no proxy on the node; the edge then reaches the sites at `node address:port` over HTTP) and `docker-compose.node.yaml` (agent + Matcad + Caddy for a node that serves sites itself; an already running Caddy is used through the node's Proxy tab instead). `NodeService.AgentComposeAgentOnly` / `AgentCompose` fill them from its `name:` line on with the cloud address and node id filled in (`<TOKEN>` only right after creating/rotating, `<MATCAD-KEY>` always the operator's own); the REST/MCP create and token answers carry them as `composeAgent` and `compose`. Edit the file, never a copy in C#; the agent does NOT set up a proxy, it only executes the cloud's proxy jobs against the Matcad that is already there.
- **Node access guard ("Nur über den Edge erreichbar", `Node.EdgeGuard`/`EdgeGuardTokenEnc`, `ProxyService.SetEdgeGuardAsync`;
  node page → Proxy tab, REST `PUT /api/v1/nodes/{id}/edge-guard`, MCP `set_node_edge_guard`)** — the authenticated edge → node
  hop. The node's automatic host addresses (`name.<node base>`) answer only requests carrying the secret header
  `X-MatCMS-Edge`; everybody else gets 403 from the NODE's proxy. The edge's routes to those addresses send the header
  (`ProxyRouteOptions.UpstreamHeaders` + `RewriteHost`), so customer domains at the edge keep working and the node's own addresses
  stop being a way past the edge. Plumbing: `ProxyRouteOptions { RewriteHost, UpstreamHeaders, Guard }` travels in `ProxyOp.Options`
  to `IProxyProvider.UpsertAsync`; Caddy builds a `subroute` guard (`not header` → 403) as the FIRST handler of the route, Matcad
  sends `upstreamHost`/`upstreamHeaders`/`requireHeader`. Traps, all load-bearing: **fail closed** — an old Matcad ignores the unknown
  JSON fields and would publish a "guarded" route open, so `MatcadProvider.CanGuardAsync` asks `/api/v1/status` for the capability
  `routeGuards` (Matcad 0.9) and refuses without it, and after the POST the returned route must show the guard (`valueSet`) or it is
  deleted again; an agent OLDER than the cloud drops `ProxyOp.Options` without a word → `OptionsBlocker` never sends options to an
  outdated agent; the four Matcad properties are ALWAYS sent (null = clear, missing = keep on their side) so a dropped guard really
  goes; header values are validated (`ProxyRouteOptions.HeaderProblem`: Caddy's header matcher reads `*` as a wildcard and fills in
  `{…}` placeholders, secrets ≥ 16 chars of visible ASCII only — HTTP trims blanks at the ends of a header, so such a secret
  would lock everybody out); the guard header is **stripped before the request reaches the site** (Caddy `headers.request.delete`)
  so neither the instance nor a plugin or log ever sees it, which is also why it may not double as an upstream header (a Caddy
  node route strips it as soon as the node HAS a secret — `ProxyRouteOptions.StripHeaders` — so the switching-on/off window does not
  show it to the site either; a Matcad strips it only with its own guard, so there a window of one job remains); the ORDER
  keeps customer domains up — ON/rotate: instance by instance, ITS edge route learns the secret first and ITS host address asks for
  it second (an instance whose edge route failed keeps an open host address rather than locking its customers out); OFF: the node
  stops asking, then the edge drops the header; a rotation's gap is therefore one job long, not the node's whole instance list
  (measured: 12 instances went from 1.6 s to one job); `ProbeGuardAsync` asks every address WITHOUT the key and reports anything
  but 403 (the one check that does not trust a proxy to have stored what it was told). `Node.EdgeGuard` only says what was
  REQUESTED — `Node.EdgeGuardIssues` keeps what the last application could not do (shown on the node page, `edgeGuardIssues` in
  the API); a node that is offline refuses any change (every step would be a 45-second wait). **The guard covers the addresses at
  the node's proxy only — the published container ports (the node's port range) stay open unless a firewall closes them.**
  Instances without a customer domain at the edge are closed to everybody (warned about when switching on). With the guard on, the edge may ONLY reach the node's host address (the plain
  `address:port` fallback is refused in `EdgeTargetAsync`), which is why the guard needs an edge that can rewrite the Host header
  (Caddy, or Matcad with `routeGuards`). The secret is per node, encrypted, never shown and never rides a backup.
- **Moving between hosts (increment 5, `Services/Nodes/MigrationService.cs`)** copies the DATA VOLUME 1:1 —
  NOT backup/restore, which would give the site a new identity (a restore keeps the fresh container's `cloud.*`).
  Stop → export (archive API, stopped container) → source uploads / target downloads via
  `/api/nodes/{id}/transfers/{transferId}` (only the running move's own source/target) → target creates the
  same container seeded before first start → verified by the INSTANCE beating from the target → proxy route moved
  (delete old host first, then publish) → source retired (renamed, restart "no") or removed on request. The
  invariant: one identity never runs twice — rollback removes the target BEFORE restarting the source; if it
  cannot, the source stays stopped. `MigrationWorker` runs moves one at a time and settles interrupted ones on
  startup (rollback, except past verification). Teardown on nodes goes through `InstanceRemovalService`
  (`InspectAsync`/`RemoveAsync` pick the host). Classification falls back to the reported host name (Docker's
  short id) and stores the id the DAEMON confirmed — nested Docker made old CMS versions report an outer volume id.

### Removing an instance — who owns the container

`Instances/Delete` is the page; the operator API (`DELETE /api/v1/instances/{publicId}?mode=…`, `DELETE …/removal`
to cancel a wait) and the MCP tools `remove_instance` / `cancel_instance_removal` reach the same code through
`InstanceRemovalService.RemoveByModeAsync` — same ways, same guards. What differs: no confirmation screen, so
**`mode` has no default** (a bare call must not pick a way) and EVERY way needs the key's `CanRestore` as well as
`CanManageHosting` — unregistering included, because the backups (rows AND files) go with the record on every way (a
site that was only unregistered keeps running and gets 401 on each heartbeat until it is disconnected on its side).
Verified against a throwaway cloud + real containers: all instance tables cascade; `NodeJobs.InstanceId` has no
foreign key and stays (job history). It offers **three destructive ways** (remove the container and
keep the volumes / remove both / take a backup first and then remove both) and, for everything else,
plain **unregistering**: the cloud forgets the instance and the site keeps running.

The removing itself is **not** in the page: it is `Services/InstanceRemovalService.cs`, because the
third way is finished minutes later by `InstanceMonitorService` and two implementations of "delete a
customer's site" would be two chances to get the guards subtly different.

**`Hosting == Local` does NOT mean "ours".** Local only says the container sits on the daemon we can
reach, which is equally true of a site somebody started by hand next to us. The answer is
`DockerHostService.ManagedLabel` (`matcmscloud.managed`), stamped by `HostingService` on everything
the cloud creates itself and re-read from the daemon on **every heartbeat** into
`Instance.CloudManaged` — so a site that moved falls back to "not ours" instead of keeping a licence
to delete something it no longer is. An instance that only joined with a code may be unregistered;
its container is never touched, and the two destructive options are not rendered for it at all.

Two traps, both load-bearing:

- **Nothing derives the target from a name.** The volume name is derivable on paper
  (`HostingService.StackName(...) + "-data"`), but the display name is editable on the instance page,
  so a re-derived name can point at something else entirely. `InspectTeardownAsync` reads the mounts
  off the container that is actually about to be removed. The confirmation form carries the container
  id only so the POST can check it still describes what the operator was shown — the id it acts on
  comes from the record and the daemon again. A confirmation screen that hands its own answer back as
  the instruction is how the wrong container gets removed.
- **`ContainerRemoveParameters.RemoveVolumes` does not remove NAMED volumes.** It is
  `docker rm --volumes`, which only clears anonymous ones, and an instance's data volume is named.
  Relying on it reports "completely removed" while the customer's database is still on disk. Named
  volumes are removed one by one, explicitly, *after* the container (a volume still in use cannot be
  removed), and whatever survives is reported by name rather than swallowed.

Cloud-side backups hang off the instance row and **cascade with it on every way**, including the one
that keeps the volumes — so the page says how many will go. The files go too: after the record is deleted
`BackupStore.DeleteInstanceFolder` removes the instance's whole backup folder (best effort — a file that cannot be
deleted lands in `FindOrphansAsync` as before; archived backups live in a sibling folder and are never touched).

### The third way: back up first, then remove

Confirmed now, carried out later. `ScheduleWithBackupAsync` only asks the instance for a backup and
records `Instance.PendingRemovalMode`; `InstanceMonitorService` finishes the job on a later tick.

**The gate is the FILE, and nothing else.** `InstanceService.ArrivedBackupAsync` asks for a
`CloudBackup` row carrying the id of *this* request whose bytes are on our disk. Three near-misses
that all look like an answer and are not:

- *"We asked."* Obviously not enough, and the reason this way did not exist before.
- *"The instance reported success."* The upload is a separate request that can still fail afterwards.
  `BackupReport` is recorded for the operator to read and is never what the removal decides on.
- *"A backup arrived after we asked."* A site that was offline for a week uploads last week's file the
  moment it returns. Hence `PendingBackup.RequestId`, echoed on the upload in
  `CloudProtocol.BackupRequestHeader` and stored as `CloudBackup.RequestId`. A counter, not a
  timestamp: it survives JSON, an HTTP header and two SQLite round trips as itself.

**There is no deadline, and there must never be one.** Nothing turns the wait into a removal after
some period — that would be the exact accident the way exists to prevent. It ends when the backup
arrives or when an operator takes it back (`CancelPendingAsync`, always available). What the clock
does instead is *tell somebody*: after `InstanceRemovalService.WaitNoticeAfter` (6 h) the operator
gets one mail saying the removal has not happened and why. A reported failure ends the request
outright rather than being re-asked every beat — a backup takes minutes and holds up the site's
heartbeat while it runs.

**The backup survives the removal, or the removal does not happen.** This is the trap that would have
made the whole way pointless: the backup it just took hangs off the instance row and would cascade
away with it. So the file is lifted into `ArchivedBackup` — a table with **no foreign key**, which
therefore cannot be cascaded — and the bytes move to `appdata/backups-archive/<id>/`, a *sibling* of
the live folder so neither the quota pruner nor the orphan finder can reach them. Nothing prunes the
archive. If archiving fails, nothing is removed. Found afterwards under **Backups → Archiv**, with the
former instance's name, its public id and the reason. Only that one backup is kept; the instance's
others go the way they go on every other route, and the page says so.

**The request is silenced by the file too.** `HeartbeatAsync` asks `ArrivedBackupAsync` before it
offers `PendingBackup` again. Without that the request stands in every response and the instance
builds a fresh backup every minute — fifteen of them in fifteen minutes, which is how it was found.
Deliberately the same question that releases the removal, so there are never two opinions about
whether a backup exists; it also makes it self-healing, because a file that disappears is asked for
again.

**The way is hidden for an instance older than protocol 11** (`InstanceService.IsOutdatedProtocol`),
and refused server-side as well. Such an instance does not know the field and ignores it, so the wait
would stand for ever on a site that is running perfectly well — the one state where "nothing happens,
visibly" is still the wrong answer, because nothing CAN happen. This matters during a staggered
rollout, when the cloud is necessarily updated before its instances.

A backup can also be requested on its own, from the instance's Backup tab, with no removal attached.
That is the ordinary use — the removal way is a *user* of it, not the reason for it.

**An operator can also UPLOAD a backup ZIP** from their own machine on that same tab
(`Details.OnPostUploadBackupAsync` → `BackupStore.StoreAsync` with origin `upload`), optionally
marking it for restore in the same step. It is stored and restored by the exact same path as an
instance-pushed one — there is deliberately no second format and no second restore route — so the
instance downloads and applies it on its next beat, and `ContentTransferService.ImportAsync`
preserving the `cloud.*` keys is what makes uploading even a foreign site's backup safe (it cannot
hand this container another identity). The detail page carries `[RequestSizeLimit]` /
`[RequestFormLimits]` at `BackupStore.MaxUploadBytes` because a backup with media dwarfs the
framework's 128 MB multipart default and Kestrel's 30 MB body cap; the real ceiling is still the
streaming guard in `StoreAsync`.

### Operator API (`/api/v1`) & API keys

A **key-authenticated** surface for driving the backup cycle from outside — pull a site's backup,
upload an edited one, restore it live — without a cookie session. It is the operator counterpart to
the instance API: same "anonymous at the transport level, authenticated by a secret" shape, its own
rate-limit policy (`operatorApi`), and it goes through the **same `BackupStore` / `InstanceService`**
the admin UI uses. There is no second restore path and no second backup format.

- **`ApiKey`** (`Models/ApiKey.cs`, `Services/ApiKeyService.cs`): stored as **SHA-256 only**, shown
  once, with a clear `Prefix` for the list — exactly like an instance token (`ApiKeyService.Hash`
  mirrors `InstanceService.HashToken`). Rights that were deliberate product decisions:
  **`CanRestore`** gates the one destructive call (pull/upload is the base right; overwriting a live
  site must be granted on purpose), **`CanManageProfiles`** gates all profile writes + instance↔profile
  assignment, **`CanManageStore`** gates all store writes (a store edit reaches every profile that
  selected the entry — even wider than one profile — so it is its own right), and **`AllInstances` +
  `ApiKeyInstance` scope** limits a key to named instances. A scoped key with no rows reaches nothing, on
  purpose — a mis-created key is inert, not accidentally global. Managed under **Admin → API-Schlüssel**
  (`Pages/Admin/ApiKeys/`); revoking keeps the row (a key that could restore a site is worth an audit
  trail), deleting cascades its scope.
- **Auth**: `Authorization: Bearer <key>`. `ApiCallerAsync` resolves the key or returns 401;
  `ApiInstanceAsync` resolves the target instance and returns the SAME 404 for "does not exist" and
  "outside this key's scope", so a scoped key cannot enumerate instances by 404-vs-403.
- **Endpoints** (all `/api/v1`, `Program.cs`): `GET instances`; `POST instances/{publicId}/backups/request`
  (fresh backup, returns the `requestId` to correlate the arriving file); `GET …/backups` (list, with
  `requestId` + restore state for polling); `GET …/backups/{id}/download`; `POST …/backups` (upload the
  raw body, origin `api`, Kestrel cap lifted like the instance upload); `POST …/backups/{id}/restore`
  (gated on `CanRestore`). Restore is still only MARKED — the instance downloads and applies it on its
  next beat and reports back, which the list then shows.
- **Backup WITH users** (`Api/BackupUsersApi.cs`, `POST …/backups/request-users`, MCP `request_backup_with_users`,
  `CanRestore`): ordinary backups never carry the site's accounts (`BackupOptions.Users` is opt-in), so a site moved
  by backup/restore had nobody but admin/admin. `Instance.BackupUsersRequestId` marks which request wants them and
  rides as `PendingBackup.IncludeUsers`; it is set BEFORE the request id is bumped so no beat sees the request
  without it. On import users stay add-only for existing accounts — the one exception is a default `admin` whose
  password still verifies as "admin": that is an open door, not an owner, and gets the backup's account.
- **Profile management** (`Api/ProfileApi.cs`, `MapProfileApi`): list/read profiles and edit every payload
  (settings, SMTP/translation groups, users, components, templates, mail-templates, plugins, AI flags) and
  assign instances — mirrors the admin Profile pages field for field through the SAME `ProfileService`, so
  every write bumps `TouchAsync`. Reads need any key; writes need **`CanManageProfiles`**. The work is
  **`Services/ProfileOpsService.cs`**, shared with the MCP **`Mcp/ProfileTools.cs`** (30 tools, same operations; plugin
  upload/download stays REST) — `ProfileApi` is transport only (key, rights, status codes), so the two cannot drift.
- **Store management** (`Api/StoreApi.cs`, `MapStoreApi`) over `/api/v1/store`: the cloud-wide catalogue of
  templates/components/mail-templates/plugins. All writes go through **`Services/StoreService.cs`** (shared
  with the MCP `StoreTools`), which maps the input AND bumps every profile that SELECTED the changed entry
  (the same rule as the admin Store pages' `TouchUsersAsync` — without it a store edit reaches nobody).
  Reads need any key; writes need **`CanManageStore`**. Plugin bundles travel as the raw ZIP (kept REST, not
  MCP). One `dotnet ef` trap learned here: `migrations remove --no-build` operates on the STALE snapshot and
  removed the wrong (previous) migration — build first, and verify the generated `Up()` before committing.
- **Authorization Code connector (native "Sign in")** — for a client that redirects a browser (a ChatGPT
  custom GPT action). Registered clients live in `OAuthClients` (`Models/OAuthClient.cs`,
  `Services/OAuthClientService.cs`: `client_id` `mcc_…`, secret `mcs_…` stored SHA-256-only, an **exact**
  redirect_uri allowlist), managed under **Admin → ChatGPT-Connector** (`Pages/Admin/OAuthClients/`,
  Admin-only). Flow: the client sends the browser to **`/oauth/c/authorize`** (`Pages/OauthConnect.cshtml`,
  Admin-only, ALWAYS an explicit consent click — no silent auto-approve, since approval mints a full-access
  key), which issues a PKCE/redirect-bound single-use code (`OAuthCodes.IssueConnector`, memory); the client
  exchanges it at the **`authorization_code` branch of `/oauth/token`**, authenticated by its own secret
  (`client_secret_post` or HTTP Basic), and receives a full-access operator `mck_` key. Distinct from the
  instance-SSO `/oauth/authorize` (client_id = instance PublicId, returns userinfo). Surfaced from the
  **KI tab of *Einstellungen*** ("ChatGPT verbinden"). (A Device Authorization Grant once lived here too but
  was **removed** — nothing consumed it once the MCP server shipped: ChatGPT uses this connector's OAuth,
  other MCP clients paste an operator key. Don't re-add it without a real browserless-CLI use case.)
- **"Mit ChatGPT anmelden" — the AI provider `chatgpt`** (`Services/ChatGptAuthService.cs` = the cloud's token store around the SHARED
  `MatCMS.Shared/Ai/ChatGptAccount.cs`, which also does the calls (the old `ChatGptClient.cs` is gone); the API-key provider is the shared
  `ChatCompletionsClient` — a CMS uses both for its OWN connection without a cloud; UI in the KI tab
  of *Einstellungen*, `wwwroot/js/chatgpt-login.js`; REST `/api/v1/cloud/ai/chatgpt[/login]`, MCP `start_chatgpt_login` /
  `get_chatgpt_login` / `logout_chatgpt`, rights = the cloud-settings rights). The cloud signs in to a ChatGPT account the way
  Codex CLI and Hermes do — the OAuth **device code** flow — and `AiService` then sends the relayed calls through that account
  instead of an API key (`ai.provider = chatgpt`, model = a slug the account offers). This is the OPPOSITE direction of the
  connectors above (there ChatGPT calls the cloud; here the cloud calls ChatGPT). The flow, from the Codex/Hermes sources:
  `POST {issuer}/api/accounts/deviceauth/usercode` `{client_id}` → `device_auth_id`, `user_code`, `interval`; the human types
  the code at `{issuer}/codex/device` (15 min); `POST …/deviceauth/token` is polled (403/404 = not yet) → `authorization_code` +
  `code_verifier`; `POST {issuer}/oauth/token` (form, `redirect_uri={issuer}/deviceauth/callback`) → id/access/refresh token;
  refresh = the same endpoint with `grant_type=refresh_token`; calls go to `POST chatgpt.com/backend-api/codex/responses`
  (`store:false`, `stream:true`, system text as `instructions`, `ChatGPT-Account-ID` from the access token's
  `https://api.openai.com/auth` claim) and come back as an SSE stream that `ChatGptClient` collects into an `AiResponse`.
  **Unofficial**: the client id is Codex's public one (`app_EMoamEEZ73f0CkXaXp7hrann`) and the backend is undocumented; OpenAI's
  own "Sign in with ChatGPT" program is partners-only, loopback-redirect and forbids `backend-api` — not usable for a server. If
  OpenAI changes the route the sign-in stops and the API-key provider is the way out. Traps, all load-bearing: refresh tokens
  **rotate and are single-use** — `ChatGptLoginState` (singleton) holds the lock, the token is re-read inside it, a refused
  one is marked `Dead` and never replayed, and a transient failure (network, 5xx, 429) must not kill the sign-in; the tokens
  live in ONE encrypted setting `ai.chatgpt.tokens` that is in no settings section — not editable by the API, not in a
  configuration backup (a copy on another cloud would invalidate this one on its first refresh); the login is polled lazily
  (each status call asks OpenAI at most once per interval — no background task); OpenAI's edge answers HTTP 530 to a default
  library User-Agent, so every request names itself (`MatCMS-Cloud/…`, `originator: matcms-cloud`); the endpoints can be
  pointed at a stand-in with `MatCmsCloud:ChatGpt:Issuer|BackendBase|MinPollSeconds` — a test hook, not an operator setting.
  The backend takes no length cap, so an instance's `MaxTokens` is not passed on; one account serves ALL approved sites, so
  the per-profile token budget stays the only brake.
- **AI profiles** (Einstellungen → KI, `Services/AiProfileService.cs`, page `Settings/AiProfile`): several provider connections saved side by side
  (`ai.profiles`, keys SecretProtector-encrypted, in NO settings section and no configuration backup — this key ring only), ONE active. Activating
  COPIES the profile into the live keys `ai.provider/model/baseUrl/apiKey`, so `AiService`, the settings API/MCP and the configuration backup are
  unchanged. "Active" is CHECKED, not only remembered (`ai.activeProfile` counts while the live keys still hold its values) — a change through
  the API or a restore shows as "Eigene Einstellung (kein Profil)" instead of a profile that claims values it no longer has. A cloud from before
  profiles shows its live connection as the one profile. Every ChatGPT profile has its OWN sign-in (`ai.chatgpt.tokens.{profile}`, signed in
  on the profile page, `ChatGptAccounts.For`); activating one sets `ai.chatgpt.account`, which the DI `ChatGptAuthService` (relay, REST, MCP)
  follows. The old single sign-in (`ai.chatgpt.tokens`) is moved to the first profile that reads it. The KI tab has no ChatGPT card any more. "Modelle laden" = the shared
  `ChatCompletionsClient.ListModelsAsync`. The OAuth connector card moved to the API tab (access TO the cloud, not the cloud calling a provider).
- **The AI relay serves the site's AI assistant** (protocol 18; the assistant itself is the CMS's, see the root `CLAUDE.md`). What the
  relay does for it in `AiService.CompleteAsync`: a cap of 16 000 completion tokens and 280 s (a REASONING model — DeepSeek, o-series,
  gpt-5 — spends the cap on thinking first; with the old small caps it answered with an EMPTY text, reported as success, which is why
  the old editor actions "did nothing"; an empty answer is now an error naming the length limit). A 400/422 that names `max_tokens`
  (→ `max_completion_tokens`), `temperature` (→ left out), `response_format` (→ no JSON mode) or a picture/file part (→ text only, with
  `AiResponse.Note`) is retried without it, each switch once. `AiRequest.Json` asks for JSON mode; `AiMessage.Attachments` (images, PDF,
  base64) become `image_url`/`file` parts (chat completions) or `input_image`/`input_file` (ChatGPT account); `RelayAsync` bounds them
  (≤ 8, ≤ ~10 MB each, whitelisted types). The profile's per-action guides now have `assistant` (replacing `pagegen`/`sitegen`, whose old
  text the KI tab shows in the new field until it is saved) and `plugin:bot` (the visitors' chat bot; any `plugin:{key}` reaches that
  plugin's AI calls — entries the form has no field for are kept on save). `ai.instruction` reaches EVERY use of AI on the site, the bot
  and plugins included; after it comes the site's own "Über diese Website" (root `CLAUDE.md`, "Three layers").
- **MCP server (`/mcp`)** — a remote **Model Context Protocol** server so an AI client (ChatGPT, Claude,
  Cursor) drives the cloud directly, instead of hand-wiring HTTP calls. Built INTO this app (official
  `ModelContextProtocol.AspNetCore` SDK, HTTP/streamable transport, `app.MapMcp("/mcp")`), **not** a
  separate project or image — it needs the same DB, services and key auth, and the cloud is the only node
  an outside client can reach. Tools live in `Mcp/*Tools.cs` (`[McpServerToolType]` / `[McpServerTool]`),
  discovered by `WithToolsFromAssembly()`. **Auth is the same operator key as `/api/v1`**: a `UseWhen`
  branch on `/mcp` validates `Authorization: Bearer <mck_…>` on every request (via `ApiKeyService`), stashes
  the key in `HttpContext.Items`, and `Mcp/McpContext` hands it to the tools; a missing/invalid key gets a
  401 whose `WWW-Authenticate` points at `/.well-known/oauth-protected-resource` (RFC 9728), which points at
  the connector auth server already advertised under `/.well-known/oauth-authorization-server` — so ChatGPT's
  OAuth connector flow works against the SAME connector endpoints. Every tool is **scoped to the key**
  (`ApiKeyService.CanAccess`, same opaque "nicht gefunden" for unknown vs out-of-scope as `ApiInstanceAsync`)
  and restore is gated on `CanRestore`. **Stage 1 mirrors the operator API's ACTIONS only**: `list_instances`,
  `get_instance`, `list_backups`, `request_backup`, `restore_backup` — all through the SAME
  `InstanceService`/`BackupStore` as the UI and REST. The raw backup **download/upload stays REST** on
  purpose (streaming a multi-MB ZIP through a chat model is pointless).
- **MCP content ops (Stage 2, Increment 1 — built).** Changing a connected site's CONTENT does NOT ride the
  profile rollout (content is per-site; abusing `Profile.Revision` would thrash every sibling). It is a
  separate pull-based channel modelled on the pending-backup flow: `Mcp/ContentTools.cs` (`create_page`,
  `get_content_op`, restore-right-gated) enqueues a `ContentOp` (`Models/ContentOp.cs`, table `ContentOps`,
  migration `AddContentOps`); `InstanceService` offers the pending ops on the heartbeat response
  (`HeartbeatResponse.ContentOps`, only to `Approved` instances speaking protocol ≥ 15) and folds the
  instance's `ContentOpReports` back (marks each done, logs `InstanceEventKind.ContentOp*`, prunes >2 days).
  The op carries **intent as JSON, never code**; the INSTANCE re-validates and applies it through its OWN
  writer (`MatCMS/Services/ContentOpApplier.cs` → `BlockGenerator.ValidateBlocks` + the add-only page
  writer) and reports on its next beat (`CloudState` holds the outcomes between beats). Add-only (slug
  dedupe → `skipped-exists`), so a re-offer after a lost report is idempotent.
  **This bumped `CloudProtocol.Version` 14 → 15 — cloud and instances must deploy together.**
- **Shop tools ride the same channel** (`Mcp/ContentTools.cs`: `create_product`, `create_coupon`, `list_shop_orders`, `update_shop_order`, `set_product_variants`, `create_shop_attribute`, `set_product_attributes`). They enqueue PLUGIN operations (`product.create`, `order.list`, `order.update`, `variant.set` …) that the instance's shop plugin answers; an operation that READS answers with `data`, which the instance's `ContentOpApplier` returns as the report's `ResultJson` (so `get_content_op` shows it as `result`). Orders hold personal data, so even `list_shop_orders` needs the restore right (not read scope). No REST twin yet: like the other content ops these are MCP-only.
- **Every plugin operation, generically** (`Mcp/PluginOperationTools.cs` `list_plugin_operations` / `run_plugin_operation`, REST
  `GET /api/v1/instances/{id}/plugin-operations`, `POST …/plugin-operations/{name}` with the arguments object as the body, and
  `GET …/content-ops/{opId}` — the first REST twin of `get_content_op`; all through `Services/PluginOperationService.cs`). The site reports its
  catalogue on the heartbeat only when it changed (`HeartbeatRequest.PluginOperations`, `MatCMS.Shared/PluginOperationInfo.cs`); the cloud
  keeps the last one (`Instance.PluginOperationsJson` + `PluginOperationsAt`, migration `AddInstancePluginOperations`) — the list answers at
  once, a run is a content op whose kind is the QUALIFIED name (`shop.product.create`). Rules: only a listed name (internal undo helpers are
  never listed), writes AND personal data (reads of orders included) need `CanRestore`, a core content-op kind is refused, a write is queued
  as overwrite (so "Backup vor KI-Änderung" applies). A site that never reported a catalogue (older version) is told so — no protocol bump,
  the field is additive. The hand-written shop tools above stay for the clients that use them.
- **MCP reads + edits (Stage 2, Increment 2 — built).** Reading existing content does NOT parse a backup in
  the cloud (that would duplicate the content format the instance owns — the exact coupling the repo avoids).
  Instead **reads flow through the same content-op channel**: `list_pages` / `get_page` enqueue a `pages.list`
  / `page.read` op (NOT restore-gated — reading is not writing); the INSTANCE serializes its own content and
  returns it in `ContentOpReport.ResultJson` (additive field), which the cloud stores on `ContentOp.ResultJson`
  (migration `AddContentOpResult`) and `get_content_op` hands back to the client. Editing: `update_page_blocks`
  enqueues a `page.updateBlocks` op (`Overwrite=true`, restore-gated) — the instance re-validates the new
  blocks and edits the page (since protocol 19 a PATCH by block id — see "MCP/API safety rules" below). Reads/edits are therefore **asynchronous** (one heartbeat
  round-trip): the tools return an `opId`, the client polls `get_content_op`.
- **MCP posts + safety (Stage 2, Increment 3 — built).** `create_post` enqueues a `post.create` op; the
  instance applies it add-only, and — because `Post.ContentHtml`/excerpt are AI-supplied HTML rendered raw —
  **sanitises them first** via `MatCMS/Services/SafeHtml.cs` (the `HtmlSanitizer` library, NOT a hand-rolled
  scrubber; drops scripts/`on*`/`javascript:`). **The same sanitiser also runs in `BlockGenerator.ValidateBlocks`
  on any `rich` (RichText) block field** — those are rendered raw (`@Html.Raw`), and that validator is the
  one path every model-generated block goes through (in-app AI generators AND MCP `create_page`/`update_page_blocks`),
  so a generated richtext block cannot carry a `<script>` onto a live page (verified end-to-end). The
  **`Profile.BackupBeforeAiChange`** flag (migration
  `AddBackupBeforeAiChange`, checkbox on Profiles/Edit's KI tab) rides each write op as
  `PendingContentOp.BackupFirst` (set by `InstanceService` from the profile, only for write ops, read live at
  offer time — no revision bump); when set, the instance takes ONE local restore point
  (`BackupManager.RunAsync(cfg, "ai-pre")`) before applying the beat's ops (best-effort: a failed backup is
  logged and the ops still apply). **`create_form`** (add-only, field list as JSON), **`set_setting`**
  (one site setting; refuses `SettingKeys.Cloud` keys, same guard as the sync applier) and the
  **cloud-orchestrated cleanup** (`analyze_cleanup` read → `apply_cleanup` restore-gated) are now built too —
  all content ops applied by `ContentOpApplier` (`form.create` / `setting.set` / `cleanup.analyze` /
  `cleanup.apply`). Cleanup runs the instance's OWN `CleanupService` (the same one behind the CMS's
  `Admin → Aufräumen` page), so "unused" is judged with the full content model, never a parsed backup;
  `apply_cleanup` re-checks "still unused" before deleting and rides `BackupBeforeAiChange` for a pre-backup. See
  `docs/mcp-stage2-content-channel.md`.
- **MCP/API safety rules (2026-11-27, from a review of the MCP surface)** — each one closed a real hole, keep them:
  - **Profile reads are not "any key"**: the join code (an enrolment secret — with AutoApprove it registers an approved site
    that receives the whole configuration) is shown only to `CanManageProfiles`; a key scoped to instances sees only their
    profiles and, in them, only its instances (`ProfileOpsService.ListAsync/GetAsync/EffectiveAsync/RecommendedAsync(id, viewer)`,
    `viewer == null` = the admin UI). REST and MCP pass the key.
  - **`get_content_op` hands out a result only with the right its op needed**: without `CanRestore` only `pages.list`,
    `page.read`, `cleanup.analyze` (`MatCMS.Shared/ContentOpRules.ResultNeedsOnlyReadScope`) — an `order.list` answer holds
    customers' data and was readable by any in-scope key by its op id.
  - **`set_setting` refuses `code.*`, `security.*`, `sso.*`, `smtp.*`, `mail.transport`, `members.selfRegistration`,
    `site.canonicalUrl`, `site.behindHttpsProxy`, `site.domainRoutes`, `ContactRecipient`** (`ContentOpRules.IsRefusedSetting`, ONE
    list for both sides; the cloud refuses early, `ContentOpApplier` refuses again — the site is the boundary). A model reading
    untrusted page text must not plant a script, change who can sign in, or send mail (reset links point at the canonical
    address) somewhere else; people set those in the site's admin, the profile rollout or a restore. The cloud's OWN address
    push is its own op `site.address` (`InstanceService.EnqueueAddressAsync`: https origin only, two keys only; a site below
    protocol 19 still gets the two `setting.set` ops). A generic operation tool must never let a client queue a core kind.
  - **`update_page_blocks` is a PATCH by block id** (protocol 19, `CloudProtocol.BlockPatchSince`; refused for an older site,
    which would still replace the page): `page.read` hands out each top-level block's `id`, `editable` text fields and
    `children` count; a block sent with its id keeps every field it does not send (only validated text fields are written over
    its data, under the field's own id in any casing; "" clears; an id may come as a string; a doubled id is reported) and its
    children; a block without id is new; unnamed blocks stay unless `removeMissing` — a payload WITHOUT the key (an older cloud)
    means the old replace, or every edit of such a cloud would double the page. The raw-HTML block is not in
    `BlockGenerator.AllowedBlocks` any more (neither created nor edited — the assistant's rule). It used to replace the
    page with what `BlockGenerator.ValidateBlocks` kept — every picture, link, list, nested block and everything after block 12
    was lost on a read → edit round trip. `create_page`'s `showInNav` now adds a header menu entry (the menus are MenuItems only).
  - **Who asked is written down**: `ContentOp.RequestedBy` (`mcp:<key name>`, in the instance log line), restores requested over
    REST/MCP log `InstanceEventKind.RestoreRequested` with `api:`/`mcp:<key name>`, removals log the caller in the cloud's own log
    (the instance's events go with its record). `McpContext.Actor` is the MCP spelling.
  - **Connector keys belong to their client**: `ApiKey.OAuthClientId` is set when `/oauth/token` mints a key and the key's name
    names the admin who approved it; revoking or deleting the client (Admin → ChatGPT-Connector) revokes its keys. Keys minted
    before this carry only the client's name and are matched by that name (`Connector: {client} · `). The plugin bundle download (`…/plugins/{key}/download`) asks
    `ProfileOpsService.MayReadAsync` too. The metadata no longer advertises
    `none` as a token-endpoint auth method (it never worked). Migration `McpAuditAndConnectorKeys`.
  Tests: `ProfileReadAccessTests` (cloud), `ContentOpChannelTests` (site).

## Backlog

- **Provisioning new MatCMS instances** via **MatOS** + **Matcad**: MatOS already installs apps as
  containers from Compose templates with a port pool and stamps Matcad's labels
  (`matcad.enable=true`, `matcad.host=<slug>-<instance>.<BaseDomain>`, `matcad.port=<internal>`) on
  a shared Docker network, so every install gets its own subdomain and multiple installs of the same
  app don't collide. The cloud should drive that path — create the instance record, have MatOS
  create the container, then seed it from a profile (backup ZIP restore + plugin bundles) and claim
  it automatically. Read `../MatOS/README.md` and `../MatOS/src/MatOS.Web/{Api,Docker,Engine}` before
  designing this; MatOS's App Store / template engine is itself only at milestone M2.
- Guided update execution for **remote** instances (instance-side self-update triggered over the
  heartbeat channel).
- Cloud-hosted backup storage per instance (Matmon.Cloud's `/api/instances/{id}/backups` +
  account-scoped restore is the blueprint).

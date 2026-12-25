# CLAUDE.md

Guidance for working in this repository. Keep it in sync with the code: update it whenever architecture, interfaces or conventions change.

## What MatBiz Desktop is

The **desktop client of MatBiz** (the modular ERP, repository [MatBiz](https://github.com/Real-TTX/MatBiz)) for **Windows and macOS**. The server is the
truth: it holds the data, the rules and the documents (PDF, e-invoice); this program shows them and keeps a cache on the computer. The plan and its packages
(`D-01` … `D-11`) are in the main repository under `docs/rebuild`.

**State: records, documents, stock and purchases (packages D-01 to D-07).** The program starts, installs and updates itself, checks itself and draws its windows as pictures. It signs in at a MatBiz server in the
browser, keeps its connections, names the company in the title bar and keeps a copy of its records in step with the server. The menu, "Heute" and the search are the server's; the contacts, the
items, the quotes, the orders, the invoices with their credit notes, the delivery notes, the orders to suppliers and the stock have lists and forms here, every other entry of the menu opens in the browser. Mails with a document
are written there too, locations and the terms of a supplier are kept there.

Stack: **.NET 10**, C#, **Avalonia 11.3** with **MatDesktop** (the desktop toolkit of MatDesign), SQLite (Microsoft.Data.Sqlite), and the packages `MatBiz.Domain`
and `MatBiz.Contracts` of the main repository. The scaffold (setup, updates, autostart, tray, self test, snapshots, CI) is the one of the owner's other desktop
apps; the app follows MatDesign's rules DESK, TRAY and SETUP (`docs/DESKTOP.md` there).

The product is called **MatBiz** everywhere; "MatBiz Desktop" stands only in About (Matthix.Apps `docs/NAMING.md`).

## Build / run / test

- `dotnet build MatBiz.slnx` – expected: 0 warnings, 0 errors. On Windows the projects target `net10.0-windows10.0.19041.0`, elsewhere `net10.0`
  (`DesktopTargetFramework` in `Directory.Build.props`).
- **Packages**: `MatBiz.Domain` and `MatBiz.Contracts` (`MatBizDomainVersion`, `MatBizContractsVersion` in `Directory.Build.props`) and the `MatBill.Domain` they build
  on come from GitHub Packages (`nuget.config`). `NUGET_AUTH_TOKEN` must hold a token with `read:packages`. Without one: pack them from the main repository into a folder and restore
  with a config of your own outside this repository (`-p:RestoreConfigFile=<file>`); never change `nuget.config` for that.
- `dotnet test MatBiz.slnx`:
  - `tests/MatBiz.Tests` (no UI): `PlatformTests` (install options, autostart, setup, macOS bundle, updates from the launcher), `UpdateChannelTests` (checksum, a package that was
    replaced meanwhile, an installation that failed), `StorageTests` (settings, database, device key), `ConnectionTests` (sign-in, connections, company, late answers, the key nowhere but in its store, against `FakeMatBiz`, a server in memory), `ProblemReportTests`, `WorkflowTests` (who may write in the CI),
    `SyncTests` (the cache and the sync) and `RecordTests` (changes), both with the invented kind of `FakeNotes`; `NavigationTests` and `ShellServiceTests` (menu, "Heute", search);
    `DocumentTests` (sums, drafts, actions, the kept PDF) and `DocumentAnswerTests` (what an answer brings onto a document somebody types in, the rules and rights of the server, the kept files) against `FakeDocuments`; `StockTests` and `PurchasingTests` (bookings, stocktakes, receipts, the proposal, delivery notes) against `FakeStock`, a stock that counts; `ContactTests`, `ItemTests`, `LookupTests` and `AccessTests` (every service refuses without the right or the server) against the contacts and items of `FakeModules`.
  - `tests/MatBiz.UiTests`: the UI rendered headless. `WindowTests` (first start, menu and keys, the tray option off and on, resetting, the setup's options, every page light and
    dark and in the smallest window (960 × 600; `MATBIZ_SCREENSHOTS=<folder>` keeps those pictures), About, the name rule, no colour of its own, the copy of MatDesktop unchanged), `TitleBarTests`, `DocumentPageTests` (the form of a document, its lines, its actions, by keyboard and mouse), `DocumentAnswerPageTests` (answers held back with `FakeMatBiz.HoldCall` while somebody types, chooses again or saves; refusals; the preview), `StockPageTests` and `PurchasingPageTests` (goods in, moved, counted, ordered, received in parts, sent), `PrintingTests`, `UpdateTests` (the page and the check in the background), `ConnectionSignInTests` (the pages of the connections and the company in the title bar), `SyncStateTests` (the foot of the menu, the note without a connection), `ShellTests` (menu, "Heute", search), `RecordPageTests` (lists and forms: errors, conflict, offline, unsaved input), `RecordFormTests` (what a form must not do: overwrite what it never showed, save twice, drop what was typed), `UnsavedInputTests` (an update, "Beenden", the X and a restart ask before input is lost; both on `RecordWorld`), `LanguageTests` (no German text in the English program). Every UI test ends
    with no exception a handler threw on the dispatcher (`TestApp.LateErrors`): the end of its `TestData` checks it.
  - What only macOS can do (Security.framework, `access`, the update script) is a thin call; what its answers mean is a pure function every system tests.
  - `LiveServerTests` walk through the connections against a real MatBiz server on this computer and compare `FakeMatBiz` with it; skipped unless `MATBIZ_LIVE_SERVER` (localhost only), `MATBIZ_LIVE_USER` and `MATBIZ_LIVE_PASSWORD` (a test account of a server with demo data) are set. Run them (`--filter LiveServerTests`) when the sign-in or `me` changes on either side.
    An endpoint new in `FakeMatBiz` gets its path there and a line in `TalkAsync`, so the fake is compared with the real server.
  - Tests never touch real data, the key store, the network, the registry (but a key of their own) or LaunchAgents (`TestData`: the keys lie in memory, a call to a server fails without a `FakeMatBiz`).
- **Snapshots**: `dotnet run --project src/MatBiz -- --snapshot docs/images [--language en]` draws every window headless, light and dark: clock 14.12.2026 09:47,
  version 0.1.0, channel nightly, computer ANNA-PC, company Klangwerk HiFi GmbH (`SampleCompany`, no server). A new page goes into `Snapshot.cs` (`FileNames` and `RenderMainWindow`). Look at the pictures after a change of the UI.
- `MatBiz.exe --self-test <report>` checks the published (trimmed) program: JSON, SQLite, the DTOs of MatBiz.Contracts, a sign-in against a server in memory, install options, token store, shortcut (COM), every window. CI runs
  it after every Windows publish. `--headless` behind it runs it without a window on the screen: use that on a computer somebody works at.
- **Texts: German and English.** Every text a person reads is a pair, German first: `T("Speichern", "Save")`, `F("Version {0} ist verfügbar", "Version {0} is available", v)` in `src/MatBiz`
  (`MatDesktop.MatLanguage`) and in `src/MatBiz.Core` (`CoreLanguage`), `{mat:T Speichern, Save}` in AXAML (quotes around a text with a comma or an apostrophe). The system decides, the
  setting Sprache/Language overrides it at the next start. Texts are short: one sentence and a button; German says "du". Code, comments and commits are English.
- **MatDesktop** is a COPY from MatDesign in two parts: the part without a UI (`Client/`: sign-in, key store) in `src/MatBiz.Core/MatDesktop/`, the rest in `src/MatBiz/MatDesktop/`. Never edit it here
  (a test compares the hashes of both `matdesktop.version`). Change it there and copy both again: `node ../MatDesign/tools/matdesktop-copy.js src/MatBiz.Core --client` and `… src/MatBiz --no-client`.
- **Icons**: `branding/icon.svg` and `icon-bleed.svg` are copies of the main repository (Matthix.Apps `docs/ICONS.md`); this client draws none of its own.
  `cd tools && npm install && npm run icons` renders them into `branding/png` and `src/MatBiz/Assets`, on Windows with Playwright's headless shell (never Edge or Chrome).
- `MATBIZ_DATA_DIR=<folder>` runs an instance of its own with its own data.
- `scripts/package-macos.sh` builds `MatBiz.app`, the update zip and the dmg (macOS only, signed ad hoc).

## Map

```
src/MatBiz.Core       (no UI) models, business layer (static classes), infrastructure, native code
  installer.json       what the setup offers and its defaults; embedded, and written into the update manifest as "installer"
  Models/              AppSettings (this computer only), Connection, SyncStatus, InstallerConfig, BusinessException(message, field), ConflictException (somebody changed the record meanwhile)
  Infrastructure/      AppInfo (names, version, channel; Pin for tests and snapshots), AppPaths (data folder, matbiz.db, logs), AppClock, SettingsStore (settings.json),
                       DeviceKeys (the device keys in MatTokenStore: DPAPI / Keychain), AppStore (the table Connection), ServerHttp (the one HttpClient for servers: no redirects, no cookies),
                       ServerAccess (connection, key and company of a call), CacheStore (one SQLite file per connection and company), ApiErrors (what an error means for a change), Pause,
                       Log, ProblemReports, CoreLanguage
  Business/            SettingsService (the only way to change a setting), Database (the connection of matbiz.db and the lock around it), ServerAddress (what counts as an address; http only in the own network),
                       ConnectionService (connect, reconnect, check, open, choose the company, disconnect), Session (who is signed in where: Me, Company, Client, rights and modules),
                       SyncService (follows the session, asks for changes every ten seconds; one SyncRun per open company), CacheKinds (the kinds of records the cache holds), Cache (reads and searches it, CacheTable
                       in memory), Records (create, save, action, delete, read anew, and the parts of a record that have a path of their own) with WriteAttempt, WriteAccess (right and server in one question),
                       ShellService (menu, "Heute", search), Navigation (NavModel, ClientModules), Terms (the words of the trade, from the menu), Lookups (value lists, categories, custom fields, what a new record starts with; kept in the cache),
                       ContactService, ItemService, DocumentKinds (what differs between the types of documents) + DocumentService (one service for all of them) + DocumentAnswers (what an answer changes in a document somebody types in), StockService + StocktakeService, PurchasingService (terms, receipts, the proposal), DeliveryService, SampleCompany + SampleRecords + SampleAnswers + SampleDocuments + SampleStock (the company of the pictures and what its server answers), UpdateService (manifest
                       matbiz-update.json of the channel, download, hash, install; a build whose installation failed is not installed automatically again), InstallService + InstallerOptions (Windows setup), MacAppBundle (macOS update),
                       AutostartService (Run key / LaunchAgent), AccessPolicy (policy DisableUpdates), LauncherLink (updates come from MatLauncher when it installed MatBiz)
  Platform/            WindowActivation, FileSystemActions, StorageException, Windows/ (ShellLink, EnvironmentChange), Mac/ (ObjC, MacTrash)
src/MatBiz            the app (Avalonia)
  Program, App         start, one instance, setup, tray, language, theme (the accent #17b0a7 stands only in the call of MatTheme.Install)
  MainWindow           title bar (over it, in the middle of the window, the company: CompanySwitch), menu (MatDesktop's MatNav with a MatNavModel) and the page; Esc goes back
  PageRegistry         the pages of the modules by the key of their menu entry; ModulePages registers all of them and the kinds of their records
  Pages/               TodayPage, SearchPage, ContactPages, ItemPages, DocumentPages (DocumentListPage, DocumentForm, DocumentLineForm, DocumentPartsForm), DeliveryForm, StockPages (the list) + StockForms (book, move, count, reorder level), MovementsPage, StocktakePages, ItemStock (the tabs "Bestand" and "Einkauf" of an item), ReceiptPages, ReorderPage, ConnectionsPage, ConnectionForm, SettingsPage (tabs Allgemein, Updates, Erweitert), AboutPage; ConnectionViews (states in words, "Trennen").
                       For every module: RecordListPage (list), RecordForm (form of a record), FormPage (form of a part of it), PageActions (errors at the field, the conflict)
  Controls/, Dialogs/  CompanySwitch, SyncStateRows (the foot of the menu), OfflineNote (on every page that changes something), SyncViews (its words and dots), InfoBar, ActionBar, FormErrors, IconLabel, Spinner, Formats (times, amounts, numbers as typed),
                       BizCells (cells and pills), ChoiceBox (a ComboBox with keys), DateInput, Countries, CustomFieldsPanel, PartList (a table inside a form), RecordPicker (a record by typing), AddressBox, DocumentLines, TotalsBox, DocumentSide, DocumentDetail, DocumentParts, PaperView (the pages of a document), ConflictBar, FreshAnswer; ConfirmDialog, AskTextDialog (a question with a text), ProblemReportDialog. New pages take MatDesktop's MatPage, MatFormFields, MatEntryList
  Platform/            Printing (IPrintSystem: GDI on Windows, /usr/bin/lpr on macOS; the tests, the pictures and the self test put a MemoryPrinter there)
  Setup/, Tray/        MatBizSetup (the program is its own setup), TrayIcon; TrayBehavior ("Anwendung ins Tray minimieren", off by default)
  UpdateCoordinator    checks at the start and every 6 hours; an update by itself waits while the window has input nobody saved; SessionCoordinator asks the server at the start and every 15 minutes; SelfTest, Snapshot, UiWatchdog
  MatDesktop/          COPY of MatDesign's toolkit
tests/                MatBiz.Tests, MatBiz.UiTests
branding/, tools/     the icon and what renders it
docs/images/          the snapshots
```

## Interfaces

| | |
|---|---|
| Command line | `--self-test <file> [--headless]`, `--snapshot <folder> [--language de\|en]`, `--quiet`, `--update`, `--uninstall [--quiet]`, `--configure`, `--start`, `--tray`, and the options `--autostart=`, `--desktop-shortcut=`, `--automatic-updates=`, `--minimize-to-tray=` with `yes` or `no` |
| Data folder | `%LOCALAPPDATA%\MatBiz`, `~/Library/Application Support/MatBiz` |
| Program folder | `%LOCALAPPDATA%\Programs\MatBiz` (per user), `MatBiz.app` (`info.schmoldt.matbiz.desktop`, macOS 13 or later) |
| Packages | `MatBizSetup.exe`, `MatBiz-macOS-arm64.zip/.dmg`, `MatBiz-macOS-x64.zip/.dmg`, `matbiz-update.json` |
| Versions | `main` → `<major>.<minor>.<build>-<date>`, `dev` → `nightly-<build>-<date>`, else `local-<date>` |

## So entsteht eine Seite (how a page of a module is made)

`ContactPages.cs` is the pattern, `ItemPages.cs` the second one. A module needs, in this order:

1. **The JSON** of its DTOs from `MatBiz.Contracts`: a source-generated context in `Infrastructure` (`ContactJson`), because the published program is trimmed. No models of the client's own.
2. **A service** in `Business`, a static class: `Type` and the rights as constants, `RegisterKinds()`, `List(filter)`, `Find`, `New`, `InputOf(dto)` (the DTO back into the input with EVERY field: the
   server clears what is left out), `ProblemsOf(input)` (only the obvious; rules and amounts from `MatBiz.Domain`), `SaveAsync`, `DeleteAsync`. Each one that writes starts with `WriteAccess.Demand(right, attempt)`.
   What has a path of its own below a record (addresses, prices) is read online (`ShellService.AskAsync`) and saved at once (`Records.SavePartAsync`, `DeletePartAsync`). A new part the server gives an id goes
   through `Records.CreatePartAsync`: it sends the id of the attempt, so a second try after a lost answer never makes a second one.
   `New` takes what the company set from `Lookups` (`items/defaults`, `contacts/defaults`) and leaves empty what the server did not say; the form shows that as "Vorgabe der Firma". Never put a default of the client there.
   A field the person may not see (or the cache may not have yet) must not be sent as empty: `ItemService.SaveAsync(…, keepsPurchasePrice)` reads the record first and sends what it has.
3. **The list**, a `RecordListPage<T>`: columns and choices in the constructor, `EmptyText`, `Open`, the question and the sentence of "Löschen". Redrawing, selection, buttons and the reason why they are off are done.
4. **The form**, a `RecordForm<T>`: every input through `Input(…)` (that is how unsaved input is noticed), every field through `Fields.Add(name, …, tab)` with the name the server uses in `field`, then
   `Load(id, content)` as the last line of the constructor. `Fill` shows a record, `SendAsync` reads the inputs `with` what the record had before. Conflict, "Änderungen verwerfen?", another company, a lost
   connection and the message after saving are done. A record's parts are `PartList<T>`; a new one or a change of a part is a `FormPage` of its own, never an edit inside a row. Its buttons that need the list (a change replaces the whole part)
   are off until the server answered once. A date goes through `DateInput`: it sees what is typed before the picker does and remembers what that could not read, and the form says so once instead of dropping it.
5. **The registration**: one class with `Key` (the menu entry) and `Register()` (`PageRegistry.Register` AND `RegisterRecord`: a record page without its list counts as gone), one line for the kinds and one for the
   pages in `ModulePages`.
6. **Company's own fields**: `CustomFieldsPanel(type, Fields, tab)`; the tab hides itself without fields. Value lists come from `Lookups`, a word of the trade ("Kunden", "Gäste") from `Terms.Of(key)`.
7. **The sample and the fake**: records in `SampleRecords`, answers in `SampleAnswers`, the rules of the server in `FakeModules`, lines in `TalkAsync`; the page in `Snapshot`, `WindowTests.ModulePagesOf` (light, dark,
   small, English) and the behaviour of its own in tests of its own.

### Documents (quotes, orders, invoices, credit notes)

One list, one form, one page of a line and one service serve every type; what differs is data in `DocumentKinds`. A new type is one entry there (path, rights, menu entry, states, what it can become, which dates it has) and
its samples, never a page or an `if` in one.

- `DocumentService` takes the type in every call: all of them share `DocumentDto`. In the cache a type has two kinds of records, the rows of the list and the documents opened before.
- **Lines are never edited in the table.** `DocumentLines` only shows them; a line has its page (`DocumentLineForm`), and the head is saved before it opens. Its table draws every row (a `StackPanel` as its panel): a
  list that saves its rows inside a tab that scrolls never comes to rest in the layout.
- **Answers come while somebody types.** The page asks with a ticket and drops an answer (its error too) once another customer, item or price mode is chosen. What counts goes onto the state of THAT moment:
  `DocumentAnswers` (pure, in the business layer) says which fields it is about and leaves alone what was typed since; the page writes only controls whose value differs, never by filling the form again. Whatever still
  changes the input belongs into `FormPage.SettleInputAsync`: saving waits for it while "Speichern" is busy. A new answer of this kind gets a UI test with `FakeMatBiz.HoldCall`.
- A mouse click on an entry of a `RecordPicker` takes the focus out of its text box before the entry is chosen: whatever a page does with the words when the field is left (`LostFocus`) waits while the list is open.
- The server gives the lines of a copy no ids; `DocumentService.NewAsync` does, because pages, tables and tests tell lines apart by them.
- The price of an item is turned from net to gross at the domestic rate of its class, whatever the tax case. A line with a price agreed in the order or quote before it keeps it (`DocumentAnswers.IsAgreed`), while it has the item of that order; the order is only looked up in the cache. Prices the server did not say (`DocumentLineForm.IsPriceUnsure`) are asked for again when the line is saved, and without an answer it is not saved until somebody types the price.
- `DocumentLines.Show` and `TotalsBox.Show` draw nothing when nothing changed, and other rows leave the page where it is scrolled to: a sync calls them every few seconds.
- What can be done says the server: `DocumentDto.Actions` become buttons, also those the client does not know. Issuing, cancelling and converting never wait for a connection, each has a `WriteAttempt` of its own that is
  kept until it is done.
- Sums while typing come from `DocumentMath` (`DocumentService.TotalsOf`), after saving the server's count (`SumsOf`). `InputOf` carries `Fields` and `Extensions` back unchanged.
- The PDF and the pages of an issued document are kept under `cache/<connection>/files/` and can be read offline; those of a draft never are. After the server began anew, files of documents it does not name any more go (`SyncRun.ForgetOldFiles`). The sync asks who the person is before it looks up documents: with the rights from before it would take the ones of a new right for none of this client's. Without an answer the documents of an unknown type wait for the next sync. The server draws at most 100 pages. Mails are written in the browser (`SendUrlOf`).
- Further buttons of a form go through `FormPage.SetFurtherButtons`, what is done to a record beside saving through `FormPage.RunAsync`. Ctrl+S (⌘S) saves every form.
- Printing: `DocumentPages.PrintAsync` asks and names the printer. What needs no printer (`PrintPages`: turning a page, what an error code means) is pure and tested. No test, picture or self test ever sends a job to a real one (`Printing.UseForTests`, `Printing.Probe`).

### Stock, purchases and delivery notes

- The cache holds the levels per item, the locations, the stocktakes, the orders and the delivery notes; journal, reservations, open quantities, receipts and the proposal are asked for when a page shows them, and without the
  server that page says so in one sentence. Every booking goes through `Records.PostAsync` with a `WriteAttempt` (its key makes a double click and a second try book once) and starts the sync afterwards. Nothing is booked offline.
- `StockService.IsReadable`/`PurchasingService.IsReadable` (module AND right) decide about menu, tab, card and column. Without them there is none of it, and no request.
- **Counting is no editing in a table.** The table of a stocktake and of a receipt only shows; an item is counted on its own page with "Speichern und nächste" (Ctrl+Enter, ⌘Enter). The quantities of a receipt
  (`ReceiptLineForm`) are the input of `ReceiptForm` and are sent together, once. The tick in `ReorderPage` chooses a line, it changes nothing.
- An order to a supplier is a document like the others: `DocumentTypeInfo.IsPurchase` turns the words, the tax cases and the source of the prices. The price of a line comes from the server (`orders/line`: the terms of the supplier, its
  own number, the least it sends), never from the sales price of the item.
- A delivery note has no prices (`DocumentTypeInfo.HasPrices` is false) and no pages to look at: it has its own form (`DeliveryForm`) and shares list, states and PDF. It is only made from an order (`DocumentPartsForm`).
- "Verfügbar" may be below zero. Quantities have three places and are `decimal` all the way.

A page that is opened below another one goes through `MainWindow.Show(key, page)`; the form before it stays in the history with its input. The menu, "Zurück" and Esc ask before input is lost (`IKeepsInput`).
What ends the program asks for the input of the open page and of the whole history: `MainWindow.LetInputGoAsync()` (the X, "Beenden", ⌘Q, a restart, "Installieren"). What happens by itself never asks: it looks at
`IsInUse` (input, or a sign-in at a server) and waits. While the installation starts the window takes no input (`HoldForUpdate`). A place with input never falls out of the history. Only `App.ExitApplication` ends without a question, for the setup and after one of these.
A page that takes the keyboard (`ITakesFocus`) gets it when it was in the page before: a form its first field, a list the row the person came from.

## Rules

- **The server decides**: rights, numbers, documents and money are its business. The client never computes what the server answers.
- **Servers**: sign-in through `MatDeviceClient`, everything else through `Session.Client` (`MatBizClient`), never an HTTP client of its own. The client belongs to one connection and one company: take it once
  per piece of work and ask `Session.IsCurrent(client)` before you keep an answer, so a late one never lands in another company. The device key is read and written only by `DeviceKeys`: never in the clear in the
  database (on Windows the row holds the DPAPI value, on macOS nothing), never in a log, a message, a picture or a `ToString`.
- **The cache is never the truth** (D-03): pages read through `Cache` and change only through `Records`. Nothing is written or queued without a connection; the buttons are off then and an `OfflineNote` says why
  (`SyncState.Offline` is not `Lost`: the sign-in still holds). An older revision never replaces a newer one; records and cursor are saved in one transaction.
- **A kind of record** is registered once with `CacheKinds.Register(…)` before `SyncService.Start()`; its title and search text cope with empty values. `Cache.Changed` comes from a background thread.
- **A change** needs a `WriteAttempt`. A form makes it when it OPENS and keeps it: it carries the id and the key of the call, so pressing "Speichern" again never saves twice, and it belongs to the company of
  that moment. `DeleteAsync` returns the record when the server keeps it; `ConflictException` carries what the server has now.
- Words: Verbindungen, Server, Server verbinden, Anmelden im Browser, Prüfen, Neu verbinden, Trennen, E-Mail (Matthix.Apps `docs/CONNECTIONS.md`).
- Business layer: **static classes** only; no SQL or file I/O in models or UI; every permission and policy check in the business layer, the UI only hides what is not allowed.
- Names say what things are; avoid needless nesting; Microsoft C# conventions; `BusinessException(message, field)` for errors a person can fix (the UI shows it at the field).
- UI: list page (toolbar with search, filter and sort above, actions below left, pagination below right) and form page (Speichern, Zurück, gap, Löschen); icons from the MatDesktop
  sprite; colours only from MatDesktop's resources (a UI test checks it). No command palette.
- A control that is added to a panel more than once must be built once (Avalonia refuses a second parent).
- No server names, addresses or passwords in this repository. A secret never goes onto a command line or into a log.
- CI (`.github/workflows/desktop.yml`): every branch builds and tests on Windows and macOS; `dev` publishes the nightly channel, `main` the release channel. macOS jobs of pushes run on the owner's
  Mac mini, those of pull requests on GitHub. A fork can change that line in its pull request: what keeps it off the Mac mini is the approval its runs wait for, so look at changes to
  `.github/workflows` before approving, and register the runner only with `Tools/MacRunner/add-repo.sh MatBizDesktop` (it sets the approval). Only the job `publish` may write.
- Git: branches `main` (release) and `dev` (nightly), work on `wp/<package>` from `dev`. Commits only under the owner's name – no co-author trailers, no assistant names in commits, PRs or
  branch names.

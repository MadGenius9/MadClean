# MadClean

A personal Windows desktop utility for understanding storage, startup entries, Microsoft Defender status, and software/driver update offers. **Phase 1 is read-only inventory.** It does not delete inventory candidates, change startup settings, start antivirus scans, install updates, elevate, or restart Windows. Explicitly selected exclusion preferences are saved only in MadClean’s local settings.

Security also offers an explicit [retained scan-event history reader](docs/DEFENDER-LIFECYCLE-EVENTS.md). It shows bounded Windows Defender lifecycle event metadata without starting a scan or claiming a clean result; Windows runtime validation remains outstanding.

Drivers also offers a [selected-offer prerequisite worksheet](docs/DRIVER-UPDATE-REVIEW.md), separating Windows Update declarations from missing compatibility and action evidence. It uses the existing query snapshot, starts no new check and cannot install.

Hardware planning can also [attach the existing detected inventory](docs/HARDWARE-UPGRADE-CONTEXT.md) for the chosen upgrade area. Reported observations remain separate from unverified manufacturer limits; no new query or recommendation is made.

**Health check** looks at junk, updates, disk space, startup programs and antivirus in one go. It can clean the junk after you confirm, and lists updates for you to choose from.

**Put apps to sleep** stops what an app runs in the background until you wake it. Nothing is uninstalled.

**Clean cloud drives** finds large files and identical copies in your OneDrive, Dropbox, Google Drive and iCloud Drive folders.

**Clean this PC** on the Cleanup page finds temp files older than 7 days and browser cache, history and cookies. You choose what goes and confirm. Temp files go to the Recycle Bin; browser data is deleted for good. Saved passwords, bookmarks and settings are never touched.

**Clean automatically** on the Cleanup page does the same on a day and time you choose, through one Windows task that you can turn off there. Keep MadClean in a permanent folder, because the task points to it.

**Startup programs** on the Startup page turns sign-in programs on and off with the same switch as Task Manager. Nothing is uninstalled or deleted.

**Uninstall an app** on the Installed apps page lists what is installed and runs the app's own uninstaller after you confirm. It then checks that Windows no longer lists the app, and keeps a record in `%LocalAppData%\MadClean\uninstall-history.jsonl`.

**Scan for updates** on the Updates page lists app updates (WinGet) and driver updates (Windows Update), each with a checkbox. **Update ticked** installs only the ones you tick. Windows asks for permission once at the start, and MadClean accepts the licence terms and installs quietly. It makes a restore point before drivers, checks app updates with a second scan, and keeps a record in `%LocalAppData%\MadClean\update-history.jsonl`. It never installs BIOS or firmware and never restarts Windows. **Check updates** only looks.

Update Center also includes an explicit [local Windows Update history read](docs/WINDOWS-UPDATE-HISTORY-RESEARCH.md). It shows at most 128 recorded events with per-field uncertainty; history does not establish current installation, available updates or MadClean ownership. Current-source Windows runtime validation is still required.

The selected MSI workflow also connects accepted historical results to an explicit [leftover candidate review](docs/MSI-UNINSTALL-LEFTOVER-CONNECTION.md), requiring an earlier complete baseline and fresh complete registrations. It does not enable the gated MSI launcher or establish ownership/removal eligibility.

## Stack and architecture

C# / **.NET 10 LTS**, WPF, and a small MVVM presentation layer. WPF provides a maintainable Windows-native desktop surface without a web runtime. The verified cloud SDK is **10.0.403**; `global.json` selects that exact SDK to preserve the locked build-tool graph. The UI uses the Windows desktop framework. The Apps update check uses Microsoft’s pinned Windows Package Manager projection through an isolated read-only adapter. Its backend, actual App controls and owned published-App query passed scoped disposable-Windows qualification; Partial and Unknown results remain visible. This does not establish complete software coverage or physical Windows 11 certification.

- `src/MadClean.App`: dark WPF UI, navigation, dashboard, background-operation orchestration and cancellation. Default state is unchecked; all production data comes from Windows. No sample/design data is injected.
- `src/MadClean.Core`: platform-independent models, conservative filesystem inventory, structured WinGet observation policy and legacy table parser, bounded cancellable process execution, and privacy-limited activity log.
- `src/MadClean.Windows`: read-only registry, disk, Windows PowerShell/Defender, WinGet, and Windows Update Agent adapters.
- `src/MadClean.Windows.WinGet`: isolated Windows 11/x64 structured WinGet SDK reader used by the App and explicit development qualification. It never installs software or accepts source agreements; pending native calls remain owned after cancellation.
- `tests/MadClean.Tests`: core boundary tests. Windows-only runtime behavior is tracked separately in [validation](docs/VALIDATION.md).
- `.github/workflows`: Windows build/test/package workflow and a separate disposable-runner qualification for one freshly generated inert MSI product. No automatic release, signing or deployment; the ordinary validation harness does not install applications.

The app requests **asInvoker**, not administrator privileges. It reports inaccessible data rather than silently elevating. Disk space is available to the current user, not necessarily total free bytes under disk quotas.

The local activity log contains only UTC time, module and outcome. It refuses detected links/reparse paths and reports failed write attempts while keeping the latest 200 events in memory. Later successful writes do not replay earlier failures or verify existing contents. Fixed current/previous generations rotate around 1 MiB; this log is not a durable recovery journal or protection against hostile path replacement/hard links.

For the first personal Windows test, use the [home-test checklist](docs/HOME-TEST-CHECKLIST.md). It covers normal-account discovery, navigation, cancellation and display checks while leaving maintenance actions out of the test. On 2026-11-12 the user reauthorized pushes and standard Windows GitHub Actions after making the repository public. Paid/larger runners and premature final release packaging remain excluded. Later changes still require matching Windows evidence; local compilation does not provide it.

## Build and run

Requirements: a supported Windows 11 x64 installation, .NET SDK 10.0.403 (the exact version selected by `global.json`), and Internet access to NuGet for the first restore. Windows PowerShell 5.1 and the local Defender provider are needed for security status; Microsoft's App Installer / WinGet and configured source agreements are needed for app discovery. Organizational policy may restrict any provider. MadClean does not accept agreements for you.

From the existing checkout root:

```powershell
dotnet --info
dotnet restore MadClean.sln --locked-mode
dotnet build MadClean.sln -c Release --no-restore
dotnet test tests/MadClean.Tests -c Release --no-build
dotnet run --project src/MadClean.App -c Release --no-build
```

Click **Inspect this PC** for disks, cleanup preview (with saved exclusions), startup inventory and Defender status, followed by a scan for app and driver updates. Click **Check updates** to run only the update scan, which queries the exact supported official WinGet catalog and Windows Update. App rows separately show Available and Unknown counts and the last attempt UTC. Unknown never means up to date. Update Center separates Apps, Drivers and BIOS / Firmware; **Read BIOS / PC identity** is a separate local read-only action. Online checks may refresh provider metadata and contact configured sources. **Cancel** stops waiting for unfinished inventory. The structured WinGet query retains its native owner until actual completion, keeping a new check and window close blocked while it is pending; it never kills the provider or promotes late results after cancellation. Other bounded inventory child queries may be terminated, while provider-owned Windows services may finish an already-dispatched read-only search. Completed results remain timestamped. Switching tabs does not restart checks.

### Produce a Windows executable

```powershell
dotnet publish src/MadClean.App/MadClean.App.csproj -c Release -r win-x64 --self-contained true -p:MadCleanPackage=true -p:PublishSingleFile=true -p:PublishTrimmed=false -p:IncludeNativeLibrariesForSelfExtract=true -p:RestoreLockedMode=true -o artifacts/win-x64
Get-FileHash artifacts/win-x64/MadClean.exe -Algorithm SHA256
```

Normal development uses `packages.lock.json`; single-file `win-x64` packaging uses separate committed `packages.win-x64.lock.json` graphs, since the SDK adds runtime/linker build tooling. Both commands restore in locked mode. Refresh these graphs intentionally when servicing the SDK or dependencies.

`artifacts/win-x64/MadClean.exe` is an **unsigned**, self-contained Windows x64 executable. WPF native dependencies extract under the normal .NET bundle directory on first launch. Do not enable trimming for this reflection/binding-based WPF app. The [Windows workflow](.github/workflows/windows.yml) builds and runs tests on pushes. Distribution publishing, ZIP creation and its SHA-256 manifest are disabled by default during roadmap development; the manual workflow has an explicit `prepare_package` input for the later distribution step. Test reports and scoped validation evidence remain available without a distribution ZIP. It must actually run before a CI artifact exists. Compilation/packaging alone does not validate executable behavior or Defender/WinGet/WUA integration. Signing and distribution are later release tasks; SmartScreen may flag unsigned builds.

On Linux, install the pinned SDK, use a writable `DOTNET_CLI_HOME` and `NUGET_PACKAGES` if home is read-only, then run the same restore/build/test commands. Windows targeting packs allow compilation; **WPF cannot run on Linux**. Do not substitute mock values and call Windows checks verified. No web server, database, API key or personal-PC access is needed to build.

For a repeatable local check without Actions, use `python tools/validate_local.py` (Python 3 required), or add `--no-restore` when restore assets are already present. It builds and runs unit/tooling tests, writes fresh local results, and stops on failure. It does not launch MadClean, native qualification modes or maintenance commands. [Commands, output and limits](docs/LOCAL-VALIDATION.md).

A separate optional `--local-ui-validation` mode in the development Windows harness checks neutral WPF startup, coarse layout, programmatic navigation and normal closure on Windows 11 x64 without Actions. It runs no inventory or maintenance commands and does not use the CI-enabling variable. Its local report cannot qualify providers or action readiness. See the exact command and [scope limits](docs/LOCAL-VALIDATION.md#optional-local-windows-neutral-window-check); the build/test helper never invokes it automatically.

The separate [prepare-only repair-review observation](docs/LOCAL-REPAIR-REVIEW-VALIDATION.md) is compiled for a later coordinated Windows run. It checks actual local draft/acknowledgment bindings and blocked confirmation, invokes only local preparation, and grants no repair qualification. It is not part of the older frozen neutral test bundle. The coordinator's [temporary internal neutral transfer](docs/INTERNAL-NEUTRAL-TRANSFER.md) is a test transport file, not a release or final delivery.

## Additional explicit review tools

More tools includes duplicate content review, shortcut target observations, Windows Diagnostics (event metadata and separately requested minimized WER store metadata), guided Windows pages, startup recovery previews, and Microsoft integrity-tool identity previews. Each starts unchecked and requires its own selection/action; ordinary Inspect does not invoke them. Startup changes and repairs remain disabled. The separate non-repair SFC request requires fresh identity/preview, scope acknowledgement, explicit confirmation and existing administrator rights; its normal confirmation workflow passed scoped Windows qualification, while integrity remains Unknown. Recorded component-store status and a fresh non-repair component-store scan have their own separately confirmed checks described below. Opening a Windows Settings page does not prove a task completed. See [the execution ledger](docs/ROADMAP-STATUS.md) for implemented behavior, Windows evidence and unresolved action/source gates.

Windows integrity tools now presents [tool identity evidence separately from Windows integrity](docs/SYSTEM-TOOL-IDENTITY-OBSERVATION.md). Accepted identity observations show their time and expiry; unavailable, inconsistent or stale metadata remains unknown. A Microsoft signature observation does not run a corruption check or authorize a command. The legacy DISM/SFC executor remains disabled; recorded component-store status uses a separate fixed cmdlet route. A separate [SFC verification candidate](docs/SFC-VERIFICATION.md) supplies the fixed non-repair contract and process ownership model. After verifying the selected SFC identity, choose **Review SFC verification preview** to read its exact scope, permissions and limitations without starting another query. The fixed client lifecycle passed disposable-Windows qualification. The reviewed development candidate now offers the separate non-repair request: read its scope, acknowledge it, then choose **Confirm SFC verify-only request**. Existing administrator access is required; MadClean does not request elevation. The client may take many minutes. Observation stop does not stop SFC, so the App waits for actual exit and output cleanup. Its normal-button Windows cycle passed scoped qualification; integrity remains Unknown and broader policy/stop/physical-input cases remain separate limits. Cancelling an identity-check wait does not abort Windows signature/revocation work; MadClean keeps the pending owner visible and waits for its actual return before allowing another identity check or closing.

Tool version metadata is read from [the same held executable bytes](docs/SYSTEM-TOOL-EMBEDDED-VERSION.md), with strict embedded-name/version checks and no MUI/path-based lookup or executable loading. Parsing metadata successfully does not establish signature trust or Windows health; both remain separate checks.

Shortcut review also offers [Recheck selected shortcut](docs/SHORTCUT-RECHECK.md): a fresh read of one selected `.lnk` and supported local target metadata, with prior/current evidence shown separately. It does not rescan siblings or overwrite the historical inventory. Missing/inaccessible/network/offline contexts remain unverified where appropriate; no shortcut is resolved, launched, saved or removed.

Its separate [selected file evidence](docs/SHORTCUT-FILE-EVIDENCE.md) action reads bounded shortcut contents, current native identity, optional [recorded access-control facts](docs/SHORTCUT-DACL-OBSERVATION.md) and target metadata after protected-folder checks. Repeated observations do not prove inactivity, immutable contents, effective access, ownership, privacy or safe removal. Moving remains disabled.

In Hardware Upgrades, a separate online action can verify narrow official Surface Laptop 6 for Business family service observations after a complete supported PC identity is read. It requests three fixed public Microsoft articles without sending device identifiers. It does not establish RAM/CPU/BIOS limits, exact replacement-part fit or upgrade advice; other models and missing evidence remain Unknown/Unsupported. See [source scope and validation](docs/SURFACE-SERVICE-FACTS.md).

Diagnostics also shows [independent WER store counts](docs/WER-STORE-COUNTS.md) when the supported optional API returns them. These cover all currently stored reports, separately from the selected report window; enumeration can remain Unknown and zero is not a health verdict.

Diagnostics now includes [inspection evidence from this session](docs/DIAGNOSTIC-INSPECTION-EVIDENCE.md): the disk-capacity and Defender observations already collected by Inspect this PC, with source, collection time, coverage, uncertainty, possible impact and next step. Selecting rows starts no query; these observations are not a health score.

Diagnostics also offers a separate [recorded component-store status preview](docs/COMPONENT-STORE-STATUS.md). It describes the fixed inbox `Repair-WindowsImage -Online -CheckHealth -NoRestart` request, required existing administrator access, Windows log writes and cooperative stop limits. This is an existing-flag check, never a fresh scan, repair or overall health verdict. Its fixed backend passed dedicated disposable Windows qualification and independent review. The real public Prepare/acknowledgement/Confirm workflow also passed on the disposable Windows runner. Ordinary inspection does not invoke it; broader Windows policy and mid-operation stop scenarios remain in the validation matrix.

A separate [fresh component-store scan](docs/COMPONENT-STORE-SCAN.md) uses the same owned controller. It uses only the supported `ScanHealth` switch, can take several minutes, and requests no repair. The fixed backend and real public WPF Prepare/acknowledgement/Confirm cycle passed their separate disposable Windows qualification. Broader policy, physical Windows 11 and mid-native stop behavior remain unverified. Its findings cannot be substituted for recorded flags or overall PC health.

## Interface

The supplied concept is implemented as a native navy/blue WPF workspace: horizontal Overview/Cleanup/Security/Startup/Updates navigation, an Inspect this PC hero, four inspection rows, a per-drive storage ring, Before you start guidance and an Activity footer. More tools retains every additional module. Inspect this PC runs the local inventory, then looks for app and driver updates without installing any. The ring uses real returned capacity or a neutral unchecked/unknown state, never the concept’s sample numbers. [UI structure and visual validation](docs/UI.md) records the inspected reference and remaining Windows rendering, keyboard/DPI and visual-comparison checks. Linux compilation does not verify visual fidelity.

## Read-only discovery extensions

- **Cleanup preview:** select an eligible file to inspect/copy its complete path and observation, then optionally exclude that exact file. Choose a folder exclusion for that folder and descendants. Preferences persist in `%LocalAppData%\MadClean\cleanup-exclusions.json`; saving/removing preferences changes only MadClean settings and requires an explicit rescan. Invalid/unreadable/reparse settings are preserved and block cleanup discovery. No candidate is deleted.
- **Cleanup file recheck:** explicitly select a candidate and read its current metadata after actual temporary-root, protection and saved-exclusion checks. The earlier scan remains historical; first observed identity and matching size/time do not establish continuity, active use or safe deletion. No contents or deletion rights are requested. [Scope and validation](docs/CLEANUP-FILE-EVIDENCE.md).
- **Startup apps:** source-aware inventory remains available. Reversible selected enable/disable is explicitly queued in the in-app Capability queue.
- **Installed apps:** Refresh registrations reads covered Add/Remove Programs metadata. Mechanism hints are not proof an uninstaller works; NoRemove restrictions remain visible. An explicit selected-registration preview requires fresh complete typed evidence, respects removal restrictions and offers a separately reviewed general Windows Settings handoff. No app identifier or uninstall command is passed to Windows; no uninstall is executed. Portable/unregistered apps and packaged apps lacking these registrations are outside coverage.
- **Selected MSI verification:** choose a reported Windows Installer app and explicitly verify its product/context and display registration through supported MSI metadata APIs. Only that exact product and current-user/source-matching machine contexts are queried; no SIDs, installer packages or uninstall commands are retrieved. Partial source coverage, advertised/mismatched/ambiguous metadata and removal restrictions remain visible. A metadata match never authorizes uninstall or authenticates a package. [Scope and limits](docs/MSI-REGISTRATION-VERIFICATION.md).
- **Remembered MSI recheck:** remember one fresh verified selected MSI product in memory, then separately reread its exact ProductCode across three ARP sources and current-user/machine MSI contexts. The historical target survives later list selection/refresh for up to 24 hours. Present/Absent/Unknown stays per source; registration absence never proves complete uninstall or safe leftover removal. No uninstaller runs. [Workflow and limits](docs/MSI-REGISTRATION-WATCH.md).
- **MSI request postcheck:** an accepted actual client-exit result can be followed by an explicit exact-product registration read bound to the original historical target. This does not enable uninstall execution, change the global baseline or prove leftover ownership. [Workflow and limits](docs/MSI-UNINSTALL-POSTCHECK.md).
- **Installed-app search:** filter loaded app names or publishers, then clear the filter to restore the list. Search performs no new scan, preserves inventory coverage and full baselines, and invalidates a hidden app's selected review/MSI details. Search text is not saved or logged. No match does not prove an app is absent. [Behavior and validation](docs/INSTALLED-APP-SEARCH.md).
- **Current app selection:** desktop and Windows-package details/reviews require the actual visible row from both the accepted source and published list. Old, cloned, hidden or ambiguous callbacks cannot restore a departed selection. Partial rows remain reviewable with their original coverage; selection never grants uninstall or installation permission.
- **Windows packages:** the existing Installed apps page separates Desktop registrations from a current-user Main/Bundle package inventory. Read package identities and provider-reported version/type/signing/removal flags without requesting manifests, installation paths, dependencies or user SIDs. Unknown fields and provider warnings retain Partial coverage. Package rows are not unique apps or update/removal eligibility; desktop baselines remain separate. [Source and scope](docs/PACKAGED-APPLICATIONS.md).
- **Disk space map:** choose one fixed-local folder. The original treemap and linked list show known logical bytes, allow exact selection and drill/up/reset of the snapshot, and retain unknown/skipped/limited states. This is not physical allocation or safe-to-delete space. It reads metadata, not contents, and does not automatically scan all drives. The optional **Analyze snapshot file identities** action revalidates bounded metadata for the original map and distinguishes observed path-logical from unique-file logical bytes using native volume/file IDs. Outside-scope links, unobserved bytes, physical allocation and reclaimable space remain unknown. It does not read contents or change the map totals. Cleanup exclusions apply only to cleanup previews. **Refresh original folder** reruns the explicitly selected original scope even while viewing a child, clears old navigation/map/identity results, and displays attempt/report times. Cancellation or failure leaves no current map; retry retains only the requested path. [Refresh behavior and validation limits](docs/DISK-MAP-REFRESH.md).
- **Leftover review:** explicitly Capture baseline before manually using Windows or an application's supported uninstaller outside MadClean. Later choose Review registration changes. Only complete inventories are compared, and only previously recorded local install locations are probed. A surviving directory is a **candidate**, not proven junk or proof that uninstall completed. Shared files, data, saves and settings are never automatically removed. Snapshots/results remain in memory and are lost on exit. Select one surviving directory and choose **Preview selected folder contents** for a separate bounded metadata review after another real registration refresh. Known shared/protected roots are blocked; protected descendants and unsafe metadata are excluded. Filenames/logical sizes are observations, not proven junk, exclusive ownership, inactive-use or removal eligibility. No contents are read and no item is deleted.

[Capability queue and action gates](docs/CAPABILITIES.md) · [Official workflow benchmark](docs/WORKFLOW-BENCHMARK.md). The existing phase-one features remain intact; cleanup execution, startup changes, supported uninstall execution and deeper leftover ownership analysis are queued explicitly.

## Additional explicit discovery

Under **More tools**, **Duplicate review** reads bounded selected-folder contents, confirms matches by full byte comparison and distinguishes hard-link aliases using actual Windows file identity. Protected/application/credential/save locations, links, unknown streams and active/unverifiable files are skipped; no item is removed and no reclaimable-space promise is made.

Its [snapshot pair worksheet](docs/DUPLICATE-PAIR-REVIEW.md) lets you explicitly choose a copy to retain and a different candidate from the same byte-compared group, then inspect their exact paths and evidence. Choices start empty and reset on rescans; aliases, uncertain evidence and expired observations cannot produce a pair preview. The worksheet uses only the loaded snapshot. It does not establish current safety, protect a keeper, authorize removal or change files.

The separate [fresh pair recheck](docs/DUPLICATE-PAIR-RECHECK.md) reads exactly those two selected files again after refreshing protection metadata, distinguishing current Equal, Different, Changed and Unknown observations. It does not rescan the folder or alter history. Incomplete optional application locations remain visibly Partial; unknown essential exclusions block. A byte comparison does not prove application ownership. All read handles close before publication; no retained copy stays protected and removal remains unavailable.

**Shortcut review** inspects stored `.lnk` metadata without Resolve, execution, tracking, saving, icon retrieval or installer activation. A missing supported local target is evidence for review; offline/network/access/reparse/unsupported cases remain unknown. No shortcut is removed.

**Windows Diagnostics** shows an [in-session evidence report](docs/DIAGNOSTIC-SESSION-EVIDENCE.md) from already-collected storage, Defender and separately confirmed DISM/SFC observations, each with independent source/time/coverage/uncertainty and no health score. Reading the report starts no operation. Its event reader reads existing minimized Application/System event metadata for an explicitly chosen 1/7/30-day window, grouping event records with source, time, coverage, uncertainty and impact. No records does not mean healthy; no event message/dump content, DISM/SFC or repair command is read/run. D1b/D2/D3 remain separate gated work.

Its **Observed recurrence** summary shows counts from the returned event evidence, with an optional repeated-groups-only list filter. Counts mean event records, not unique crashes. Unknown checks have unknown totals; Partial evidence retains its coverage gaps. Filtering does not query Windows again, change the UTC window or combine WER store references with event counts.

These modules never run with ordinary Inspect this PC. Linux tests validate portable policies, not Windows native behavior. The opt-in development [Windows validation harness](tools/README-WINDOWS-VALIDATION.md) and [execution ledger](docs/ROADMAP-STATUS.md) distinguish actual scoped evidence from pending roadmap gates.

## BIOS / Firmware and Hardware Upgrades

Update Center's **Apps**, **Drivers**, and **BIOS / Firmware** categories keep distinct evidence and coverage. The BIOS page reports available CIM PC/model/SKU, motherboard and installed BIOS/date fields as **firmware-reported**; the reported board version is not necessarily a verified PCB revision. Windows Update firmware-class offers include source, package date/description and attempt time, but can concern device firmware rather than the system BIOS. Installed/available versions are never guessed from titles or dates: available BIOS version, exact-model applicability, release notes and prerequisites remain **Unknown** until verified.

A separate **Check supported official history** action reads two fixed Microsoft pages for the exact supported Surface Laptop 6 for Business 15-inch SKU. It shows dated release notes and an explicitly published UEFI version where present; driver-only releases leave that version unknown. It does not determine the latest applicable BIOS or compare installed versions. The ambiguous 13/13.5-inch variant remains Unknown and other unsupported models send no request. [Source coverage and limits](docs/SURFACE-FIRMWARE-HISTORY.md).

The first official guide catalog is generic **Microsoft Surface only**, via explicit browser actions; it is not exact-model/revision matching. Other manufacturers are Unsupported until their official references/adapters are verified. OEM PCs/laptops require OEM firmware, never a similarly named retail board's BIOS. No assets, flashes, silent installs, encryption changes or restarts occur. See [firmware source/precaution contracts and staged matching](docs/FIRMWARE-UPDATES.md).

The [Hardware Upgrades tab](docs/HARDWARE-UPGRADES.md) starts with a separate **Read hardware inventory** action for allowlisted local CIM PC/motherboard/CPU/RAM/GPU/storage facts, with exact provider sources and query-attempt time. It does not run with Scan local, contact manufacturers, or collect serial numbers/UUIDs/service tags. Missing, malformed, inaccessible or truncated provider data stays Unknown/Partial/Failed; these observations are not compatibility advice. Exact-model official RAM/CPU/required-BIOS/expansion/storage specifications and budget/use-case-gated advice remain queued. Detected facts, manufacturer-verified limits and manual checks stay separate. PSU/connectors, clearance, free physical slots and soldered-memory upgradeability are never inferred. This request authorizes no purchase or BIOS update.

## Selected application review routes

Loaded current-user Main/Bundle packages now support a separate **Preview package page** and **Open reviewed package page** workflow. The exact documented Windows App features destination is family-level. MadClean refreshes current-user metadata before requesting it, preserves partial coverage/restrictions, and invalidates stale selections. It does not request uninstall, reset or repair, and a shell return does not prove that the page appeared. [Scope and validation](docs/PACKAGED-APP-SETTINGS.md).

The desktop registrations page also prepares an exact **selected MSI request** preview with a separate acknowledgement and confirmation. It uses only a canonical registered ProductCode and full Windows Installer UI with `/x ... /qf /norestart`, never a raw uninstall string or folder deletion. The fixed per-user unmanaged backend passed its source-bound Windows test. Public submission remains disabled pending approval and the separate actual WPF qualification; ordinary inventory remains read only. The separate disposable test can install/remove only its fresh inert per-user validation product. Windows Installer reports, registration refresh and leftover candidates remain distinct evidence. [Request contract](docs/MSI-UNINSTALL-REQUEST.md).

## MadClean updates and the in-app reminder

The **MadClean updates** page and Overview status show **“Update checking not configured”** in the default build. No release source is enabled or contacted automatically. The existing Check updates action continues to cover installed apps and Windows/driver offers; **Check MadClean updates** is a separate explicit action, with progress and cancellation.

For a session-only choice, use **Use trusted GitHub source for this session** on the MadClean updates page. It enables only the pinned `MadGenius9/MadClean` source and changes the status to **Not checked**. You must then choose **Check MadClean updates** yourself. Configuring a source does not create a release or establish that anonymous access works. **Disable for this session** clears that session's release result, notes and reminder; **Use deployment setting** restores the setting loaded at launch. These controls send no request, write no settings and cannot install anything. Restart restores the deployment setting. An invalid deployment setting remains visible even when you explicitly choose a session override.

For an optional deployment default, create `madclean-updates.json` **beside MadClean.exe** with exactly:

```json
{"repository":"MadGenius9/MadClean"}
```

Restart MadClean after changing this deployment configuration. This build accepts only that pinned GitHub repository; arbitrary hosts, repositories and extra fields (including credentials) are rejected. The configuration is optional, read only, bounded to 4 KiB, and is not shipped/enabled in the package. Do not put a GitHub token or password in it.

A user-initiated check anonymously queries GitHub's latest published full-release metadata. Supported stable tags use `vMAJOR.MINOR.PATCH` or `MAJOR.MINOR.PATCH`. A successful comparison is scoped to that configured stable channel; malformed versions, failed requests and unchecked sources never become an up-to-date claim. Offline/timeouts, denied/rate-limited access, malformed responses and cancellation have explicit results. GitHub may return 404 for a private/inaccessible/missing repository **or** for no published stable release; MadClean reports that ambiguity honestly.

A confirmed newer version shows an **in-app reminder** across pages, its confirmation time, and plain-text release notes. Failed/cancelled rechecks retain that previously confirmed reminder with the latest check status; a successful no-newer-release comparison clears it. This knowledge lasts for the current app session. There are no startup checks, polling timers, scheduled tasks or external reminder services.

**Release notes / download** opens a validated HTTPS GitHub release page in your browser for manual review/download. If anonymous access fails for the private repository, the configured releases page can still be opened in your signed-in browser. MadClean does not collect/store/embed credentials, retrieve release assets, install itself, elevate, or restart Windows. Review the publisher/signature and release notes before choosing a download.

## Safety and scope

See [integration contracts](docs/INTEGRATIONS.md), [validation limits](docs/VALIDATION.md), and [agent rules](AGENTS.md).

- Cleanup enumerates only `%LocalAppData%\Temp` and `%WinDir%\Temp`. It inventories old readable files, reports categories/bytes/exclusions/errors, and makes **no deletion-safety guarantee**. Downloads, documents, saves, credential stores and browser profiles are not supported cleanup roots. Recent files, known protected names/extensions, encrypted/offline/system files, locked files and reparse points are skipped. No browser cache/profile sweep is implemented in phase 1. A successful sharing check does not prove inactivity; active use remains explicitly Unknown, including surviving mapped views. Candidates are read-only and never deletion permission.
- Startup coverage is Run/RunOnce in shared HKCU and both 32/64-bit HKLM views, plus the user/common Startup folders. These are registered entries, not proven enabled executions. Publishers and shortcut targets remain unknown; command lines are deliberately not collected. Services, scheduled tasks and packaged startup tasks are not covered.
- Defender results are actual provider flags and recorded detection IDs/actions. No new malware scan runs. An empty history does not mean a malware-free computer. MadClean is not an antivirus engine.
- App update discovery uses the structured WinGet SDK against the configured `winget` source; unmapped installed apps remain outside coverage. The separate legacy CLI diagnostic parses a limited English text-table format, so localization/version changes and ambiguous Unicode widths produce Unknown in that diagnostic. A structured SDK result does not qualify the legacy parser. Missing update information never becomes “up to date.” Windows Update returns offers from the configured service, including drivers; this is not an exhaustive OEM driver catalog or a recommendation to replace every driver.
- Activity events go to `%LocalAppData%\MadClean\activity.jsonl`, rotated into one `.previous` file at approximately 1 MB. Only timestamp + enumerated operation/outcome are persisted. No provider output, filenames, command lines, usernames, detection resources or secret values are logged. Inventories/baselines exist only in memory. Explicitly chosen exclusion paths and scope flags persist separately in the local cleanup-exclusions settings file; no file contents, raw uninstall commands or scan inventories are saved there.

## Later milestones

[Duplicate-file and shortcut discovery](docs/FILE-REVIEW-ROADMAP.md) now ship as separate explicit read-only modules. Later last-copy-protected duplicate actions and selected shortcut-only removal remain gated; neither runs during ordinary inspection.

See the explicit [capability queue](docs/CAPABILITIES.md), including the later [Windows Diagnostics module](docs/WINDOWS-DIAGNOSTICS.md): evidence-based health/crash reporting, explicit non-repair corruption checks, then guided selected repairs. D1a event evidence is implemented separately; deeper WER metadata, integrity checks and repairs remain gated. Ordinary scans run no SFC/DISM or repair commands. Fresh exact candidate review before any selected cleanup; reversible startup actions; supported selected uninstall and ownership-evidence leftover review; explicit user-initiated Defender scans; individually selected software/driver installs using Windows Update, official manufacturers or trusted package sources. No registry cleaner, bulk driver replacement, forced restart or silent elevated action. Restore points may support eligible system changes; **they do not recover deleted files**. File recovery needs a separate backup strategy.


Development CI separately prepares an owned self-contained build to validate standalone startup, without a distribution ZIP or executable upload. [The startup check](docs/PUBLISHED-STARTUP-VALIDATION.md) distinguishes publication, neutral UI observation, loaded bundled runtime, actual exit and owned teardown; compilation alone is not a tested executable. The [roadmap ledger](docs/ROADMAP-STATUS.md) records outstanding action, manufacturer-source and release gates.


Selected Windows Update driver and firmware offers now show [provider-reported driver names and declared installation characteristics](docs/WUA-OFFER-METADATA.md), with independent unknown/failed field coverage. These declarations do not verify versions, compatibility, elevation or complete OEM prerequisites; no installation or restart is performed.


Cleanup now includes a [selected metadata worksheet](docs/CLEANUP-SELECTION-REVIEW.md) for up to eight explicitly added actual candidates. Fresh per-file observations retain exclusions, stream coverage and blockers; cancellation leaves unprocessed rows Not checked. No deletion, persisted selection or reclaimable-byte claim is introduced.


The Drivers page also offers a separate explicit [present-device driver-property inventory](docs/DEVICE-DRIVERS.md). It reports Windows device-property versions, INF dates and providers with independent missing/denied/invalid states. It never matches those rows to update offers or establishes loaded-binary versions, signatures or update eligibility.


The app-update SDK query uses a bounded caller wait, but its native operation may finish later. Cancellation preserves an Unknown/Cancelled result and keeps ownership visible. MadClean waits for its actual native worker before allowing another app check or closing the window; it never kills the shared WinGet server or promotes a timeout after it settles. The legacy CLI observation remains development evidence, with no silent fallback from a failed SDK query. [App UI validation](docs/APP-UPDATE-UI-VALIDATION.md) and [published App validation](docs/PUBLISHED-APP-UPDATE-VALIDATION.md) passed separately at source `b670db51`, with actual Partial results and settled ownership; they remain separate from the SDK harness proof.

Optional disk identity accounting now also displays [reported default-stream allocation](docs/DISK-IDENTITY-ACCOUNTING.md), taken from existing native metadata observations. Missing/conflicting values stay Unknown; logical sizes remain independent, and no allocation sum or physical/reclaimable-space claim is made.

Disk identity analysis now keeps its actual metadata worker visible through caller timeout/cancellation and blocks retry or normal window close until that owner settles. Its attempt/response times do not claim simultaneous per-file observations. Cleanup selection uses exact display-row/candidate bindings: excluded/error rows cannot become candidate actions by sharing a displayed path, and interrupted publication leaves no current preview.

In Update Center, select a current Available app offer and choose **Read selected catalog metadata** to review bounded publisher, description, license and release-note text for that exact offered version. This explicit online read may refresh WinGet's manifest cache. Catalog claims do not verify publisher identity, compatibility or installation readiness. Changed/ambiguous versions and missing fields remain Unknown; no download or installation is requested. [Contract and Windows validation limits](docs/APP-PACKAGE-METADATA.md).

**Review selected installer requirements** separately asks the SDK for an applicable manifest installer under a fixed User/Interactive profile and shows reported type, architecture, scope, locale, elevation and authentication. This is an exact-version requirements review, not a completed upgrade check or permission to install. Installed scope, restart behavior, dependencies and readiness remain unknown; no applicable installer never means up to date. [Supported contract](docs/APP-INSTALLER-REVIEW.md).

The [guided repair protocol](docs/SYSTEM-REPAIR-WORKFLOW.md), disabled native lifecycle and existing-history recovery now connect to a [guarded public Diagnostics review](docs/SYSTEM-REPAIR-PUBLIC-REVIEW.md). Select RestoreHealth/scannow to prepare a local effects review; no history, identity or servicing query starts automatically. Repair execution, production journal creation and history review remain disabled. Portable model tests/WPF compilation are not Windows repair or public-control qualification.

### Build SDK selection

`global.json` selects SDK 10.0.403 exactly. SDK patch roll-forward is disabled so a newer preinstalled runner SDK cannot silently change the SDK-supplied linker dependencies used by the separate publish lockfiles. CI records `dotnet --version` after setup in each .NET job. Keep locked restore enabled; an intentional SDK update must also regenerate and review the affected development/publish lockfiles. This is build-tool selection, not an app runtime update or self-install feature.

The explicit present-device driver read now retains bounded hardware/compatible-ID lists in memory. The existing selected-offer prerequisite review can show counts of literal identifier correspondence from current accepted sources. This is not exact-device/OEM compatibility, installed/offered-version ordering or permission to install. ID values are withheld from the device panel/logs, and absent correspondence remains Unknown. [Contract and limits](docs/DEVICE-DRIVERS.md).

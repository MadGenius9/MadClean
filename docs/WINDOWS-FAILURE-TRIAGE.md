# Bounded Windows failure triage

## How CI treats inconclusive checks

`tools/windows_check_gate.py` decides whether the Windows checks job is green. Any failed check fails it. An inconclusive check also fails it unless it is listed, with a reason, in `tools/windows_known_inconclusive.json`. Accepted checks appear as a warning and stay inconclusive in the published report, so a green job is not proof that they passed. Remove an entry once its check passes reliably. Add one only when the runner cannot settle the check, never to hide a regression.

Assessment: 2026-11-13, exact source `f7007946152105e10cbe9de13386a2f522505ce1`, hosted run `43322307377` attempt 1, immutable verification commit `51b59d6ea86db2dbd3dd5800fc024f714f0e7e40`. The preserved original-byte capture manifest SHA-256 is `f77fdfa64abb0b7a1391a257a1453de3b636437f5a27f0c059414e47c00dfb04`.

The build passed. Windows Core records contain 2,432 Passed and 13 NotExecuted out of 2,445; NotExecuted records are not passes even though the raw VSTest counter says zero. Separate repair-review UI, local update history, SDK compilation, structured update discovery/selected metadata and actual published neutral startup passed their recorded scopes. The combined passive report is **inconclusive**, not a finished product or production action qualification.

## Ten inconclusive checks

| Check | What the actual evidence establishes | Hypothesis or limitation | Smallest justified next step |
| --- | --- | --- | --- |
| Defender scan timestamps | The real shared status response contains no qualified scan timestamp. | Runner data may lack one; Unknown does not mean never scanned, healthy or malware-free. | Keep nullable Unknown. A positive timestamp case needs an actual supported provider observation, not an invented scan or ordinary-inventory scan action. |
| WER store read | Both stores return S_OK with a null key and no projected metadata. | Current contract does not establish whether that is supported empty enumeration. No populated metadata was validated. | Keep Unknown and seek exact supported end-of-enumeration evidence. Do not reinterpret null as empty or invent a native error. |
| DISM metadata capability | Fixed-host/manifest and both import-command lookups pass; import under disabled autoload fails. | A startup dependency may be unavailable under this isolated profile, but the actual missing command is unknown. | Document the probe profile. A further experiment must answer the actual-host-profile question below, not expand the classifier. |
| DISM captured built-in import | Actual Core CmdletInfo and assembly binding pass; invoking that object still fails under disabled autoload. | This is not proof that Import-Module itself is missing or that production DISM is broken. | Keep the original result and production host separate. No fallback or metadata acceptance relaxation. |
| Managed Win32 relative rename | Actual owned relative-root move returns Win32 87. | The tested Win32 profile is not established on this runner. Error 87 alone does not identify an invalid field. | Retain the unsupported observed profile; no padding guess, absolute-path retry or backend switch. |
| C++ Win32 relative rename | SDK-compiled control using actual fields returns the same 87 and sizes. | This narrows the issue beyond managed packing; it does not prove a universal Win32 relative-root prohibition. | Preserve this independent outcome and the official RootDirectory wording below. No further duplicate probe. |
| Mapped-view witness | A new exclusive read-only open is refused with Win32 32 while the view is live. | No mapped write or universal inactivity guarantee was observed. | Keep the witness unverified; never use the refusal as proof that every active file is protected. |
| NT source-parent guard | Moving out succeeds; restoring into the read-only-shared source fails with `0xC0000043`. | The target-directory internal write open conflicts with this exact guard. | Record this protection design as incompatible with the required full move/restore sequence. Do not weaken sharing. |
| NT destination-parent guard | First move into the read-only-shared destination fails with `0xC0000043`. | Same documented target-directory sharing conflict. | Preserve the failure and closed action gate. Baseline/ancestor success cannot qualify it. |
| Legacy update discovery | Process exits zero with nonempty output, but the limited English table header is unrecognized. | No retained header, locale or version establishes which compatibility condition failed. Structured SDK discovery independently returns Partial with 68 rows. | Document the legacy response limitation. Do not broaden parser acceptance without an actual supported schema or call zero rows up to date. |

## Specific conclusions

The native rename reference documents an internal target-directory open for `FILE_WRITE_DATA | SYNCHRONIZE`; the fixture intentionally strengthens selected directory sharing to read-only. The direction of the two observed sharing failures therefore matches the tested design. See [the guard contract and earlier independent observations](SHORTCUT-DIRECTORY-GUARDS.md).

The exact official Win32 `FILE_RENAME_INFO` reference was retrieved from MicrosoftDocs/sdk-api commit `656e9656bfaef34dd29cd7ee9e1146aec17e924c`, path `sdk-api-src/content/winbase/ns-winbase-file_rename_info.md`, SHA-256 `14ab160d2f24a8e49ca364c2572944a45196a00673c66178922ef3925719647d`. Its RootDirectory member explicitly permits a directory handle for a relative name; FileNameLength is in bytes and a terminating null is not required. Thus the current reference does **not** justify replacing the observed runner limitation with a universal NULL-root requirement. The independent absolute-name control is not a production fallback.

Both passive DISM scripts set `PSModuleAutoLoadingPreference=None`. The actual `ComponentStoreStatusHost` instead creates a default runspace, sets `All`, and imports the same fixed inbox manifest. A precise remaining question is whether the *actual host metadata profile*, stopped before any health command, imports/binds successfully on the current runner. Alternatively, reading the exact inbox manifest/startup dependency could establish the missing dependency. Neither comparison has been executed here. No claim about its answer, trust, elevation or command readiness follows from the restricted probes. Repeating their error-classifier expansion would not answer that question.

The legacy parser's four supported English layouts already have regression coverage for narrow spacing, localization, Unicode/control ambiguity and malformed/truncated responses. There is no demonstrated parser defect in the retained data. Production App discovery uses the structured SDK, whose positive evidence remains independent.

## Engineering outcome and boundaries

This bounded pass found no demonstrated production defect warranting native behavior changes. It corrected stale documentation and distinguished explained guard incompatibility, restricted probe coverage, unresolved environment responses and independently successful product paths. Existing check states, required report semantics, parser acceptance, native call profiles and all execution gates remain unchanged. No new diagnostic fields, probes, host/VM operations, maintenance commands, permission changes or final package were added.

The next roadmap dependency under research is hardware **and compatible-ID** correspondence in the existing present-device worker and selected driver review. It requires actual official property-key/type/list contracts first. Matching declarations would still not establish exact-device/OEM suitability, installed version, restart safety or installation permission. The remaining WUA COM handoff/restart, production journal/recovery, active-file cleanup/keeper, startup and manufacturer evidence gates remain separate. See [the completion assessment](END-TO-END-COMPLETION-ASSESSMENT.md).

## Matching-source comparison after the device-ID implementation

Run `43438866005` attempt 1 at `db5f779e86eaa4f50014026ae2108a8e70cfcdb1`, verification commit `85265df069cc57719beefecee96dcd74bcab1a38`, contains the same 99 checks: 89 passed and 10 inconclusive, with no failed check record. Every non-passing check's state and full detail are unchanged from f700794. No new regression is demonstrated. Smoke and legacy discovery return exit 2 for incomplete evidence; this explains the outer job failure without claiming a failing test. Build passed, Windows Core recorded 2,483 Passed and 13 NotExecuted out of 2,496, and distributable publishing was skipped.

The new real identifier projection accepted 63 hardware-ID lists and 40 compatible-ID lists among 67 observations; those counts include valid empty lists. Actual UI state/count bindings and normal published neutral startup passed. This establishes neither a real offered-driver correspondence nor unique hardware, compatibility or installation readiness. Captured original-byte manifest SHA-256: `dee0d0879f34aa27c0ec984d1714fdd27ff43f5ef64bc9d069728e9a723f3877`. An independent evidence review verified all sizes, hashes and source/run/attempt/ref contexts.

Unchanged probes are not rerun manually. The next finite diagnostic adds one separate metadata-only default-runspace import observation. Its result is independent of both existing restricted probes; [its fixed scope](DISM-CAPABILITY.md#finite-default-runspace-import-control) cannot enable or qualify servicing. No parser expansion, sharing relaxation or gate activation follows from this comparison.

## Finite question resolved at 319c380

The separate default-runspace import/binding control passed on run `43485392342`, with exact one-module binding and all observed object cleanup confirmed. The ten original inconclusive check objects remain unchanged; 90 of 100 checks pass and none is failed. This confirms that the inbox module can import under that compound metadata profile, not that autoload alone caused the restricted failures. No health operation/output schema, publisher trust or action readiness is qualified. See [the exact evidence and stopping rule](DISM-CAPABILITY.md#actual-default-profile-windows-result). No unchanged fixture was manually retried.

## Unchanged adad27e evidence

Source `adad27e3285f8bfb37f325daf032bf68c9870e81`, run `43487855484` attempt 1, verification commit `301536096cf899b56d16080bc3bc22e9f482b003`, again contains 100 checks: 90 passed, 10 inconclusive, none failed. All ten non-passing full check objects equal the preceding 319c380 run. Default-profile DISM import remains passed. Windows Core records are 2,560 Passed and 13 NotExecuted; build/boundary checks passed and distributable publishing was skipped. Smoke/legacy exit 2 explain the outer failure; its WPF/native step name identifies no new root cause.

The MSI job was skipped and supplied no report. Artifact absence is not an attempted failed installer test. Capture manifest SHA-256: `4cd559b588746d484d5de71aafd0f1bfd199a6bf2de05380be3403dd72cd863e`; independent review verified file sizes/hashes and source/run/attempt/ref contexts. No unchanged fixture was retried.

A read-only GitHub CLI capability check reports an invalid configured GH_TOKEN, despite returning process exit zero. That is not usable-authentication evidence. Authorized Git transport still reads/pushes source; no current connector exposes workflow dispatch. No credential was printed, replaced or borrowed, and no manual MSI workflow was dispatched. Its exact disposable fixture authorization must be established from authenticated standing instructions before execution; repository guidance records constraints, not standalone user consent. Public activation remains the distinct historical decision in the MSI review.

## Source-bound f82f9bf comparison, 2026-11-14

Run `43537524544` attempt 1 at full source `f82f9bf97fb7e5c57b3c5af6e02bea7fe534e05e`, verification commit `35bc8b191dc2cba6c8f242b68510572d65a42a78`, again has 100 checks: 90 passed, ten inconclusive, none failed. All ten full nonpassing objects equal adad27e. Build/boundary passed; Windows Core records show 2,577 Passed and 13 NotExecuted; package publication and MSI were skipped. Smoke/legacy incomplete-evidence exit 2 explains the outer failure. No unchanged diagnostic was manually retried.

There is **no guarded existing-only reopen result**: the report contains no modern/reopen check, source guards are false and no App/tools runtime callsite exists. Reopening therefore did not run; neither success nor a native reopen defect is established. Source/parsing tests cannot replace this missing runtime evidence.

Raw capture manifest SHA-256 is `fbf012567032b7a9c76ea222642397f8f03d14cb28c80e2037aaccaa036ba06a`; an independent reviewer verified hashes, contexts and the unchanged comparison. A fresh catalog check still exposes no dispatch connector or handoff-start capability. `get_handoff_status` can only observe an existing operation and does not dispatch a workflow. CLI authentication still reports invalid; no credentials were extracted or changed. The concrete manual test route remains in [the MSI handoff](MSI-RECOVERY-BACKEND-QUALIFICATION.md), subject to its exact fixture authorization and separate public-activation restriction.

## Source-bound 688ffcb comparison

Run `43613301768`, attempt 1, full source `688ffcb06d339f1f7b311c663e2e87b0a9a822e5`, verification commit `cb83328be57941b88fed1383fc007cb077f4c7f7`: same 100 names and states, 90 passed/ten inconclusive/zero failed. All ten full inconclusive objects equal f82f9bf. Four passed details change only observed counts. Windows Core has 2,618 Passed and 13 NotExecuted (2,631 actual records); no failure. The raw counter's zero notExecuted is not substituted for the actual records. Smoke/legacy exit 2 again records incomplete evidence. Distributable publication and MSI qualification were skipped.

The journal SDK compile-only stage passed, now including the BOTH signature, classes, error constants and layout assertions. This resolves that source checkpoint's installed-SDK compilation question, not native enumeration, reopening or recovery. No modern runtime observation exists; its source gate is still false. Repair-review UI passed; the history provider returned Partial with two requested/two returned records, not complete coverage. Do not rerun the unchanged probes to manufacture qualification.

Nine raw evidence files are preserved with capture manifest SHA-256 `28f4d17efbf8112b871555e950ff6a4ee08a5e3b365ff4e60c7a9685d2fc5ae7`; independent review verified hashes and contexts. A repeated read-only CLI status still reports invalid configured authentication despite exit zero; the current catalog still has no dispatch or handoff-start tool. No credential change, manual dispatch, installer or modern native test occurred. The next useful runtime question is a separately reviewed, exact owned existing-only fixture, with current source identity and negative namespace cases—not another API-shape assertion or a repeat of the old shortcut/import controls.

## Source-bound 796c290 comparison, 2026-11-16

Run `43617343081`, attempt 1, source `796c29057007aa3984033f4063541a2395e5b5e2`, verification commit `b254ca1592200ae9adb99c75aec9f1fd5d5e81b0`: same 100 check names/states, 90 passed and ten inconclusive. All ten full inconclusive objects equal the preceding 688ffcb run. Windows Core records 2,639 Passed and 13 NotExecuted (2,652 total), zero failures; the 21-case increase is portable observation-policy coverage, not native reader execution. Build and installed-SDK ABI stages passed. Smoke/legacy exit 2 again reflects incomplete observations. Packaging and MSI qualification were skipped; no modern runtime result exists.

Raw nine-file capture manifest SHA-256 is `d35d22a20995870f1bbe7fb4a469418fb7ab81eb2206b9ace36cf2aa2500df87`; independent review verified byte counts/hashes, source/run/attempt/ref and the exact comparison. No CI retry occurred. The proposed fixture review found precise ACL/seed-framing requirements and a missing reached-boundary observation contract; those are recorded in [the existing reader plan](MODERN-OWNED-JOURNAL-SAMPLE.md#exact-next-runtime-boundary-plan-only). Fixing that local evidence contract does not enable a hook, establish fixture authorization, qualify native behavior or change production guards.

## Dispatch-path clarification, 2026-11-21

The cloud runtime's supported read-only network comparison now identifies a proxy-layer blocker: sandbox curl cannot reach its proxy bridge; the same public Actions API request outside that bridge receives CONNECT403 before TLS reaches api.github.com. Desired host metadata omits api.github.com, while Git transport hosts are listed; reported enforcement state remains unknown, so the actual proxy response is the observed fact. No network configuration or credential changed. Earlier gh-auth invalid-token labels do not prove GitHub rejected credentials under this blocked path. No workflow-dispatch connector/live request-changes tool is available here.

The new [existing-reader qualification route](EXISTING-READER-QUALIFICATION.md) is reviewed/source-tested and remains unrun pending API access or an owner manual dispatch. Its isolated evidence never replaces ordinary latest/report.json and cannot resolve or relabel the ten previous inconclusive checks. No CI retry, MSI/repair action or release was dispatched during local implementation.


## Workflow expression correction, 2026-11-21

Commit `ce7dbaced35ad101f309919124189b23b30ac09f` introduced an extra closing parenthesis in the evidence-publisher job condition. A YAML-only check missed it. Pinned actionlint 1.7.7 reproduces the historical expression error at line 438; the corrected workflows pass its Actions-aware checks. This is a workflow-definition defect, separate from earlier runs whose build/tests passed and native observations remained inconclusive. The live GitHub annotation was not retrieved: API access remains blocked at the cloud proxy.

The new standard Ubuntu Workflow syntax job verifies the official actionlint release archive against SHA-256 `023070a287cd8cccd71515fedc843f1985bf96c436b7effaecce67290e7e0757` before validating every workflow. Shellcheck/pyflakes integrations are disabled; syntax success establishes neither shell correctness nor Windows qualification. Distinct job display names and a source/run/attempt-bound passive summary now distinguish build/unit-test stages from incomplete Windows qualification. The summary never changes native exit codes, readiness, action gates or release permission.

Local verification: all workflow lint checks passed; Python 409 passed and one skipped (410 total). The summary was also checked against the preserved cf58105/run44201567805/attempt1 evidence: it correctly reports build/test success and 90 passed, ten inconclusive, zero failed Windows observations. No C# source changed and the .NET suite was not rerun for this CI-only correction. Independent review found no blocking issue. No new native fixture or manual workflow dispatch occurred; the seven-case existing-reader route remains unqualified until its separate source-bound Windows run.

## Publisher checkout failure in run 44976128151

Source `388a16b9ec7ee946c0a5aba618d8a1ac736ac35e`, attempt 1, verification commit `0c3bd2a`. The workflow started and the solution compiled with zero warnings and errors. The bounded diagnostics trace ends at the existing-reader publisher's checkout-root comparison during Python tests. Core tests and runtime qualification were skipped, so no runtime report exists for this run. The log excerpt omits both paths. Git for Windows expanding an 8.3 alias is consistent with the trace and is a known issue addressed in the ordinary evidence publisher.

The existing-reader publisher now checks both ancestor chains for reparses before comparing filesystem identities. It checks the input's ancestor identities too, preventing another spelling of the checkout from bypassing the report-location restriction. The summary displays verified stage outcomes when the source-bound record explicitly reports an absent runtime report. The actual run's preserved latest.json reproduced the missing-report summary locally. Local Python ran 413 cases with 411 passed and two Windows-only skips. The short-path regression requires Windows with 8.3 names available. Windows confirmation remains pending.

## Runtime follow-up from run 44988294797

Source `c454c7a1d667c535efb2f61be32e91ea2ee6400d`, attempt 1, verification commit `af13c3f`. The Windows build, Python publisher tests and Core tests passed. The runtime report contains 89 passed, 11 inconclusive and zero failed checks. Nine inconclusive check records are identical to the prior completed runtime report at `6be8355`. The combined update discovery check still reports an unknown legacy WinGet result. Its WUA source returned Available with zero offers, compared with three software offers previously. With no rows, the WUA metadata projection could not be observed on a real offer. Structured and published SDK discovery passed. Packaging was skipped.

The legacy WinGet parser had a separate reproducible defect. Removing every carriage return could join output fragments into a plausible package identifier. The parser now normalizes CRLF and preserves standalone carriage returns for the existing control-character checks. The regression returned Available before the correction and Unknown after it. Normal Windows line endings preserve the verified row and its versions. The recorded runner diagnosis is HeaderNotRecognized, and its raw output was never exported. This local defect does not establish the cause of that runner observation.

Locked restore and Release solution build passed with zero warnings and errors. Core ran 2,745 cases with 2,744 passed and one Windows-only skip. The parser correction still needs its own hosted run.

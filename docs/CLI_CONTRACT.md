# CLI Contract — AgentDebugToolkit.UiAutomation.Cli

All commands are invoked as `agentdebug-ui <verb> [options]` and print one JSON object to stdout.
Exit code 0 = success, non-zero = failure (with `"error"`/`"message"` fields populated).

This document covers Phases 1-4 verbs (see `IMPLEMENTATION_PLAN.md`). Extend this file as new
verbs are added in later phases — do not silently diverge from what's documented here.

## Executable identity (all four executables)

`agentdebug-ui.exe`, `agentdebug-vs.exe`, `agentdebug-console.exe` and `agentdebug-mcp.exe`
support `info [--verifyPackage [true|false]]` (also `--verifyPackage=true|false`). Only this verb
accepts bare `--verifyPackage`; malformed booleans/unknown info arguments return `invalid-argument`.
It prints one minified JSON envelope and exits before DPI/STA setup, UIA, EnvDTE, broker/session
access, or MCP hosting. No target HWND, debugger instance or console session is required.

Success fields (camelCase, identity `contractVersion:1`):
- `tool`: `ui`, `vs`, `console`, or `server` (the MCP executable).
- `version`: assembly informational version; `moduleVersionId`: compiled module identity.
- `executablePath` / `executableSha256`: actual process executable and lowercase SHA-256.
- `assemblyPath` / `assemblySha256`: this component's actual loaded assembly path and file hash.
  Under `dotnet component.dll`, the process executable is dotnet, not an invented apphost path.
- `architecture`: actual process architecture (`x64`, `x86`, etc.), not an inference from RID.
- `build`: embedded `sourceCommit`, nullable `sourceDirty`, `configuration`, nullable
  `runtimeIdentifier`, `deploymentKind`, nullable `selfContained`. Unknown Git facts are null,
  never a fabricated clean build. Git failures during compilation emit a build warning.
  `managed-source` denotes an ordinary source build; the publisher explicitly embeds
  `portable-package` with win-x64/self-contained identity. This is build distribution intent,
  not a guess based on a directory name or the presence of a manifest.
- `capabilities`: versioned feature IDs compiled into this binary, not inferred from a live
  checkout, installer marker, file timestamp, provider, or another executable. Common IDs are
  `toolkit.info.v1` and `toolkit.package-verification.sha256.v1`. UI IDs include
  `ui.get-state.v1`, `ui.set-toggle-state.v1`, `ui.activate.restore.v1`,
  `ui.lookup-diagnostics.v1`, `ui.click.coordinates.v1`, `ui.click.background.v1`,
  `ui.send-keys.window.v1`.
  VS IDs include `vs.get-callstack.v1`, `vs.get-exception-info.v1`,
  `vs.evaluate.side-effect-opt-in.v1`; console has `console.sessions.v1`; server has
  `mcp.toolkit-info.v1` and `mcp.tool-groups.v1`. These do not grant mutation permissions.

Build facts never query Git or .built-version at runtime. Copied managed builds retain their
embedded facts but report their new actual paths/hashes. A dirty source commit cannot reproduce
the modified source by itself; the binary hashes identify the exact observed files. An unreadable
identity file returns `identity-read-failed`, not success with a missing/default hash.

### Portable package provenance

The existing publisher writes `package-manifest.json` only in its fresh staging package,
after publishing all four tools and copying docs. Schema 1 records `createdUtc`, `sourceCommit`,
nullable `sourceDirty`, `configuration`, `runtimeIdentifier`, four `tools` entries and `files`.
Each tool entry records `tool`, package-relative `executablePath`/`assemblyPath`, `version`,
`moduleVersionId`, `contractVersion`, `capabilities`, and embedded `build`. Each file entry has
a Windows-relative `path` and lowercase `sha256`; every payload file (including docs and native
runtime files) is covered, except the manifest itself. Source identity changes during publishing
abort before destination replacement. The publisher requires every tool's verification to match
before it moves the staged package; existing destination/backup behavior is unchanged.

`info --verifyPackage` checks the assembly directory, then its immediate parent only; it never
searches the disk/checkout. It adds `packageVerification`:
```json
{"status":"matched","manifestPath":"C:\\package\\package-manifest.json","checkedFiles":123,"issues":[]}
```
- `matched`: all listed payload hashes, required tool identities, running module/build/capabilities
  and paths match; relocation is allowed because manifest tool/file paths are relative.
- `mismatched`: malformed/unsupported manifest, missing/extra/tampered files or mixed/stale identity.
  Exit 1, `success:false`, `error:"package-verification-failed"`; identity and available verification
  facts remain present. `issues` entries have `path` and `reason`; uncertain checks never match.
- `not-present`: no manifest at either supported location. Identity read succeeds (exit 0), but
  this **does not mean verified**. `manifestPath:null`, `checkedFiles:0`. Consumers requiring a
  portable package must explicitly require `status == "matched"`.

Verification is read-only, rejects traversal/rooted/alternate-stream paths and reparse points,
and caps the manifest at 4 MiB/depth 32 and package entries at 10,000. It is a sequential snapshot,
not an atomic lock, code signature or trust mechanism: anyone able to replace both payload and
unsigned manifest can forge integrity evidence. Missing manifests do not reclassify portable
builds as managed builds; no installed toolkit or installer is updated by `info`.

### Managed install executable discovery

The existing managed build script writes `.built-version` at the checkout root only after
all four builds, required `info` identity/path/hash checks, and enabled legacy smoke checks
succeed. The legacy `toolkit`, numeric `version`, `commit`, and `builtUtc` fields remain.
Additive `schemaVersion:1` and `tools` provide exact absolute paths without layout guessing:

```json
{"tools":{"ui":{"executablePath":"C:\\checkout\\src\\AgentDebugToolkit.UiAutomation.Cli\\bin\\Debug\\net8.0-windows\\agentdebug-ui.exe"},"vs":{"executablePath":"C:\\checkout\\src\\AgentDebugToolkit.Debugger.VisualStudio\\bin\\Debug\\net8.0-windows\\agentdebug-vs.exe"},"console":{"executablePath":"C:\\checkout\\src\\AgentDebugToolkit.ConsoleAutomation.Cli\\bin\\Debug\\net8.0-windows\\agentdebug-console.exe"},"server":{"executablePath":"C:\\checkout\\src\\AgentDebugToolkit.Mcp\\bin\\Debug\\net8.0-windows\\agentdebug-mcp.exe"}}}
```

An old marker is invalidated before prerequisite checks. `-SkipSmokeCheck` skips only the
legacy no-verb ui/vs smoke checks, never the required four-tool `info` checks. Publication uses
a temporary file followed by a rename, with no marker on a failed prerequisite/build/check.
Dot-sourcing the script exposes its testable functions without running a build.
When the checkout commit is unavailable, the legacy `commit` remains empty; all four
binaries must still agree on their reported source commit, including consistently unknown
values. When the checkout commit is known, every binary must match it. Unknown provenance
is supported, not represented as a verified checkout commit.
Legacy markers without `tools` do not provide exact discovery: report that limitation rather
than invent a path. A marker is a successful-build snapshot, not runtime identity or an
integrity guarantee after files change; consumers must check the selected executable's `info`.
For portable packages, reuse `package-manifest.json` paths relative to that package's root and
require `info --verifyPackage` to report `matched`. MCP override precedence is unchanged;
neither mechanism searches for another installation or infers general interaction reliability.

## Option parsing

Boolean-style options that may be bare (bare means
`true`) are limited to `--screenshot`, `--paste`, `--verify`, `--clear`, `--all`,
`--includeUntitled`, and `--allowOutsideWindow`. `--allowOutsideWindow` accepts only `true` or
`false` (case-insensitive); any other value returns `invalid-argument`. For the other boolean-style
options, explicit `false` disables them and any other value enables them, as before.
A non-boolean flag with no following value, or followed by
another `--` flag, returns `invalid-argument` before window or element resolution. The error names
the missing flag and advises `--<flag>=` for an explicit value. For `--text`, the message is
`--text requires a value. Some shells (Windows PowerShell 5.1) drop empty-string arguments; use
--text= or, for type, --clear.`

Use `--name=value` to pass an empty value (`--text=`) or a value beginning with `--`
(`--text=--foo`). Only option tokens beginning with `--` are split at the first `=`; `=` in a
separate value token is preserved (for example, `--text foo=bar`).

**Behavior change (2026-10-14):** non-boolean bare flags no longer default silently to `true`.
Supply a value, or use `--flag=value` when it is empty or begins with `--`.

## DPI awareness (all coordinates)

**Fixed 2026-09-17:** `agentdebug-ui.exe` now declares per-monitor-v2 DPI awareness
(`SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2)`, falling back to the
legacy per-process `SetProcessDPIAware` on pre-Windows-10-1703 systems) once at process startup,
before any window/coordinate work happens. Previously the process was DPI-unaware, so Windows
silently virtualized every coordinate it observed or produced (UIA `BoundingRectangle`,
`GetWindowRect`, and the `SetCursorPos`/synthetic-input targets computed from them) against a
scaled ("low-res") virtual desktop — self-consistent on a single-monitor 100%-scale setup, but
inconsistent/inaccurate on scaled or multi-monitor displays, and the root cause of `click`/`type`/
`drag` landing on the wrong element on such systems.

**This is a coordinate-semantics change for every verb that reports or consumes screen
coordinates** — `inspect`'s `ElementInfo.BoundingRectangle`, `list-windows`' `WindowInfo`,
`click`/`type`/`drag`'s target math, `screenshot`'s captured region, etc. all now report/consume
**real physical pixel coordinates** instead of DPI-virtualized ones. No schema field changed (no
new "dpi" or "scale" property was added), only the numeric values' meaning on any display that
isn't at 100% scale. A caller that was compensating for the old virtualized values (e.g.
independently re-scaling coordinates before comparing them against its own physical-pixel
measurements) should stop doing so.

## Common types

### Selector
```json
{ "strategy": "Name" | "AutomationId" | "NameRegex" | "ControlTypeIndex" | "Coordinates",
  "value": "string" }
```
- `Name`: exact match against `AutomationElement.Current.Name`.
- `AutomationId`: exact match against `AutomationId` property (works for some target apps, not
  reliably for the target app family — see VALIDATION_FINDINGS.md).
- `NameRegex`: value is a regex tested against `Name`. **Not yet implemented** — reserved for
  Phase 3. **Fixed 2026-09-15 (Phase 16):** `--strategy`/`--scopeStrategy` parsing across every
  selector-consuming verb now goes through a central helper
  (`UiaHelper.TryParseImplementedSelectorStrategy`) that rejects `NameRegex` at argument-parsing
  time with a clean `invalid-argument` error, instead of it reaching
  `UiaHelper.ResolveSelector`/`ResolveSelectorAll`'s `NotSupportedException` uncaught (previously
  surfaced as a generic `unhandled-exception`). See `docs/KNOWN_OPEN_FINDINGS.md`.
- `ControlTypeIndex`: value format `"<ControlType>:<index>"`, e.g. `"Button:2"` — the nth matching
  control (0-based) among descendants of the scope. **Not yet implemented** (same as `NameRegex`
  above; rejected the same way at argument-parsing time since Phase 16).
- `Coordinates`: value format `"x,y"`, **client-area-relative** to the scope window. **Not yet
  implemented** (same as `NameRegex` above; rejected the same way at argument-parsing time since
  Phase 16).

### WindowInfo
```json
{ "hwnd": "0x00123456", "title": "Field Deployment Manager", "className": "WindowsForms10...",
  "pid": 12345, "processName": "TargetApp", "ownerHwnd": "0x00000000" | null, "isModal": false,
  "isForeground": true, "boundingRect": { "x": 21, "y": 69, "width": 1253, "height": 900 } }
```
(`ownerHwnd`/`isModal` fields added in Phase 4; omit or default false/null before then.)

`processName` (added 2026-10-16) is the owning process's `Process.ProcessName`; successful lookups
are cached per pid per invocation and failed lookups are retried. It is omitted when the process
cannot be read (exited, access denied). It is
additive and therefore also appears in `attach`, `list-windows`, and `wait-for-window-change`
output. Packaged (UWP/MSIX) apps may report `ApplicationFrameHost` rather than the app itself.

`list-windows` and `attach` enumerate visible top-level windows through Win32 `EnumWindows`, not
only UIA desktop-tree children. This includes owned native dialogs such as WPF
`MessageBox.Show(...)` windows (class `#32770`), returned with their owner handle and modal flag.
The returned HWND can be passed directly to `inspect`, `screenshot`, `click`, and `get-text`;
for example, `click --hwnd <message-box-hwnd> --strategy Name --value Yes`.

`boundingRect` is omitted entirely (not emitted as JSON `null`, per `JsonOutput`'s default
null-field-omission behavior) when Win32 `GetWindowRect` cannot read the window bounds. Callers
must treat a missing `boundingRect` key as "bounds unavailable", not as an error.

### ElementInfo (used by `inspect`, `read-visible-text`)
```json
{ "name": "OK", "controlType": "ControlType.Pane", "className": "WindowsForms10...",
  "automationId": "18750130", "isEnabled": true, "isOffscreen": false,
  "boundingRect": { "x": 1116, "y": 882, "width": 90, "height": 36 },
  "supportedPatterns": ["InvokePatternIdentifiers.Pattern"],
  "children": [ /* ElementInfo[] */ ] }
```
`boundingRect` is omitted entirely (same rule as `WindowInfo` above) when the element's
`BoundingRectangle` contains non-finite values, instead of serializing invalid numeric data or
throwing. `inspect` remains successful in this case; only the affected element(s) lack
`boundingRect`.

`inspect` additionally includes an optional **`State`** object on each element. Existing
element field names/casing, filters and depth-limit behavior are unchanged (the DTO currently
serializes its fields in PascalCase, including `State`). The new object's own fields are
camelCase and follow the `get-state` contract below. Unsupported state values are omitted;
failed reads appear in `State.errors`, not as off/false defaults. A supplemental state-read
failure does not turn an otherwise successful inspection into an error. Other verbs returning
`ElementInfo` do not request the additional state reads.

### Error envelope (on failure, any verb)
```json
{ "success": false, "error": "element-not-found" | "stale-context" | "ambiguous-process" |
  "ambiguous-window" | "ambiguous-match" | "timeout" | "process-not-responding" | "window-gone" | "window-not-responding" |
  "foreground-activation-failed" | "input-injection-failed" | "invalid-argument" |
  "session-context-write-failed",
  "message": "human readable detail" }
```

All HWND-based target verbs share an existence/responsiveness check before UIA or input work.
If `IsWindow` is false, they return `window-gone` and advise:
`Re-run list-windows --processName <name> to find the new hwnd and pid.` Replace `<name>` with
the target process name; do not reuse the old handle. A window that still exists but does not
respond returns `window-not-responding`. Scoped HWNDs use the same check. An already-running
`wait-for-element --state disappeared` still succeeds if its previously resolved window closes.

`ambiguous-match` includes the total `count` and at most 10 `candidates`, using the same summary
shape as `find-all`:
```json
{ "success": false, "error": "ambiguous-match", "message": "...",
  "count": 2, "candidates": [
    { "name": "OK", "automationId": "ok", "controlType": "ControlType.Button", "className": "Button" }
  ] }
```
The message states when more than 10 matches exist and only the first 10 candidates are shown.
**Behavior change (2026-10-14):** selectors matching several elements that previously acted on
the first match now fail for `click`, `right-click`, `double-click`, `drag`, selector-based
`move-mouse`, `type`, `get-text`, and `send-keys`. Use `find-all` to pre-check the count and
`--scopeHwnd` to narrow the action's search. Zero matches still return `element-not-found`;
exactly one match behaves as before. `find-first`, `find-all`, `wait-for-element`,
`set-grid-cell`, and `submit-chat-message` retain their existing resolution semantics.

Missing selectors can add an optional `lookupDiagnostics` object without changing the existing
error code. `find-first` with `found:false`, `find-all` with `count:0`, and filtered `inspect`
with `matchCount:0` may add it while **remaining successful**. Missing scope selectors and
`wait-for-element` timeouts with no matched element can also carry it; polling, timeout,
depth-limit hints and ambiguity behavior are unchanged.
```json
{"rootHwnd":"0x1234","isMinimized":true,"hint":"..."}
```
`rootHwnd` is the top-level root of the effective search HWND (`scopeHwnd` when applicable).
`isMinimized` is an actual Win32 `IsIconic` observation guarded by existence checks, not an
inference from missing UIA elements; unknown/gone-window facts are omitted rather than false.
The hint conditionally suggests checking the selected tab **if this is a WinForms tabbed UI**:
inactive pages may not expose controls, but a failed Name/AutomationId lookup does not prove
that the control is on another tab. The toolkit never switches tabs or restores/activates a
window to generate diagnostics. When actually observed minimized, the hint suggests an explicit
`activate --hwnd <rootHwnd> --restore true` only if interaction is intended, followed by another
lookup. Restoration cannot guarantee that the provider exposes the desired content.

State-changing UI verbs (`click`, `right-click`, `double-click`, `drag`, selector-based
`move-mouse`, `type`, `set-grid-cell`, `send-keys`, and `submit-chat-message`) verify that the
target top-level window is foreground before sending input. If it is not foreground, they request
activation and wait briefly for Windows to confirm it. They fail with
`foreground-activation-failed` rather than risking input in another foreground application when
Windows denies activation. Synthetic keyboard input rechecks foreground between independently
dispatched key units; if focus changes mid-sequence, it stops before the next unit and reports
`foreground-activation-failed`. The original target can therefore receive a partial sequence, but
the remaining input is not sent to the newly foreground application. Read-only verbs do not change
activation.

Foreground failures add `foregroundDiagnostics`: a read-only sequential snapshot of
`targetRootHwnd`, `isMinimized`, `foregroundHwnd`, this process's `processSessionId`,
`sessionProtocolType` (0 console, 2 RDP), nullable `isRemoteSession`,
`sessionConnectionState`/`sessionConnectionStateValue`, and per-field `errors`.
Unavailable nullable observations are explicitly null; unknown connection states are `unknown`.
`remoteClientWindowState` is always `unknown`: a local RDP client does not establish that the
toolkit process runs remotely, and session observations cannot establish whether the remote
client is minimized or why foreground activation failed. RDP restoration is a workaround,
not a proven fix. Diagnostics never activate, restore, reconnect, send input or retry activation.
Existing failure codes/messages remain, including legacy `activate`'s `stale-context`,
restore-attempt facts, and chat's existing `resolve-input` step on a false foreground result.
Success output is unchanged. These observations do not prove improved interaction reliability.

For coordinate-form `click`, `right-click`, and `double-click`, unless `--allowOutsideWindow` is
true, a non-minimized target's current `GetWindowRect` is checked before any activation or restore.
An outside point or unreadable rectangle returns `invalid-argument` without raising/restoring the
window or sending mouse input, independent of foreground focus. This preflight is skipped when
the target's top-level window is minimized: it is restored with `ShowWindow` before foreground
verification. After requesting restoration, the CLI polls every
20 ms for up to 1 second until `IsIconic` is false and `GetWindowRect` returns the same rectangle
on two consecutive reads. A failed rectangle read or a minimized state resets the consecutive-read
check. If restoration does not settle before the timeout, the command returns
`foreground-activation-failed` with a restore-timeout message and sends no coordinate input.
The point is still checked against a freshly read rectangle after activation/restore, immediately
before mouse input, unless `--allowOutsideWindow` is true. This second check covers restored and
moved windows; rejection at this stage can occur after activation/restoration.

---

## Phase 1 verbs

### `attach --process <name>`
Resolves a running process by exact name match (no `.exe` suffix assumed either way — match
flexibly). Persists session context and returns every visible top-level window owned by the
process, including owned native dialogs.
- **Fixed 2026-09-15:** a trailing `.exe` suffix on `--process` (e.g. `--process TargetApp.exe`) is now
  stripped (case-insensitively) before matching against `Process.ProcessName` (which never includes
  it). Previously this silently produced `process-not-found` despite the "match flexibly" contract
  above — the flexible matching was documented but not actually implemented for the `.exe` case.
- Success: `{ "success": true, "pid": 145376, "processName": "TargetApp", "windows": [WindowInfo, ...] }`
- Failure: `ambiguous-process` (include `"candidates": [{pid, title}, ...]`) or
  `"process-not-found"`.
- **Fixed 2026-09-15 (Phase 15):** persisting session context (`SessionContext.Save`) retries a
  transient `UnauthorizedAccessException` from the underlying `File.Move` (observed intermittently
  even with a single writer thread) with a short exponential backoff (5 attempts, 20/40/80/160/320ms)
  before giving up. If all retries are exhausted, `attach` now reports the dedicated
  `session-context-write-failed` error instead of the generic `unhandled-exception`. See
  docs/KNOWN_OPEN_FINDINGS.md for the original finding.

### `list-windows [--pid <n> | --all | --processName <name>] [--titleContains <s>] [--className <s>] [--limit <n>] [--includeUntitled]`
Scope (mutually exclusive; any combination returns `invalid-argument`):
- `--pid <n>`, or none of the three: the given pid, else the session context pid (unchanged
  fallback and `stale-context` errors). Every visible top-level window of that process, including
  owned native dialogs such as `#32770` MessageBox windows. No default exclusions.
- `--all`: every visible top-level window on the current desktop, any process.
- `--processName <name>`: windows of all processes whose `ProcessName` matches case-insensitively
  (a trailing `.exe` is stripped, as in `attach`).

Filters (narrow any scope; case-insensitive substring; an empty value returns `invalid-argument`):
`--titleContains`, `--className`.

Unknown, misspelled, or misplaced flags and missing values return `invalid-argument` with the
problem flag named and the accepted flags listed: `--pid`, `--all`, `--processName`,
`--titleContains`, `--className`, `--limit`, and `--includeUntitled`.

In `--all`/`--processName` modes only, these are excluded by default: DWM-cloaked windows
(`DWMWA_CLOAKED`; an API failure counts as not cloaked), windows with an empty title, and windows
with zero-area bounds. `--includeUntitled` re-includes empty-title windows only.

`--limit` (integer 1..200, default 50, else `invalid-argument`) caps the returned list after
filtering, in every mode. Order is Win32 `EnumWindows` order: top of the z-order first.
- Success: `{ "success": true, "windows": [WindowInfo, ...], "count": <returned>, "truncated": <more matches than limit> }`.
  Zero matches is success with `count` 0.
- Discovery is read-only and never changes the session context. Pass the returned `hwnd` to
  hwnd-based verbs, or `set-context` the `pid` for pid-based verbs.
- Window titles can contain sensitive data: filter first and keep only the rows you need. Example:
  `list-windows --all --titleContains "Sample Report"` might return a window titled
  `"Sample Report - Example App"`.
- Limits: windows in other logon sessions, on the secure desktop, or in session 0 are never
  visible to the CLI. Windows of elevated processes may be listed but probably cannot be driven
  from a non-elevated CLI (UIPI; not verified).

### `inspect --hwnd <h> [--maxDepth <n>] [--maxNodes <n>] [--maxDurationMs <ms>] [--screenshot true|false] [--nameContains <substring>] [--controlType <short name>]`
Dumps the UIA subtree rooted at the given window/element handle, and optionally saves a
screenshot.
- `--screenshot` is off by default: a screenshot is saved only when `--screenshot true` (or a
  bare `--screenshot`) is passed. Absent, `--screenshot false`, or any other value saves nothing.
- Success: `{ "success": true, "root": ElementInfo }`, plus
  `"screenshotPath": "C:\\...\\shot_20260914...png"` only when a screenshot was saved.
  `screenshotPath` is omitted, not `null`, when nothing was saved. The MCP `ui_inspect` tool
  omits the CLI-only `--screenshot` option and is read-only.
- `--maxDepth` defaults to `8`; the root is depth `0`. Filtering uses the same depth limit,
  without extending the traversal or resetting depth at each match.
  Deep trees are written in full (JSON nesting up to 1000 levels, about two per control level).
- `--nameContains`: case-insensitive substring match on a node's Name.
- `--controlType`: recognized short UIA control type name, such as `Button` or `Edit`
  (case-insensitive). Unknown names fail with `invalid-argument`.
- With both filters, a node must satisfy both (AND). With either filter, `root` is a pruned
  tree: retain matching nodes, the minimal ancestor chains connecting them to the root, and
  each matching node's own subtree within `--maxDepth`. Unrelated branches are omitted; the
  result is not a flat list.
- Filtered success adds `matchCount`, the number of matching nodes within the depth-limited
  traversal, not the number of retained ancestors or nonmatching descendants:
  `{ "success": true, "root": ElementInfo, "matchCount": 2 }` (plus `"screenshotPath": "..."`
  only when `--screenshot true` saved one).
  Zero matches still succeed with `matchCount: 0` and a root with `children: []`.
- Without filters, the tree is unchanged and `matchCount` is absent; the default response
  omits `screenshotPath` because no screenshot is taken. When requested, screenshots capture the
  original root, not just matching controls.
- Screenshots save to a standard folder, e.g. `%LOCALAPPDATA%\AgentDebugToolkit\screenshots\`.
- Depth-limit detection (additive; the default `--maxDepth` stays `8`). When traversal stopped at
  the depth limit and at least one node at that limit still has children, the response (filtered
  or unfiltered, including `matchCount: 0`) adds:
  `"depthLimited": true`, `"maxDepth": <value used>`, `"nodesBeyondDepth": <n>` and a `"hint"`
  string. `nodesBeyondDepth` counts the nodes at the limit that have children, not all hidden
  descendants. When nothing was cut off these four fields are **omitted** (never
  `depthLimited: false`). The check asks each limit-depth node for its first child
  (`TreeScope.Children`, `TrueCondition`, same as the traversal) and does not walk hidden
  subtrees; a provider error counts as "no children". The probing has a fixed budget, because a
  first-child request can make a provider build a large child list: at most 300 limit-depth nodes
  are probed and probing stops after 50 positives, and then `"nodesBeyondDepthCapped": true` is
  added and `nodesBeyondDepth` is a lower bound (the hint says "at least"). The cost of a single
  probe is still up to the provider. Electron/Chromium page content is often
  deeper than 8 (for example the Claude desktop chat input is at depth 16): a frame-only result
  with `depthLimited: true` is not an opaque app, so re-run with a larger `--maxDepth`. The hint
  suggests `max(30, 2 * maxDepth)`, always deeper than the depth already used.

#### Opt-in bounded inspection (also `read-visible-text`)

- `--maxNodes` accepts 1..100000 and counts admitted node snapshot attempts, including the
  root and failed reads. `--maxDurationMs` accepts 1..120000 milliseconds. Either flag enables
  incremental raw-UIA first-child/next-sibling traversal instead of eager child-list materialization.
  Both may be supplied; the first exhausted bound stops traversal. Repeating either flag,
  missing/noninteger/zero/negative/out-of-range values, or using them on an unsupported verb
  returns `invalid-argument`; paged readers and verified selection also accept these budgets.
  Bounded `--maxDepth` must be a nonnegative integer (default 8, root 0).
- Omit **both** flags to retain the legacy traversal and response shape. Limits are not new
  implicit defaults. Bounded inspection adds top-level `truncated` and `traversal`; bounded
  text retains `lines`/`truncated` and adds `traversal`. Existing `ElementInfo` names/casing,
  state, filters, depth-limit fields and optional screenshot behavior remain available.
- The cooperative timer covers traversal and its UIA property/pattern/navigation reads, not
  window resolution, subsequent filter pruning, screenshots, serialization or process startup.
  It is checked before/after provider reads; an **in-flight UIA call cannot be interrupted**
  and can overrun arbitrarily. This is not a hard wall-clock deadline or a provider-work limit.
  Providers may internally build children even for a first-child request. One extra navigation
  probe may detect an omitted node; it does not admit/read that node's snapshot. Exactly N
  exposed nodes at a budget of N are complete if no other limit/error intervenes.
- Example bounded envelope (normal success still does not mean exhaustive observation):
  ```json
  {"success":true,"root":{"Name":"Example","Children":[]},"truncated":true,
   "traversal":{"scope":"exposed-uia-tree","complete":false,"truncated":true,
    "nodesVisited":1,"nodesCaptured":1,"elapsedMs":12,"maxNodes":1,
    "stopReasons":["node-budget"],"errorCount":0,"errors":[],"errorsTruncated":false,
    "hint":"Partial observation: retry from the root with a smaller root HWND or deliberately larger budgets/depth. Filters prune output after traversal; counts cover visited nodes only, and zero matches do not prove absence. No resume token is provided. Provider calls cannot be interrupted by this budget."}}
  ```
  The root above abbreviates unchanged element fields. `nodesCaptured` counts returned node
  snapshots, not atomic/fully successful state observations; partial `State.errors` remain
  explicit and also make traversal incomplete. `elapsedMs` freezes when traversal finishes.
  Requested `maxNodes`/`maxDurationMs` appear only when supplied; text also reports
  `legacyNodeLimit:5000`. `stopReasons`/`errors` are arrays even when empty.
- Possible reasons: `node-budget`, `time-budget`, `legacy-node-limit`, `max-depth`,
  `depth-probe-limit`, `child-limit`, `text-limit`, `provider-error`. `complete` is true only
  when there are none. `truncated` means a known limit or capped depth-probe uncertainty;
  provider errors alone give `complete:false,truncated:false`. Completeness concerns only
  the exposed UIA tree, not virtualized/inactive content or hardware state.
- Known provider failures record `errors:[{stage,error,message}]`, with
  `inspection-provider-error` or `stale-context` (state failures retain their state codes).
  At most 20 examples of 1024 message characters are returned; `errorCount` counts all,
  and `errorsTruncated` marks omitted examples or shortened messages. Failed branches are
  not fabricated as disabled/off/empty successful nodes. Unexpected exceptions still fail.
  If no root snapshot can be captured, exit 1 returns
  `{"success":false,"error":"inspection-incomplete","message":"...","traversal":{...}}`
  (text also returns `lines`). A partial captured root can instead succeed with incomplete metadata.
- Filters still prune **after** bounded traversal. `matchCount` covers captured nodes only;
  zero partial matches do not establish absence. Matching a node retains only its captured
  subtree. Narrow the root HWND or deliberately increase budgets/depth and rerun from the root;
  there is no paging/resume token. No focus, activation, selection, scrolling or realization is added.
- Bounded text retains the existing 5000-node, 200-child-per-node and 2000-character-per-value
  caps, even if a larger node budget is requested. It requests 2001 TextPattern characters to
  detect clipping beyond 2000; Name/ValuePattern may still return larger strings before clipping.
  All limits, including depth, affect its `truncated`. Legacy text truncation semantics below
  remain unchanged when both new flags are omitted. Existing depth probes retain 300/50 caps.
- Capabilities: `ui.inspect.bounded.v1`, `ui.read-visible-text.bounded.v1`.

### `read-rows --hwnd <h> --offset <n> --limit <n> [--strategy <s> --value <v> [--controlType <type>]] [--scopeHwnd <h2>] [--maxColumns <n>] [--maxDepth <n>] [--maxNodes <n>] [--maxDurationMs <ms>]`

Read-only structured row observations, not the mutating `set-grid-cell` scroll-search path.
Targets the explicit HWND/scope root, or uses existing Name/AutomationId selectors and
control-type/scoping/ambiguity rules to resolve one container. Does not auto-discover a grid
among multiple children. Existing window-gone/unresponsive/selector errors are unchanged.

- Required `offset` is zero-based 0..int.MaxValue; required `limit` is 1..100. No implicit
  first-page defaults. Optional `maxColumns` defaults to 32 (1..64); `maxDepth` defaults to
  8 (0..64 raw UIA edges). Both readers have finite defaults `maxNodes=5000` (1..100000)
  and `maxDurationMs=10000` (1..120000 milliseconds). Unlike opt-in `inspect`, these new
  readers are always bounded. Unknown flags, duplicate flags (even identical), positional
  garbage, missing/noninteger/invalid values and conflicting selector/options fail
  `invalid-argument` before target lookup. `maxColumns` is invalid on the tree reader.
- Prefer GridPattern when the target supports it: `backend:"uia-grid-pattern"`,
  `scope:"logical-grid-rows"`, `offsetCost:"provider-coordinate-access"`. Read sequential
  RowCount/ColumnCount, only requested GetItem coordinates, then counts again. No skipped
  row enumeration in toolkit code; provider work/seek complexity is unknown, **not promised
  O(1)**. Row `index` is the requested provider-logical row coordinate, not a row element ID;
  `cells[].index` is the requested column coordinate. Cells expose actual UIA identity and
  optional GridItem row/column/spans; merged spans are valid, unrelated coordinates fail.
- Without GridPattern, List/DataGrid/Table containers use incremental raw UIA enumeration of
  DataItem/ListItem descendants: `backend:"uia-exposed-rows"`, `scope:"exposed-rows"`,
  `offsetCost:"scan-from-root"`. Wrappers count against the budget; matched rows are not
  descended for more rows. Skipped rows must be scanned/classified but are not snapshotted.
  Each returned row has its own element and at most maxColumns immediate exposed children
  as `cells`. These child indices are **not invented logical column numbers**; only an
  available GridItem observation supplies column coordinates. No children means no exposed
  cells, not zero logical columns. WinForms SysListView32 and DataGrid are not assumed to be
  interchangeable native controls; this mode uses only what their UIA providers expose.
- `rows:[{index,element?,path?,depth?,parentIndex?,cells:[{index,status,element?}],
  cellsComplete,exposedCellCount?}]`. Grid rows omit row-element identity when no row element
  was acquired; their root identity plus requested coordinate locates the observation.
  Cell status is `read`, `partial`, `unavailable` (failed read), or `incomplete` (snapshot not
  captured before a limit). Failed cells remain indexed placeholders. Exposed cell counts
  are supplied only after successful sibling exhaustion, not guessed after a cap/error.

### `read-tree-items --hwnd <h> --offset <n> --limit <n> [--strategy <s> --value <v> [--controlType <type>]] [--scopeHwnd <h2>] [--maxDepth <n>] [--maxNodes <n>] [--maxDurationMs <ms>]`

Same targeting, finite budgets and shared response semantics. Requires a Tree/TreeItem root;
`backend:"uia-exposed-tree"`, `scope:"exposed-tree-items"`. Enumerates exposed TreeItem
**descendants** depth-first; the root itself is excluded. Supports SysTreeView32 only through
its exposed UIA representation, not native messages/remote memory. Returns
`items:[{index,path,depth,parentIndex?,element?}]`. Index counts matching exposed items, not
wrappers. Path contains raw child/sibling ordinals from the resolved root; depth counts raw
edges. ParentIndex references the nearest enumerated TreeItem ancestor, possibly outside this
page; it is omitted when no such ancestor exists. Paths/indices are not persistent IDs.
Never expand collapsed nodes or fetch missing virtualized content.

#### Shared structured-page envelope and limitations

- Success adds `backend`, `scope`, `atomic:false`, `offsetCost`, `root`, `offset`, `limit`,
  `maxDepth`, row-only `maxColumns`, `rows` or `items`, `returned`, `pageComplete`, `complete`,
  optional `hasMore`/`nextOffset`/`retryOffset`, `traversal` and `hint`.
  Root/item/cell element fields are camelCase: `runtimeId` (up to 32 integers), `processId`,
  `automationId`, `name`, `controlType`, `className`, `isOffscreen`, existing `state`,
  `valueSupported`/`value`, `textSupported`/`text`, `gridItemSupported`/`gridItem`,
  `expandCollapseSupported`/`expandCollapseState`, `virtualizedItemSupported`, `complete`.
  Unsupported values are omitted with support false; failed probes leave support unknown and
  report errors. Disabled/offscreen items are included. VirtualizedItem support is not proof
  of current virtualization; expansion states are UIA enum names such as `Collapsed`/`LeafNode`.
  Name is a label, not a fabricated ValuePattern cell value. Empty text can be genuine.
- Every string data field is capped at 512 characters; supported TextPattern reads request
  513 to detect clipping. Name/ValuePattern may return larger values before clipping.
  Runtime-ID/text clipping is explicit and incomplete. Maximum output is 100 rows/items,
  64 cells per row, bounded strings/IDs and the Phase 3 20-example/1024-message error report.
  Read state uses its existing nullable/error semantics; state error strings are also capped.
- Grid `total`/`logicalTotal` and `totalColumns` are valid **entry provider observations**;
  `totalKind:"provider-logical-rows"`. These are not verified application/database totals.
  Valid ending counts appear as `logicalTotalAfter`/`totalColumnsAfter`; changed counts fail
  `snapshot-changed` while preserving both observations. Equal counts do not prove consistency.
  Exposed modes omit logical totals and columns. They return `total` with
  `totalKind:"observed-exposed-items"` only after successful exhaustion without hidden-depth
  uncertainty; they do not scan the whole collection merely to compute totals.
- `pageComplete` means the requested page was read (or a genuine empty/out-of-range page
  was established), with no errors, missing requested cells or exhausted work/depth/text caps.
  `complete` is stricter: only a complete offset-zero logical GridPattern collection can
  establish it. Exposed modes always carry `exposure-only` and `complete:false`, including
  empty exposure with unknown logical data. Offset pages carry `offset`; full pages with
  verified additional entries carry `page-limit`. These deliberate omissions are not errors.
  A one-match lookahead distinguishes exactly-limit exhaustion from more exposed items.
- Known `hasMore` concerns rows/items in the selected backend, not missing virtualized data.
  It is omitted when enumeration is uncertain. A clean page with more entries provides
  `nextOffset`; use it with identical target/options. Partial pages give `retryOffset` equal
  to the requested offset: fix errors or deliberately increase budgets/caps and reread that
  page rather than skipping lost cells. Offset scans restart at the root and can exhaust the
  work budget before reaching a distant offset; there is no cheap seek/resume-token guarantee.
- `traversal` reuses Phase 3 counts, requested node/time budgets, bounded provider errors and
  stop reasons, with the backend-specific scope. Here node counts mean admitted node-read
  attempts, including root metadata/pattern reads, skipped-node classification and cell/item
  snapshots; a node can be read more than once. Additional reasons: `offset`, `page-limit`,
  `column-limit`, `identity-limit`, `exposure-only`, `unsupported-provider`, `snapshot-changed`.
  Provider failure, unsupported, changed-snapshot and exposure-only reasons are not themselves
  limit truncation. No complete tree is built before slicing a page.
- Unsupported roots return exit 1 `unsupported-provider`, not a successful empty collection.
  Provider failures return exit 1 `page-provider-error` with partial records and traversal;
  no root captured within a budget returns `page-incomplete`. Budget/output limits may return
  successful **partial** observations; inspect pageComplete/complete rather than success alone.
  Field/cell failures are never silently dropped or changed into false/zero/off. Errors before
  reader setup retain existing window/selector/stale codes and may lack page metadata.
- Only read-only UIA getters/pattern probes/navigation are requested. No scrolling, expansion,
  realization, selection, editing, input, focus or activation fallback; no native remote-memory
  APIs or x86/x64 structure marshalling. UIA/provider internals can perform their own work.
  Window/selector resolution is outside the cooperative timer and retains existing costs;
  in-flight provider calls may overrun arbitrarily. No hard deadline, atomic snapshot, stable
  cross-page identity or proof of hardware connection is promised. Legacy get-text and
  read-visible-text behavior is unchanged.
- Capabilities: `ui.read-rows.uia-paged.v1`, `ui.read-tree-items.uia-paged.v1`.

### Verified replacement selection

```
select-item --hwnd H --strategy S --value V --mode replace
  [--controlType T] [--scopeHwnd H2] [--maxNodes N] [--maxDurationMs MS]
select-row --hwnd H --row N --rowKind logical|exposed --mode replace
  [--strategy S --value V [--controlType T]] [--scopeHwnd H2]
  [--maxDepth N] [--maxNodes N] [--maxDurationMs MS]
```

- Both commands **mutate selection** and may deselect other items. `mode=replace` is required;
  add/remove modes are not implemented. Replacement is scoped to the target's actual UIA
  SelectionContainer, not every control in a window. An item can be a cell; selecting an item
  does not assert selection of its row. No session/host discovery is used: HWND is explicit.
- `select-item` requires a unique existing selector match. For `select-row`, the optional
  selector identifies the List/DataGrid/Table **container**, not the row. `row` is an explicit
  zero-based decimal integer 0..2147483647; `rowKind` is never inferred:
  - `logical`: GridPattern.GetItem(row,0), exact GridItem row/column and containing-grid identity,
    rowSpan=1, and a **proper row ancestor** establish the requested row. A DataItem ancestor
    must not itself expose GridItemPattern. The coordinate cell is never selected. Providers
    returning the row itself as the coordinate cell, spanning rows, or exposing only cells
    cannot establish this contract and fail explicitly.
  - `exposed`: the paged reader's same DataItem/ListItem descendant ordinal, excluding the root
    and not descending into matched rows. It scans from the root, including skipped items;
    ordinals are not logical GridPattern row numbers. Cell-like candidates are rejected, not
    skipped to renumber later rows. Missing/virtualized rows are never realized. No partial or
    failed prefix scan is accepted as exact ordinal evidence.
- Shared finite budgets: maxNodes=5000 (1..100000), maxDurationMs=10000 (1..120000);
  select-row maxDepth=8 (0..64). Unknown, duplicate, positional and conflicting page/input flags
  fail before mutation. Scoping, selector ambiguity and HWND availability checks are reused.
  Three fresh resolutions guard before/preAction/after target identity, row anchor and grid
  dimensions; each resolve/state observation, selected member and exposed/ancestor classification
  consumes the shared node budget. Snapshot properties use cooperative time checks. Selector/HWND
  acquisition is an operation checked around the call, not incremental per-match enumeration.
  In-flight provider calls (including FindAll/SelectionPattern.Current.GetSelection) cannot be interrupted and may
  allocate internally or exceed the requested time. There is no hard end-to-end deadline.
- Require a readable enabled target, SelectionItemPattern and the container's SelectionPattern.
  Read authoritative IsSelected and SelectionPattern.Current.GetSelection, validating every returned item's full
  runtime/process identity, selected state and container ownership. At most **128** selected
  identities are accepted per observation; larger arrays fail with `selection-limit` and the
  reported count, without reading a prefix as a complete set. IDs remain capped at 32 integers,
  snapshot strings at 512 characters; incomplete/clipped snapshots conservatively refuse action.
- No-op requires the full reported set to be exactly the selected target, with fresh final
  verification. Target IsSelected=true with other items still selected is **not** a no-op.
  Otherwise invoke SelectionItemPattern.Select **at most once**, then freshly verify the same
  identity/container, target IsSelected=true and full singleton target set. Unsupported/unknown,
  disabled, inconsistent or changed-before-action evidence causes zero Select calls. There is
  no click/key/invoke/native-memory/scroll/expand/realize/focus/activation fallback or retry.
  UIA/provider internals may focus or activate on Select; focus preservation is not guaranteed.
- Success requires `verified:true`. Output includes request, mode, atomic:false, stage,
  actionAttempted, noOp, nullable postconditionSatisfied/selectionChanged, mutationOutcome,
  partialMutationPossible, before/preAction/after observations and resolution evidence
  (target/expectedContainer/coordinateCell/known dimensions), actionError, details and traversal.
  Observations retain target identity/state, actual container, support/multiple/required flags,
  reportedSelectionCount, selectedItems, selectionSetComplete and complete. Null/unknown fields
  may be omitted by the normal JSON envelope; omission never means false or empty.
- Failures preserve known observations and actionAttempted. Selection errors include
  unsupported-selection, unsupported-row-selection, row-out-of-range, row-identity-unavailable,
  element-disabled, selection-incomplete, selection-inconsistent, selection-provider-error,
  selection-changed, selection-container-mismatch/changed, selection-action-failed and
  selection-verification-failed; existing argument/window/selector codes remain applicable.
  A thrown Select never becomes verified success, even if the postcondition is observed true.
  `partialMutationPossible:true` means an attempted operation was not verified; it does not prove
  causality or a particular partial change. mutationOutcome is not-attempted, unknown,
  selection-change-observed, or no-net-selection-change-observed, comparing available full
  reported sets in the same container. No-net change is not proof that no transient change occurred.
  After attempted failure, inspect current state before retrying; no rollback is attempted.
- These sequential observations are **non-atomic**. Equal endpoint identities/sets cannot rule
  out intervening changes, runtime IDs are not persistent cross-call identifiers, and UI selection
  does not establish hardware state. Legacy get-text/read-visible-text behavior is unchanged.
  Capabilities: `ui.select-item.verified.v1`, `ui.select-row.verified.v1`.

### `click --hwnd <h> (--strategy <s> --value <v> [--controlType <type>] [--scopeHwnd <h2>] | --x <n> --y <n> [--allowOutsideWindow])`
Supply exactly one target form: the existing selector form or an absolute screen coordinate pair.
Coordinates are physical screen pixels (same coordinate frame as `move-mouse`). The window handle
is still required and is checked for responsiveness and foreground activation before input; the
coordinate point itself is not relative to that window. By default, the point must lie within the
`--hwnd` window rectangle read by `GetWindowRect`. A non-minimized target is checked before any
activation/restore, so an outside point or unreadable rectangle returns `invalid-argument` without
raising/restoring it or sending mouse input, independent of foreground focus. Minimized targets
skip this preflight. A fresh check after activation (and restoration if minimized), immediately
before input, also covers moved windows; rejection then may follow activation/restoration.
`GetWindowRect` includes the invisible resize border of about 7 to 8 pixels at 100% DPI (scaled
at higher DPI); this is not a visible-content hit test. `--allowOutsideWindow` disables both
bounds checks. A point inside the rectangle can still hit
another window covering it. `--controlType` and `--scopeHwnd` apply only to
the selector form. The two forms are mutually exclusive.
- Optional `--controlType` narrows candidates to the named UIA control type before ambiguity is
  checked. Unrecognized short type names return `invalid-argument`; multiple matches of the same
  type still return `ambiguous-match`. Pre-check the count with `find-all`; narrow the search with
  `--scopeHwnd`.
Resolves the element via selector (scoped to `--scopeHwnd` if given, else `--hwnd`), attempts
`InvokePattern`/`TogglePattern`, falls back to synthetic click at `BoundingRectangle` center.
- **Fixed 2026-09-15:** `--scopeHwnd` is now actually honored — previously it was accepted as an
  argument but silently ignored, and the selector was always resolved against `--hwnd`/the session
  context window regardless. It now narrows the selector search to the element identified by
  `--scopeHwnd` (and its subtree) when given, falling back to `--hwnd` otherwise, matching the
  documented contract. Applies to both `click` and `type` (both call the same internal resolution
  helper). An invalid or unresolvable `--scopeHwnd` fails with `invalid-argument` /
  `element-not-found` respectively, before the `--strategy`/`--value` selector is even attempted.
- Selector success: `{ "success": true, "method": "pattern" | "synthetic-click", "elementFound": ElementInfo }`.
- Optional `--background true` (selector form only; capability `ui.click.background.v1`): acts only
  through `InvokePattern`, `TogglePattern` or `SelectionItemPattern` and never activates the target
  or sends synthetic input. An element with none of these returns `background-unsupported` and
  nothing is done. Success adds `"background": true`, `focusTaken` and `focusRestored` (omitted
  unless focus was taken), with `method` `pattern` or `selection-pattern`. Targets often take the
  foreground by themselves (small WPF and WinForms test apps did on every successful click); the
  previous window is then handed back if Windows allows it, which is not guaranteed, and keys typed
  during that moment can reach the target. Success does not prove the effect: verify it.
  A build without this capability silently ignores the flag and takes the foreground, so check the
  capability first.
- Coordinate success: `{ "success": true, "method": "synthetic-click", "x": 123, "y": 456 }`.
  Coordinates use the absolute physical-pixel screen frame and bypass selector resolution and UIA
  click patterns.
- `elementFound` reflects the element's state as resolved **before** the click is invoked, not
  after — this avoids reporting the click's own aftereffect (e.g. `isEnabled`/`isOffscreen`
  changing, or the element disappearing) as if it were the pre-click target. A caller that needs
  to confirm the click's effect (e.g. an element becoming disabled/offscreen, or a new window
  appearing) should use `wait-for-element`/`wait-for-window-change` afterward rather than reading
  this field.
- Failure: `element-not-found` if selector resolves to nothing.

### `right-click --hwnd <h> (--strategy <s> --value <v> [--scopeHwnd <h2>] | --x <n> --y <n> [--allowOutsideWindow])`
Supply exactly one target form: the existing selector form or an absolute screen coordinate pair.
Coordinates are physical screen pixels (same coordinate frame as `move-mouse`). The required
`--hwnd` is checked for responsiveness and foreground activation before input; the coordinate point
itself is not relative to that window. By default, the point must lie within the `--hwnd` window
rectangle read by `GetWindowRect`. A non-minimized target is checked before any activation/restore,
so an outside point or unreadable rectangle returns `invalid-argument` without raising/restoring
it or sending mouse input, independent of foreground focus. Minimized targets skip this preflight.
A fresh check after activation (and restoration if minimized), immediately before input, also
covers moved windows; rejection then may follow activation/restoration. `GetWindowRect` includes
the invisible resize border of about 7 to 8 pixels at 100% DPI (scaled at higher DPI); this is not
a visible-content hit test. `--allowOutsideWindow` disables both bounds checks. A point inside the rectangle can still hit
another window covering it. `--scopeHwnd` applies only to the selector form. The forms are
mutually exclusive.
- Fails with `ambiguous-match` instead of right-clicking the first of several matches. Pre-check
  the count with `find-all`; narrow the search with `--scopeHwnd`.
Resolves the element via selector (same scoping/error semantics as `click`), then performs a
synthetic right mouse click at its `BoundingRectangle` center via `SendInput`
(`MOUSEEVENTF_RIGHTDOWN`/`MOUSEEVENTF_RIGHTUP`). Unlike `click`, no UIA pattern is attempted
first — a right-click's usual purpose (opening a context menu) isn't expressed via
`InvokePattern`/`TogglePattern`, so this goes straight to the synthetic mechanism.
- Selector success: `{ "success": true, "method": "synthetic-right-click", "elementFound": ElementInfo }`.
- Coordinate success: `{ "success": true, "method": "synthetic-right-click", "x": 123, "y": 456 }`.
  The supplied coordinates are absolute physical-pixel screen positions; selector resolution is
  skipped.
- `elementFound` reflects the element's state as resolved **before** the right-click is invoked,
  same pre-action-state rule as `click`.
- Failure: `element-not-found` if selector resolves to nothing, `window-not-responding`.

### `double-click --hwnd <h> (--strategy <s> --value <v> [--scopeHwnd <h2>] | --x <n> --y <n> [--allowOutsideWindow])`
Supply exactly one target form: the existing selector form or an absolute screen coordinate pair.
Coordinates are physical screen pixels (same coordinate frame as `move-mouse`). The required
`--hwnd` is checked for responsiveness and foreground activation before input; the coordinate point
itself is not relative to that window. By default, the point must lie within the `--hwnd` window
rectangle read by `GetWindowRect`. A non-minimized target is checked before any activation/restore,
so an outside point or unreadable rectangle returns `invalid-argument` without raising/restoring
it or sending mouse input, independent of foreground focus. Minimized targets skip this preflight.
A fresh check after activation (and restoration if minimized), immediately before input, also
covers moved windows; rejection then may follow activation/restoration. `GetWindowRect` includes
the invisible resize border of about 7 to 8 pixels at 100% DPI (scaled at higher DPI); this is not
a visible-content hit test. `--allowOutsideWindow` disables both bounds checks. A point inside the rectangle can still hit
another window covering it. `--scopeHwnd` applies only to the selector form. The forms are
mutually exclusive.
- Fails with `ambiguous-match` instead of double-clicking the first of several matches. Pre-check
  the count with `find-all`; narrow the search with `--scopeHwnd`.
Resolves the element via selector (same scoping/error semantics as `click`). Attempts
`InvokePattern` first (same as `click`); falls back to two rapid synthetic left-clicks at the
element's `BoundingRectangle` center, using a shorter button-hold time per click (10ms) than a
standalone `click` (50ms) and an inter-click delay budgeted so the total down-to-down round trip
stays safely under the OS-configured double-click time (`GetDoubleClickTime`) — roughly half of
it, after subtracting both clicks' hold time — so Windows/the target app recognizes it as a
double-click rather than two independent single clicks, even on systems with a short
custom-configured threshold. Unlike `click`, `TogglePattern` is not attempted as a fallback (a
double-click semantically differs from a single toggle).
- Selector success: `{ "success": true, "method": "pattern" | "synthetic-double-click", "elementFound": ElementInfo }`.
- Coordinate success: `{ "success": true, "method": "synthetic-double-click", "x": 123, "y": 456 }`.
  The supplied coordinates are absolute physical-pixel screen positions; selector resolution and
  UIA click patterns are skipped.
- `elementFound` reflects the element's state as resolved **before** the double-click is invoked,
  same pre-action-state rule as `click`.
- Failure: `element-not-found` if selector resolves to nothing, `window-not-responding`.

### `drag --hwnd <h> --strategy <s> --value <v> (--targetStrategy <s> --targetValue <v> | --targetX <n> --targetY <n>) [--scopeHwnd <h2>] [--steps <n>] [--durationMs <n>]`
- Fails with `ambiguous-match` instead of using the first of several source or destination
  selector matches; no drag is performed. Pre-check each count with `find-all`; narrow both
  searches with `--scopeHwnd`. Coordinate destinations are unaffected.
Resolves the source element via selector (scoped to `--scopeHwnd` if given, else `--hwnd`, same
as `click`), then performs a synthetic mouse drag from that element's `BoundingRectangle` center
to a destination — either another selector-resolved element's center, or explicit screen
coordinates.
- Destination is mutually exclusive: exactly one of `--targetStrategy`/`--targetValue` or
  `--targetX`/`--targetY` must be given. Both given or neither given fails `invalid-argument`
  before any element resolution is attempted.
- `--targetStrategy`/`--targetValue`: same `Selector` semantics as `--strategy`/`--value`
  (resolved against the same scope — `--scopeHwnd` if given, else `--hwnd`).
- `--targetX`/`--targetY`: absolute screen coordinates (same frame as `BoundingRectangle`,
  consistent with how the underlying synthetic click/drag input already uses screen coords).
- `--steps` (default `15`): number of interpolated intermediate mouse-move points between source
  and target. Must be a positive integer no greater than `1000` (bounds the maximum work done by
  a single invocation); values outside this range fail `invalid-argument`.
- `--durationMs` (default `300`): total time spent moving through the interpolated points,
  divided evenly across `--steps` (i.e. `durationMs / steps` sleep between each move). Must be a
  non-negative integer; a negative value fails `invalid-argument`. `0` performs all intermediate
  moves with no delay between them.
- Mechanism: `SetCursorPos` to the source center, a `SendInput`-issued `MOUSEEVENTF_LEFTDOWN`,
  `--steps` interpolated `SetCursorPos` moves toward the target spread across `--durationMs`
  (some drag targets only recognize a drag if they observe intermediate mouse-move events rather
  than an instantaneous jump), then a `SendInput`-issued `MOUSEEVENTF_LEFTUP` at the target.
  Mouse button events go through `SendInput` (the modern, non-deprecated Win32 input-injection
  API) rather than the legacy `mouse_event` — cursor *movement* still uses `SetCursorPos`, which
  is not deprecated. Unlike `click`, there is no UIA pattern-based path attempted first —
  `DragPattern`/`DropTargetPattern` are rarely implemented by real controls, so this verb goes
  straight to the synthetic mechanism `click` only falls back to.
- Success: `{ "success": true, "method": "synthetic-drag", "elementFound": ElementInfo, "source": { "x": n, "y": n }, "target": { "x": n, "y": n } }`
- `source` contains the source center coordinates used by the drag; `target` contains the
  destination coordinates used by the drag.
- Success means the input was dispatched, not that the application accepted the drop.
- `elementFound` reflects the source element's state as resolved **before** the drag is invoked,
  same pre-action-state rule as `click`.
- Failure: `invalid-argument` (missing/conflicting target args, non-integer `--targetX`/
  `--targetY`, non-positive `--steps`, or negative `--durationMs`), `element-not-found` (source or
  target selector resolves to nothing), `window-not-responding`.

### `move-mouse (--hwnd <h> --strategy <s> --value <v> | --x <n> --y <n>) [--scopeHwnd <h2>]`
- The selector form fails with `ambiguous-match` instead of moving to the first of several
  matches. Pre-check the count with `find-all`; narrow the search with `--scopeHwnd`.
  Coordinate-only moves are unaffected.
Moves the cursor to an absolute screen position via `SetCursorPos`, without pressing any mouse
button. Destination is mutually exclusive: exactly one of `--strategy`/`--value` (resolved to
that element's `BoundingRectangle` center, same selector/scope semantics as `click`/`drag`'s
source) or `--x`/`--y` (explicit absolute screen coordinates) must be given.
- Unlike `drag`, there is no separate "source" element — the selector form here plays the role
  `drag`'s target selector plays, just as the sole destination for a plain cursor move.
- Success: `{ "success": true, "x": n, "y": n }` (the resolved/given destination coordinates).
- Failure: `invalid-argument` (missing/conflicting destination args, non-integer `--x`/`--y`, or
  the underlying selector validation failures), `element-not-found` (selector form only),
  `window-not-responding` (selector form only — the `--x`/`--y` form never resolves a window and
  cannot produce this error).

### `get-cursor-pos`
Returns the current cursor position via `GetCursorPos`. Takes no arguments — no window/element
resolution involved.
- Success: `{ "success": true, "x": n, "y": n }`.

### `cursor-session start [--kind UiAutomation|Orchestrator]` / `cursor-session stop [--kind UiAutomation|Orchestrator]`
Shows a coloured dot on the system arrow, hand, and I-beam cursors while monitoring or driving a
UI. Start defaults to `UiAutomation` (green); `Orchestrator` is blue. The first active kind owns
the cursor: starting another kind reports the current owner without changing it, and stopping
the wrong kind leaves the session alone. Stop without `--kind` clears any session and restores
the user's cursor scheme. A repeated start of the owning kind refreshes the session and mark.
The session is shared with `AgentCursor.ps1` through `%TEMP%\agent-cursor-session.flag` in the
format `kind=<Kind> pid=<pid> started=<ISO time>`; flags at least 12 hours old are ignored, and
legacy flags without a kind count as `Orchestrator`. Either `--kind <value>` or
`--kind=<value>` is accepted. Do not leave a session active after handing control back to the
user; use `cursor-session stop` without a kind for recovery.
- Success: `{ "success": true, "kind": "UiAutomation" | "Orchestrator" | null,
  "owner": "UiAutomation" | "Orchestrator" | null, "changed": true | false }`.
  `kind` is the requested kind (or null for an unqualified stop), and `owner` is the active
  owner afterward (or null once cleared). A native marking or restoration failure still returns
  success with a `warning` field explaining that the cursor indicator or restoration failed.
- Failure: `invalid-argument` for unknown actions, kinds, options, or stray arguments; file I/O
  failures are reported through the CLI's `unhandled-exception` error envelope.

### `type --hwnd <h> --strategy <s> --value <v> (--text <input> | --clear) [--scopeHwnd <h2>] [--verify] [--paste]`
- Fails with `ambiguous-match` instead of typing into the first of several matches. Pre-check
  the count with `find-all`; narrow the search with `--scopeHwnd`.
Resolves element, attempts `ValuePattern.SetValue`, falls back to click-to-focus + synthetic
keyboard input.
- Exactly one of `--text` or `--clear` is required. `--clear` is mutually exclusive with
  `--text` and `--paste`. Without either option, the command fails with `invalid-argument`.
  `--text=` supplies an empty string; use `--text=--foo` for text beginning with `--`.
- `--clear` empties a writable `ValuePattern` control (`method: "pattern-clear"`). Otherwise it
  uses the same click-to-focus approach as the synthetic typing fallback, then sends select-all
  and delete (`method: "synthetic-clear"`). Shared element resolution, ambiguity detection, and
  foreground activation are the same as for ordinary `type`.
- **`ValuePattern.SetValue` (`method: "pattern"`) always REPLACES the control's entire existing
  value** — it is not an insert/append at the caret. This replace-whole-value behavior is
  inherent to `ValuePattern.SetValue`. The caret position afterward is control-dependent: live
  validation against Notepad's WinUI RichEdit "Text editor" control (2026-10-02) showed the
  caret left at position 0, not at the end of the new text, so a following `send-keys` call
  types at the start of the document unless the caller first moves the caret (e.g. `send-keys
  --keys "^{END}"`).
- Success: `{ "success": true, "method": "pattern" | "synthetic-keyboard" | "clipboard-paste" | "pattern-clear" | "synthetic-clear" }`
  (`clipboardRestored: true|false|null` is also included when `method == "clipboard-paste"` — see
  the tri-state explanation under `--paste` below).
- **`--verify` with `--clear`:** verification is performed only for `method: "pattern-clear"`,
  and succeeds only when read-back is the empty string. It is skipped for `synthetic-clear`, just
  as it is skipped for `synthetic-keyboard`.
- **`--verify` (optional, Phase 9, added 2026-09-15):** boolean-style flag — absent or
  `--verify false` disables it, any other value (including a bare `--verify`) enables it.
  (`inspect`'s `--screenshot` differs: it saves only when its value is `true`.) After typing, re-reads the element's text (same mechanism as
  `get-text`) and compares it to `--text`. **Verification is only performed when `method` is
  `"pattern"`** (i.e. `ValuePattern.SetValue` was used) — when `Type` falls back to
  `"synthetic-keyboard"`, the corresponding read-back (`get-text`) also has no `ValuePattern` to
  read from and falls back to the element's accessibility `Name` (a static label, not typed
  content), which would produce a false-positive mismatch on essentially every successful type
  into such a control. `--verify` is silently skipped (not reported as an error) for
  `"synthetic-keyboard"` results — the response is the normal `{ "success": true, "method":
  "synthetic-keyboard" }` with no verification having occurred. Callers needing verified confirmation
  for synthetic-keyboard-only controls must currently do their own `get-text`-based comparison
  with a control-appropriate expectation (e.g. reading `Value` some other way), since generic
  `Name`-based comparison cannot serve that purpose.
- Failure (verify only): `verify-mismatch` if `method == "pattern"` and the read-back text does
  not equal `--text`. Response includes `expected`/`actual` fields:
  `{ "success": false, "error": "verify-mismatch", "message": "...", "expected": "...", "actual": "..." }`.
  Found and fixed during Regression Audit: an initial version used presence-only detection
  (`opts.ContainsKey("verify")`), which left no way to pass
  `--verify false` to disable it — fixed so `false` disables it. The audit also found the pattern-only
  verification scoping described above was necessary to avoid the `synthetic-keyboard` false-positive
  described above; this was fixed before any live validation, not discovered live.
- **Known limitation / mitigation — asynchronous post-paste mutation by the target control
  (Phase 14, added 2026-09-15).** A real bug was observed pasting multi-paragraph text (with
  blank-line paragraph breaks) into a JS-driven chat composer: `type --paste --verify` reported
  success (`method: "clipboard-paste"`, no `verify-mismatch`), but the composer itself then
  asynchronously truncated the content to just the first line and/or submitted it — after our
  one-shot read-back already looked complete. Root cause: some composer-style targets (unlike
  native Win32 edit controls) treat an embedded newline as a submit trigger or otherwise mutate
  pasted content on a delay, racing ahead of a single synchronous verification read. This is
  app-side behavior on the target control, not a defect in the paste/verify mechanism itself, and
  cannot be fully eliminated from the automation side. Mitigation implemented: for
  `method == "clipboard-paste"` only, after the existing exact-match verification passes, a
  second check (`VerifyPasteStability`) (a) flags the read-back as suspicious if its length is
  under 50% of the input length even though it nominally matched, and (b) re-reads the element
  after an additional ~250ms settle delay and compares against the first read, failing with a new
  `verify-unstable` error (`{ "success": false, "error": "verify-unstable", "message": "...",
  "expected": "...", "actual": "..." }`) if the content changed or shrank in that window, instead
  of reporting success. This does not apply to `method == "pattern"` (`SetValue` is synchronous;
  no such race exists) or `"synthetic-keyboard"` (verification is already skipped for that path).
  Callers should treat `verify-unstable` as a signal to retry, reduce message size, or investigate
  the target control's own paste-handling behavior — it is not a transient/no-action error.
- Validated live (2026-09-15) against the real Copilot Chat input (`--strategy Name --value "Ask
  Copilot"`, resolved via the synthetic-keyboard fallback since this control has no `ValuePattern`):
  `type --verify` returned `{ "method": "synthetic-keyboard", "success": true }` with no
  `verify-mismatch` — confirming verification was correctly skipped rather than spuriously
  failing. The `verify-mismatch` failure path itself (for `ValuePattern`-backed controls) was
  validated by code review and build only, not live, per user direction (no safe
  `ValuePattern`-backed control was available to deliberately mistype into in this session).
- **Known limitation — embedded newlines are rejected on the synthetic-keyboard path only
  (added 2026-09-15; narrowed 2026-09-15).** `--text` containing an embedded `\n`/`\r` is rejected
  with `invalid-argument` — but only when the resolved element has no usable `ValuePattern` (i.e.
  `type` would otherwise fall back to the synthetic-keyboard path) and `--paste` is not given: `{
  "success": false, "error": "invalid-argument", "message": "--text must not contain embedded
  newline characters..." }`. The check now runs after window/element resolution rather than up
  front, since it needs to know which path the resolved element will take. This is a real behavior
  change (not just a doc note) — previously a raw newline was passed through uninterpreted-as-
  literal to the underlying `SendKeys.SendWait` call on the synthetic-keyboard fallback path, which
  was observed live to trigger unintended UI navigation (unexpectedly focusing a different control)
  rather than being typed as literal text.
  `ValuePattern`-backed controls (the `"pattern"` method, via `ValuePattern.SetValue`) are now
  **exempt** from this rejection and may receive embedded newlines directly: `SetValue` never goes
  through `SendKeys`, so the observed navigation bug does not apply there. This was originally a
  deliberate simplicity/uniformity tradeoff (one consistent rule across both paths, flagged during
  Regression Audit and confirmed as intended at the time) but was revisited once `--paste` existed
  as a proven safe multi-line path, and the unconditional rejection was judged an unnecessary
  restriction for `ValuePattern`-backed controls specifically — reconsidered and narrowed to be
  path-aware.
  Validated live (2026-09-15, before narrowing): `type --text "line1\nline2"` (containing an
  embedded newline) against the Copilot Chat input (synthetic-keyboard path) returned a clean
  `invalid-argument` with no unhandled exception and no attempt to send the text. The narrowed,
  path-aware behavior (`ValuePattern`-backed controls now accepting newlines via `"pattern"`) was
  validated by code review and build only, not live, pending a suitable multi-line
  `ValuePattern`-backed control to test against.
- **`--paste` (optional, Phase 12, added 2026-09-15):** boolean-style flag (same convention as
  `--verify`) that, when the target element has no usable `ValuePattern` (the case `--paste` is
  actually for), pastes `--text` via the clipboard (`Clipboard.SetDataObject` + `Ctrl+V`) instead
  of per-character synthetic keystrokes — faster and non-interruptible for long text, and unlike
  the plain synthetic-keyboard path, does **not** reject embedded newlines (pasted text is never
  typed character-by-character through `SendKeys.SendWait`, which is what made raw newlines
  dangerous on that path). Reports `method: "clipboard-paste"`.
  - **No-op when `ValuePattern` is available:** `--paste` is ignored and `method: "pattern"` is
    used instead — `ValuePattern.SetValue` is already instant and non-interruptible, so clipboard
    paste has nothing to improve there. The flag is not silently dropped from the response in this
    case; the reported `method` simply reflects what was actually used.
  - **Clipboard History / Cloud Clipboard opt-out:** the text written to the clipboard for a paste
    is marked with the documented Windows opt-out formats (`ExcludeClipboardContentFromMonitorProcessing`
    zero-byte marker, plus `CanIncludeInClipboardHistory`/`CanUploadToCloudClipboard` DWORD-0
    formats) so this transient automation input does not appear in Windows Clipboard History or
    sync via Cloud Clipboard. The restored original clipboard content (see below) is written
    plainly, without these markers, since it is the user's own prior data being put back, not new
    content from this operation.
  - **Original clipboard preserved (full fidelity):** before pasting, the current clipboard
    content is snapshotted via `Clipboard.GetDataObject()` (not text-only) and restored afterward
    via `Clipboard.SetDataObject(originalData, copy: true)` on a best-effort basis — preserving
    whatever formats were actually present (e.g. HTML/RTF/image/file-drop data alongside a text
    representation), not just a plain-text approximation. **Fixed during Regression Audit**: an
    earlier version snapshotted/restored via `GetText()`/`SetText()` only, which would have
    silently discarded any non-text formats that coexisted with text on the clipboard (a common
    case, e.g. copying a spreadsheet cell), permanently losing the user's actual prior clipboard
    content while still reporting a successful restore — fixed before commit, not discovered live.

    A second, related bug was found (and fixed) during live re-validation of the fix above:
    `Clipboard.GetDataObject()` returns a live COM wrapper tied to the current clipboard owner,
    not a deep copy of the data — once the clipboard is overwritten with the paste text, that
    wrapper can go stale, so restoring it back silently no-ops despite reporting
    `clipboardRestored: true`. Fixed by eagerly copying every format's actual data out of the
    snapshot into a `DataObject` the code owns (via `GetFormats()`/`GetData(format)`) before
    overwriting the clipboard, so the later restore writes real captured bytes rather than a
    now-invalid live reference. Confirmed via a manual marker-text round-trip against the real
    VS Copilot Chat composer (set a known clipboard marker, paste, confirm the marker was
    genuinely back on the clipboard afterward — not just a truthy flag).    `clipboardRestored` in the response is **tri-state**, not boolean, reflecting this fix:
    - `null` — there was nothing on the clipboard to restore (no prior content existed); not a
      failure, simply a no-op.
    - `true` — a prior clipboard snapshot existed and was successfully restored.
    - `false` — a prior clipboard snapshot existed but restoring it failed (e.g. the clipboard
      became locked by another process during the restore attempt); non-fatal — the paste itself
      already succeeded by this point — reported for visibility only.
  - **Clipboard busy/locked:** both the snapshot read and every clipboard write retry up to 3 times
    with a short backoff on a transient `ExternalException` (the standard Windows
    `CLIPBRD_E_CANT_OPEN` failure mode when another process holds the clipboard open). If writing
    still fails after retrying, returns `{ "success": false, "error": "clipboard-unavailable",
    "message": "..." }` rather than proceeding with a corrupted paste. A snapshot-read failure is
    non-fatal and simply skips the restore (`clipboardRestored: null`, same as "nothing to
    restore" — a read failure is treated the same as there having been no prior content to
    restore) instead of failing the whole call.
  - **Verification (`--verify` combined with `--paste`):** attempted for `method ==
    "clipboard-paste"` using a dedicated read-back (`GetTextForPasteVerification`) that tries
    `TextPattern` before falling back to `Name` — plain `GetText`'s `Name`-only fallback (used for
    `"synthetic-keyboard"`, where verification is still skipped) would almost always report a
    false-positive mismatch for a paste target, since `--paste` specifically targets elements
    without `ValuePattern`. Comparison normalizes line endings (`\r\n`/`\r`/`\n` all treated as
    equivalent) before comparing — live validation against a real `RichEdit`-based control showed
    the control itself normalizes `\n` to `\r` on paste, a genuine editor behavior rather than data
    loss, so a raw string comparison would report a false `verify-mismatch` for any multi-line
    paste.
  - **STA requirement — found live, not anticipated.** `System.Windows.Forms.Clipboard` requires
    the calling thread to be STA (`InvalidOperationException` otherwise: "Current thread must be
    set to single thread apartment (STA) mode..."). Top-level-statement `Main` does **not**
    automatically apply `[STAThread]` (a wrong assumption made during design, corrected by live
    testing) — the process now explicitly checks `Thread.CurrentThread.GetApartmentState()` at
    startup and, if not already STA, re-runs on a new thread with `SetApartmentState(STA)`. This
    is a startup-level fix (`Program.cs`'s entry point), not scoped to `--paste` alone, but was
    only exercised/discovered by `--paste`'s live validation since no prior verb used
    `System.Windows.Forms.Clipboard`.
  - Validated live (2026-09-15) against the real Copilot Chat composer (`--strategy Name --value
    "Ask Copilot"`, hwnd `0xCA18B2`, no submission — cleared via `send-keys --keys "^a{DEL}"`
    afterward, never pressing Enter): `type --paste true --verify true` with a 3-line
    `--text` containing embedded newlines returned `{"method":"clipboard-paste",
    "clipboardRestored":true,"success":true}` with no `verify-mismatch`, confirming the paste,
    verification, and clipboard-restore paths all worked correctly against the actual motivating
    target (a control with no `ValuePattern`).

### `get-text --hwnd <h> --strategy <s> --value <v> [--controlType <type>] [--scopeHwnd <h2>]`
- Optional `--controlType` narrows candidates to the named UIA control type before ambiguity is
  checked. Unrecognized short type names return `invalid-argument`; multiple matches of the same
  type still return `ambiguous-match`. Pre-check the count with `find-all`; narrow the search with
  `--scopeHwnd` (now honored by `get-text` too).
Reads current `Name` or `ValuePattern.Value` (whichever is more appropriate/available) of the
resolved element.
- Success: `{ "success": true, "text": "192.0.2.10" }`

### `get-state --hwnd <h> --strategy Name|AutomationId --value <v> [--controlType <type>] [--scopeHwnd <h2>]`

Reads `IsEnabled`, `TogglePattern` support/current state, and `SelectionItemPattern`
support/current selection. Uses the same selector, optional control-type filter, scoped HWND
and ambiguity rules as `get-text`. Missing/invalid selector arguments, control types and
malformed handles return `invalid-argument`. No match returns `element-not-found`; multiple
matches return `ambiguous-match` with the existing count/candidate details. Target and scope
HWND checks retain `window-gone` / `window-not-responding`.

This operation only reads published UIA properties and patterns. It never invokes, toggles,
selects, focuses, scrolls, realizes items, sends input or activates a window. Disabled targets
can still be read. An observed UI control state is not proof of hardware connection state.
The fields are sequential observations, not an atomic snapshot.

Success (exit code 0):
```json
{"success":true,"state":{"isEnabled":false,"toggleSupported":true,"toggleState":"indeterminate","selectionItemSupported":true,"isSelected":false}}
```
- `toggleState` is exactly `on`, `off` or `indeterminate`, and is present only after a
  successful supported-pattern value read.
- `isSelected` is present only after a successful `SelectionItemPattern.IsSelected` read.
- Unsupported patterns have the corresponding support flag set to `false` and **no value
  field**, e.g. `{"toggleSupported":false,"selectionItemSupported":false}`. Unsupported is
  never represented by `toggleState: "off"` or `isSelected: false`.
- A failed support probe omits that support flag (unknown); a successful probe followed by a
  failed value read retains `true` but omits the value. A failed enabled read omits `isEnabled`.
- `errors` is omitted when all attempted reads succeeded, including unsupported patterns.

State-read failure (exit code 1) retains any successful observations:
```json
{"success":false,"error":"state-provider-error","message":"...","state":{"isEnabled":true,"toggleSupported":true,"selectionItemSupported":false,"errors":[{"pattern":"TogglePattern","error":"state-provider-error","message":"..."}]}}
```
`errors[].pattern` is `IsEnabled`, `TogglePattern` or `SelectionItemPattern`.
Unavailable elements are reported as `stale-context`, which takes precedence over other
state-read errors; provider exceptions are `state-provider-error`, not unsupported patterns.
Failures during window/selector resolution may have no `state` object because no state
observation was obtained. Inspection uses the same state object and error entries inside
`State`, while preserving its existing top-level success/error behavior.

### `set-toggle-state --hwnd <h> --strategy Name|AutomationId --value <v> --desiredState on|off|indeterminate --expectedState on|off|indeterminate [--controlType <type>] [--scopeHwnd <h2>]`

Requests a desired `TogglePattern` state with a mandatory expected-state precondition. Both
state arguments use exactly the lowercase values shown; neither has a default or wildcard.
Selectors, control-type filtering, HWND/scope validation and ambiguity errors follow
`get-state`. Missing/malformed arguments return `invalid-argument` before target access.

The operation reads current enabled state and authoritative `TogglePattern` support/value.
It refuses failed or unknown reads (`state-provider-error` / `stale-context`), unsupported
patterns (`toggle-not-supported`), an expected-state mismatch (`precondition-mismatch`), and
disabled targets (`element-disabled`, including no-ops). No refusal calls `Toggle`.
The expected-state check applies even when the target already has the desired state.

After those checks, an already-correct state is re-read and verified without mutation.
Otherwise the operation calls **`TogglePattern.Toggle` at most once**, then immediately reads
and verifies the resulting state. Three-state transitions are provider-defined: requesting
`indeterminate`, or leaving it, is allowed, but a single toggle may not reach the requested
state. A wrong result returns `verify-mismatch`; it never cycles or retries to reach a value.
There is no click, keys, invoke, selection, scrolling, realization, focus or activation fallback.
The toolkit adds no explicit focus or activation request. During a real `TogglePattern.Toggle`,
UIA/runtime internals or the target provider may nevertheless focus or activate the target;
**focus preservation is not guaranteed**. In the synthetic WPF fixture used for validation,
a direct single-toggle call requested focus once before the provider's toggle method; CLI/MCP
tests compare equivalent fresh fixtures against that direct-call baseline and prohibit any
additional focus requests or other forbidden operations. This observation is not a guarantee
about other providers. No-op and rejected paths retain strict zero-toggle/zero-focus checks.

Success (exit code 0):
```json
{"success":true,"desiredState":"on","expectedState":"off","before":{"isEnabled":true,"toggleSupported":true,"toggleState":"off"},"after":{"isEnabled":true,"toggleSupported":true,"toggleState":"on"},"mutationAttempted":true}
```
No-op success has `mutationAttempted:false` and two matching observations. Observations use
the `get-state` field/error semantics, but query only enabled/toggle state; selection fields
are omitted, not reported as unsupported.

Failure (exit code 1) after resolving and observing the target contains `desiredState`,
`expectedState`, `before`, `mutationAttempted`, and `after` if verification was attempted:
```json
{"success":false,"error":"verify-mismatch","message":"...","desiredState":"off","expectedState":"on","before":{"isEnabled":true,"toggleSupported":true,"toggleState":"on"},"after":{"isEnabled":true,"toggleSupported":true,"toggleState":"indeterminate"},"mutationAttempted":true}
```
Unsupported or unreadable values are omitted, never invented as off/false. A throwing toggle
is marked attempted, is followed by a read-back, and remains a failure even if read-back
matches. Failed post-reads retain partial `after.errors`; unavailable elements take precedence
as `stale-context`. Early argument/window/selector errors retain their existing envelope and
ambiguity details and have no observations. They may omit `mutationAttempted`; no action occurred.

**Safety:** Read-check-action-read is sequential, not atomic or a compare-and-swap. Another
actor can change state between any steps; the precondition does not lock the application.
`mutationAttempted:true` means the call was issued, not that it completed or changed state.
Failure is not rollback: inspect the observations and re-read before deciding what to do;
never blindly repeat a failed or uncertain request. Verification is one immediate read, not
an eventual-state wait. UI state does not establish hardware connection or physical state.

### `set-grid-cell --hwnd <h> --gridStrategy <s> --gridValue <v> --rowStrategy <s> --rowValue <v> --columnIndex <n> --text <input> [--editorControlType Edit|ComboBox|CheckBox] [--applyStrategy <s> --applyValue <v>]`
Edits a cell in a UIA `DataGrid` without relying on a previously captured screen coordinate.
`--gridStrategy`/`--gridValue` locate the grid; `--rowStrategy`/`--rowValue` locate a descendant
within the requested row; `--columnIndex` selects the sibling cell by its `GridItemPattern` column.
For virtualized grids, the search starts at the top and re-queries realized rows after each
incremental scroll until the requested row is found or the grid cannot scroll further.

The resolved cell is brought into view, then its descendant editor of `--editorControlType`
(default `Edit`) is focused. If the editor is not realized, the cell is selected/focused and
double-clicked at its freshly read bounding rectangle before the editor lookup is retried. `Edit`
and `ComboBox` text is set through `ValuePattern` when available; otherwise it falls back to a
synthetic click using the editor's freshly read bounding rectangle followed by keyboard input.
`CheckBox` requires `--text true|false` and sets that state through `TogglePattern`. `--applyStrategy`/
`--applyValue`, when supplied together, resolve and invoke an action element inside the same cell
after editing.

- Success: `{ "success": true, "row": { ... }, "cell": { ... }, "editor": { ... }, "editorMethod": "pattern" | "synthetic-keyboard", "applyMethod": "pattern" | "synthetic-click" | null }`
- Failure: `invalid-argument` for invalid/missing selectors, column index, editor control type, or
  incomplete Apply selector; `element-not-found` when the grid, row/cell, editor, or Apply element
  cannot be resolved; `window-not-responding` when the target window cannot be probed.
- The virtualized-row search shares the scroll search used by `scroll-into-view` and has the same
  provider behaviour: the target's UI Automation provider may activate its window during a scroll
  (observed with WPF), although the verb itself does not request activation for the search.

---

## Phase 2 verbs

**Implementation status (added 2026-09-15): all four verbs below were previously documented but
had no dispatch case in the CLI (an unimplemented gap); they are now implemented as described.**
All four accept `--pid` explicitly or fall back to the persisted session context (same convention
as `list-windows`/`click`/`type`), even though the signatures below show `--pid` without brackets.

### `wait-for-window-change [--pid <n> | --all | --processName <name>] [--titleContains <s>] [--className <s>] [--includeUntitled] --timeoutMs <n> [--settleMs 300] [--until settle|match] [--excludeHwnds <list>] [--limit <n>]`
Scope, mutual exclusivity, filters, default exclusions, and context fallback are the same as
`list-windows`. Filters, exclusions, and `--excludeHwnds` apply to every snapshot, so every
returned list contains only windows that pass them. Polling compares hwnd sets only.
- `--until settle` (default, existing behavior): snapshots immediately, then polls until the set
  is unchanged for `settleMs` consecutive milliseconds, or `timeoutMs` elapses.
- `--until match`: succeeds once at least one window passing all filters and exclusions is
  present and the set has been unchanged for `settleMs`. A matching window already present at
  start satisfies it (no baseline needed). Requires at least one of `--titleContains`,
  `--className`, `--processName`, else `invalid-argument`.
- `--excludeHwnds`: comma-separated hwnds, each `0x`-prefixed hex or plain decimal. Any empty,
  non-numeric, zero, negative, or overflowing entry returns `invalid-argument`.
- `--limit` (1..200, default 50) caps each returned list in `--all`/`--processName` modes only;
  polling and comparison always use the full set.
- Invalid `--until`, `--limit`, `--timeoutMs`, or `--settleMs` returns `invalid-argument`.
- Success: `{ "success": true, "windowsBefore": [WindowInfo,...], "windowsAfter": [WindowInfo,...],
  "newWindows": [WindowInfo,...], "closedWindows": [WindowInfo,...], "elapsedMs": 480,
  "changed": true, "truncated": false }`. `changed` is false when the before and after hwnd sets
  are equal (an explicit no-op). `truncated` is true if any list was cut by `--limit`. With
  `--until match`, `matchedWindows: [WindowInfo,...]` is added.
- Failure: `timeout` (message: `Window set did not satisfy the requested condition within <n>ms.`;
  includes the same fields captured at timeout, best-effort; `matchedWindows` is empty).
- Baseline race: a window that opens before the first snapshot is part of `windowsBefore`, so it
  is not reported in `newWindows`. To avoid this, take hwnds from an earlier `list-windows` and
  pass them to `--excludeHwnds`, or wait with `--until match` on a distinctive title (for example
  `--titleContains "Sample Report"`).

### `wait-for-element --strategy <s> --value <v> [--controlType <type>] [--hwnd <h> | --pid <n>] [--state appeared|disappeared|enabled] [--timeoutMs <n>] [--pollMs <n>]`
Resolves the target window **once, up front**, the same way as `click`/`type` (explicit `--hwnd`,
else `--pid`, else the persisted session context) — a resolution failure here (bad `--hwnd`/
`--pid`, no session context, ambiguous window) fails immediately and is not retried across the
poll loop. `--timeoutMs` (default `5000`) must be a non-negative integer and `--pollMs` (default
`250`) must be a positive integer, validated before polling begins. Then polls the given selector
within that window until it reaches `--state` (default `appeared`) or `--timeoutMs` elapses. The
optional `--controlType` filters candidates before each poll; unrecognized short type names return
`invalid-argument`.
- `appeared`: element resolves via the selector (scope window assumed to persist).
- `disappeared`: the scope window itself closes, or the element no longer resolves within it.
- `enabled`: element resolves and `IsEnabled` is true (scope window assumed to persist).
- Success: `{ "success": true, "elementFound": ElementInfo | null, "elapsedMs": 210 }`
  (`elementFound` is always present, explicitly `null` only for a satisfied `disappeared` wait —
  this verb's success payload preserves null fields rather than omitting them.)
- Failure: `timeout` if the state is never reached in time; otherwise the same window-resolution
  errors as `click`/`type` (`invalid-argument`, `ambiguous-window`, `stale-context`,
  `element-not-found`), returned immediately without polling.

### `wait-for-process-responding --pid <n> --timeoutMs <n>`
Polls the target process's foreground window with `SendMessageTimeout` (via
`NativeMethods.IsResponding`, 100ms probe) until it responds, or `timeoutMs` elapses — this
reflects whether the process's *main*/active window is responsive, not just any window (a
secondary/tool window could stay responsive while the main window hangs). Falls back to "any
top-level window responds" only when there is no single unambiguous window to prefer (no
foreground window and more than one top-level window); a process with exactly one window uses
that window regardless of its foreground state. A process with no top-level windows is treated as
not-responding.
- Success: `{ "success": true, "responding": true, "elapsedMs": 15 }`
- Failure: `"process-not-responding"` if it never responds within timeout; `invalid-argument` for a
  missing/negative `--timeoutMs`; same pid-resolution errors as other pid-based verbs otherwise.

### `delay --ms <n>`
Plain `Thread.Sleep`; reports actual elapsed time (may exceed the requested `--ms` slightly due to
OS scheduling granularity).
- Success: `{ "success": true, "waitedMs": 500 }`
- Failure: `invalid-argument` for a missing/negative `--ms`.

### `set-context --pid <n>`
Manual session-context override: persists `--pid` as the current process the same way `attach`
does, without a by-name lookup — useful when the caller already knows the pid.
- Success: `{ "success": true, "pid": 145376 }`
- Failure: `invalid-argument` for a missing/non-integer `--pid`; `stale-context` if the pid is not a
  running process; `session-context-write-failed` if persisting the session context still fails
  after the retry-with-backoff described under `attach` (Phase 15).

---

## Phase 3 additions

- New selector strategies (`NameRegex`, `ControlTypeIndex`, `Coordinates`) usable in `click`,
  `type`, `get-text`, `wait-for-element` — no new verbs, just expanded `--strategy` values.
- `--scopeHwnd` becomes documented/required-by-convention on all element-resolving verbs once
  multi-window scenarios matter (Phase 4), to avoid accidental desktop-wide search.

## Phase 4 additions

- `list-windows` output gains accurate `ownerHwnd`/`isModal`/`isForeground` (may be stubbed
  false/null in Phase 1-3).

## Phase 8 verbs (read-only IDE chat observation)

These verbs never activate/focus the target window, invoke a UIA pattern, click, type, or
otherwise alter target process/window state. They are strictly read-only observation helpers,
added to let the agent inspect visible text and capture screenshots from an existing window
(e.g. a Visual Studio Copilot Chat panel) without interacting with it.

### `read-visible-text --hwnd <h> [--maxDepth <n>] [--maxNodes <n>] [--maxDurationMs <ms>]`
Optional traversal budgets and their additive metadata are specified under **Opt-in bounded
inspection** above. The following depth/truncation distinctions describe the legacy unbounded mode.
Traverses the UIA subtree rooted at the given window handle (bounded depth/breadth/node-count,
mirroring `inspect`'s traversal caps) and returns de-duplicated, ordered text extracted
opportunistically from `TextPattern`, `ValuePattern`, and element `Name`. `--maxDepth` defaults
to `8` (same default as `inspect`) and must be a non-negative integer if given. Internally capped
at 200 children per element, 5000 total visited nodes, and 2000 characters per extracted text
value. `truncated` reports these explicit caps, but does not currently prove that every provider
branch was read successfully or that all transcript content is exposed.
- Text assessment (2026-10-27): `read-visible-text` reads `TextPattern.DocumentRange.GetText(2000)`.
  Newlines within the returned text (including code-block line breaks) remain within that string;
  identical extracted strings are de-duplicated. Because the provider call already limits the
  result to 2000 characters, the later `Length > 2000` check cannot detect TextPattern truncation,
  so that cutoff is currently silent. The traversal does not exclude off-screen elements. Missing
  patterns fall back to other text sources; exceptions from `GetText` and child `FindAll` are
  swallowed, so provider failures can also leave incomplete output without setting `truncated`.
- The separate `get-text` verb does not use `TextPattern`: it returns `ValuePattern.Value` when
  available, otherwise the element `Name`, without this 2000-character cap. Newlines in those
  property values are returned as provided.
- Proposed minimal implementation change (not made in this assessment): request 2001 characters
  from `DocumentRange.GetText`, then apply the existing 2000-character trim and truncation flag.
  Track provider read/enumeration failures as incomplete output rather than presenting them as
  complete. Suggested tests: multiline prose and code blocks preserve embedded line breaks; text
  longer than 2000 characters is trimmed and sets `truncated`; unavailable patterns use fallback
  text; off-screen and virtualized content behavior is explicit; provider failures are reported as
  incomplete (or with the established error result), not silently represented as complete.
- A visible transcript is not proof of a complete record: collapsed tool-call details may not be
  exposed in the UI Automation tree, and `read-visible-text` cannot recover content the provider
  does not expose.
- Success: `{ "success": true, "lines": ["...", "..."], "truncated": false }`
- Depth-limit detection (additive; default `--maxDepth` stays `8`): when a visited node at the
  depth limit has children, the response adds `"depthLimited": true`, `"maxDepth"` (value used),
  `"nodesBeyondDepth"` (visited nodes at the limit that have children, not all hidden
  descendants; a lower bound with `"nodesBeyondDepthCapped": true` once the 300-probe / 50-positive
  budget described under `inspect` ran out) and `"hint"`; otherwise these fields are omitted. `depthLimited` is independent of
  `truncated`: `truncated` covers only the breadth (200 children), node-count (5000) and
  per-value length caps, so a result can have either, both or neither. If `truncated` stopped the
  walk before reaching some limit-depth nodes, those are not counted. Electron/Chromium content is
  often deeper than 8 (read-visible-text returned 6 lines at depth 8, 91 at 16, 272 at 30 on the
  Claude desktop window); re-run with a larger `--maxDepth` before concluding the app is opaque.
- Failure: `invalid-argument`, `stale-context`, `ambiguous-window`, `element-not-found` (same
  window-resolution errors as `inspect`), or `window-not-responding` (checked up front, since
  UIA calls against a hung target's message pump can otherwise block).
- Validated live (2026-09-15) against a real Visual Studio Insiders window's Copilot Chat panel:
  successfully returned the actual chat transcript text (prompt, responses, UI chrome), including
  a `truncated: true` result on that window given its large accessibility tree. Confirms Copilot
  Chat content is UIA-exposed in this environment; the `screenshot` fallback below is not required
  for that specific content, but remains available for chat/webview UIs where it is not.

### `screenshot --hwnd <h> [--region x,y,w,h] [--scale <0.1..1.0>]`
Captures a bitmap of the given window, optionally cropped/downscaled, and returns the saved PNG path plus capture geometry/DPI — a fallback observation
method for content not meaningfully exposed via UIA (e.g. custom controls or webview-hosted
content). Does not activate/focus the window.
- Capture method: attempts `PrintWindow` with `PW_RENDERFULLCONTENT` first, which renders the
  target window's own content directly (needed for modern DirectComposition/WPF-rendered windows,
  e.g. Visual Studio's own UI) regardless of z-order or whether the window is obscured by other
  windows on screen. Falls back to a `CopyFromScreen` capture of the window's screen rect (via
  `GetWindowRect`) only if `PrintWindow` reports failure; that fallback captures whatever is
  currently visible at those screen coordinates, so it only reflects the target window's true
  content when the window is topmost/unobscured at capture time — a caller relying on the
  fallback path specifically should ensure the window is not covered by another window first.
- Success (new fields are additive; `screenshotPath` is unchanged):
  ```json
  { "success": true, "screenshotPath": "C:\\...\\shot_20261108...png",
    "windowRect": { "left": 40, "top": 40, "right": 460, "bottom": 360 },
    "imageWidth": 420, "imageHeight": 320, "dpiScale": 1.0 }
  ```
- `windowRect` is the `GetWindowRect` snapshot used to size the capture, in absolute physical
  screen pixels; it always describes the full window, even when cropping. Without the new options,
  `imageWidth` and `imageHeight` are the saved PNG dimensions and equal
  `windowRect.right - windowRect.left` and `windowRect.bottom - windowRect.top` respectively.
  Non-positive bounds fail without saving an image. `GetWindowRect` includes the invisible resize
  border (about 7-8 pixels at 100% DPI, scaled at higher DPI); a maximized rectangle can extend
  beyond the monitor's visible edges.
- Map an image pixel to the screen with `screenX = windowRect.left + imagePixelX` and
  `screenY = windowRect.top + imagePixelY`. `dpiScale` is `GetDpiForWindow(hwnd) / 96.0`;
  the image and rectangle already use physical pixels, so do not multiply by this scale again.
  Geometry is a capture-time snapshot: recapture if the window moves or resizes before clicking.
- `--region x,y,w,h` uses four invariant-culture integers in the original window image's pixel
  frame, with its origin at the window top-left (including resize borders, not the client-area
  top-left). `x`/`y` must be non-negative, `w`/`h` positive, and the entire rectangle inside the
  full window image. Touching the right/bottom edges is allowed. Malformed, overflowing or
  out-of-bounds regions return `invalid-argument` without saving an image. Only the region is saved.
- `--scale` is an invariant-culture finite number from 0.1 to 1.0 inclusive, default 1.0.
  It downsizes the cropped image; non-finite or out-of-range values return `invalid-argument`.
  Saved dimensions are `ceil(region.width * scale)` and `ceil(region.height * scale)` (at least
  one pixel). High-quality resampling uses the requested scale, not a stretch to those rounded
  dimensions; the last row/column can cover a partial source-pixel span.
- When either option is supplied, the response also contains `region` with lowercase `x`, `y`,
  `width`, `height` in original window-image pixels, and `scale`. With scale only, `region` is the
  full image `(0,0,window width,window height)`; with region only, `scale` is 1.0.
  `imageWidth`/`imageHeight` always describe the saved PNG, not the original window or source region.
  Example with `--region 20,30,101,81 --scale 0.5`:
  ```json
  { "success": true, "screenshotPath": "C:\\...\\shot_20261108...png",
    "windowRect": { "left": 40, "top": 40, "right": 460, "bottom": 360 },
    "region": { "x": 20, "y": 30, "width": 101, "height": 81 }, "scale": 0.5,
    "imageWidth": 51, "imageHeight": 41, "dpiScale": 1.0 }
  ```
- Map transformed image pixels with
  `screenX = windowRect.left + region.x + imagePixelX / scale` and
  `screenY = windowRect.top + region.y + imagePixelY / scale`.
  Do not multiply by `dpiScale`; round the final coordinates to physical pixels for integer
  click arguments. Without either option, the existing full-window image and response fields
  are unchanged: `region` and `scale` are omitted, and the original mapping above still applies.
- These fields are returned by both `screenshot` and MCP `ui_screenshot`. The legacy
  `inspect --screenshot` response remains unchanged and has no region/scale options. MCP accepts
  optional `region` (the same comma-separated string) and `scale` (a number).
- Failure: `invalid-argument`, `window-gone` (the window no longer exists), `stale-context`
  (the existing window's bounds or DPI cannot be read during capture),
  `ambiguous-window`, `element-not-found` (same window-resolution errors as `inspect`), or
  `window-not-responding` (checked up front, matching `read-visible-text`).
- Screenshots save to the same folder as `inspect`'s screenshots:
  `%LOCALAPPDATA%\AgentDebugToolkit\screenshots\`.
- Region/scale verified live 2026-11-08 on a NEW empty Notepad window at DPI scale 1.5:
  default bounds `(57,57,1208,785)` produced 1151 x 728 pixels with unchanged fields;
  region `(20,30,101,81)` produced 101 x 81 pixels and three sampled pixels exactly matched
  their full-image offsets; scale 0.5 alone produced 576 x 364 pixels; that region at scale 0.5
  produced 51 x 41 pixels. Decoded PNG sizes matched responses. An out-of-bounds region returned
  `invalid-argument` with no image. The new empty window was closed without saving, existing
  windows were untouched, and generated images were removed.
- Verified 2026-11-08 on a newly opened Notepad window at `dpiScale: 1.5`: normal
  `windowRect: (-213, 172, 938, 900)` produced a 1151 x 728 PNG; maximized
  `windowRect: (-11, -11, 1931, 1019)` produced a 1942 x 1030 PNG. Both decoded image sizes
  exactly matched the rectangle sizes. The maximized rectangle included an 11-physical-pixel
  invisible border at this DPI, not just the visible monitor/work-area bounds. This verified
  geometry and file dimensions, not completeness of every rendered pixel. Images were removed;
  the new empty window was closed without saving, and its old HWND returned `window-gone`.
- Validated live (2026-09-15) against the same Visual Studio Insiders window while it was fully
  obscured on-screen by another application window: the `PrintWindow` path correctly captured the
  target window's own content (menu bar, editor, Chat panel with correct text), confirming the
  fix for the `CopyFromScreen`-only fallback's obscured-window limitation.
- **Known limitation — `PrintWindow`/`PW_RENDERFULLCONTENT` capture can be incomplete or
  incorrectly scaled for a non-foreground/non-visible window (flagged during Phase 9, documented
  2026-09-15).** The obscured-but-still-visible-on-a-monitor case above was validated live and
  works correctly, but `PrintWindow` with `PW_RENDERFULLCONTENT` is not guaranteed to fully or
  correctly render a window that is minimized, on a different virtual desktop, or otherwise not
  currently part of the visible desktop composition — some applications (particularly
  DirectComposition/hardware-accelerated-rendering windows) can return a partially-rendered,
  stale, or incorrectly-scaled bitmap in that situation rather than failing outright, which would
  not be caught by the existing failure-triggered fallback to `CopyFromScreen` (since `PrintWindow`
  reports success even though the content is wrong). This was flagged as a concern during Phase 9
  but never live-validated against an actually-minimized or off-desktop window, and no code change
  has been made for it. Callers needing a guaranteed-correct capture should ensure the target
  window is not minimized and is on the current virtual desktop before calling `screenshot`.

## Phase 9 verbs (reliable interaction primitives)

### `activate --hwnd <h> [--restore true|false]`
Brings the given window to the foreground via `SetForegroundWindow`. **Unlike every Phase 8
verb, this is intentionally interactive/non-read-only** — it changes window activation, z-order,
and input focus rather than only observing the target. Requires an explicit `--hwnd`; does not
fall back to `--pid`/persisted session context.
- Omitted `--restore` or `--restore false` keeps the legacy no-explicit-restore behavior and
  response envelope. The default does not request `ShowWindow` or promise restoration.
- Default success: `{ "success": true, "activated": true }`
- Failure: `invalid-argument` if `--hwnd` is missing or malformed.
- Failure: `window-gone` if the HWND no longer exists; rediscover its replacement as described above.
- Failure: `window-not-responding` if the window exists but is hung.
- Failure: `stale-context` if `SetForegroundWindow` returns false. This can mean the window
  still exists but Windows legitimately denied the foreground switch due to focus-stealing
  prevention (which process last had input focus determines whether the OS honors the request) —
  this is not necessarily a fatal condition for the caller. A caller receiving `stale-context`
  from `activate` should not assume the window is gone; it may retry, or fall back to manual
  activation (e.g. asking the user to click the window) before continuing with `click`/`type`.

**Explicit verified restore:** `--restore true` validates the supplied HWND and its top-level
root for existence/responsiveness. It observes minimized state and calls `ShowWindow(SW_RESTORE)`
only if that valid root is actually minimized. Non-minimized normal/maximized placement is
left unchanged. It reuses the existing restore poll (up to 1000 ms, non-minimized with stable
bounds on two consecutive 20 ms samples) and foreground verification (up to 250 ms). No dummy
input, coordinates, keys, tab selection, or provider action is used to restore a window.
`--restore` requires an explicit boolean value; malformed/missing values return `invalid-argument`.

Opt-in success requires verified foreground activation **and** a final non-minimized observation:
```json
{"success":true,"rootHwnd":"0x1234","restoreRequested":true,"restoreAttempted":true,"isMinimizedBefore":true,"isMinimizedAfter":false,"activated":true}
```
`restoreAttempted` records an actual restore call, not the initial minimized snapshot or the
return value of `ShowWindow` (which indicates previous visibility, not restoration success).
An already non-minimized root has `restoreAttempted:false` and no placement-changing restore.
Failed restoration or foreground verification returns `stale-context`, `success:false`,
`activated:false`, and available before/after facts. A restored-but-background window therefore
reports `isMinimizedAfter:false` while still failing activation. Closure returns `window-gone`;
an initially hung window retains `window-not-responding` and is not restored. Unknown observations
are omitted, never invented as non-minimized. Failures before root validation may only carry
`restoreRequested:true` / `restoreAttempted:false` without before/after fields.

Windows can deny foreground activation; these sequential observations are not atomic and do
not reserve focus afterward. Restoring/activating does not select a tab, realize a virtualized
control, bypass UIA/provider restrictions, or prove that a later selector will succeed. Existing
read-only verbs do not opt into restoration. The historical default-path observations below
do not establish guaranteed success for another desktop or invocation.

- Validated live (2026-09-15): backgrounded the target Visual Studio Insiders window (hwnd
  `0xCA18B2`) by opening Notepad on top of it, confirmed via `list-windows` that its
  `isForeground` was `false`, then called `activate --hwnd 0xCA18B2` from a shell that was itself
  not the foreground process. `SetForegroundWindow` returned `false` and the verb correctly
  reported `stale-context` with the documented message; a follow-up `list-windows` confirmed the
  window remained backgrounded. This is a live demonstration of the documented focus-stealing
  prevention behavior itself (the calling process was not privileged to steal foreground focus),
  not a verb defect — it confirms the failure path is surfaced cleanly rather than crashing or
  silently no-oping. Also validated the `invalid-argument` paths: missing `--hwnd`, empty string,
  `"0x"`, and non-hex text all return a clean `invalid-argument` response (no unhandled
  exception), including the empty/`"0x"` cases that required broadening the exception filter to
  catch `ArgumentException` (found via Regression Audit, see below).
- **Known limitation — foreground denial depends on the caller's own focus state, not just the
  target's.** `SetForegroundWindow` is denied by Windows' focus-stealing prevention whenever the
  *calling* process does not itself currently hold foreground/input focus — this was reproduced
  live (2026-09-15): a shell that was not itself the foreground process called `activate` against
  a valid, open, backgrounded window and was denied (`stale-context`), even though the target
  window was perfectly healthy. This means a caller cannot assume `activate` will succeed just
  because the target window is known-good; success also depends on what currently holds
  foreground focus on the desktop at call time, which the caller does not directly control. A
  `stale-context` result from `activate` should be treated as "could not activate this time," not
  as evidence the window/session is invalid.

### `send-keys --hwnd <h> [--strategy <s> --value <v>] --keys <SendKeys syntax> [--focusMode set-focus|click|none] [--scopeHwnd <h2>]`
- **Window-level form (no `--strategy`/`--value`).** The keys go to whatever currently has focus
  in the `--hwnd` window; no element is resolved, so it works for an app whose content UI
  Automation cannot see (for example an Electron/Chromium window). An explicit `--hwnd` is
  required. The window is brought to the foreground first, restoring it if minimized, and the
  same per-key foreground guard as the selector form applies. `--scopeHwnd` is not allowed, and
  `--focusMode`, if given, must be `none` (anything else is `invalid-argument`). Success:
  `{ "success": true, "sent": true, "focusMethod": "window" }`. The caller must first put focus
  where the keys should go (for example with a coordinate click), and must verify the result
  independently, because success only means the keys were sent.
- Providing only one of `--strategy` and `--value` is not the window-level form: it takes the
  selector path and fails with `invalid-argument`.
- **MCP parameter order.** `ui_send_keys` now takes `hwnd` and `keys` first, then the optional
  `strategy`, `value`, `focusMode` and `scopeHwnd`, because required parameters cannot follow
  optional ones. MCP clients pass arguments by name and are unaffected; a C# caller passing the
  old positional order (`hwnd, strategy, value, keys`) would silently bind the wrong values.
- Fails with `ambiguous-match` instead of sending keys to the first of several matches. Pre-check
  the count with `find-all`; narrow the search with `--scopeHwnd`.
- `--scopeHwnd` follows the same scope semantics as `click`.
Companion to `type` for input `type` cannot express. `type` sends literal Unicode keyboard input,
so literal text is never interpreted as `SendKeys` syntax — this means `type` has no way to send key combinations like
`Ctrl+A`, `Delete`, or `Enter` as actual key presses. `send-keys` instead accepts and passes
through **unescaped** `SendKeys.SendWait` syntax via `--keys` (e.g. `--keys "^a"` for Ctrl+A,
`--keys "{DELETE}"`, `--keys "{ENTER}"`, `--keys "^{END}"` for Ctrl+End). Element-scoped, consistent with `click`/`type`: resolves
the window and element via the same `--hwnd`/`--strategy`/`--value` selector mechanism, checks
`IsResponding` up front, then applies `--focusMode` before sending the raw key sequence:
`set-focus` (default) calls UIA `SetFocus()` without a mouse event; `click` preserves the former
synthetic center-click behavior for controls that require physical mouse focus; and `none` leaves
focus unchanged for callers that already established it. **`set-focus` only establishes focus and
does not move the caret (verified on Notepad's RichEdit control); `click` performs a synthetic
click that may reposition the caret depending on the control (unverified).** Keys are sent at
whatever caret position the control ends up in (e.g. position 0 if a preceding `type` call used
`ValuePattern.SetValue`, which resets to the start — see the `type` verb above). To append after
such a `type` call, send `^{END}` first. `set-focus` avoids custom controls whose
mouse handlers change selection before a navigation key can be delivered. There is no UIA-pattern
fast path for the raw key sequence itself (unlike `type`'s `ValuePattern` attempt), so
`send-keys` always uses synthetic keyboard input. Like other state-changing verbs, it first
ensures the target top-level window is foreground; this prevents `SendKeys.SendWait` from
delivering keys to another application. It rechecks foreground before every ordinary key, braced
key, or shortcut it dispatches. Explicit parenthesized modifier groups and braced repeat
expressions remain one grouped SendKeys operation. If foreground changes mid-sequence, the command
stops with `foreground-activation-failed` before the next independently dispatched key unit; the
target may therefore receive a partial sequence, but remaining keys are not sent to the new
foreground application.
- Success: `{ "success": true, "sent": true, "focusMethod": "set-focus" | "click" | "none" }`
- Failure: `invalid-argument` if `--keys` is missing/empty, or if `--keys` is not valid `SendKeys`
  syntax (e.g. an unbalanced `{` or an unrecognized key name like `{FOO}` — `SendKeys.SendWait`
  throws for these; `send-keys` catches this and reports it as `invalid-argument` with the
  underlying message rather than propagating as `unhandled-exception`).
- Failure: same window/element-resolution error codes as `click`/`type`
  (`element-not-found`/`ambiguous-window`/`stale-context`/etc.), and `window-not-responding`
  (checked up front, matching `click`/`type`).
- **Known limitation — embedded newlines.** Like `type` (see below), `--keys` is not restricted
  from containing characters that `SendKeys` syntax interprets specially in ways that don't map
  to "literal key" (e.g. a `{FOO}` typo, or characters requiring escaping that were not escaped).
  Since `--keys` is documented as raw/unescaped by design, this is expected — callers are
  responsible for passing valid `SendKeys` syntax; `send-keys` only guards against outright
  `SendKeys.SendWait` exceptions, not semantically "wrong but syntactically valid" key sequences
  (e.g. sending `{ENTER}` to a control that doesn't expect it).
- Validated live (2026-09-15) against the real Visual Studio Insiders window's Copilot Chat
  input box (resolved via `--strategy Name --value "Ask Copilot"`, the placeholder Name shown
  when the input is empty — note `--strategy AutomationId --value WpfTextView` was tried first
  and resolved ambiguously to the code editor pane instead, since `WpfTextView` is not unique to
  the chat input; `Name`-based selection was used instead for this specific control). Sent
  literal-safe `--keys "test"`, confirmed via `read-visible-text` that "test" landed in the chat
  input, then cleared it back to empty via `--keys "^a{DEL}"` (Ctrl+A, Delete), confirmed via a
  follow-up screenshot showing the input back at its placeholder-empty state. Also validated that
  malformed syntax (`--keys "{"`) returns a clean `invalid-argument` rather than crashing.

### `paste-text --hwnd <h> --text <input> [--restoreDelayMs <0..5000>]`
Pastes text into whatever currently has focus in the window, with no selector and no click, so it
works for an app whose content UI Automation cannot see (for example an Electron/Chromium
window). `type --paste` needs a resolved element and clicks its center first; `paste-text` does
neither.
- `--hwnd` and a non-empty `--text` are required (`invalid-argument` otherwise; use
  `--text=<value>` for a value that starts with `--`). Embedded newlines are allowed, and this is
  the safe way to enter multi-line text: `send-keys` breaks on `+ ^ % ~ { }` unless every such
  character is escaped.
- The window is brought to the foreground first (restored if minimized). The text is then placed
  on the clipboard, excluded from clipboard history and cloud sync, Ctrl+V is sent, and the
  previous clipboard contents are restored on a best-effort basis after a wait of
  `--restoreDelayMs` (default 300, maximum 5000). The wait gives a renderer that reads the
  clipboard asynchronously time to take the text, but it is **not a guarantee**: a target that
  reads the clipboard later than that pastes the restored contents instead, and the command still
  reports success. Raise the delay for a slow target. The caller must first put focus where the
  text should go, and must verify the result independently (for example with a cropped
  screenshot), because success only means the keys were sent.
- The snapshot, paste and restore sequence is serialized across processes with a named mutex, so
  two concurrent `paste-text` calls cannot corrupt each other's clipboard snapshot. A call that
  cannot get the clipboard within 15 seconds fails with `clipboard-unavailable` and pastes nothing.
  `type --paste` does not take this mutex.
- Success: `{ "success": true, "method": "clipboard-paste-focus", "length": <n>,
  "clipboardRestored": true | false, "clipboardSnapshotComplete": true | false }`.
  `clipboardRestored` is omitted when there was nothing on the clipboard to restore and `false`
  when a prior snapshot existed but restoring it failed. `clipboardSnapshotComplete` is `false`
  when reading the previous clipboard failed or some of its formats could not be copied, so the
  previous contents may be lost even if `clipboardRestored` is `true` or omitted; an omitted
  `clipboardRestored` with `clipboardSnapshotComplete: false` does **not** mean the clipboard was
  empty.
- Failure: `invalid-argument`, `window-gone`, `window-not-responding`,
  `foreground-activation-failed`, and `clipboard-unavailable` (the clipboard could not be written
  after retrying; nothing was pasted).

### `submit-chat-message --hwnd <h> (--inputAutomationId <id> | --inputStrategy Name --inputValue <value>) [--sendAutomationId <id> | --submitKeys <SendKeys syntax>] --text <input> [--paste]`
Composite verb tailored to the Copilot Chat input pattern specifically: click the input, type the
text, verify it landed via read-back, then submit it — as a single call instead of a caller
scripting the equivalent `click` → `type --verify` → `click`/`send-keys` sequence themselves.
Unlike `click`/`type`/`send-keys` (which accept any `Selector` strategy via `--strategy`/`--value`),
this verb's input selection is limited to two explicit modes (see below), and submission is either
an `AutomationId`-based Send-button click or keyboard input to the input element.
- **Input selection (Phase 10, 2026-09-15):**
  - `--inputAutomationId <id>` — original compatibility mode: resolve the input by `AutomationId`.
  - `--inputStrategy Name --inputValue <value>` — resolve the input by its `Name` instead. Added
    specifically for the real Visual Studio Copilot Chat composer, which exposes no
    `AutomationId` distinguishing it from the code editor's `WpfTextView`/`AutomationId` but does
    expose a unique `Name` ("Ask Copilot") while its text is empty.
  - Exactly one of these two modes must be specified; specifying both, or neither in a valid form,
    is `invalid-argument`.
- **Submission (Phase 10, 2026-09-15):**
  - `--sendAutomationId <id>` — original compatibility mode: resolve a Send button by
    `AutomationId` and click it via `UiaHelper.Click`.
  - `--submitKeys <SendKeys syntax>` — send raw/unescaped `SendKeys` syntax to the already-resolved
    input element via `UiaHelper.SendKeys` (same mechanism as the standalone `send-keys` verb)
    instead of resolving a separate Send button. If neither `--sendAutomationId` nor
    `--submitKeys` is given, this is the default path, using `{ENTER}`.
  - `--sendAutomationId` and `--submitKeys` are mutually exclusive.
- Internal sequence: resolve window → resolve input element (by `AutomationId` or `Name`) →
  synthetic click at the input's bounding-rect center (see rationale below — deliberately NOT
  `UiaHelper.Click`) → `UiaHelper.Type` (or `UiaHelper.TypeViaPaste` if `--paste` is given and the
  input has no usable `ValuePattern`) → conditional read-back verification (`method == "pattern"`
  or `method == "clipboard-paste"`, same rationale as `type --verify`) → either resolve Send
  button by `--sendAutomationId` and `UiaHelper.Click` it, or `UiaHelper.SendKeys` the input with
  `--submitKeys` (default `{ENTER}`).
- **`--paste` (optional, Phase 12, added 2026-09-15):** same flag, mechanics, STA fix,
  Clipboard-History/Cloud-Clipboard opt-out, restore behavior, and line-ending-normalized
  verification as `type --paste` (see that section above) — this verb reuses
  `UiaHelper.TypeViaPaste` and `UiaHelper.GetTextForPasteVerification` directly rather than
  duplicating the logic. Also lifts the embedded-newline rejection for this verb's `--text` when
  `--paste` is used, for the same reason.
- Success: `{ "success": true, "method": "pattern" | "synthetic-keyboard" | "clipboard-paste" }`
  (`clipboardRestored: true|false|null` also included when `method == "clipboard-paste"` — see the
  tri-state explanation under `type --paste` above; the `method` reflects how the input's
  `Type`/paste call proceeded; the Send click/keyboard submission's own internal mechanism is not
  reported — a known simplification, see below).
- Failure: `invalid-argument` (with `"step": "validate-arguments"`) for a missing/empty `--text`;
  an embedded newline in `--text` when the resolved input has no usable `ValuePattern` and
  `--paste` is not given (same conditional rejection as `type`, duplicated here since this verb
  calls `UiaHelper.Type` directly rather than going through `Verbs.Type` — see that section above
  for the full rationale); a missing, empty, or
  conflicting input-selection mode (`--inputAutomationId` together with
  `--inputStrategy`/`--inputValue`, or neither a valid `--inputAutomationId` nor a valid
  `--inputStrategy Name --inputValue <value>` pair); an empty `--sendAutomationId` or
  `--submitKeys`; or `--sendAutomationId` together with `--submitKeys`.
- Failure: any window-resolution error code (with `"step": "resolve-window"`), or
  `window-not-responding` (with `"step": "resolve-window"`).
- Failure: `element-not-found` (with `"step": "resolve-input"`) if the selected input
  (`AutomationId` or `Name`) does not resolve.
- Failure: `verify-mismatch` (with `"step": "type-verify"`, plus `expected`/`actual` fields) if the
  input element supports `ValuePattern` (`method == "pattern"`) and the read-back text after typing
  does not match `--text`. **Unlike `type --verify` (which is opt-in), this verb always attempts
  verification when possible** — it exists specifically to catch silent typing failures before
  committing to submitting.
- Failure: `verify-unstable` (with `"step": "type-verify"`, plus `expected`/`actual` fields) for
  `method == "clipboard-paste"` only — same asynchronous post-paste mutation guard as `type --paste
  --verify` (see that section's Phase 14 known-limitation entry above). This verb's own send
  action (Send-button click or `--submitKeys`) happens immediately after this check, so blocking
  here on an unstable read-back specifically prevents sending an incomplete/mutated message —
  this was the original real-world trigger for adding this check.
- Failure: `element-not-found` (with `"step": "resolve-send"`) if an explicitly requested Send
  button `AutomationId` does not resolve. **Note:** if this occurs after typing has already
  succeeded (and passed verification, if attempted), the typed text remains in the input — it is
  not cleared or rolled back. A caller retrying after a `resolve-send` failure should account for
  the input already containing the previously-typed text.
- Failure: `invalid-argument` (with `"step": "submit"`) if `--submitKeys` (or the default
  `{ENTER}`) is not valid `SendKeys` syntax — same translation as the standalone `send-keys` verb
  (`ArgumentException`/`InvalidOperationException`/`FormatException` from `SendKeys.SendWait`).
  Same partial-typed-state caveat as a `resolve-send` failure: the typed text remains in the input.
- **Design note — synthetic click instead of `UiaHelper.Click` for the input.** The input-focus
  click (before typing) uses a plain `NativeMethods.Click(x, y)` synthetic mouse click at the
  element's bounding-rect center, not `UiaHelper.Click`. This was a fix applied during Regression
  Audit: `UiaHelper.Click` tries `InvokePattern`/`TogglePattern` before falling back to a synthetic
  click, so reusing it here risked invoking or toggling the input element as an unintended side
  effect if it happened to also expose one of those patterns — a real risk distinct from `Type`'s
  own click-to-focus fallback, which is always a plain physical click. The Send button click still
  uses `UiaHelper.Click` (an actual invoke/click of the button is the intended action there).
- **Known limitation — partial-typed state on `verify-mismatch`.** If verification fails, the
  mismatched/partial text remains in the input and submission never happens, leaving the input in
  a different state than before the call. This is inherent to a composite verb that performs real,
  non-transactional side effects across multiple steps — there is no rollback.
- **Known limitation — no ambiguity detection on `AutomationId`/`Name` lookups.** Input and Send
  button resolution use the existing `ResolveSelector` helper, which returns the first match
  (`FindFirst`) with no error if multiple elements share the same `AutomationId`/`Name` within the
  window — this is a pre-existing limitation of `ResolveSelector` shared with `click`/`type`, not
  something new to this verb, but is worth calling out here since this verb can chain two such
  lookups back to back (input + Send button, when `--sendAutomationId` is used).
- **Live validation status (2026-09-15, Phase 9): not completed end-to-end against a real Copilot
  Chat panel using the original `AutomationId`-only design.** A full tree inspection
  (`inspect --hwnd 0xCA18B2 --maxDepth 15`) of the real, running VS Insiders window found no
  `AutomationId` resembling a Send button anywhere in the tree, and the only `AutomationId`
  matching `WpfTextView` resolves to the code editor pane, not the chat input — consistent with
  `send-keys`'s finding that the chat input required a `Name`-based selector instead. This gap is
  what Phase 10's `--inputStrategy Name`/`--submitKeys` modes above were added to close.
- **Live validation status (2026-09-15, Phase 10): completed end-to-end.** Against this session's
  own VS Insiders window (hwnd `0xCA18B2`), `submit-chat-message --hwnd 0xCA18B2 --inputStrategy
  Name --inputValue "Ask Copilot" --text "ping-test-phase10"` resolved the composer by `Name`,
  typed the text (`method: "synthetic-keyboard"`), and submitted it via the default `--submitKeys
  {ENTER}` — result `{"method":"synthetic-keyboard","success":true}`, with the message actually
  landing in and being processed by the live chat session. No `--sendAutomationId`/Send-button
  resolution was needed for this path.

### `find-first --hwnd <h> --strategy <S> --value <V> [--controlType <type>] [--scopeStrategy <S> --scopeValue <V>]` (Phase 13, 2026-09-15)
Generic, shallow-cost single-match lookup: a single `FindFirst` against the resolved window (or a
narrower scope, if `--scopeStrategy`/`--scopeValue` are both supplied) — no fixed-depth tree
walk/serialization the way `inspect --maxDepth N` does. This is a general-purpose UIA primitive
with no assumption about any particular application's UI shape; callers compose whatever
app-specific detection logic they need (e.g. "is a confirmation prompt pending") out of one or
more calls to `find-first`/`find-all`, keeping app-specific patterns (element names, AutomationIds,
control types) in caller-side scripts/config rather than baked into this exe.
- `--strategy`/`--value`: same `Selector` semantics as `click`/`type`/etc. (`Name`, `AutomationId`
  today; `NameRegex`/`ControlTypeIndex`/`Coordinates` are accepted by the enum but not yet
  implemented — see "Common types" above and `docs/KNOWN_OPEN_FINDINGS.md`).
- Optional `--controlType` filters candidates to a recognized short UIA type name (e.g. `Button`)
  before lookup; an unrecognized type returns `invalid-argument`.
- `--scopeStrategy`/`--scopeValue` (optional, must both be supplied together or neither): resolves
  a descendant of the window first and searches under it instead of the whole window — useful to
  narrow a search to a specific panel, both for speed and to avoid ambiguous matches elsewhere in
  the window (e.g. a control that appears in both a chat panel and a code editor pane).
- Success (found): `{ "success": true, "found": true, "element": { "name", "automationId",
  "controlType", "className" } }`.
- Success (not found): `{ "success": true, "found": false }` — not an error, matching
  `wait-for-element`'s non-error "not found" convention; optional `lookupDiagnostics` adds facts
  and conditional recovery guidance without restoring, activating or switching tabs.
- Failure: same window-resolution error codes as `inspect` (`element-not-found`/
  `ambiguous-window`/`stale-context`/etc.), `window-not-responding` (checked up front, matching
  `click`/`type`/`send-keys`/`submit-chat-message`/`find-all`), and `invalid-argument` if
  `--scopeStrategy`/`--scopeValue` are only partially supplied.

### `find-all --hwnd <h> --strategy <S> --value <V> [--controlType <type>] [--scopeStrategy <S> --scopeValue <V>] [--excludeValue <V>]` (Phase 13, 2026-09-15)
Same scoping/strategy support as `find-first`, but uses `FindAll` to return every matching
descendant instead of stopping at the first. Its optional `--controlType` filter is applied before
matching; unrecognized short type names return `invalid-argument`.
- `--excludeValue` (optional): skips any matched element whose `Name` equals this value — a
  generic convenience for the common case of filtering out one known placeholder/fallback option
  (e.g. a catch-all "Other" choice in a list of real options). This is a plain string filter, not
  tied to any specific application's semantics.
- Success: `{ "success": true, "count": N, "elements": [ { "name", "automationId", "controlType",
  "className" }, ... ] }`.
- Zero results remain successful and can include optional `lookupDiagnostics` as described above.
- Failure: same error codes as `find-first`.

**Design note — supersedes the former `has-pending-prompt` verb (Phase 11).** That verb hardcoded
Copilot-Chat-specific detection patterns directly into the CLI (`Name == "Waiting..."` as the
pending-prompt anchor, `AutomationId == "RadioFieldLabel"` for the question text, and
`ControlType.RadioButton` descendants excluding the literal `"Other"` label for options) — a
design concern raised after Phase 11 shipped: the tool should stay a generic UIA interface, with
app-specific patterns living in caller-side scripts/config, not baked into `agentdebug-ui.exe`
itself. `find-first`/`find-all` replace it with fully generic primitives; a caller reproduces the
exact same check by composing them, e.g.:
```
agentdebug-ui find-first --hwnd 0xCA18B2 --strategy Name --value "Waiting..."
# if found.found == true:
agentdebug-ui find-all --hwnd 0xCA18B2 --strategy AutomationId --value RadioFieldLabel
```
Enumerating the radio-button *options* themselves (as opposed to the label) needs a
control-type-based match, which `find-all` does not yet support as a `Selector` strategy (`Name`/
`AutomationId` only today — see "Common types" above); until `ControlTypeIndex` or an equivalent
strategy is implemented, a caller can fall back to `inspect` scoped narrowly (e.g. via
`--scopeStrategy`/`--scopeValue` first, then a shallow `inspect` on just that scope) for that
specific sub-lookup. This mirrors what
`tools/Watch-CopilotChatV1.ps1` already does today — it never called `has-pending-prompt`; it
performs its own client-side filtering (Name/AutomationId/ControlType checks) over a full
`inspect` dump, i.e. the app-specific logic already lived in the caller script, not the CLI. No
existing caller depended on `has-pending-prompt`'s shape, so removing it is not a breaking change
in practice.

### `scroll --hwnd <h> --direction up|down|left|right [--clicks <1..50>] [--x <n> --y <n> [--allowOutsideWindow]]`
Scrolls with the mouse wheel, with no UI Automation, so it works for an app whose content UI
Automation cannot see (for example an Electron/Chromium window). `scroll-container` and
`scroll-into-view` need UIA patterns and do not.
- `--hwnd` and `--direction` are required. `--clicks` is the number of wheel notches (default 3,
  1 to 50); each notch is one standard 120-unit wheel step, and how far the content moves is up to
  the application. `up`/`down` use the vertical wheel and `left`/`right` the horizontal wheel
  (`up` and `right` are the positive, away-from-user/rightward directions).
- The window is brought to the foreground first (restored if minimized). The **real cursor is
  moved** to the target point and the notches are sent there, so the window under that point
  receives them. The point is the center of the window rectangle (read after activation) unless
  `--x`/`--y` are given together (physical screen pixels, same frame as `click --x/--y`).
- An explicit point must lie inside the `--hwnd` window rectangle, checked before activation for a
  non-minimized window and again after activation or restore, exactly like the coordinate form of
  `click`; `--allowOutsideWindow` (true or false, a bare flag means true; only valid with
  `--x/--y`) disables the check. A point inside the rectangle can still be covered by another
  window, which would then receive the wheel.
- The foreground window is re-checked before every notch; if it changes mid-sequence the command
  stops with `foreground-activation-failed` and the remaining notches are not sent.
- The cursor position is verified after the move and again before every notch. If it is not at
  the target point (the user moved the mouse, or a clip rectangle moved the cursor elsewhere), the
  command stops with an input-injection error and the remaining notches are not sent, so the
  wheel never goes to a window other than the one under the validated point. Avoid touching the
  mouse while a scroll runs.
- `--allowOutsideWindow` is rejected with `invalid-argument` whenever `--x/--y` are absent,
  including `--allowOutsideWindow=false`.
- Success: `{ "success": true, "method": "synthetic-wheel", "direction": "down", "clicks": 3,
  "x": <n>, "y": <n> }`. Success means the wheel input was sent, not that the content moved, so
  verify independently (for example with a cropped screenshot).
- Failure: `invalid-argument`, `window-gone`, `window-not-responding`,
  `foreground-activation-failed`, or an input-injection error if `SendInput` rejects an event.

### `scroll-container --hwnd <h> --strategy <Name|AutomationId> --value <v> --verticalPercent <0..100> [--scopeHwnd <h2>]`
Sets the selected container to an absolute vertical scroll percentage via UI Automation `ScrollPattern` only. It does not request window activation and sends no mouse or keyboard input. Container selection follows the standard selector rules: one matching descendant is required; zero matches return `container-not-found`, and multiple matches return `ambiguous-container` with candidate details. An optional `--scopeHwnd` narrows the search.

- `--verticalPercent` is required and must be a finite number from 0 through 100; otherwise the CLI returns `invalid-argument`. No direction/relative-step mode is provided.
- A container without a vertically scrollable `ScrollPattern` returns `not-scrollable`. A stale UIA element returns `stale-context`; provider failures return `scroll-provider-error` with `details.stage`. A closed hwnd returns `window-gone`; an existing but unresponsive hwnd returns `window-not-responding`.
- When the current percent is already the requested percent, no `SetScrollPercent` call is made. After setting a new position, the CLI re-reads the percent for up to 500 ms to allow the provider to update.
- Success: `{ "success": true, "container": { "name", "automationId", "controlType", "className" }, "verticalScrollPercentBefore": <number>, "verticalScrollPercentAfter": <number>, "boundaryReached": <bool>, "changed": <bool> }`. `boundaryReached` is true when the requested boundary (0 or 100) is reached; `changed` reflects whether the reported percent moved.

### `scroll-into-view --hwnd <h> --strategy <Name|AutomationId> --value <v> [--scopeStrategy <s> --scopeValue <v>] [--step small|large] [--maxScrolls <n>] [--timeoutMs <n>]`
Uses UI Automation patterns only. It does not request activation and makes no cursor or input
calls, but the target's UI Automation provider may activate its window during a scroll (observed
with WPF). It does not restore the scroll position after the call. Run `find-all` first to check selector matches; use a
scope to avoid choosing an unintended container or target.

- `--scopeStrategy` and `--scopeValue` must both be supplied or neither. A supplied scope is both
the search area and the scroll container; zero scope matches return `container-not-found`, and
multiple scope matches return `ambiguous-container` with count and up to 10 candidates.
- `--step` defaults to `large`; `small` uses `SmallIncrement`. `--maxScrolls` is 1..1000 (default
100). `--timeoutMs` is a non-negative integer (default 10000), validated like `wait-for-element`.
- If the target is already in the UIA tree, the verb first checks visibility and then tries
`ScrollItemPattern` or a vertically scrollable ancestor. For a target absent from the tree, an
explicit scope is used; otherwise the verb requires exactly one vertically scrollable descendant
container. `ItemContainerPattern.FindItemByProperty` (Name or AutomationId) and `Realize` are
tried before a scroll-search from the top; if `FindItemByProperty` or `Realize` fails with a provider
error, the verb falls through to scroll-search. Scroll-search re-resolves the target after every step;
a partly visible match does not end the search: it attempts `ScrollItemPattern`, re-resolves the
match, and keeps stepping until the target is fully visible or a stop condition is reached.
If the post-scroll lookup is briefly empty, it retries within the configured timeout. Success is
returned only when `fullyVisible` is true.
- `--maxScrolls` stops with `element-not-found-after-scroll` and `reachedEnd: false`; reaching
100% vertical scroll or three consecutive non-advancing scroll steps returns the same error with
`reachedEnd: true`. Advancing the vertical scroll percent resets the non-advancing-step counter.
The latest non-null match rejected as not fully visible is retained across empty lookups; at the
end or scroll limit, it goes through the existing visibility fallback and, if still partly visible,
reports that the target was found but could not be brought fully into view, with `reachedEnd`
preserved. A timeout still returns `timeout`, even when a partial match was retained.
Lazy-loading content may stop at `maxScrolls` before more items are loaded. Nested
scrollers may require an explicit scope; custom controls without usable UIA scroll/item patterns
return `not-scrollable`. The view is not restored, and horizontal virtualization is not searched.
Error responses returned after scrolling started, including `ambiguous-match`, `element-not-found-after-scroll`, and `timeout`, can report a scroll position the verb has already changed; the percent fields show the position before and after that change.
- Success includes `method` (`already-visible`, `scroll-item`, `ancestor-scroll`, `item-container`,
or `scroll-search`), `scrollSteps`, `reachedEnd`, `fullyVisible`, `element`, `container`, and both
`verticalScrollPercentBefore` and `verticalScrollPercentAfter`; `-1` means UIA reports no vertical
scrolling (or no vertical scroller exists). `container` is always present as
`{ "controlType": "..." }`: the scroll container used, or, when there is no scrollable ancestor,
the scope element (or the window element when no scope was given).
- Percent-field rule: every response produced after the window (and the scope, when given) has been
looked up includes both `verticalScrollPercentBefore` and `verticalScrollPercentAfter`. This covers
success and `timeout`, `element-not-found-after-scroll`, `not-scrollable`, `container-not-found`,
`ambiguous-container`, `ambiguous-match`, `stale-context`, and `scroll-provider-error`; `-1` is used when no vertical
scroller is known (for example `container-not-found`, or `ambiguous-container` both for an
ambiguous scope and for auto-detect with several scrollable containers, because no single scroller
was chosen). Early errors
(`invalid-argument`, `window-gone`, and `window-not-responding`) do not include the
percent fields. A dead or closed `--hwnd` is reported as `window-gone` by the shared window check;
an existing but hung window returns `window-not-responding`. `element-not-found-after-scroll`
is returned when the element disappears or cannot be found after scrolling.
- Failures include `invalid-argument`, `window-gone`, `window-not-responding`, `element-not-found`, `stale-context`,
`container-not-found`, `ambiguous-container`, `not-scrollable`, `ambiguous-match`, `timeout`,
`element-not-found-after-scroll`, and `scroll-provider-error`. The `not-scrollable` message states
that a mouse-wheel fallback is not implemented. `stale-context` is returned when a UIA element
becomes unavailable mid-operation. `scroll-provider-error` is returned when the UIA provider throws
any other `InvalidOperationException` or a `COMException` while scrolling, realizing, or scrolling
into view (for example on a disabled or unsupported container); it includes `details.stage` (one of
`resolve-scope`, `resolve-target`, `scroll-item`, `ancestor-scroll`, `container-detect`,
`item-container`, `scroll-search`, `visibility-check`). Stage `visibility-check` is reported when
the already-visible, item-container, scroll-search, or ancestor-scroll check finds the element's or
the container's `BoundingRectangle` empty or of zero area, so visibility cannot be decided; it is
never reported as `reachedEnd`. Example:
`{ "success": false, "error": "scroll-provider-error", "message": "...", "details": { "stage": "scroll-search" }, "verticalScrollPercentBefore": -1, "verticalScrollPercentAfter": -1 }`.

Observed on the synthetic WPF list: `ItemContainerPattern` was available; `FindItemByProperty`
matched both Name (`Item 3000`) and AutomationId (`row-3000`), and `VirtualizedItemPattern.Realize`
succeeded. Far targets were reported with method `item-container`. On a separate virtualized
scroll-search list, a 56-target comparison found 56/56 with `large` and 48/56 with `small`; eight
targets differed. A focused post-fix check found `E Item 070` with `small` in 54 steps. This does
not establish parity for every virtualized list/provider.

## Conventions for future phases

- New verbs must follow the same JSON envelope style (`success`, verb-specific fields on success,
  `error`/`message` on failure).
- Document every new verb here before/as it's implemented — this file is the source of truth the
  agent relies on to issue commands correctly.

---

# CLI Contract — AgentDebugToolkit.Debugger.VisualStudio (Phase 6)

Commands are invoked as `agentdebug-vs <verb> [options]` and print one JSON object to stdout,
following the same envelope conventions as `agentdebug-ui` above (exit 0 = success, non-zero =
failure with `"error"`/`"message"` populated). This is a fully independent project/process from
`AgentDebugToolkit.UiAutomation.Cli` — no navigation-map awareness, no shared dependency beyond
JSON envelope *style* (see `docs/ARCHITECTURE.md`).

## Option parsing

Only `--allowSideEffects`, `--all` and `--context` may be bare, meaning `true`. Existing evaluation
semantics are unchanged: `allowSideEffects` enables side effects only for a case-insensitive
`true` value. All other flags require a value token that does not begin with `--`, or the
`--name=value` form. Missing values return `invalid-argument` through the JSON error envelope
before Visual Studio is contacted. The message names the flag: `--<flag> requires a value.
Some shells (Windows PowerShell 5.1) drop empty-string arguments; use --<flag>=.`

Equals-form values may be empty or begin with `--`; only option tokens starting with `--`
are split, at the first `=`. A separate value such as `a=b` is preserved. For example,
`--expression=` passes an empty expression to verb validation. `--i` is a legitimate C#
expression, but must now be supplied as `--expression=--i`, not `--expression "--i"`.

**Behavior change (2026-10-14):** bare value flags no longer silently become `true`. Use
`--flag=value` for empty or `--`-prefixed values, consistent with UI `--text=`.

## Attaching to Visual Studio

All targeted verbs accept optional `--solution <name>` (solution file name without extension)
and/or `--instancePid <n>` (the **Visual Studio process PID**, not the debuggee PID). These
common options apply to the signatures below even when omitted for brevity. Static `help`/
`info` do not select an instance; `list-instances` accepts no options.

With neither option, ordinary verbs retain first-ROT-instance behavior; PID-targeted process
operations retain their existing cross-instance scan. Explicit `--solution` must not be empty
or whitespace; `--instancePid` must be a positive integer. Both together are AND constraints.
PID filtering precedes solution metadata reads. No match returns `devenv-not-found`, multiple
explicit matches return `ambiguous-instance`, and unverifiable explicit target metadata or
process collections return `instance-unavailable` or `com-busy-retry-exhausted`. Duplicate
solution names require an exact VS PID rather than first-match guessing. An explicit target
never falls through to another instance; no new default target is persisted.

- Failure (any verb, if no matching instance is found or the ROT can't be read):
  `{ "success": false, "error": "devenv-not-found" | "rot-unavailable", "message": "..." }`
- Failure (call requires break mode but the debugger isn't stopped):
  `{ "success": false, "error": "not-in-break-mode", "message": "..." }`
- Failure (call requires break mode and the debugger is stopped, but has no current
  thread/stack frame to inspect — e.g. between a break and the IDE fully settling):
  `{ "success": false, "error": "no-stack-frame", "message": "..." }`
- Failure (`continue` called with no active debugging session at all):
  `{ "success": false, "error": "no-active-session", "message": "..." }`
- Failure (any verb, if a COM call into Visual Studio kept failing with the IDE reporting itself
  busy — `RPC_E_SERVERCALL_RETRYLATER` / `RPC_E_CALL_REJECTED` / `RPC_E_SERVERCALL_REJECTED` /
  `RPC_E_CALL_COMPLETE` — after automatic retries):
  `{ "success": false, "error": "com-busy-retry-exhausted", "message": "..." }`
  Every EnvDTE/COM call site in this project is wrapped in a shared retry helper (`ComRetry`)
  that retries up to 3 times with a short backoff (100ms/200ms/300ms) before surfacing this
  error, since Visual Studio's COM message filter can transiently reject cross-process calls
  while it's busy (e.g. mid-build, mid-launch, servicing another call).

## Verbs

### `help [--verb V]` / `--help` / `<verb> --help`

Returns static JSON without contacting VS, including when none is running. `--verb=V` works;
unknown/empty verbs and malformed help arguments return `invalid-argument`.
Success fields: `success:true`, `tool:"vs"`, `contractVersion:1`, `verbs`, `wait`, `hint`.
Each canonical `verbs` item has `name`, `aliases`, `readOnlyByDefault`, `options` (strings).
Filtered aliases resolve to one canonical entry: `get-call-stack` calls the existing
`get-callstack` implementation, not a second reader. `get-exception-info` is not duplicated.
Help/capabilities do not grant permission to enable side effects.

`wait` contains `defaultPollMs:250`, `maxMcpTimeoutMs:590000`, `processHeadroomMs:10000`,
`legacyCliMaxTimeoutMs:2147483647`, `maxTimeoutSeconds:590`. VS `info` advertises additional
IDs `vs.help.json.v1`, `vs.wait-for-break.long.v1`, `vs.instance-targeting.v1`,
`vs.break-context.v1`.

### `list-instances`

Read-only ROT discovery; no activation, attachment, execution or selection change.
Success fields: `success:true`, `count`, `instances:[{instancePid,moniker,solutionPath,mode,errors}]`.
`instancePid`, `solutionPath`, `mode` may be null; mode otherwise is `design`, `run`, `break`
or `unknown`. Each error contains `field,error,message`, using `instance-read-failed` or
`com-busy-retry-exhausted`; unavailable facts never become false/zero defaults.
Zero instances succeeds with an empty array. ROT failure returns `rot-unavailable`.
Busy/unregistered instances may be absent; this is not an atomic process inventory.
Extra options fail with `invalid-argument`, rather than silently ignoring a supplied target.

### `debugger-status [--solution <name>] [--instancePid <n>] [--context [true|false]]`
Reports current mode and the location observed via `Debugger.BreakpointLastHit` while in
break mode. An unavailable location is null; a last-hit location may be historical and does
not establish the current stop cause or selected frame's source. Omitted/false `context`
preserves the existing response. Invalid context booleans fail before contacting VS.
- Success: `{ "success": true, "mode": "design" | "run" | "break", "activeDocument": "C:\\...\\Foo.cs" | null, "activeLine": 42 | null }`
  `activeDocument`/`activeLine` are always present as explicit JSON `null` (not omitted) when
  not applicable — this verb opts into `preserveNullFields`, the same behavior documented for
  `wait-for-element` above, since callers need to distinguish "field present but null" from a
  malformed/older response.

With `--context true`, the root gains a `context` object:
- Nullable `instance`: `{instancePid,moniker,solutionPath}`.
- `breakReason:"unknown"`; no exception/manual/breakpoint cause is inferred.
- Nullable `selectedThreadId`, `selectedFrameFunction`, observed only in break mode.
- Nullable `exceptionLocal:{type,value}` from an exposed `$exception` local in the selected
  frame, using the existing locals reader without evaluation or side-effect enablement.
- Nullable `lastBreakpointHit:{file,line}`, distinct from selected frame/current source.
- Nullable `modeAtEnd`, a second mode observation.
- `observationsAreAtomic:false`, `errors:[{field,error,message}]`, explanatory `hint`.

Nullable fields stay present. Known COM/provider failures produce recorded
`context-read-failed`/`com-busy-retry-exhausted` errors, never zero/false defaults. Break-only
fields are not read outside initial break mode. Observations are sequential, not locked;
even equal starting/ending modes do not prove an unchanged session/thread/frame. Neither an
exposed nor absent `$exception` proves cause. Current selected-frame source is not provided.
Existing root status failures remain failures rather than fabricated context.

### `get-callstack [--solution <name>]`
Returns the current thread's call stack. Requires break mode.
- Success: `{ "success": true, "frames": [ { "function": "Namespace.Type.Method" }, ... ] }`
  (ordered outermost-last, i.e. `frames[0]` is the innermost/current frame, per
  `EnvDTE.Debugger.CurrentThread.StackFrames` enumeration order.)
- Failure: `no-stack-frame` if the debugger has no current thread (see above).

### `get-locals [--solution <name>]`
Returns local variables for the current (innermost) stack frame. Requires break mode.
- Success: `{ "success": true, "locals": [ { "name": "x", "value": "5", "type": "int" }, ... ] }`
  (`value` is EnvDTE's string representation of the expression, not a typed/structured value.)
- Failure: `no-stack-frame` if the debugger has no current stack frame (see above).

### `get-exception-info [--solution <name>]`
Reads the exposed synthetic `$exception` local in the selected frame. Requires break mode.
Its presence/absence does not establish why the debugger currently stopped.
- Success: `{ "success": true, "exceptionType": "System.NullReferenceException", "message": "Object reference not set to an instance of an object." }`
- Failure: `{ "success": false, "error": "no-active-exception", "message": "No $exception local is exposed in the selected frame; its absence does not establish the break cause." }`
- Failure: `no-stack-frame` if the debugger has no current stack frame (see above).

### `continue [--solution <name>]`
Resumes execution (`Debugger.Go`). Requires an active debugging session (`CurrentMode` other
than `dbgDesignMode`) — `EnvDTE.Debugger.Go` is the same entry point as Start Debugging (F5), so
calling it with no active session would launch a brand-new debug session against the IDE's
current startup project rather than being a no-op; this verb explicitly rejects that case
instead of silently starting one.
- Success: `{ "success": true, "mode": "design" | "run" | "break" }`
- Failure: `{ "success": false, "error": "no-active-session", "message": "There is no active debugging session to resume." }`

### `step-over [--solution <name>]` / `step-into [--solution <name>]` / `step-out [--solution <name>]`
Steps one line, following EnvDTE's `Debugger.StepOver`/`StepInto`/`StepOut`. Requires break mode.
- Success: `{ "success": true, "mode": "design" | "run" | "break" }`
  (`mode` reflects the state immediately after the step call returns; a step can itself land back
  in break mode at the next line, or in run mode if it triggers further execution.)

### `start-debugging [--solution <name>]`
Starts a new debugging session (equivalent to pressing F5 / `Debug.Start`, launching the IDE's
configured startup project) via `dte.ExecuteCommand("Debug.Start", "")`. Only valid from design
mode — matches the same "guard against surprising side effects" principle as `continue`'s
`no-active-session` guard, just in the opposite direction: this verb refuses to restart or
interfere with a session that's already running/broken rather than silently doing nothing.
- Success: `{ "success": true, "mode": "design" | "run" | "break" }`
- Failure: `{ "success": false, "error": "already-debugging", "message": "A debugging session is already active (run or break mode)." }`

### `stop-debugging [--solution <name>]`
Stops the active debugging session via `Debugger.Stop(WaitForDesignMode: true)`. Requires an
active session (run or break mode); rejects the call from design mode with the same
`no-active-session` error code `continue` uses for its analogous guard.
- Success: `{ "success": true, "mode": "design" | "run" | "break" }`
- Failure: `{ "success": false, "error": "no-active-session", "message": "There is no active debugging session to stop." }`
- Failure: `no-stack-frame` if the debugger has no current stack frame to step from (see above).

## Phase 20 verbs (breakpoints and wait-for-break, 2026-09-15)

### `set-breakpoint --file <path> --line <n> [--solution <name>]`
Adds a breakpoint via `Debugger.Breakpoints.Add(File:, Line:)`. `--file` (non-empty) and `--line`
(positive integer) are validated before resolving the target Visual Studio instance. The response
reflects the actual `Breakpoint` object Visual Studio created (via the `Breakpoints` collection
`Add` returns), not the caller's raw input — VS can in principle adjust/reject the request, so this
avoids reporting success with an unconfirmed line.
- Success: `{ "success": true, "file": "C:\\...\\Foo.cs", "line": 42, "enabled": true }`
- Failure: `invalid-argument` for a missing/empty `--file` or a missing/non-positive `--line`;
  `devenv-not-found` / `rot-unavailable` / `com-busy-retry-exhausted` as usual (see "Attaching to
  Visual Studio" above).

### `list-breakpoints [--solution <name>]`
Enumerates all currently set breakpoints in the attached Visual Studio instance.
- Success: `{ "success": true, "breakpoints": [ { "file", "line", "enabled" }, ... ] }`
- Failure: same attach-resolution errors as other verbs.

### `remove-breakpoint [--file <path> --line <n>] [--all] [--solution <name>]`
Removes one specific breakpoint (`--file`/`--line`, matched case-insensitively against
`Breakpoint.File`/`Breakpoint.FileLine`) or every breakpoint (`--all`). `--all` is mutually
exclusive with `--file`/`--line`; without `--all`, both `--file` and `--line` are required.
- Success: `{ "success": true, "removed": <count> }` (`--all` removing zero breakpoints is still
  success, not an error).
- Failure: `invalid-argument` for combining `--all` with `--file`/`--line`, or for a missing/invalid
  `--file`/`--line` when `--all` is not given; `breakpoint-not-found` if `--file`/`--line` are
  given but no matching breakpoint exists; same attach-resolution errors otherwise.

### `wait-for-break (--timeoutMs <n> | --timeoutSeconds <n>) [--pollMs <n>] [--solution <name>] [--instancePid <n>]`
Exactly one timeout unit is required. Missing/both, malformed/negative values and nonpositive
poll intervals return `invalid-argument` before resolving VS. Whole `timeoutSeconds` is 0..590;
legacy direct-CLI `timeoutMs` remains 0..2147483647 milliseconds, not a 170-second ceiling.
`pollMs` defaults to 250 milliseconds. Target resolution precedes the polling clock.

Status is observed before checking the deadline, including once with zero budget. Sleeps
never exceed remaining budget. COM calls/retries can overrun that deadline; the polling
budget cannot interrupt an in-flight COM call or guarantee an atomic snapshot.
- Success: `{ "success": true, "mode": "break", "activeDocument": "C:\\...\\Foo.cs" | null, "activeLine": 42 | null }`
  — the same shape as `debugger-status`, including `preserveNullFields` (see above).
- Failure: `{ "success": false, "error": "timeout", "message": "..." }` if break mode is never
  reached in time; adds `timeoutMs`, `pollMs`, `elapsedMs` observations. Same target errors otherwise (including
  `com-busy-retry-exhausted` if a poll iteration's COM call exhausts its retries mid-wait).

MCP accepts milliseconds 0..590000 or whole seconds 0..590, with identical unit/poll validation.
Out-of-range requests fail explicitly rather than silently clamping to the prior 120000ms cap.
The outer process budget is requested wait plus 10000ms, at most 600000ms. Headroom includes
target discovery/COM/serialization overhead, not a promise of completion. Outer timeout is
a distinct MCP wrapper error. UI wait limits are unchanged.

## Phase 21 verbs (PID-targeted attach/break-all/detach, 2026-10-02)

These three verbs operate on an explicit `--pid` (target debuggee process), unlike every other
verb above which operates on the Visual Studio instance itself (`--solution`/`--instancePid` disambiguate
*which* `devenv.exe`, never *which* debuggee process). All three use EnvDTE/COM exclusively — no
UI automation/SendKeys is involved in locating or attaching to the target process.

Resolution for `--pid` is unambiguous by construction: every running `devenv.exe` instance (or
just the unique one matching explicit `--solution`/`--instancePid` constraints) is scanned for a `Process` with a matching
`ProcessID`. If the PID is visible to more than one instance, or isn't found in any instance's
candidate set, the verb fails rather than guessing — see the `ambiguous-process` /
`process-not-found` / `process-not-debugged` errors below, each of which includes a `candidates`
array describing every instance that was a partial match, so the caller can retry with
`--solution` to disambiguate.

### `attach-process --pid <n> [--solution <name>]`
Attaches the debugger to an already-running process by PID, via `Process.Attach()` on the
matching entry in the resolved Visual Studio instance's `Debugger.LocalProcesses` collection (the
full set of processes that instance could attach to — matches the instance/process scanned by
EnvDTE's own documented `Process.Attach` usage pattern).
- Success: `{ "success": true, "pid": 12345, "mode": "design" | "run" | "break" }`
- Failure: `{ "success": false, "error": "invalid-argument", "message": "--pid is required and must be a positive integer." }`
- Failure: `{ "success": false, "error": "process-not-found", "message": "..." }` if no running
  Visual Studio instance (that matches `--solution`, if given) can see a process with that PID in
  its `LocalProcesses` collection.
- Failure: `{ "success": false, "error": "ambiguous-process", "message": "...", "candidates": [ { "instance": "!VisualStudio.DTE.17.0:1234", "solution": "MySolution" | null }, ... ] }`
  if the PID is attachable from more than one running Visual Studio instance; retry with
  `--solution` to pick one.
- Failure: same `devenv-not-found` / `rot-unavailable` / `com-busy-retry-exhausted` errors as
  other verbs (see "Attaching to Visual Studio" above).

### `break-all --pid <n> [--solution <name>]`
Breaks *all* threads in the target debuggee process (not just the current thread, and not every
process any instance happens to be debugging), via `Process.Break(WaitForBreakMode: true)` on the
matching entry in the resolved instance's `Debugger.DebuggedProcesses` collection (processes
currently under an active debug session — distinct from `LocalProcesses`, which is every
attachable process on the machine whether or not it's being debugged).
- Success: `{ "success": true, "pid": 12345, "mode": "design" | "run" | "break" }`
- Failure: `{ "success": false, "error": "invalid-argument", "message": "--pid is required and must be a positive integer." }`
- Failure: `{ "success": false, "error": "process-not-debugged", "message": "..." }` if no running
  Visual Studio instance (that matches `--solution`, if given) is currently debugging a process
  with that PID.
- Failure: `{ "success": false, "error": "ambiguous-process", "message": "...", "candidates": [ { "instance": "...", "solution": "..." | null }, ... ] }`
  if more than one running Visual Studio instance is debugging that PID; retry with `--solution`.
- Failure: same `devenv-not-found` / `rot-unavailable` / `com-busy-retry-exhausted` errors as
  other verbs.

### `detach --pid <n> [--solution <name>]`
Detaches the debugger from the target debuggee process via `Process.Detach(WaitForBreakOrEnd:
false)` — this stops the debugger from monitoring the process **without terminating it**,
deliberately distinct from `stop-debugging`'s `Debugger.Stop`, which ends the debuggee. The target
is resolved the same way as `break-all` (via `Debugger.DebuggedProcesses`), since only an actively
debugged process can be detached from. `WaitForBreakOrEnd: false` is used so the call returns
immediately rather than blocking until the now-undebugged process happens to hit a break or exit
on its own.
- Success: `{ "success": true, "pid": 12345, "mode": "design" | "run" | "break" }` — the debuggee
  process itself keeps running after this call; only the debugger's monitoring of it stops.
- Failure: same `invalid-argument` / `process-not-debugged` / `ambiguous-process` /
  `devenv-not-found` / `rot-unavailable` / `com-busy-retry-exhausted` errors as `break-all`.

**Live verification (2026-10-02):** all three verbs were exercised end-to-end against real
running Visual Studio instances (not just unit-level): `attach-process --pid <n>` against a
spawned long-lived `powershell.exe` process correctly returned `ambiguous-process` with 4
candidates when 4 devenv instances could all see the PID, then succeeded once `--solution` was
supplied; `break-all --pid <n> --solution ...` returned `"mode":"break"`; `detach --pid <n>
--solution ...` returned `"mode":"design"`, and the target process was confirmed still alive via
`Get-Process -Id <n>` immediately afterward — proving `Process.Detach` does not terminate the
debuggee, as opposed to `Debugger.Stop`.

**Note on `ambiguous-process` candidate shape:** this is a distinct `candidates` shape
(`{instance, solution}`, describing which Visual Studio instance/solution the PID was found
under) from the `ambiguous-process` candidates documented for `agentdebug-ui`'s `attach` verb
(`{pid, title}`, describing which OS process a process-name match resolved to) — same error code,
different domain, disambiguated by which CLI/verb emitted it.

**Note on `com-busy-retry-exhausted` retry coverage:** `ComRetry`'s busy-HRESULT set now also
covers `RPC_E_SERVERCALL_REJECTED` (`0x8001010C`, distinct from the pre-existing
`RPC_E_CALL_REJECTED` `0x80010001` already handled — both ends of VS's COM message-filter
rejection path) and `RPC_E_CALL_COMPLETE` (`0x80010117`), alongside the original
`RPC_E_SERVERCALL_RETRYLATER` (`0x8001010A`). All four are retried with the same bounded backoff
(100ms/200ms/300ms) before surfacing `com-busy-retry-exhausted` — this applies to every verb's
state-reporting calls (`debugger-status`, `wait-for-break`, and the new
`attach-process`/`break-all`/`detach`'s post-action mode read), never silently falling back to a
default/assumed debugger state on retry exhaustion.

**Live verification of the retry path (2026-10-02):** 20-30 concurrent PowerShell processes
calling `debugger-status`/`list-threads` against the same attached VS instance reliably triggered
the real `RPC_E_SERVERCALL_RETRYLATER` HRESULT. This surfaced three call sites that bypassed
`ComRetry` entirely: `DteLocator.EnumerateDteInstances()`'s `rot.EnumRunning`/`enumMoniker.Reset`/
`enumMoniker.Next` calls (hit on every CLI invocation, before any debugger-specific call), bare
`dte.Debugger`/`thread.ID`/`thread.Name` reads in `debugger-status`/`list-threads`, and —
isolated via temporary diagnostic logging after an initial partial fix — `ListThreads`'s
`foreach (EnvDTE.Thread thread in threadsCollection)`, whose compiler-generated
`EnvDTE.Threads.GetEnumerator()` call is itself a cross-process COM call that can throw the same
busy HRESULTs, bypassing `ComRetry` since `foreach`'s enumerator acquisition is implicit. All
three were fixed: the first two wrapped in `ComRetry.Invoke`, and the `foreach` replaced with
explicit `ComRetry.Invoke(() => threadsCollection.GetEnumerator())` +
`ComRetry.Invoke(() => enumerator.MoveNext())` calls. The two P/Invoke-based suspects
(`GetRunningObjectTable`/`CreateBindCtx`) were investigated and ruled out — they never appeared
in the diagnostic log across any repro run. After all three fixes, two further concurrent stress
runs (250 and 360 calls respectively) completed with 0 leaked `unhandled-exception` and 0
`com-busy-retry-exhausted` results (610 total calls, 0 failures) — see
`docs/KNOWN_OPEN_FINDINGS.md`'s now-resolved entry for the full isolation narrative.

**Broader fix and re-verification (2026-10-02, follow-up):** the `foreach`-bypasses-`ComRetry`
pattern found above was not unique to `ListThreads` — every other `foreach` over an EnvDTE/COM
collection in the project had the same latent gap. Added a shared `ComRetry.ForEach<T>` helper
(an always-exhaust `Action<T>` overload and an early-exit `Func<T,bool>` overload, both routing
`GetEnumerator()`/`MoveNext()`/`Current` through `ComRetry.Invoke`) and converted every remaining
site to use it: `get-callstack`'s `thread.StackFrames` loop, `get-locals`'s and
`get-exception-info`'s `stackFrame.Locals` loops, `select-frame`'s frame-resolution loop,
thread-by-id resolution (used by `select-thread`), `list-breakpoints`'s and
`remove-breakpoint`'s `breakpointsCollection` loops, and `DteLocator`'s process-by-pid scan (used
by `attach-process`/`break-all`/`detach`). Re-ran two 25-30-parallel-job concurrent stress tests
exercising `debugger-status`, `list-threads`, `get-callstack`, `select-thread`, `select-frame`,
`get-locals`, and `list-breakpoints` together against a real break-mode session with real stack
frames, locals, and breakpoints present: 1540 total calls across both runs, 0 leaked
`unhandled-exception`, 8 correctly-surfaced `com-busy-retry-exhausted` results under heavy
contention. The retry-coverage gap is now considered closed project-wide, not just for the
originally-reproduced `debugger-status`/`list-threads` path.

## Phase 22 verbs (thread listing/selection, frame selection, evaluate, 2026-10-02)

These four verbs add thread/stack-frame selection on top of an already-attached, break-mode
debug session, and a side-effect-safe-by-default expression evaluator built on the same
`Expression`-reading pattern `get-locals` already uses. All require break mode (same
`not-in-break-mode` failure as `get-callstack`/`get-locals`/stepping verbs), and all use
EnvDTE/COM exclusively — no UI automation/SendKeys.

### `list-threads [--solution <name>]`
Enumerates `Debugger.CurrentProgram.Threads` (the threads of the currently-debugged program) and
returns each thread's real, stable `Thread.ID` (an OS/runtime thread id, not a CLI-invented
handle) alongside its name.
- Success: `{ "success": true, "threads": [ { "id": 1234, "name": "Main Thread" }, ... ] }`
- Failure: `{ "success": false, "error": "no-current-program", "message": "..." }` if
  `Debugger.CurrentProgram` is null (no program is currently being debugged).
- Failure: same `not-in-break-mode` / `com-busy-retry-exhausted` / attach-resolution errors as
  other verbs.

### `select-thread --threadId <n> [--solution <name>]`
Re-scans `Debugger.CurrentProgram.Threads` for the thread whose `.ID` matches `--threadId`, then
sets `Debugger.CurrentThread` to it. `Debugger.CurrentThread` is a genuinely settable EnvDTE
property (confirmed via the EnvDTE API reference, not assumed), so this call actually changes
which thread subsequent `get-locals`/`get-callstack`/`evaluate` calls operate on — it is not
merely tracked externally and never applied to the real debugger session.
- Success: `{ "success": true, "threadId": 1234, "name": "Main Thread" }`
- Failure: `{ "success": false, "error": "invalid-argument", "message": "--threadId is required and must be an integer." }`
- Failure: `{ "success": false, "error": "thread-not-found", "message": "..." }` if no thread with
  that id exists in the current program.
- Failure: `{ "success": false, "error": "thread-selection-not-applied", "message": "..." }` if,
  after setting `Debugger.CurrentThread`, re-reading it back does not confirm the selection (null,
  or a different thread id than the one just set). This is a defense-in-depth confirmation read
  added after live testing showed `Debugger.CurrentThread = thread` can silently fail to "stick"
  in some cases — this verb never reports success on the strength of the assignment call alone.
- Failure: same `no-current-program` / `not-in-break-mode` / `com-busy-retry-exhausted` errors as
  `list-threads`.

### `select-frame --index <n> [--solution <name>]`
Resolves `Debugger.CurrentThread.StackFrames` and sets `Debugger.CurrentStackFrame` to the frame
at `--index` (0-based, innermost-first — frame 0 is the innermost/current frame, matching
`get-callstack`'s enumeration order for the same collection). Unlike
`Thread.ID`, EnvDTE's `StackFrame` interface exposes no stable id/handle of its own, so frames are
necessarily addressed by position in the live `StackFrames` collection and re-resolved fresh on
every call rather than cached.
- Success: `{ "success": true, "index": 0, "function": "MyApp.Program.Main" }`
- Failure: `{ "success": false, "error": "invalid-argument", "message": "--index is required and must be a non-negative integer." }`
- Failure: `{ "success": false, "error": "no-thread-selected", "message": "..." }` if
  `Debugger.CurrentThread` is null (no thread selected yet — call `select-thread` first, or
  confirm the debugger has a current thread).
- Failure: `{ "success": false, "error": "frame-index-out-of-range", "message": "..." }` if
  `--index` is beyond the selected thread's frame count.
- Failure: `{ "success": false, "error": "frame-not-managed", "message": "..." }` if the frame at
  `--index` is detected as not managed/evaluable (a native transition frame, or a VS pseudo-frame
  placeholder such as `"[Application execution paused, double-click to view all thread stacks]"`)
  — detected via `FunctionName` pattern-matching plus a check that `StackFrame.Language` reads back
  non-empty. Confirmed live that attempting to select these either silently fails to apply or (for
  native-transition frames specifically) can surface a raw native-debug-engine HRESULT on
  subsequent evaluation, so this is checked and rejected up front instead. Select a different
  frame index.
- Failure: `{ "success": false, "error": "frame-selection-not-applied", "message": "..." }` if,
  after setting `Debugger.CurrentStackFrame` to a frame that passed the managed-frame check above,
  re-reading `Debugger.CurrentStackFrame` back immediately returns null — same defense-in-depth
  read-back confirmation as `select-thread`, for the same reason (observed live that the
  assignment does not always "stick").
- Failure: `{ "success": false, "error": "frame-selection-stale", "message": "..." }` if setting
  `Debugger.CurrentStackFrame` itself throws a `COMException` AND a re-check of
  `Debugger.CurrentMode` immediately afterward shows the debugger has left break mode. Live-isolated
  root cause: the debuggee can spontaneously resume and re-pause (e.g. an enabled breakpoint
  elsewhere in frequently-executed/background code firing) between enumerating `StackFrames` and
  applying the selection, invalidating the just-enumerated `StackFrame` COM object out from under
  the call — this previously surfaced as a raw `unhandled-exception`/`COMException("Element not
  found.", 0x80070490)` instead of a clear, actionable error. This is the same staleness condition
  described in the note below, just reached via a different code path (a mid-call race instead of a
  pause that occurred before the call started) — retry via `break-all` then `select-frame` again.
- Failure: `{ "success": false, "error": "frame-selection-failed", "message": "..." }` if setting
  `Debugger.CurrentStackFrame` throws any other `COMException` not covered by the
  `frame-selection-stale` case above — the message is a human-readable HRESULT translation (reusing
  `evaluate`'s `DescribeComFailure` helper) rather than the raw exception text. **Known EnvDTE
  limitation** (live-isolated, not a transient failure): for stack shapes with a native/managed
  transition region (e.g. a WinForms/WPF message loop between managed frames, collapsed
  `"[External Code]"` positions, and the outermost managed frame beyond that region such as
  `Program.Main`), this setter can throw `COMException(0x80070490, "Element not found")`
  reproducibly for certain `--index` values while the debugger stays in break mode the whole time
  (confirmed by re-checking `Debugger.CurrentMode` immediately after the throw — this rules out the
  `frame-selection-stale` race above). There is no known workaround from this side; EnvDTE does not
  expose a settable `CurrentStackFrame` for every position in this region. The error message says so
  explicitly so callers don't retry expecting a different result. `evaluate`/`get-locals` remain
  fully usable on frames outside this region (e.g. the innermost managed frames of the thread), and
  on the boundary frame closest to managed code, which correctly returns `frame-not-managed`/0
  locals instead of this error (see below).
- Failure: `{ "success": false, "error": "frame-selection-mismatch", "message": "..." }` if setting
  `Debugger.CurrentStackFrame` reports success, but re-reading it back afterward shows a different
  `FunctionName` or `Module` than the one requested at `--index`. **Known EnvDTE limitation**, same
  root cause as `frame-selection-failed` above: live-confirmed that for some positions inside the
  native/managed transition region, EnvDTE's setter does not throw, but silently rebinds
  `CurrentStackFrame` to a different frame — observed live selecting a shallow `"[External Code]"`
  index (`FunctionName='TryCatchWhen'`, `Module=WindowsBase.dll`) to silently bind to the outermost
  managed frame instead (`FunctionName='Program.Main'`, `Module` the app's own assembly), which would
  have made `get-locals`/`evaluate` silently return Main's data under the requested index's name
  without this check. The message names both the requested and the actually-bound function/module so
  a caller can decide whether to use the frame that was actually bound instead. This check requires
  both `FunctionName` and `Module` to match (`StackFrame` has no stable id) — comparing both rather
  than `FunctionName` alone rules out the one scenario `FunctionName` could false-pass on (two
  distinct frames sharing a function name, e.g. recursion), since those would almost always still
  differ by `Module` unless it's the same recursive call. `Language` was considered but rejected for
  this comparison since it reads back `"Unknown"` for most non-pure-managed frames, which would not
  usefully distinguish them.
- Failure: same `not-in-break-mode` / `com-busy-retry-exhausted` errors as other verbs.
- **Staleness note**: a successful `select-frame`/`select-thread` selection is only valid until the
  next continue/step/break. If a new pause occurs between selecting and a later `get-locals`/
  `evaluate` call, the prior selection is invalidated and the next call against it returns
  `no-stack-frame` (or `not-in-break-mode` if the process is no longer paused at all) — this is
  expected behavior, not a bug; there is currently no separate staleness/generation signal in the
  success response, so callers must re-select after every new pause rather than assuming a prior
  selection still applies. If a pause/resume cycle happens *during* a `select-frame` call itself
  (rather than between calls), it now surfaces as `frame-selection-stale` instead of a raw
  `COMException` (see above) — live-confirmed this is not specific to any particular thread (e.g.
  not a WPF-dispatcher-thread limitation): it reproduces on any thread whenever an enabled
  breakpoint elsewhere is actively firing, and disappears once the firing breakpoint is removed.

### `evaluate --expression <text> [--allowSideEffects] [--solution <name>]`
Evaluates `--expression` against the currently selected stack frame (`Debugger.CurrentStackFrame`
— set via `select-frame`, or whatever EnvDTE's own current frame happens to be if no explicit
selection was made) and returns its resulting name/value/type, using the same `Expression` object
shape `get-locals` already returns for `Locals` entries.

- **Safe by default**: calls `Debugger.GetExpression(expressionText, UseAutoExpandRules: false,
  Timeout: -1)`, which evaluates (reads) an expression without executing statements or
  assignments — the same non-mutating read path `get-locals` uses for every `Locals` entry.
  Implicit property-getter/function evaluation during this read is governed solely by Visual
  Studio's own global Tools > Options > Debugging > General "Allow property evaluation and other
  implicit function calls" setting; this verb does not change that setting and never calls
  `ExecuteStatement` on this path.
- **Unsafe opt-in**: `--allowSideEffects` (accepted case-insensitively, e.g. `true`/`True`/`TRUE`;
  any other value, or omitting the flag, keeps the safe default path) switches to
  `Debugger.ExecuteStatement(expressionText, Timeout: -1, TreatAsExpression: true)`, which CAN run
  property getters, method calls, and assignment statements against the live debuggee. This is
  explicitly unsafe-by-default-off — only reached when the caller passes `--allowSideEffects` set
  to `true`.
- Success (safe path): `{ "success": true, "name": "myVar", "value": "42", "type": "int" }`
- Success (unsafe/`--allowSideEffects` path): `{ "success": true, "expression": "...", "allowSideEffects": true, "executed": true }`
  (`ExecuteStatement` does not return an `Expression` object, so there is no name/value/type to
  report back for this path — only confirmation that the statement was executed).
- Failure: `{ "success": false, "error": "invalid-argument", "message": "--expression is required." }`
- Failure: `{ "success": false, "error": "no-frame-selected", "message": "..." }` if
  `Debugger.CurrentStackFrame` is null — deliberately distinct from the generic `no-stack-frame`
  error used elsewhere, since this condition specifically covers a stale/never-made selection or
  an attached process with no managed frames, which callers of the new selection verbs need to
  distinguish from "not in break mode" at all.
- Failure: `{ "success": false, "error": "frame-not-managed", "message": "..." }` if
  `Debugger.CurrentStackFrame` resolves to a frame but it is detected as not managed/evaluable
  (same detection as `select-frame`'s check above, applied here to whatever the ambient current
  frame happens to be — this covers callers who never went through `select-frame` at all, not only
  ones who did). This replaces what would otherwise be a raw native-debug-engine HRESULT (observed
  live as `0x89711006`) surfacing through the generic `unhandled-exception` path.
- Failure: `{ "success": false, "error": "evaluation-failed", "message": "...", "name": "...", "type": "..." }`
  (safe path only) if `GetExpression` returns a result whose `IsValidValue` is false (e.g. a
  malformed expression that parses but cannot be evaluated), OR if `GetExpression`/
  `ExecuteStatement` itself throws a `COMException` that isn't one of the `com-busy-retry-exhausted`
  HRESULTs already handled by `ComRetry` — in that case the message is a human-readable translation
  of the HRESULT (e.g. the `0x89711006` case is translated to a specific explanation) rather than
  the raw exception text/HRESULT alone.
- Failure: same `not-in-break-mode` / `com-busy-retry-exhausted` errors as other verbs.

---

# CLI Contract — AgentDebugToolkit.ConsoleAutomation.Cli (Phase 7)

Commands are invoked as `agentdebug-console <verb> [options]` and print one JSON object to
stdout. Exit code 0 means success; a non-zero exit code has a `"success": false` envelope with
`"error"` and `"message"` fields.

The CLI is a short-lived named-pipe client. `launch` starts a separate broker process that owns the
ConPTY session, target process, terminal buffer, and pipe server; later commands reuse its
persisted session context. The broker has its own private stdio pipes and does not inherit the
caller's standard handles, so `launch` returns promptly even when the caller captures its output.
The persisted broker PID and UTC start time are validated before use,
so a stale or PID-reused session is removed and reported as `session-not-found`.

`read-screen` returns the ConPTY VT terminal buffer, not a native console-window capture. The
broker processes exactly one newline-terminated JSON request per pipe connection. It serializes
target input through a bounded single-writer queue; if that queue is full, input commands return
`input-busy` rather than blocking pipe handlers.

## Option parsing

Only `--regex` may be bare, meaning `true`. Its existing presence-based semantics are unchanged:
supplying `--regex false` still selects regex matching. All other flags require a value token
that does not begin with `--`, or the `--name=value` form. Missing values return `invalid-argument`
through the JSON error envelope before any session access or console launch. The message names
the flag: `--<flag> requires a value. Some shells (Windows PowerShell 5.1) drop empty-string
arguments; use --<flag>=.`

Equals-form values may be empty or begin with `--`; only option tokens starting with `--`
are split, at the first `=`. A separate value such as `a=b` is preserved. Examples: `--text=`
and `--text=--x`; `--args=` for empty launch arguments and `--args=--foo` for dash-prefixed
launch arguments. Parsing an empty value does not bypass the verb's own validation.

**Behavior change (2026-10-14):** bare value flags no longer silently become `true`, and
`--args` no longer swallows a following `--` token. `--args --cols 80` fails for the missing
`args` value; use `--args=<value>` for empty or `--`-prefixed arguments. This is the same
equals-form convention as VS `--expression=--i` and UI `--text=`.

### `launch --exe <path> [--args <value>] [--cols <n>] [--rows <n>]`
Starts a broker and target under ConPTY. The broker uses private stdio pipes and does not inherit
the caller's standard handles, so `launch` returns promptly even when its output is captured.
`--cols` and `--rows` default to `120` and
`30`; both must be positive. `--args` is preserved as one value; empty or `--`-prefixed values
must use `--args=<value>`. The broker receives reconstructed strict flag/value pairs through
`ProcessStartInfo.ArgumentList`, including empty values; it does not receive equals-form flags.
- Success: `{ "success": true, "sessionId": "guid-without-hyphens", "pid": 12345 }`
- Failure: `invalid-argument`, `already-running`, `launch-in-progress`, `broker-unreachable`, or
  `session-write-failed`.

### `read-screen [--lines <n>]`
Returns all buffer rows, or the requested positive count of trailing rows.
- Success: `{ "success": true, "lines": ["C:\\path>command", "output", ...] }`
- Failure: `invalid-argument`, `session-not-found`, or `broker-unreachable`.

### `send-text --text <text>`
Queues text for UTF-8 input to the active ConPTY target.
- Success: `{ "success": true, "sent": true }`
- Failure: `invalid-argument`, `session-not-found`, `broker-unreachable`, `target-exited`, or
  `input-busy`.

### `send-keys --keys <keys>`
Queues a supported terminal key sequence. Supported keys are `ENTER`, `TAB`, `ESC`, `UP`, `DOWN`,
`LEFT`, `RIGHT`, and `CTRL+C`.
- Success: `{ "success": true, "sent": true }`
- Failure: `invalid-argument`, `session-not-found`, `broker-unreachable`, `target-exited`, or
  `input-busy`.

### `wait-for-text --pattern <text|regex> [--regex] [--timeoutMs <n>] [--pollMs <n>]`
Polls the terminal buffer until the literal pattern, or a .NET regular expression when `--regex`
is present, matches. `--timeoutMs` defaults to `5000`; `--pollMs` defaults to `250`; both must
be positive. Each pipe request, matching attempt, and sleep is bounded by the remaining deadline.
- Success: `{ "success": true, "matched": true, "elapsedMs": 210 }`
- Failure: `invalid-argument`, `session-not-found`, `broker-unreachable`, or `timeout`.

### `is-running`
Reports target liveness. Liveness uses the process wait handle rather than treating exit code 259
as a sentinel, so a target that really exits with code 259 is reported as stopped.
- Running: `{ "success": true, "running": true, "exitCode": null }`
- Exited: `{ "success": true, "running": false, "exitCode": 0 }`
- Failure: `session-not-found` or `broker-unreachable`.

### `stop`
Requests broker shutdown, which terminates the target if needed, drains final ConPTY output, and
clears the current persisted session context.
- Success: `{ "success": true, "stopped": true }`
- Failure: `session-not-found` or `broker-unreachable`.

# WFN work plan

Living document: current priorities, what is done, what comes next, and the findings of the code audit that are not handled yet. Update it at the end of each piece of work (move items to "Done", add new findings).

See [ARCHITECTURE.md](../ARCHITECTURE.md) for how the application works today.

## Priorities

1. **Technical modernization and reliability of notifications.**
   Major work item: an optional interception mode based on the Windows Filtering Platform (WFP) API (event subscription, block/allow filters) instead of reading the Security event log. It must be opt-in and must not cause regressions for the existing mode.
2. **Usability of the Console and of the notifications**: accessibility, data grids, window resizing, performance.

## Done

| Change | Where | Notes |
|---|---|---|
| Atomic "find a pending request, else add" on the UI thread (`TryMergeWithExisting`): no more duplicate popups for concurrent events. | `Notifier/App.cs` | |
| `int.Parse(SourcePort)` replaced by `int.TryParse` (fallback to 0 with a warning): a non-numeric port no longer drops the notification silently. | `Notifier/App.cs` | |
| Scheduled task creation: the `schtasks /Create` result is no longer overwritten by `/Run`; arguments are XML-escaped (the command is already in CDATA); the generated XML is validated; the temp file is always deleted. | `Console/Helpers/InstallHelper.cs` | `LogHelper.Error` now accepts a null exception. |
| Upgrade to .NET 10 (LTS, .NET 8 support ended on 2026-11-10): target frameworks, runtime-aligned packages (10.0.x), `log4net` 3.6.0 (fixes NU1902), `System.Linq.Dynamic.Core` pinned to 1.8.0 (transitive dependency of Wokhan.Core, 1.2.24 has critical vulnerabilities), obsolete `System.*` 4.3.x and `Microsoft.VisualBasic` references removed, CI on .NET 10 with `actions/checkout@v4` and `actions/setup-dotnet@v4`. | csproj files, `.github/workflows/` | Branch `feature/net10-upgrade`. Same warning count as before (157). Self-contained `win-x64` publish checked on Linux. To check on Windows: log4net output (major version change), sorting in the Console grids (Dynamic LINQ). |
| Lockout guard when applying the firewall settings: if the change blocks more on an active profile and the session is remote, the machine is virtual (or a cloud VM), or established connections giving access to the machine (incoming connections, known remote control/VPN/cloud agent programs) have no allow rule, the user is warned (and can create allow rules for those programs); the change is then reverted automatically unless confirmed within 60 seconds. | `Common/Net/WFP/Lockout/`, `Console/UI/Pages/Status.xaml.cs`, `Console/UI/Windows/ConfirmPolicyChange.xaml` | Branch `feature/lockout-guard`. To test on Windows: Remote Desktop session + outgoing blocking, a VM, TeamViewer/AnyDesk, and the "create rules" option. The list of known remote access programs is in `LockoutRiskAnalyzer`. |
| Rule matching used the asynchronously resolved `FwRule.ApplicationName`, always null at matching time: program-specific rules were treated as rules for any program (e.g. a block rule for one program could hide the Notifier popups of other programs). Matching now uses the raw path. | `Common/Net/WFP/Rules/Rule.cs`, `FwRule.cs` | Branch `feature/lockout-guard`. Changes the Notifier behavior (bug fix): check that popups appear as expected. |
| Linked resources in `.resx` use the exact file name casing, so the solution builds on Linux with `-p:EnableWindowsTargeting=true`. | `Common/`, `Console/` `Properties/Resources.resx` | |

Status: built with the .NET 8 SDK on Linux (0 errors). **Not yet tested on Windows** (in progress, maintainer): run the tests and a manual check of the notification popup and of the Notifier installation (Console > Status) before merging.

## Roadmap

Direction agreed with the maintainer (2026-12-12): leave WPF for the WinUI API through **Uno Platform** and, later, port WFN to **Linux** to widen its audience. Priorities 1 and 2 above still drive the order. The key structural step, needed by the WFP mode, the new UI and Linux alike, is to separate a **privileged core** (interception + rule management, running as a service/daemon) from an **unprivileged UI** talking to it over IPC.

Steps, in order (each one shippable on its own, WPF stays the shipped UI until the Uno UI reaches parity):

### 0. Pull request for the reliability fixes

Being tested on Windows by the maintainer; then open the PR to `master`.

### 1. Upgrade .NET 8 → .NET 10 (LTS)

Done on branch `feature/net10-upgrade` (see "Done"): to test on Windows, then merge after step 0.

### 2. Isolate a UI-free core

- `Common` currently has `UseWPF` and mixes logic with WPF view models, themes and converters: move the WPF parts to a separate UI assembly, so the core targets plain `net10.0-windows` (later also `net10.0` for Linux, with Windows-only code isolated).
- Define two abstractions, with the current behavior as the first implementation:
  - **blocked-connection source** (today: the Security event log),
  - **rule manager** (today: Windows Firewall rules through COM `INetFwPolicy2`).
- Then switch the event-log source to `EventLogWatcher` (issue #167):
  - XPath query restricted to the firewall event IDs (`*[System[(EventID=5152 or EventID=5157)]]`, plus 5156 if the activity indicator is kept);
  - `EventBookmark` so that no event is lost between restarts or under load;
  - read the event data by name (`EventRecord.Properties` / XML) rather than by replacement-string index;
  - the rest of the pipeline (`CurrentConn`, `App.AddItem`) unchanged.

### 3. Privileged service + IPC (architecture to validate with the maintainer before coding)

- A Windows service (elevated) owns the connection source and the rule manager; the Notifier and the Console become clients and no longer need to run elevated.
- IPC to choose (named pipes with a simple contract, or gRPC over named pipes), with access control (only the interactive user / administrators).
- Replaces the scheduled task + elevated Notifier model; must keep a migration path and an uninstall that reverts everything.

### 4. Optional WFP interception mode (architecture to validate with the maintainer before coding)

- **Events**: subscribe with `FwpmNetEventSubscribe` (`FWPM_NET_EVENT_TYPE_CLASSIFY_DROP`, and `CLASSIFY_ALLOW` if needed). This does not depend on the system audit policy. It needs administrator rights (hence the service) and the `FWPM_ENGINE_OPTION_COLLECT_NET_EVENTS` engine option.
- **No "suspend and ask"** from user mode: pausing a connection while the user decides requires a signed kernel callout driver. Realistic approach: **block by default, notify, then add an allow filter** (the application retries, as today with the Windows Firewall).
- **Filter management**: a dedicated WFP provider and sublayer (fixed GUIDs, own weight), persistent or dynamic filters by design choice, cleanup on uninstall, and a clear story for coexistence with Windows Firewall rules (which are WFP filters themselves, in other sublayers: arbitration rules must be documented and tested).
- **Product**: an option, not a replacement. The event-log mode stays the default until the WFP mode is proven.
- **Native API access**: CsWin32 can generate the `Fwpm*` functions and structures (add them to a `NativeMethods.txt`).

Steps 4 and 5 can be swapped if UI progress is preferred.

### 5. Uno Platform UI, Windows target only (= the WinUI port)

- Single Uno project targeting Windows App SDK (native WinUI) first; the Skia desktop target is added in step 6 on the same UI code. Check the current Uno documentation and templates before starting (platform.uno).
- Start with the **Notifier** (small) to validate the risky parts: small always-on-top popup positioned near the notification area (`AppWindow`), tray icon, behavior when not elevated. Then the Console, page by page.
- Known porting work from WPF:
  - no `Style.Triggers` / `DataTrigger` / `MultiBinding`: use visual states, `x:Bind`, converters;
  - **no built-in DataGrid** in WinUI: choose the grid component early (data grids are part of priority 2), check what works well on Uno today;
  - Mapsui and LiveCharts have WinUI/Uno packages; `CountryFlag.Wpf` must be replaced; `TempSharedLib/System.Device.dll` (geolocation) must be replaced.
- **Wokhan.Core** (published for `netstandard2.0`/`net6.0`) is cross-platform and can stay (used in `Console/UI/Controls/BandwidthGraph*`, `Console/UI/BindingConverters/UnitFormatConverter.cs`).
- **Wokhan.UI** (published for `net6.0-windows` and Android only) is to be dropped or its features replaced. Current usage:
  - `CustomAdorner` attached properties (`Image` about 40 times, `Header`, `HeaderImage`, `CornerRadius`, `PreserveTemplate`): icon + text decorations on buttons/tabs/headers;
  - `CustomWindowChrome` (Console windows, Notifier popup): custom title bar, replaced by the WinUI title bar customization;
  - converters `BooleanNegateConverter`, `ObjectToBoolConverter`, `ValueToVisibilityConverter`, `ValueToVisibilityNegateConverter` (trivial to rewrite), `GeoLocationToBingLocation`, `GeoLocationsToBingLocationCollection` (probably obsolete: check);
  - `Wokhan.UI.Extensions` in `Console/UI/Pages/EventsLog.xaml.cs`, and `Common/UI/Theme.xaml`.

### 6. Linux

- Enable the Uno Skia desktop target.
- Linux backends for the two core abstractions, in a daemon:
  - interception with **nftables + NFQUEUE**: user space can hold the first packet of a connection until the user decides, i.e. a real "suspend and ask" (unlike Windows without a driver);
  - attribution of connections to processes through `/proc` (or eBPF): nftables can match on uid/cgroup but not on executable path;
  - rules in a dedicated nftables table, easy to isolate and remove; document coexistence with firewalld/ufw.
- Riskiest UI part: the notification popup (positioning, always-on-top, tray icon depend on the window manager/desktop environment).
- Positioning: OpenSnitch and Portmaster already exist on Linux; WFN must bring something of its own (e.g. the Console: map, bandwidth, unified Windows/Linux experience).

## Audit findings not handled yet

Reliability:

- `Common/Properties/Resources.fr.resx`: `RULE_NAME_FORMAT` is "Règle personnalisée - {0}" in French but "[WFN] - {0}" in English, while WFN rules are recognized by their prefix: rules created with a French UI may not be recognized as WFN rules. To check.
- Status page: the "Reload" button is marked as not properly implemented (`Console/UI/Pages/Status.xaml.cs`).

- `Common/Security/EventLogAsyncReader.cs` (Console log page): `filteredPagesMap.Add` can throw on a duplicate key (see #159); `matchesCount` is never reset; `Entries[^n]` access is slow.
- `Notifier/App.cs`: when a connection is merged into a pending one, `AddItem` returns `false`, which logs the misleading message "blocked by a rule - ignored". Return a richer result (added / merged / blocked).
- `Notifier/App.cs`: no filter on the event direction (inbound blocked connections are processed too, while rule matching only looks at outbound rules). Check whether this is intended.
- `Common/Net/WFP/Filtering/NetshHelper.cs`: two `netsh` processes on each initialization, a static cache that is never invalidated, XPath built by string concatenation (low risk).
- `RuleManager/Program.cs`: checks for 11 parameters but reads `param[11]` (index out of range). The project is not in the solution and targets .NET Framework 4.5.2: confirm whether it is still used, otherwise remove it (same question for `Console.Tests/` and `Notifier.Tests/`).
- `Console/Helpers/InstallHelper.Uninstall` only removes the scheduled task (audit policy, registry value and default rules stay).
- CI runs no tests (`.github/workflows/*.yml`).
- `Console/UI/Windows/MainWindow.xaml.cs` uses the obsolete `AssemblyName.ProcessorArchitecture` (SYSLIB0037) for the title.

Documentation:

- `CONTRIBUTING.md` is still marked as a draft (requirements updated, the rest to review).

Repository hygiene:

- Line endings are mixed (most files LF, some CRLF) and there is no `.gitattributes`. Normalizing should be a dedicated, isolated commit agreed with the maintainer (it touches many files).

## Notable open issues

- Reliability: #163, #159, #166, #91, #167.
- Usability: #141, #134, #133, #131, #122.
- Performance: #116, #138, #135.
- Rules: #41, #152.

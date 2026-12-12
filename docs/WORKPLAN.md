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
| Linked resources in `.resx` use the exact file name casing, so the solution builds on Linux with `-p:EnableWindowsTargeting=true`. | `Common/`, `Console/` `Properties/Resources.resx` | |

Status: built with the .NET 8 SDK on Linux (0 errors). **Not yet tested on Windows**: run the tests and a manual check of the notification popup and of the Notifier installation (Console > Status) before merging.

## Next steps

### 1. `EventLogWatcher` instead of `EventLog.EntryWritten` (issue #167)

Low-risk intermediate step before WFP:

- use `System.Diagnostics.Eventing.Reader.EventLogWatcher` with an XPath query restricted to the firewall event IDs (`*[System[(EventID=5152 or EventID=5157)]]`, plus 5156 if the activity indicator is kept);
- keep an `EventBookmark` so that no event is lost between restarts or under load;
- read the event data by name (`EventRecord.Properties` / XML) rather than by replacement-string index;
- keep the existing pipeline (`CurrentConn`, `App.AddItem`) unchanged behind it.

### 2. Optional WFP interception mode (architecture to validate with the maintainer before coding)

Constraints and proposed approach:

- **Events**: subscribe with `FwpmNetEventSubscribe` (`FWPM_NET_EVENT_TYPE_CLASSIFY_DROP`, and `CLASSIFY_ALLOW` if needed). This does not depend on the system audit policy. It needs administrator rights and the `FWPM_ENGINE_OPTION_COLLECT_NET_EVENTS` engine option.
- **No "suspend and ask"** from user mode: pausing a connection while the user decides requires a signed kernel callout driver. Realistic approach: **block by default, notify, then add an allow filter** (the application retries, as today with the Windows Firewall).
- **Filter management**: a dedicated WFP provider and sublayer (fixed GUIDs, own weight), persistent or dynamic filters by design choice, cleanup on uninstall, and a clear story for coexistence with Windows Firewall rules (which are WFP filters themselves, in other sublayers: arbitration rules must be documented and tested).
- **Process model**: probably an elevated Windows service owning the WFP session and filters, with the Notifier (user session) talking to it over IPC. To be decided.
- **Product**: an option, not a replacement. The event-log mode stays the default until the WFP mode is proven.
- **Native API access**: CsWin32 can generate the `Fwpm*` functions and structures (add them to a `NativeMethods.txt`).

### 3. Pull request for the reliability fixes

Open the PR to `master` from this branch once tested on Windows.

## Audit findings not handled yet

Reliability:

- `Common/Security/EventLogAsyncReader.cs` (Console log page): `filteredPagesMap.Add` can throw on a duplicate key (see #159); `matchesCount` is never reset; `Entries[^n]` access is slow.
- `Notifier/App.cs`: when a connection is merged into a pending one, `AddItem` returns `false`, which logs the misleading message "blocked by a rule - ignored". Return a richer result (added / merged / blocked).
- `Notifier/App.cs`: no filter on the event direction (inbound blocked connections are processed too, while rule matching only looks at outbound rules). Check whether this is intended.
- `Common/Net/WFP/Filtering/NetshHelper.cs`: two `netsh` processes on each initialization, a static cache that is never invalidated, XPath built by string concatenation (low risk).
- `RuleManager/Program.cs`: checks for 11 parameters but reads `param[11]` (index out of range). The project is not in the solution and targets .NET Framework 4.5.2: confirm whether it is still used, otherwise remove it (same question for `Console.Tests/` and `Notifier.Tests/`).
- `Console/Helpers/InstallHelper.Uninstall` only removes the scheduled task (audit policy, registry value and default rules stay).
- CI runs no tests (`.github/workflows/*.yml`).
- `log4net` 2.0.17 has a known moderate vulnerability (NU1902): update.

Documentation:

- `README.md` says .NET 7 (the code targets .NET 8) and mentions Windows 7.
- `CONTRIBUTING.md` still mentions Visual Studio 2019 / .NET 5 and is marked as a draft.

Repository hygiene:

- Line endings are mixed (most files LF, some CRLF) and there is no `.gitattributes`. Normalizing should be a dedicated, isolated commit agreed with the maintainer (it touches many files).

## Notable open issues

- Reliability: #163, #159, #166, #91, #167.
- Usability: #141, #134, #133, #131, #122.
- Performance: #116, #138, #135.
- Rules: #41, #152.

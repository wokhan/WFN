# WFN architecture

This document describes how WFN (Windows Firewall Notifier) is built today. It is meant to help a new contributor (human or AI) find their way quickly. Paths are relative to the repository root.

> Keep it up to date: when you move or replace a component described here, update this file in the same pull request.

## 1. Overview

WFN is **not** a firewall. It sits on top of the built-in Windows Firewall and adds:

- **Notifier**: a popup that appears when an outgoing connection is blocked and lets the user allow or block the program (permanently or temporarily).
- **Console** (`WFN.exe`): a monitoring application (live connections, map, bandwidth, adapters, firewall status, rules, security event log) that also installs and configures the Notifier.

Default operating mode ("notification mode"):

1. The Windows Firewall is configured to **block outgoing connections by default**.
2. WFN enables the auditing of the *Filtering Platform Connection* subcategory (`auditpol`), so that Windows writes event **5157** (connection blocked) to the **Security** event log.
3. The Notifier, started at logon by a scheduled task with the highest privileges, listens to that log, shows a popup per blocked program, and creates a Windows Firewall rule (allow or block) based on the user's choice.

```
 Outgoing connection
        │
        ▼
 Windows Filtering Platform ──(no allow rule, default = block)──► Security event log (5157 / 5152)
                                                                        │  EventLog.EntryWritten
                                                                        ▼
                                                             Notifier (App.HandleEventLogNotification)
                                                                        │  LoggedConnection.TryCreateFromEventLogEntry
                                                                        ▼
                                                             App.AddItem → NotificationWindow (popup)
                                                                        │  Allow / Block
                                                                        ▼
                                                             FirewallHelper.AddRule (INetFwPolicy2 COM)
```

## 2. Solution layout

`WindowsFirewallNotifier.sln` contains four projects, all targeting `net10.0-windows` (WPF):

| Project | Output | Role |
|---|---|---|
| `Common/` | `Wokhan.WindowsFirewallNotifier.Common.dll` | Everything shared: firewall access, event log reading, IP/process helpers, settings, logging, shared view models and themes. |
| `Console/` | `WFN.exe` | Monitoring console and installer of the notification mode. |
| `Notifier/` | `Notifier.exe` | The notification popup, started at logon. |
| `Common.Tests/` | NUnit tests | Unit/integration tests for `Common` (about 10 tests). |

Build output goes to `bin/` at the repository root (`OutputPath` = `..\bin\$(Configuration)`, the target framework folder is appended).

Not in the solution (legacy, probably dead, do not invest in them without checking with the maintainer):

- `Console.Tests/` (old-style csproj, `netcore3.1`, MSTest, no real tests),
- `Notifier.Tests/` (.NET Framework 4.5.2, one test),
- `RuleManager/` (.NET Framework 4.5.2 command-line rule tool; it validates 11 parameters but reads `param[11]`).

Binary dependencies checked into the repository (still referenced):

- `Interop/Interop.NetFwTypeLib.dll`: COM interop for the Windows Firewall API (`INetFwPolicy2`, `INetFwRule`).
- `TempSharedLib/System.Device.dll`: `System.Device.Location`, used only by `Console/Helpers/GeoLocationHelper.cs`.

Main NuGet packages: CommunityToolkit.Mvvm, Microsoft.Windows.CsWin32 (P/Invoke generation), log4net, MaxMind.GeoIP2, Microsoft.Extensions.Configuration (JSON), LiveChartsCore (bandwidth graph), Mapsui (map), Wokhan.Core / Wokhan.UI (the maintainer's own libraries, beta).

## 3. Common (`Common/`)

| Folder | Content |
|---|---|
| `Net/WFP/FirewallHelper.cs` | Wrapper around the COM `HNetCfg.FwPolicy2` (`INetFwPolicy2`): add/remove/list rules, `GetMatchingRules` (does a rule already cover this connection?), profiles, firewall status. Despite the folder name, **no native WFP (`Fwpm*`) API is used anywhere** today. |
| `Net/WFP/Rules/` | `Rule` (base), `FwRule` (existing COM rule), `CustomRule` (rule created by WFN), `WSHRule` (Windows Service Hardening rules). |
| `Net/WFP/Lockout/` | Lockout guard: `FirewallPolicySnapshot` (default policy of the three profiles, read/applied by `FirewallHelper.GetPolicySnapshot`/`ApplyPolicySnapshot`), `RemoteAccessDetector` (remote session via `GetSystemMetrics`, virtual/cloud machine via WMI and cloud agent services), `LockoutRiskAnalyzer` (established connections of servers and known remote access tools that no allow rule covers). |
| `Net/WFP/Filtering/NetshHelper.cs` | Runs `netsh wfp show filters` / `show state` and parses the XML output (to find the filter that blocked a connection). |
| `Net/IP/` | `IPHelper` (`GetMaxUserPort`, `MergePorts`, TCP/UDP tables, EStats bandwidth, routes), with CsWin32 overrides in `NativeOverrides/`. |
| `Net/DNS/`, `Net/GeoLocation/` | Reverse DNS cache, MaxMind GeoIP lookup. |
| `Processes/` | `ProcessHelper` (WMI, process launching, `GetProcessFeedback`, elevation), `ServiceNameResolver` (svchost → service name), `ProcessNames`. |
| `Security/EventLogAsyncReader.cs` | Firewall event IDs (`IsFirewallEvent*`: 5156 allowed, 5157 blocked, 5152 dropped, 5154/5155 listen) and a paged, virtualized reader of the Security log used by the Console's events page. |
| `Security/` (other) | UAC helper, impersonation. |
| `UAP/StorePackageHelper.cs` | Resolves the Store (UWP) package id of a process. |
| `Config/Settings.cs` | `ApplicationSettingsBase` loaded with Microsoft.Extensions.Configuration from `<app dir>/settings.json` (portable mode) or `%LOCALAPPDATA%\Wokhan Solutions\WFN\settings.json`; `Save()` writes JSON. |
| `Logging/LogHelper.cs` | log4net wrapper, configured by `WFN.config.log4net` (watched); logs are written next to the executables. In DEBUG builds the caller name/file/line are added. |
| `UI/` | Shared view models (`LoggedConnection`, `ConnectionBaseInfo`...), themes (light/dark/system) and converters. |
| `NativeMethods.json` + per-folder `NativeMethods.txt` | CsWin32 configuration: the listed Win32 APIs are generated as `internal` P/Invoke. |

## 4. Notifier (`Notifier/`)

- **Entry point**: `Notifier/App.cs` (`Main`, `[STAThread]`). It requires administrator rights (needed to read the Security log) and enforces a single instance with the mutex `MTX_NotificationWindowInstance`.
- **Windows**: `UI/Windows/NotificationWindow` (the popup, `MainWindow`), `ActivityWindow` (small activity indicator flashing on allowed/blocked events), `UI/NotifierTrayIcon` (WinForms tray icon).
- **Detection**: `App` subscribes to `new EventLog("Security").EntryWritten`. For each entry:
  - `EventLogAsyncReader.IsFirewallEventSimple` filters the IDs (5156, 5157, 5152);
  - allowed events (5156) only flash the activity window;
  - blocked events are converted by `LoggedConnection.TryCreateFromEventLogEntry` into a `CurrentConn` (`Notifier/Helpers/CurrentConn.cs`). Replacement strings used: 0 pid, 1 path, 2 direction (`%%14593` = outbound), 3 source IP, 4 source port, 5 target IP, 6 target port, 7 protocol. Note: the Notifier does not filter on direction, so blocked inbound connections are processed too (while `GetMatchingRules` is called with `outgoingOnly: true`) — to be checked.
- **`App.AddItem(CurrentConn)`**:
  1. merges the connection into an already pending one (same path, target, protocol; source ports are merged with `IPHelper.MergePorts`) — this check-and-add is done atomically on the UI thread (`TryMergeWithExisting`) to avoid duplicate popups;
  2. resolves the Store package id and the process owner (off the UI thread);
  3. drops the connection if a block rule already matches (`FirewallHelper.GetMatchingRules(..., blockOnly: true, outgoingOnly: true)`);
  4. otherwise adds it to `App.Connections`, which the popup displays.
- **Decision**: `NotificationWindow.createRule(doAllow)` builds a `CustomRule` (program, service, Store app, target IP/port, protocol, local port, profiles, depending on the options checked) and calls `FirewallHelper.AddRule`. Temporary rules are removed later with `FirewallHelper.RemoveRule`. "Skip" options ignore the current connection, the program, or everything.

**Known weakness** (main reason for the current work, see `docs/WORKPLAN.md`): the whole chain depends on the Security log and on the audit policy. `EventLog.EntryWritten` can miss or delay events under load, events are lost while the Notifier is not running, and third-party tools or group policies can disable the auditing.

## 5. Console (`Console/`)

- **Entry point**: `Console/App.xaml` (`StartupUri = UI/Windows/MainWindow.xaml`); `App.xaml.cs` applies the theme and can restart elevated (`RestartAsAdmin`).
- **Pages** (`UI/Pages/`, hosted in `MainWindow`): `Connections`, `AdapterInfo`, `Status` (firewall status + Notifier installation), `Rules`, `EventsLog`. Periodically refreshed pages derive from `TimerBasedPage`.
- **Controls**: `UI/Controls/` (`AdminPanel`, `BandwidthGraph`, `Map`). **Windows**: `UI/Windows/` (`About`, `Options`).
- **View models**: `ViewModels/` (`MonitoredConnection`, `FirewallStatusWrapper`, grouped collections...).
- **Applying the firewall settings** (`UI/Pages/Status.xaml.cs`, "Apply" button):
  1. `LockoutRiskAnalyzer.Analyze` compares the current and new policies on the active profiles. If the change blocks more and the session is remote, the machine is virtual, or connections giving access to the machine are not covered by a rule, a warning is shown (with an option to create allow rules for those programs);
  2. `FirewallStatusWrapper.ApplyPolicies` applies the policy;
  3. for a risky change, `UI/Windows/ConfirmPolicyChange` asks for a confirmation within 60 seconds, otherwise the previous policy is restored (a frozen remote session cannot answer);
  4. `FirewallStatusWrapper.InstallOrUninstall` installs or uninstalls the notification mode.
- **Installation of the notification mode**: `Helpers/InstallHelper.Install`, called from `FirewallStatusWrapper`:
  1. remove the previous scheduled task;
  2. create the `WindowsFirewallNotifierTask` scheduled task (logon trigger, highest privileges) from the embedded template `Resources/TaskTemplate.xml` (`{0}` user id and `{1}` command are in CDATA sections, `{2}` arguments is plain XML text), then run it;
  3. set `HKLM\SYSTEM\CurrentControlSet\Control\Lsa\SCENoApplyLegacyAuditPolicy = 1` so that subcategory audit settings are applied;
  4. enable auditing of the *Filtering Platform Connection* subcategory with `auditpol` (failure always, success if `AuditPolEnableSuccessEvent`);
  5. create default allow rules (Windows Store host, Windows Update/BITS/crypto services).
  `Uninstall` only removes the scheduled task: the audit policy, the registry value and the default rules are left in place.

## 6. Communication between Console and Notifier

There is no IPC. Both executables read the same settings file. The Console starts the Notifier through the scheduled task; the Notifier can start the Console (`WFN.exe`) with `Process.Start`. Settings changes are not pushed live to a running Notifier.

## 7. Localization

Resources exist in English and French: `Common/Properties/Resources(.fr).resx` and `Console/Properties/Resources(.fr).resx`. The Notifier uses the `Common` resources for its user-facing text.

## 8. Build, CI and tests

- Windows: open the solution in Visual Studio 2026 or run `dotnet build WindowsFirewallNotifier.sln`.
- Linux (e.g. cloud agents): `dotnet build WindowsFirewallNotifier.sln -p:EnableWindowsTargeting=true` compiles everything (.NET 10 SDK). The tests cannot **run** on Linux (they need the Windows Desktop runtime, and several need the Windows Firewall).
- CI (`.github/workflows/nightly.yml` on push to `master`, `release.yml` on release): `windows-latest`, .NET 10, `dotnet publish` for AnyCPU, x64 self-contained and x86 self-contained, then zip and upload. **No test is run in CI.**
- Tests: `Common.Tests` (NUnit 3). Categories defined in `Common.Tests/NUnit/NUnitTestBase.cs`: integration, manual and "fixme" (`NetshHelperTest` is marked fixme). Firewall and `netsh` tests need Windows, and probably administrator rights.

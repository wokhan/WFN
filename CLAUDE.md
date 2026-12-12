# CLAUDE.md

Guidance for AI coding agents (and humans) working on this repository.

## Start here

1. Read [ARCHITECTURE.md](ARCHITECTURE.md): how WFN works (Console, Notifier, Common) and where things are.
2. Read [docs/WORKPLAN.md](docs/WORKPLAN.md): current priorities, what is done, next steps and known issues. Update it when you finish a piece of work.

## Project in one paragraph

WFN (Windows Firewall Notifier) is a C# / .NET 10 / WPF application for Windows. It is **not** a firewall: it configures the Windows Firewall to block outgoing connections by default, reads blocked-connection events (5157/5152) from the Security event log, and shows a popup (Notifier) to allow or block the program by creating Windows Firewall rules (COM `INetFwPolicy2`). The Console (`WFN.exe`) monitors connections and installs the Notifier (scheduled task + `auditpol`).

## Build and test

- Windows: `dotnet build WindowsFirewallNotifier.sln` (or Visual Studio 2026). Tests: `dotnet test Common.Tests/Common.Tests.csproj`.
- Linux (cloud agents): install the .NET 10 SDK, then `dotnet build WindowsFirewallNotifier.sln -p:EnableWindowsTargeting=true`. This only checks compilation: tests cannot run on Linux (Windows Desktop runtime, Windows Firewall, admin rights). Say so explicitly when reporting.
- The solution has many existing warnings (nullability, NU1701...). Do not add new ones in the code you touch; do not mass-fix existing ones in unrelated changes.
- CI (`.github/workflows/`) only publishes builds; it runs no tests.

## Conventions

- **Language**: code, comments, commit messages, PR descriptions and documentation in English.
- **Line endings and encoding**: the repository is mixed (most files LF, some CRLF, many with a UTF-8 BOM) and has no `.gitattributes`. **Preserve each file's existing line endings and BOM.** A change must never show a whole-file diff; check `git diff --stat` before committing.
- **Branches**: `bugfix/short_description`, `feature/my_feature` (see CONTRIBUTING.md). `master` is protected; changes go through pull requests.
- **Commits**: small and focused, imperative subject line, body explaining why. Squash "fixup" commits before opening a PR.
- Style: `.editorconfig` (4 spaces). File-scoped namespaces, collection expressions (`[]`) and modern C# are used in recent code: follow the style of the surrounding code.
- Win32 APIs: prefer CsWin32 (add the function name to the relevant `NativeMethods.txt`) over hand-written `DllImport`.
- Logging: `LogHelper.Debug/Info/Warning/Error` (log4net).
- User-facing strings: resources in `Common/Properties/Resources.resx` (and `.fr.resx`), `Console/Properties/Resources.resx` (and `.fr.resx`).

## Working rules

- The Notifier and the Console run elevated and change system settings (firewall rules, audit policy, registry, scheduled tasks). Be conservative: no new system-wide change without an explicit request, and always provide a way to undo it.
- No regression on the existing event-log-based mode: new mechanisms (e.g. WFP interception) are opt-in.
- The WFP interception mode and the privileged service + IPC need an architecture agreed with the maintainer **before** any code is written (see docs/WORKPLAN.md).
- Target direction: Uno Platform (WinUI API) UI, then Linux. Keep new logic out of WPF code-behind and view models when it can live in the core, and keep interception and rule management behind the core abstractions (see docs/WORKPLAN.md, roadmap). Do not add new dependencies on `Wokhan.UI`.
- `RuleManager/`, `Console.Tests/` and `Notifier.Tests/` are legacy projects outside the solution: do not modify them without asking.
- Do not commit build outputs (`bin/`, `obj/`).

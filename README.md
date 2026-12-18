<p align="center">
  <img src="docs/media/logo.svg" width="88" height="88" alt="TIA NSVCI logo">
</p>

<h1 align="center">TIA NSVCI</h1>

<p align="center"><strong>Git-based version control for Siemens TIA Portal (V20 &amp; V21) via TIA Openness.</strong></p>

<p align="center"><em>NSVCI = &quot;No Shit Version Control Interface&quot; — version control for TIA Portal that just works.</em></p>

TIA NSVCI pulls your PLC blocks and HMI out of a TIA Portal project as text in
one step — instead of clicking through the integrated TIA VCI export every time —
and keeps the project and a Git working folder (the "master") in sync: compare
project against master, apply changes in both directions, commit to Git. It runs
on the TIA Openness API and ships a WPF GUI (`TiaNsvci.exe`) and a command-line
tool (`nsvci.exe`) that writes JSON to stdout.

<p align="center">
  <img src="docs/media/flow.svg" width="820" alt="Workflow: TIA Portal project to Master folder to Git">
</p>

<p align="center">
  <strong>HMI support currently covers WinCC Advanced only.</strong>
  <br><sub>Only WinCC Advanced has been tested. The other WinCC editions (Comfort, Professional, Unified) are not supported yet.</sub>
</p>

## Why

TIA Portal ships an integrated Version Control Interface (TIA VCI), but getting
the source text out of a project still meant the same unnecessary steps every
time, block by block, before anything was in Git. TIA NSVCI collapses that into
one action: your blocks and HMI objects land as text files you can diff, review
and commit — so you stop keeping versions as `..._final_DONT_USE.zap` archive
copies.

## What it does

- Exports PLC blocks as SimaticML XML or SIMATIC SD (`.s7dcl`/`.s7res`), and exports HMI screens, popups, templates, slide-ins, faceplates, HMI tag tables and text lists.
- Compares project and master and shows the differences per file.
- Applies changes in both directions: project to master ("Apply to master"), and master to project ("Apply to project", an import).
- Commits the master folder to Git.
- Archives the TIA project (`.zapNN`).
- Compiles after applying a change to the project.
- Shows a dependency graph and explains the effect of a change ("where used").

Faceplate export is export-only. Faceplates cannot be re-imported.

## Screenshots

<p align="center">
  <img src="docs/media/demo.gif" width="760" alt="TIA NSVCI in action">
  <br><sub>TIA NSVCI in action.</sub>
</p>

<p align="center">
  <img src="docs/media/screenshot-compare.png" width="760" alt="TIA NSVCI Compare view">
  <br><sub>The Compare view — status and diff per file, apply in either direction.</sub>
</p>

<p align="center">
  <img src="docs/media/screenshot-git.png" width="760" alt="TIA NSVCI Git view">
  <br><sub>The Git view — commit the master folder and browse history.</sub>
</p>

## Requirements

- Windows.
- TIA Portal V20 or V21 with TIA Openness installed.
- A Windows user that is a member of the local group "Siemens TIA Openness" (setup can add you).
- .NET Framework 4.8.
- Git for Windows (also found when it is not on `PATH`; setup can download it).

TIA Portal V20 and V21 are both tested, including export, compare, import and compile. Exporting program blocks needs a STEP 7 Professional license in TIA Portal.

HMI support currently covers **WinCC Advanced only**, and only WinCC Advanced has been tested. The other WinCC editions (Comfort, Professional, Unified) are not supported yet (see the note at the top).

V21 split the Openness API into several assemblies, so the setup and the ZIP contain two builds, one for V20 and one for V21. A small launcher starts the one that matches your TIA Portal.

If V20 and V21 are both installed, the launcher follows the running TIA Portal. If none is running, it starts the V21 build, so open TIA Portal V20 before the tool when you want to work with V20. The `TiaVersion` setting does not change which build the launcher starts. A TIA Portal installed on another drive is detected from the running portal, or else from the installer registry.

## Install

### Setup (recommended)

1. Download `TiaNsvci-Setup-<version>.exe` from the GitHub Releases page.
2. Run it. The setup is not code-signed yet, so Windows SmartScreen may show "Windows protected your PC". Click "More info", then "Run anyway".
3. Setup asks for administrator rights and checks the PC:
   - .NET Framework 4.8 is required. Without it setup stops and shows the download link.
   - TIA Portal with Openness: shown as information only. You can continue without it.
   - Git: if it is missing, setup offers to download it (official Git for Windows release, pinned version, SHA-256 checked) and install it.
   - Group "Siemens TIA Openness": setup offers to add your Windows user to it. Sign out and in again afterwards.
   - Optional, off by default: add the install folder to the machine-wide `PATH`, so `nsvci` works in every shell.
4. Start "TIA NSVCI" from the Start menu while a TIA Portal project is open.

Settings and data live in `%AppData%\TIA NSVCI\`. Updating means running a newer setup over the old one; settings stay. Settings from another installation can be imported in the system check: pick the folder with `TiaNsvci.exe` or `TiaMasterTool.exe`.

Uninstall: the uninstaller asks whether to delete the settings in `%AppData%\TIA NSVCI\` (default: No). Group membership and your master folder are never touched.

Silent install (`/SILENT`, `/VERYSILENT`): the group is only changed with the switch `/ADDOPENNESSGROUP`, and Git is only downloaded and installed with the switch `/INSTALLGIT`. Details are in [installer/README.md](installer/README.md).

### Portable ZIP

`TiaNsvci-<version>-portable.zip`: unpack it anywhere and run `TiaNsvci.exe`. It needs the same prerequisites as the setup (.NET Framework 4.8, TIA Portal with Openness, Git for Windows, group membership). Nothing is installed for you, but the system check still runs on the first start and lists what is missing.

By default the portable build also stores settings in `%AppData%\TIA NSVCI\`. To keep them next to the EXE (for example on a USB stick), create an empty file `portable.txt` next to `TiaNsvci.exe`.

`Siemens.Engineering.dll` is not part of this repository, the setup or the ZIP. The program loads it from your local TIA Portal installation.

### First start

On the first start the tool opens a system check. It lists what the tool needs on this PC: TIA Portal, the Openness interface, membership in the group "Siemens TIA Openness", .NET Framework 4.8, Git, your Git name and e-mail, a writable data folder and a master folder. Rows with a problem have a fix button, for example "Add me to the group" (Windows asks for administrator rights) or "Download Git". Settings from an earlier version can be imported from its folder (the folder with `TiaNsvci.exe` or `TiaMasterTool.exe`); this row stays available in every later check. The check opens again by itself when a blocking problem is found (Openness or Git). You can run it any time from the Settings tab ("Run system check"), which also shows the version.

After the system check, connect to your TIA project and choose the master folder. A new master is empty, so start with **Write to the master → Export whole project to master** once. This writes every block and HMI object as text. After that, compare, commit and import have a complete master to work against.

## Build from source

Requirements:

- Visual Studio 2022 or later (or MSBuild with the .NET Framework 4.8 targeting pack).
- A local TIA Portal V20 installation. The projects reference `C:\Program Files\Siemens\Automation\Portal V20\PublicAPI\V20\Siemens.Engineering.dll`. If your install is elsewhere, change the `HintPath` in the four `.csproj` files (GUI, Core, CLI and the test project all reference it).

```
msbuild TiaNsvci.slnx -restore -p:RestorePackagesConfig=true -t:Build -p:Configuration=Release
```

This builds the V20 variant. For the V21 variant, copy the files from `Portal V21\PublicAPI\V21\net48` of a TIA Portal V21 installation to `refs\v21net48` and add `-p:TiaApi=V21`. Without that folder the release build below produces a V20-only setup.

Projects:

| Project | Output | Purpose |
|---|---|---|
| `TiaNsvci` | `TiaNsvci.exe` | WPF GUI |
| `TiaNsvci.Core` | library | All logic |
| `TiaNsvci.Cli` | `nsvci.exe` | Command line, JSON output |
| `TiaNsvci.Core.Tests` | tests | xUnit, no TIA needed at run time |

### Release build

```
powershell -NoProfile -ExecutionPolicy Bypass -File tools/build-release.ps1 [-Iscc <path>] [-MsBuild <path>]
```

Needs MSBuild and [Inno Setup 6.2 or newer](https://jrsoftware.org/isdl.php). The script reads the version from `Version.cs`, builds in Release, runs the unit tests, copies the output to `build\stage` (without `*.pdb`, XML docs, `Siemens.Engineering*.dll` and settings files), scans the stage for forbidden text, compiles the installer and builds the ZIP. Output in `build\out\`: `TiaNsvci-Setup-<version>.exe`, `TiaNsvci-<version>-portable.zip`. It prints both SHA-256 values and exits 1 on any failure.

Code conventions are in [docs/CODE_STANDARDS.md](docs/CODE_STANDARDS.md) (German).

## Settings

File: `TiaNsvci.settings.json` in `%AppData%\TIA NSVCI\`. In portable mode (a `portable.txt` next to the EXE) it is next to the EXE instead.

| Key | Values | Default | Note |
|---|---|---|---|
| `Language` | `auto`, `de`, `en` | `auto` (follows Windows) | Restart required |
| `TiaVersion` | `auto`, `V20`, `V21` | `auto` (running portal, else newest installed) | Restart required |

The file holds more keys (master folder, archive folder, theme and others). The GUI writes them.

## Command line: `nsvci`

`nsvci` attaches to a running TIA Portal and writes JSON to stdout.

```
nsvci status   [--project <hint>]
nsvci compare  [--project <hint>] [--master <dir>] [--scope <list>] [--all]
nsvci import   <file>... [--apply] [--force-origin] [--compile plc|blocks|none]
               [--project <hint>] [--master <dir>]
nsvci compile  [--blocks <A,B,...>] [--project <hint>]
nsvci export   [--check] [--force-origin] [--scope <list>] [--project <hint>] [--master <dir>]
nsvci where-used <name> [--master <dir>]
nsvci check
nsvci mcp
nsvci --version
```

- `import` without `--apply` is a dry run: it shows route, order and guard decisions and writes nothing.
- `export` refuses (exit 2) when master files hold edits that TIA does not have. `--check` runs only that guard. `--force-origin` exports anyway.
- `check` runs the system check (Git, TIA, Openness group and others) without attaching to TIA. Exit 1 when a check has status `Error`.
- `mcp` starts an MCP server on stdin/stdout (see below).
- `--version` (or `version`) prints the app version.
- `--scope` takes a comma-separated list of: `software` (blocks, tag tables, alarm text lists and PLC data types), `blocks` (`software` without data types), `plctypes` (PLC data types only), `textlists`, `tags`, `screens`, `popups`, `templates`, `slideins`, `faceplates`, `hmi`, `all`.

Exit codes:

| Code | Meaning |
|---|---|
| 0 | OK |
| 1 | Errors |
| 2 | Refused or locked |
| 3 | No TIA Portal or project found |
| 4 | Usage error |

### MCP server: `nsvci mcp`

`nsvci mcp` lets an AI assistant (Claude Desktop, Claude Code, Codex) work with the master folder and the TIA project. It speaks MCP over stdin/stdout: stdout carries JSON-RPC only, the log goes to stderr. The server ends when the client closes stdin.

| Tool | What it does |
|---|---|
| `nsvci_status` | Connected TIA project, PLC and resolved master folder. Also pins every later TIA call to that project. |
| `nsvci_check` | System check: Git, TIA Portal, Openness user group (read only, no TIA project needed). |
| `nsvci_compare` | Compares the master with the TIA project. |
| `nsvci_where_used` | What uses a symbol and what it uses (no TIA needed). |
| `nsvci_import` | Imports master files into TIA. `apply=false` (default) is a dry run. |
| `nsvci_compile` | Compiles the PLC or given blocks. |
| `nsvci_export` | Exports TIA into the master. `check=true` (default) only reports. |
| `nsvci_list_files` | Lists master files (max 2000 entries, `.git` skipped). |
| `nsvci_read_file` | Reads a text file (max 1 MB) and returns its sha256. |
| `nsvci_write_file` | Writes a text file in the master; overwriting needs `expectedSha256` from `nsvci_read_file`. |
| `nsvci_job` | Fetches state or result of a long job and waits up to `waitSeconds` (0-40, default 30). |
| `nsvci_job_cancel` | Cancels a running read job. Write jobs are never killed. |

Behaviour to know:

- Calls return within about 40 s. A longer job returns a job id; poll it with `nsvci_job`.
- One TIA call runs at a time; other TIA tools and `nsvci_write_file` are refused while it runs.
- Compare, import, compile and export run `nsvci_status` on their own when no project is known yet, and refuse only when no project with a master folder is found. Pass both `master` and `project`, or neither: neither = the project and master `nsvci_status` reported; `project` alone must match that project; `master` alone is refused.
- The file tools (`nsvci_list_files`, `nsvci_read_file`, `nsvci_write_file`) use `master` if given, else the master `nsvci_status` reported. With TIA closed they fall back to the master folder set in the GUI.
- `--force-origin` is not reachable from MCP.
- Reads time out after 2 min (status, check, where-used) or 30 min (compare, import dry run, export check); write jobs have no timeout. `McpJobTimeoutMinutes` in the settings file overrides the read timeouts (0 = built-in defaults).

Setup (use the full path to `nsvci.exe`):

- **Claude Desktop:** add to `claude_desktop_config.json`:

  ```json
  { "mcpServers": { "nsvci": { "command": "C:\\Program Files\\TIA NSVCI\\nsvci.exe", "args": ["mcp"] } } }
  ```

- **Claude Code:** `claude mcp add nsvci -- "C:\Program Files\TIA NSVCI\nsvci.exe" mcp`
- **Codex:** add to `~/.codex/config.toml` (syntax checked against the Codex MCP docs, 14.12.2026):

  ```toml
  [mcp_servers.nsvci]
  command = "C:\\Program Files\\TIA NSVCI\\nsvci.exe"
  args = ["mcp"]
  ```

  `tool_timeout_sec` (Codex default 60) can stay as it is, because calls return within about 40 s.

Adjust the install path to where `nsvci.exe` lives.

### Import audit log

Every real import into TIA (`apply=true`), by the operator in the GUI or by an AI
over `nsvci mcp`, is appended to `<master>\.nsvci\import-log.jsonl` (who, when,
origin, files, compile result). The GUI shows it under the **Import-Log** link,
newest first. For AI imports the model sets a free-text `origin`; an optional
SessionStart hook adds a `sessionId`/`transcript` anchor back to the exact chat.
See [docs/nsvci-mcp-chat-anchor.md](docs/nsvci-mcp-chat-anchor.md).

## Disclaimer

TIA NSVCI is not affiliated with, endorsed by or supported by Siemens. Siemens, SIMATIC and TIA Portal are trademarks of Siemens AG. Use at your own risk. Always keep a backup of your project before you import into it.

## License

MIT License. See [LICENSE](LICENSE). The setup and the ZIP contain third-party libraries under the MIT and Apache 2.0 licenses. See [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).

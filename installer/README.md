# TIA NSVCI installer

Inno Setup script for `TiaNsvci-Setup-<version>.exe`. Needs **Inno Setup 6.2 or newer**
(`CreateDownloadPage`). Tested with 6.7.3.

## Compile

`ISCC.exe` is in `C:\Program Files (x86)\Inno Setup 6\` for a machine-wide install,
or `%LOCALAPPDATA%\Programs\Inno Setup 6\` for a per-user install.

```
ISCC.exe /DAppVersion=0.9.0 /DStageDir=..\build\stage /DOutputDir=..\build\out installer\TiaNsvci.iss
```

* `AppVersion` is required (the release script passes the single version source).
* `StageDir`: folder with the Release output (default `..\build\stage`, relative to the script).
  Leave out `*.pdb`, `Siemens.Engineering*.dll`, `*.settings.json`, `*.machines.json`,
  `UsageStats.json`. `portable.txt` is excluded by the script as well.
* `OutputDir`: default `..\build\out`.

## What setup does

* Aborts if .NET Framework 4.8 is missing (link to the download).
* Pages appear only for what is missing: TIA Portal / Openness info page (continue allowed),
  Git download tick (default on; off in silent runs without `/INSTALLGIT`), Openness group
  tick (default on; off in silent runs without `/ADDOPENNESSGROUP`).
* Git: pinned release (see `GitUrl`/`GitSha256` at the top of the script), downloaded from
  the official git-for-windows GitHub release and verified with SHA-256, then installed with
  `/VERYSILENT /NORESTART /NOCANCEL /SP- /SUPPRESSMSGBOXES`. Update both values together
  when bumping Git. Failure or offline: message with `https://git-scm.com/download/win`;
  the in-app system check reminds the user.
* Openness group (page skipped only when the group clearly does not exist, net error 2220;
  if the check fails for another reason the page is shown and the reason is logged): `net localgroup "Siemens TIA Openness" "<DOMAIN\user>" /add`, run by the
  elevated setup. Group missing: skipped silently. The finish page asks to sign out and in.
* Uninstall keeps `%AppData%\TIA NSVCI` unless the user answers Yes (default button No).
  Group membership and the master folder are never touched.
* Task `addtopath` (off by default, own "Command line" group) adds `{app}` to the **machine**
  `Path` (HKLM), so it applies to all users of the PC, not only the installing one. Setup is
  elevated and may run as a different account than the launching user, so HKCU would be the
  wrong profile. Uninstall removes exactly that entry (also with a trailing `\`) and leaves
  neighbours such as `...\TIA NSVCI Tools` alone. `ChangesEnvironment=yes` tells new shells.

## Which user gets added to the group

Setup self-elevates (`PrivilegesRequired=admin`). Before anything else, `InitializeWizard`
runs `whoami` through `ExecAsOriginalUser`, i.e. as the user who started the setup, even if
a different admin account typed its password at the UAC prompt (over-the-shoulder). That
`DOMAIN\user` is the group member to add. The group check (`net localgroup`) also runs as
that user. Output goes through a temp file in `%ProgramData%`, deleted right away.

Limits:

* If the setup is started in an already elevated context (right-click "Run as administrator"
  from the admin's own session), the original user is that admin.
* If it is started from a service/SYSTEM context (software deployment), there is no
  interactive user, `whoami` may fail and the group step is skipped.
* Membership is matched by name against `net localgroup` output. Membership through a
  nested domain group is not seen, so the user may be added again (harmless).
* Silent runs (`/SILENT`, `/VERYSILENT`) never change group membership unless the switch
  `/ADDOPENNESSGROUP` is given, and never download or install Git unless the switch
  `/INSTALLGIT` is given (Inno simulates Next on every page in silent mode, the Ready page
  included, so the Git tick defaults to off there). Example:
  `TiaNsvci-Setup-<version>.exe /VERYSILENT /INSTALLGIT /ADDOPENNESSGROUP`.
* If `whoami` as the original user fails, the group page is skipped (no guessing).
* Message boxes use `SuppressibleMsgBox`; the uninstall question defaults to No.
* The TIA check looks at the default install path only (no registry lookup).

## Never run on a dev machine

Do not run the compiled setup just to test it: it changes group membership and may
install Git. Test it in a VM: interactive install with and without Git, TIA and group
membership; silent install with and without `/INSTALLGIT` and `/ADDOPENNESSGROUP`;
update over an older version; uninstall with No and with Yes to the settings question.

# ATCX Unified Installer Specification

## Product decision

ATCX ships one Windows x64 installer: `ATCX-Setup.exe`. There are no separate personal, internet-cafe, or USB editions. The same installer and application adapt their installation and data-handling behavior to the current Windows environment.

## Install behavior

1. Detect Windows version, architecture, available disk space, and whether MSFS 2024 is installed/running.
2. Prefer per-machine installation only when elevation is available and appropriate.
3. If elevation is unavailable or declined, install per-user under LocalAppData without administrator rights.
4. Keep application binaries in a managed install directory; keep writable cache/logs/configuration in the current user's AppData, never beside the executable or in a shared public directory.
5. Install/package required .NET runtime self-contained where licensing and deployment allow; detect and validate SimConnect dependencies. Do not silently overwrite simulator-owned files.
6. Create a desktop shortcut when permitted; always provide Start Menu entry and an in-app launch route.
7. Provide repair, update, and uninstall through the same installer channel.

## Public/shared PC behavior

- Every ATCX login has an isolated local profile; never share another Windows user's profile or credentials.
- On logout, clear access tokens, session cookies, temporary voice buffers, and transient caches according to retention settings.
- Keep user preferences synchronized to the ATCX account only when the user opts in and connectivity is available.
- Treat API keys as secrets: store in Windows Credential Manager/DPAPI where available; never put them in cloud-synced preferences or plaintext logs. If a public-PC reset removes the secret, prompt the user to re-enter it.
- Offer an explicit "清理本机数据并退出" action for shared PCs; do not delete user files outside ATCX-owned directories.
- Avoid requiring admin rights for normal launch, login, updates where possible, or simulator connection. If a network-cafe policy blocks unsigned executables, DLL loading, outbound connections, or SimConnect, show a clear diagnostic; do not attempt to bypass policy.

## MSFS 2024 / SimConnect

- Detect simulator installation and running state.
- Detect supported SimConnect client/runtime and verify connectivity before enabling live traffic features.
- Do not overwrite simulator installation files or copy SDK components from another machine without validating license and version compatibility.
- Show a clear status if SimConnect is unavailable; keep offline/demo mode available where possible.

## Release packaging

- One signed x64 `ATCX-Setup.exe`.
- Self-contained desktop application where practical, with versioned data packages and integrity checks.
- Installer and application update channels use signed manifests/packages.
- Preserve user data across ordinary updates; provide explicit migration and backup.
- Installer must be tested under standard user (no admin), administrator, and restricted/public-PC accounts, including profile reset behavior.

## Current implementation status

This is a product/engineering specification only. The installer executable, privilege-detection bootstrapper, account profile isolation, cloud preference sync, credential storage, update/repair flow, code signing, and public-PC cleanup have not yet been implemented or tested. Do not advertise the one-file installer as available until release artifacts pass the above test matrix.

<p align="center">
  <img src="docs/images/banner.svg" alt="Oxide Patcher - Rust server assembly patching, verification, hooks, and repair" width="100%">
</p>

# Oxide Patcher

[Download the latest release](https://github.com/bmgjet/OxidePatcherNext/releases/latest) · [Changelog](CHANGELOG.md) · [Open the repository](https://github.com/bmgjet/OxidePatcherNext) · [Report an issue](https://github.com/bmgjet/OxidePatcherNext/issues)

Oxide Patcher is a standalone Windows desktop tool for inspecting, hooking, verifying, and patching Rust server assemblies. It is a rebuilt Avalonia edition of the Oxide Patcher, targeting .NET 11 and supporting both the legacy Unity server layout and Ferrite, with a clean, self-contained single-file executable.

The patcher is for server owners, plugin developers, and anyone who needs to understand why a Rust hook stopped working after a game update.

> **Important:** always stop the Rust server before patching. Patch a test server first, and keep a backup of the folder that contains the game DLLs: `RustDedicated_Data\Managed` for legacy Rust, or `bin` for Ferrite.

---

## What it does

| Feature | What it means for you |
| --- | --- |
| Open existing `.opj` projects | Reuse an Oxide project and point it at a local Rust server. |
| Create a new project | Start from a server folder and add assemblies manually. |
| Browse assemblies | Search types, methods, properties, and fields from the loaded DLLs. |
| Add hooks | Pick a target method, set a hook name, and generate the patch metadata. |
| Preview hooks | Inspect `IL Before`, `IL After`, `C# Before`, and `C# After`. |
| Find changed methods | Locate a method that moved or changed after a Rust update. |
| Verify projects | Detect hooks and modifiers whose targets no longer match. |
| Patch in place | Write patched DLLs directly into `RustDedicated_Data\Managed` (legacy) or `bin` (Ferrite). |
| Keep backups | Creates pristine `*_Original.dll` backups on the first patch. |
| Install runtime files | Adds missing Oxide runtime DLLs to the managed folder or Ferrite `oxide\.oxide` layout without overwriting existing ones. |
| Repair or flag hooks | Fix, disable, or flag broken hooks so the patch can continue safely. |
| Update Rust with SteamCMD | Download or validate the Rust dedicated server from inside the app. |
| Generate docs | Export a machine-readable documentation file from the project. |
| CLI and MCP modes | Automate verification, patching, and docs generation outside the UI. |

---

## Contents

- [Quick start](#quick-start)
- [Requirements](#requirements)
- [Download and install](#download-and-install)
- [Beginner glossary](#beginner-glossary)
- [The screen layout](#the-screen-layout)
- [Set up a Rust server](#set-up-a-rust-server)
- [Where the patcher writes](#where-the-patcher-writes)
- [Open an existing `.opj` project](#open-an-existing-opj-project)
- [Create a project from scratch](#create-a-project-from-scratch)
- [Add a hook](#add-a-hook)
- [Understand the hook editor](#understand-the-hook-editor)
- [Fix methods after a Rust update](#fix-methods-after-a-rust-update)
- [Verify, patch, install, and roll back](#verify-patch-install-and-roll-back)
- [Use dnSpy to inspect assemblies](#use-dnspy-to-inspect-assemblies)
- [Deploy patched files to a hosted server](#deploy-patched-files-to-a-hosted-server)
- [Troubleshooting](#troubleshooting)
- [Command line and automation](#command-line-and-automation)
- [Build from source](#build-from-source)
- [Repository layout](#repository-layout)
- [Credits and safety](#credits-and-safety)

---

## Quick start

This is the fast path when you already have a Rust server and an Oxide `.opj` project.

![Five-step Oxide Patcher workflow](docs/images/workflow.svg)

1. **Stop the Rust server.** Do not patch while it is running.
2. **Download and launch `OxidePatcher.exe`.** It is self-contained; no separate .NET runtime is required.
3. **Open your `.opj` project.** Use a recent project or `File > Open Project...`.
4. **Point the project at the server's assembly folder.** If the project has no valid target, choose the server root, `RustDedicated_Data`, or `Managed` for legacy Rust, or `bin` for Ferrite.
5. **Review Flagged Items.** Open `Project > Verify Project` to check every hook against the current DLLs.
6. **Repair any changed targets.** Use `Tools > Find Method...` and `Tools > Browse Assemblies...` to compare signatures. Create a new hook if a signature changed.
7. **Patch.** Run `Project > Patch`. The live DLLs are written in place and backups are created automatically.
8. **Start the server.** Watch the server console for DLL load or Oxide errors.

> If this is your first time, follow the longer walkthrough below instead of jumping straight to patch.

---

## Requirements

| Item | Notes |
| --- | --- |
| Windows | Windows 10 or Windows 11, x64. |
| Rust dedicated server | A local server install is easiest. A hosted server can be patched locally and uploaded. |
| Server layout | Legacy Rust uses `RustDedicated_Data\Managed`; Ferrite uses `bin` for game assemblies and `oxide\.oxide` for Oxide runtime files. |
| Project file | An existing `.opj`, or create a new project with `New project`. |
| Permissions | Write access to the server's assembly folder and, for Ferrite, the `oxide\.oxide` runtime folder. |
| Disk space | Allow several hundred MB for the patcher and working files, plus the normal Rust server footprint. |
| Optional | dnSpy or ILSpy for manual assembly inspection. |
| Optional | SteamCMD for installing or updating the server. The app can download SteamCMD for you. |

The release executable is built with `SelfContained=true` and `PublishSingleFile=true`. You do **not** need to install the .NET 11 runtime to run the release.

---

## Download and install

1. Go to the [latest release](https://github.com/bmgjet/OxidePatcherNext/releases/latest).
2. Download `OxidePatcher.exe`.
3. Put it in a normal folder, for example `C:\Tools\OxidePatcher\`.
4. Run `OxidePatcher.exe`.
5. If Windows SmartScreen appears, choose **More info** and then **Run anyway**.

The release is a single executable. There is no installer and no registry setup. Settings are stored per user in:

```text
%APPDATA%\OxidePatcherNext\settings.json
```

Recent projects and recent server folders are stored there. If the settings file is corrupted, the app falls back to defaults instead of refusing to start.

---

## Beginner glossary

| Term | Meaning |
| --- | --- |
| `.opj` | An Oxide project file. It is JSON and records the server target, assemblies, hooks, modifiers, and fields. |
| Managed folder | The folder containing the game's .NET assemblies: `RustDedicated_Data\Managed` for legacy Rust, or `bin` for Ferrite. |
| Assembly | A `.dll` or `.exe` that contains compiled .NET types and methods. |
| Type | A class or struct inside an assembly, such as `BasePlayer`. |
| Method | A function on a type, such as `Hurt`. |
| Signature | The method name plus its parameter types and return type. A changed signature means old hooks cannot target the method. |
| Hook | A patch point that injects a call into an existing method. Oxide plugins subscribe to hook names. |
| Modifier | A structured change to a type, method, field, or property. |
| Flagged | Marked as invalid or intentionally disabled. Flagged hooks are skipped by the patcher. |
| Verify | Compare the project against the current assemblies without writing any DLLs. |
| Patch | Rebuild the live DLLs from the pristine backups and apply all valid hooks and modifiers. |
| `*_Original.dll` | The pristine backup created by the patcher. It is used as the input for every later patch. |
| Oxide runtime | `Oxide.Core.dll`, `Oxide.Common.dll`, `Oxide.Ferrite.dll`, and related runtime assemblies. |

---

## The screen layout

### Startup window

![Oxide Patcher startup window](docs/images/startup.png)

The startup window gives you three ways to begin:

- **Open project** opens an existing `.opj` file.
- **New project** creates a new project and points it at a server folder.
- **Use server folder...** starts the new-project flow with that folder already selected.

Recent projects appear below. Select one and choose **Open selected**, or double-click it.

### Main window

![Oxide Patcher main window](docs/images/main-window.png)

The main window has four useful areas:

1. **Project search bar** filters hooks by name, type, signature, category, flag reason, and more.
2. **Project tree** shows the project, assemblies, hook categories, hooks, modifiers, and fields.
3. **Editor tabs** show the Welcome page, a hook editor, a modifier editor, or a field editor.
4. **Bottom panel** contains **Flagged Items** and **Patch Log**.

The status bar at the bottom tells you what just happened. The progress bar appears while an operation is running.

### Menus

| Menu | Items |
| --- | --- |
| File | Open Project..., Save, Save As..., Exit |
| Project | Change Server Folder..., Add Assembly..., New Hook..., Update Rust Server..., Verify Project, Generate Docs..., Patch |
| Tools | Browse Assemblies..., Search Hooks..., Find Method... |
| Help | About |

---

## Set up a Rust server

### Option A: Use an existing legacy Rust server

If you already have a legacy Rust dedicated server, stop it and locate the `Managed` folder:

```text
C:\RustServer\RustDedicated_Data\Managed
```

The patcher accepts any of these three selections and normalizes them:

- `C:\RustServer`
- `C:\RustServer\RustDedicated_Data`
- `C:\RustServer\RustDedicated_Data\Managed`

The folder must contain the assemblies you want to patch, normally `Assembly-CSharp.dll`.

### Option A2: Use an existing Ferrite server

Ferrite keeps game assemblies and the .NET runtime under `bin`, separate from the Oxide runtime folder. For a Ferrite installation rooted at `C:\FerriteServer`:

```text
C:\FerriteServer\bin                                  <- project target and patched DLLs
C:\FerriteServer\bin\win-x64\shared\Microsoft.NETCore.App\11.0.0
C:\FerriteServer\oxide\.oxide                         <- Oxide runtime DLLs
C:\FerriteServer\bin\Oxide.Rust.Bootstrap.dll         <- bootstrap
```

Select `C:\FerriteServer\bin` as the server folder, or point an existing Ferrite `.opj` project at it. The patcher detects the Ferrite layout from the parent server folder and installs missing runtime files into `oxide\.oxide`, with the bootstrap in `bin`. Use the server's normal installer or updater to refresh Ferrite itself; the built-in SteamCMD dialog is intended for the legacy `RustDedicated_Data\Managed` layout.

### Option B: Install legacy Rust with SteamCMD manually

A typical SteamCMD command is:

```text
steamcmd +force_install_dir C:\RustServer +login anonymous +app_update 258550 validate +quit
```

Use `validate` after an update if you need SteamCMD to restore missing or damaged server files.

### Option C: Update legacy Rust from inside the app

Open a project first, then choose `Project > Update Rust Server...`. The built-in updater targets the legacy SteamCMD layout; update Ferrite with its own installer or update flow.

![Update Rust Server dialog](docs/images/steamcmd.png)

The dialog lets you choose:

- **Server install folder** — where the dedicated server is installed.
- **Branch** — `public` for the default branch, or type any Steam beta branch such as `staging`, `aux01`, or a custom pre-release branch.
- **SteamCMD path** — the app searches common locations and can download SteamCMD when it is missing.
- **Switch the open project to the updated managed folder when finished** — updates the project to the new `Managed` folder automatically.

The app runs SteamCMD with the same update arguments shown in the dialog. Leave the branch as `public` unless you specifically need a beta branch; typed branch names are passed to SteamCMD with `-beta`.

### Before you patch

- Stop the Rust server completely.
- Keep a copy of the whole assembly folder (`Managed` or Ferrite `bin`) if this is your first patch.
- Do not patch a live server while players are connected.
- If you are using a hosted server, patch a local copy and upload the changed files while the hosted server is stopped.

---

## Where the patcher writes

![Rust server folder layout](docs/images/server-layout.svg)

There is no separate output folder. The patcher writes directly into the project's assembly folder:

| Layout | Project target | Patched DLLs and backups | Oxide runtime files |
| --- | --- | --- | --- |
| Legacy Rust | `RustDedicated_Data\Managed` | Same folder | Same folder |
| Ferrite | `bin` | Same folder | `oxide\.oxide`, plus `Oxide.Rust.Bootstrap.dll` in `bin` |

In both layouts, `Assembly-CSharp.dll` becomes the patched live assembly and `Assembly-CSharp_Original.dll` is the pristine backup. `Facepunch.*.dll`, `Rust.Clans.Local.dll`, and other assemblies are handled the same way when they are part of the project.

### The re-patch model

![In-place patch model](docs/images/patching-model.svg)

The first patch behaves like this:

1. The live DLL is copied to `<name>_Original.dll`.
2. The original is loaded.
3. Hooks and modifiers are applied.
4. The result is written back to the live DLL.

Later patches do not stack changes on top of previous output. They load the `_Original.dll` again and build a fresh patched DLL.

### Critical: stale backups after a server update

SteamCMD can replace the live DLLs while leaving old `_Original.dll` files behind. If the backup is stale, the patcher may rebuild from the wrong assembly.

After a Rust server update, before verifying or patching:

1. Stop the server.
2. Find the assembly folder (`Managed` or Ferrite `bin`).
3. Delete the stale `*_Original.dll` files.
4. Run `Project > Verify Project`.
5. Patch normally.

The patcher will recreate backups from the newly installed vanilla DLLs.

---

## Open an existing `.opj` project

1. Launch `OxidePatcher.exe`.
2. Select a recent project and choose **Open selected**, or choose `File > Open Project...`.
3. If the project target is missing or invalid, select the assembly folder when prompted: `Managed` for legacy Rust or `bin` for Ferrite.
4. Wait for the project tree to load.
5. Open `Project > Verify Project`.

A successful open looks like this:

- The project name appears at the top of the tree.
- The assembly or assemblies appear below it.
- Hooks are grouped by category with counts.
- The status bar shows the project path and the number of flagged items.
- The Patch Log records that the project was opened.

### If the project loads with no assemblies

The target folder is probably wrong or does not contain the expected DLLs.

1. Choose `Project > Change Server Folder...`.
2. Select the server root, `RustDedicated_Data`, `Managed` for legacy Rust, or `bin` for Ferrite.
3. Save the project.
4. Reopen or verify it.

`Change Server Folder...` normalizes the folder and writes the new target path back into the `.opj` file.

---

## Create a project from scratch

Use this when you do not have an existing `.opj` project.

1. Launch the patcher and choose **New project**.
2. Enter a project name.
3. Set **Server folder** to the assembly folder (`Managed` or Ferrite `bin`) or the server root.
4. Set **Project file** to the `.opj` path you want to create.
5. Choose **Create project**.
6. After the main window opens, choose `Project > Add Assembly...`.
7. Select `Assembly-CSharp.dll` from the assembly folder.
8. Add other assemblies only if you need to patch them, for example `Facepunch.Network.dll`, `Facepunch.Rcon.dll`, or `Rust.Clans.Local.dll`.
9. Save the project.

A new project starts with no hooks. Existing Rust projects already contain a large hook set, so an existing `.opj` is usually the easier starting point.

### Add an assembly that is outside the assembly folder

The app asks whether to copy the selected DLL into the project's assembly folder. Choose **Yes** if the assembly must live next to the other game assemblies. Choose **No** if you intentionally keep it elsewhere and understand that the project target must still be valid.

---

## Add a hook

Hooks are how Oxide exposes a method to plugins. Adding a hook records the target type, method signature, injection index, and hook settings in the project.

### Before adding a hook

Use one of these tools first:

- `Tools > Browse Assemblies...` to explore types and members.
- `Tools > Find Method...` to search for an exact method and signature.
- `Tools > Search Hooks...` to check whether the hook already exists.

### Add Hook walkthrough

1. Open a project with a valid server folder.
2. Choose `Project > New Hook...`.
3. Choose an assembly, or leave **All assemblies** selected.
4. Search for a method name or type name. For example, search `Hurt`.
5. Select the matching result. The dialog shows the target type and full signature.
6. Choose the **Hook type**. The default is usually `Simple`.
7. Set **Name** — the internal project name. Keep it unique.
8. Set **Oxide hook name** — the name plugins subscribe to, for example `OnBasePlayerHurt`.
9. Set **Category** and **Description** if useful.
10. Leave **Injection index** at `0` unless you intentionally need another insertion point.
11. Choose **Create Hook**.
12. Select the new hook in the tree, review its details, and choose **Save**.

![Add Hook dialog](docs/images/new-hook.png)

### Hook naming advice

- The internal **Name** must be unique inside the assembly.
- The **Oxide hook name** is what plugins use. Do not change it casually if plugins depend on it.
- Keep categories consistent so the tree stays readable.
- If a hook already exists for the method, edit that hook instead of creating a duplicate.
- Use `Simple` for a basic call hook. Use `Modify` only when you need instruction-level changes. Use `InitOxide` for runtime initialization hooks.

### Find a method

![Find Method dialog](docs/images/find-method.png)

`Tools > Find Method...` searches the loaded assemblies and reports method names, declaring types, and signatures. Use it to compare an old hook target with the current DLL.

### Browse assemblies

![Browse Assemblies dialog](docs/images/browse-assemblies.png)

`Tools > Browse Assemblies...` is the explorer view. Search for a type such as `BasePlayer`, then expand its methods, properties, and fields. This is useful when you know the class but not the exact method name.

### Search existing hooks

![Search Hooks dialog](docs/images/search-hooks.png)

`Tools > Search Hooks...` filters the project's existing hooks. It is the fastest way to check for duplicates, find a hook by signature, or locate a hook that needs editing.

### Flag or unflag hooks

- Right-click a hook or category for **Flag** and **Unflag** actions.
- Use **Flag all** / **Unflag all** on a category when you need to disable or re-enable a group.
- Flagged items are highlighted in the tree and listed under **Flagged Items**.
- The patcher skips flagged hooks.
- A manual flag needs a reason. The editor uses `Manually flagged.` if you leave the reason blank.

---

## Understand the hook editor

![Hook editor - Details tab](docs/images/hook-details.png)

The editor opens when you select a hook in the tree. The **Details** tab contains:

| Field | Purpose |
| --- | --- |
| Name | Internal project name. Must be unique. |
| Oxide hook name | The hook name plugins see. |
| Description | Human-readable notes. |
| Category | Tree grouping and search metadata. |
| Flag reason | Why the hook is marked invalid or disabled. |

The **Hook** tab contains:

![Hook editor - Hook tab](docs/images/hook-target.png)

| Field | Purpose |
| --- | --- |
| Target type | The class that owns the target method. Editable when the method still exists but the type path changed. |
| Signature | Read-only current hook signature. Use the **Find** button to search for and select a method; this updates the target type and signature. |
| Injection index | Where the call is inserted in the method. Indices are zero-based. |
| Return behavior | For `Simple` hooks: continue or return a value. |
| Argument behavior | For `Simple` hooks: how arguments are passed. |
| Argument string | Optional argument expression or name. |
| Remove count | For `Modify` hooks. |
| Argument override | For `Modify` hooks. |
| Instructions JSON | For `Modify` hooks. |
| Flagged | Manual switch in the action row below the editor. |

The target assembly is shown in the editor header.

Buttons:

- **Save** applies the field changes and updates the project.
- **Remove** deletes the hook from the project.

### Preview tabs

![C# After preview](docs/images/hook-csharp.png)

The editor also contains:

- **IL Before** — the target method's IL before patching. Line numbers start at `0`.
- **IL After** — the IL after the hook is applied. Line numbers start at `0`.
- **C# Before** — decompiled source before patching.
- **C# After** — decompiled source after patching.
- **Docs Placement** — documentation placement data for generated docs.

IL previews are built when you open an IL tab. C# source is decompiled only when you open a C# tab, so opening the hook or its IL does not wait for the decompiler.

The previews are generated on demand. The `C# After` tab highlights the injected `CallHook` line so you can confirm that the patch is being applied where you expect.

---

## Fix methods after a Rust update

Facepunch changes Rust assemblies regularly. A hook can fail because:

- The method was renamed.
- The parameter types changed.
- The return type changed.
- The method moved to another type.
- The whole method was removed.
- A property, field, or modifier target changed.

The project's **Flagged Items** tab is the starting point.

![Flagged Items after a Rust update](docs/images/flagged-items.png)

### Step 1: Update and stop the server

1. Stop the Rust server.
2. Update it with SteamCMD or `Project > Update Rust Server...`.
3. Delete stale `*_Original.dll` files.
4. Reopen the project and run `Project > Verify Project`.

### Step 2: Read the flag reason

Open the **Flagged Items** tab. Typical reasons include:

- `Referenced method has changed.`
- `Altered modifier.`
- `Target field is no longer valid.`
- `Base hook was removed.`
- `Manually flagged.`

A flagged hook will not be applied during the patch.

### Step 3: Compare the old and new target

Use one or both of these tools:

- `Tools > Find Method...` — search the method name and inspect the current signature.
- `Tools > Browse Assemblies...` — search the type and inspect all members.

Compare these parts:

- Declaring type
- Method name
- Parameter types
- Return type
- Whether the method still exists at all

### Step 4A: The method moved or its signature changed

The **Signature** field is read-only, but the **Find** button opens **Find Method** and updates both **Target type** and **Signature** when you select a method.

1. Open the hook and switch to the **Hook** tab.
2. Choose the **Find** button next to **Signature**.
3. Search for the method and select the current result.
4. Choose **Save**.
5. Run `Project > Verify Project`.

The picker is limited to the hook's target assembly. If the method moved to another assembly, create a replacement hook in that assembly instead.

### Step 4B: The hook behavior changed

If the signature changed significantly or the method now behaves differently, create a replacement hook so the old metadata stays clear.

1. Record the old hook settings: Oxide hook name, category, description, injection index, return/argument settings, and any `Modify` instructions.
2. Rename the old hook to something clearly retired, or flag it. Flagged hooks are skipped by the patcher.
3. Choose `Project > New Hook...`.
4. Search for the method again and select the current result.
5. Use the same **Oxide hook name** so plugins still subscribe to the same hook.
6. Give the new hook a unique internal **Name**, for example `OnBasePlayerHurt (current)`.
7. Copy the relevant settings from the old hook.
8. Create and save the new hook.
9. Remove the retired hook, or leave it flagged as documentation.
10. Run `Project > Verify Project`.

> If you rename a hook in the editor, dependent hooks that use it as their base hook are re-pointed automatically. If you remove a base hook, dependent hooks are flagged with a clear reason.

### Step 4C: The method is gone

If the method no longer exists:

- Move the hook to the replacement method if one exists.
- Remove the hook if the feature no longer exists.
- Flag the hook if you want to keep the metadata for reference but skip patching it.

### Step 5: Verify a clean project

The goal is a verification result with no changed hooks:

```text
Verification: no changes detected.
```

![Verify Project result](docs/images/verify-project.png)

Only patch after verification is clean, or after you understand and accept the remaining flags.

---

## Verify, patch, install, and roll back

### Verify Project

`Project > Verify Project` checks the project against the loaded assemblies. It:

- Re-reads the current assemblies.
- Checks hooks, base hooks, modifiers, properties, and fields.
- Writes flag reasons for invalid targets.
- Does **not** modify the target DLLs.

Verification may save the `.opj` when it finds changes, because the new flag state belongs in the project. Use a test copy of the project if you do not want the original changed.

### Patch

`Project > Patch` performs the real write:

1. Ensures missing Oxide runtime files are present.
2. Copies live DLLs to `*_Original.dll` if a backup does not already exist.
3. Applies valid fields and modifiers.
4. Applies valid hooks.
5. Skips flagged hooks.
6. Writes each patched assembly back to the live `.dll`.
7. Updates the project and the Patch Log.

![Successful patch log](docs/images/patch-log.png)

A successful run ends with:

```text
Patching completed successfully.
```

An actual log excerpt looks like this:

```text
Loading assembly Assembly-CSharp.dll
Applied hook IOnBasePlayerHurt to BasePlayer::Hurt
Applied hook IOnEntityTakeDamage to BaseCombatEntity::OnAttacked
Saving assembly Assembly-CSharp.dll
Loading assembly Facepunch.Console.dll
Applied hook IOnServerCommand to ConsoleSystem::Internal
Saving assembly Facepunch.Console.dll
Finished patching.
```

If a hook fails, the log reports it and the hook is flagged for the next run.

### Install on a local server

Patching **is** the install step. The files are already in the target assembly folder.

1. Stop the server.
2. Patch.
3. Start the server with its normal start script.
4. Watch the console for DLL load errors.
5. Join with a test client before opening the server to players.

### Roll back

Stop the server before changing any DLLs.

**Safest rollback for legacy Rust:** run SteamCMD with `validate` for app `258550`. This restores missing or damaged server files. Then delete the stale `*_Original.dll` backups so the next patch starts clean. For Ferrite, reinstall or update the server with its normal installer, or restore the pre-patch `bin` and `oxide\.oxide` folders.

**Manual rollback:** for each patched assembly:

1. Copy `Assembly-CSharp_Original.dll` to a safe name, then copy it over `Assembly-CSharp.dll`.
2. Repeat for other patched assemblies.
3. Keep the backup until the server starts correctly.
4. Delete stale backups after a server update.

If the whole server fails to start, restore the complete assembly folder from your pre-patch backup (`Managed` or Ferrite `bin`), along with the Ferrite `oxide\.oxide` runtime folder.

---

## Use dnSpy to inspect assemblies

dnSpy is a .NET debugger and assembly editor. This guide uses it only for **read-only inspection**. ILSpy and dotPeek are also suitable.

### What dnSpy is useful for

- Confirming a method signature.
- Seeing parameter names and types.
- Inspecting a method body before writing a hook.
- Finding where a type or method moved after a Rust update.
- Checking whether a method is virtual, static, generic, or compiler-generated.

### Safe dnSpy workflow

1. Stop the Rust server.
2. Open dnSpy.
3. Use `File > Open` and select either `Assembly-CSharp.dll` or a copy of `Assembly-CSharp_Original.dll`.
4. Expand the assembly in the tree.
5. Use the search function to find a type such as `BasePlayer` or a method such as `Hurt`.
6. Open the method and inspect:
   - Declaring type
   - Method name
   - Parameter types
   - Return type
   - IL body
7. Compare the signature with the hook editor and `Tools > Find Method...`.
8. Close dnSpy without saving changes.

### Rules for dnSpy

- Do not save or rebuild the DLL from dnSpy unless you know exactly what you are doing.
- Do not patch a live DLL while Rust is running.
- If you need a scratch copy, copy the DLL somewhere else and inspect that.
- Use dnSpy to learn the target, then record the hook change in the project so the patcher can reproduce it.

### A practical repair example

A flagged hook reports `Referenced method has changed.`

1. In dnSpy, search for the old method name.
2. Find the new location and read the full signature.
3. In Oxide Patcher, open `Tools > Find Method...` and search the same name.
4. Compare the current signature with the old hook's **Signature** field.
5. Use the hook editor's **Find** button to select the current method; this updates the target type and signature.
6. Save and run `Project > Verify Project`.
7. If the hook behavior changed too, create a replacement hook using the current method and copy the old hook's Oxide name and settings.
8. Verify, patch, and test.

---

## Deploy patched files to a hosted server

The patcher works on files, not on a remote host. For a hosted Rust server:

1. Download or copy the server's assembly folder to your PC: `RustDedicated_Data\Managed` for legacy Rust, or `bin` for Ferrite.
2. Patch the local copy.
3. Stop the hosted server.
4. Upload the changed files back to the host:
   - The patched live DLLs.
   - Any newly installed `Oxide.*.dll` runtime files, including `oxide\.oxide` and `Oxide.Rust.Bootstrap.dll` for Ferrite.
   - The `*_Original.dll` backups if you want to keep the same re-patch history on the host.
5. Start the hosted server and check the console.

If your host gives you only FTP/SFTP access, upload the changed DLLs one at a time and make sure each transfer finishes before starting the server. Do not upload while the server is running.

When uploading documentation or builds to GitHub:

- Commit source, `README.md`, and `docs/images/`.
- Do not commit `bin/`, `obj/`, `publish/`, `log.txt`, or game DLLs.
- Do not upload licensed Rust server assemblies to a public repository.

---

## Troubleshooting

| Symptom | Likely cause | Fix |
| --- | --- | --- |
| The app opens but no project tree appears | The `.opj` target folder is wrong or the DLLs are missing. | Use `Project > Change Server Folder...` and pick the server root or assembly folder (`Managed` or Ferrite `bin`). |
| "Project loaded, but its server folder is missing" | The target path no longer exists. | Re-point the project or restore the server folder. |
| "No matching methods were found" in Add Hook | Wrong assembly filter, project not loaded, or method name changed. | Choose **All assemblies**, search the type name, and confirm the project loaded. |
| Hook is flagged with "Referenced method has changed." | A Rust update changed the signature or moved the method. | Use Find Method/Browse Assemblies and create a replacement hook if needed. |
| Patch says success but the old behavior is still present | Stale `*_Original.dll` backup or old server process still running. | Stop the server, delete stale backups, verify, patch, and restart. |
| Server fails to start after patching | Bad hook, mismatched runtime, or missing dependency. | Restore backups, validate with SteamCMD, then re-patch with flagged hooks disabled. |
| Plugins do not see the hook | The plugin expects a different Oxide hook name. | Check the hook's **Oxide hook name** and the plugin's subscription name. |
| Runtime DLLs are missing | The server has no Oxide runtime files. | Patch once; missing files are installed into `Managed` or Ferrite `oxide\.oxide`, with the bootstrap in Ferrite `bin`. |
| Existing Oxide DLLs are outdated | The patcher intentionally does not overwrite existing runtime files. | Update or replace the runtime DLLs manually, then verify and patch. |
| "Failed to apply hook ... invalid injection index" | The injection point does not exist in the current method. | Set a valid index, or use `0` for a normal call hook. |
| Verify keeps showing stale flags | The project still contains old flags or retired hooks. | Unflag valid items, remove replaced hooks, and verify again. |
| SteamCMD update fails | Server is running, path is wrong, SteamCMD is missing, or the disk is full. | Stop the server, check the install folder, run SteamCMD manually with `validate`. |
| A DLL is locked | Rust, antivirus, or dnSpy has the file open. | Stop the server and close any tool that has the DLL open. |
| Windows SmartScreen blocks the exe | The release is a downloaded single-file executable. | Choose **More info** and **Run anyway** only if you downloaded it from this repository's release page. |

### If you are unsure

1. Do not patch the live server.
2. Copy the server's assembly folder (`Managed` or Ferrite `bin`) to a test directory.
3. Point a copy of the `.opj` project at the test folder.
4. Patch the test folder first.
5. Start a test server and confirm it loads before touching production.

---

## Command line and automation

The same executable can run without the UI.

| Flag | Purpose |
| --- | --- |
| `-c`, `--cli`, `--headless` | Run in CLI mode. |
| `.opj` path | Project file to load. Defaults to `Rust.opj` in the current directory. |
| `-p <folder>` | Override the project's target assembly folder. |
| `-verify` | Verify the project before patching. |
| `-skip` | Skip the patch step. Useful with `-verify` or `-docs`. |
| `-unflag` | Clear all flags and save the project before continuing. |
| `-docs <file>` | Generate a documentation data file. |
| `--mcp` | Start the MCP server on stdin/stdout. |

### CLI examples

```bat
OxidePatcher.exe -c -verify "C:\RustServer\Rust.opj"
OxidePatcher.exe -c "C:\RustServer\Rust.opj"
OxidePatcher.exe -c -p "C:\RustServer\RustDedicated_Data\Managed" "C:\RustServer\Rust.opj"
OxidePatcher.exe -c -p "C:\FerriteServer\bin" "C:\FerriteServer\Rust.opj"
OxidePatcher.exe -c -skip -docs "C:\RustServer\docs-data.json" "C:\RustServer\Rust.opj"
```

The CLI prints verification and patch messages to the console. It returns `0` on success and `1` on an option, path, or patch error.

### MCP mode

For automation clients, `OxidePatcher.exe --mcp` starts a JSON-RPC MCP server. It exposes tools for opening projects, listing hooks and modifiers, inspecting methods, flagging items, verifying, patching, and generating docs. MCP mode is optional and is not needed for normal manual use.

---

## Build from source

### Requirements

- Windows x64
- .NET 11 SDK
- Git

`global.json` pins SDK `11.0.100` with `rollForward: latestFeature`. Run `dotnet --version` from the repository root to confirm the SDK selected for the build.

### Build

```bat
git clone https://github.com/bmgjet/OxidePatcherNext.git
cd OxidePatcherNext
dotnet build .\OxidePatcherNext.slnx -c Release
```

### Publish a single-file executable

```bat
dotnet publish .\src\Oxide.Patcher.Next.csproj -c Release -r win-x64 --self-contained true -o .\publish
```

The output is:

```text
publish\OxidePatcher.exe
```

If a previous publish folder is locked, publish to a clean temporary folder and copy `OxidePatcher.exe` into `publish` afterward. This avoids `GenerateBundle` errors caused by stale single-file bundler state.

The project uses:

- Avalonia 11
- AvaloniaEdit and TextMate syntax highlighting
- Mono.Cecil for assembly reading and writing
- ICSharpCode.Decompiler for C# previews
- Newtonsoft.Json for project and settings files

---

## Repository layout

| Path | Contents |
| --- | --- |
| `src/` | Application source. |
| `src/App.axaml` | Theme, styles, and shared resources. |
| `src/MainWindow.axaml` and `src/MainWindow.axaml.cs` | Main UI, project tree, hook editor, verify/patch flows. |
| `src/Common/` | Assembly loading, runtime installation, decompiler helpers, and shared utilities. |
| `src/OpjData/` | Project model, hook types, modifiers, fields, and signatures. |
| `src/Patching/` | Patch engine, IL weaver, Oxide definitions, and backup behavior. |
| `src/Engine/` | Patcher context shared by the UI, CLI, and patch engine. |
| `src/Docs/` | Documentation data generation. |
| `src/Deobfuscation/` | Deobfuscation helpers used while inspecting assemblies. |
| `src/Ui/` | Startup, new project, add hook, find method, browse assemblies, search hooks, SteamCMD, and dialogs. |
| `src/Cli/` | Headless command-line runner. |
| `src/Mcp/` | Optional MCP server. |
| `src/Assets/` | Embedded Oxide runtime DLLs and application icon. |
| `docs/images/` | README screenshots and diagrams. |
| `global.json` | Pins the .NET 11 SDK family used by the build. |
| `README.md` | This guide. |

---

## Credits and safety

- Original Oxide Patcher project: OxideMod and contributors.
- This standalone Avalonia edition: `bmgjet` and contributors.
- Ferrite server support: OxideMod, Ferrite contributors, and the Oxide Patcher Next contributors.
- Built with Avalonia, Mono.Cecil, ICSharpCode.Decompiler, TextMateSharp, and Newtonsoft.Json.

### Safety rules

- Stop the server before patching.
- Test on a copy first.
- Keep a full backup of the assembly folder (`Managed` or Ferrite `bin`) before the first patch, plus Ferrite `oxide\.oxide`.
- Delete stale `*_Original.dll` files after a Rust update.
- Do not upload game assemblies or patched DLLs to a public repository.
- Only run releases downloaded from the official GitHub release page.

Oxide Patcher is not affiliated with Facepunch Studios or the Rust team. Rust server files are subject to their own licenses and terms.

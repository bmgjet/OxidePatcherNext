# Changelog

All notable changes to Oxide Patcher Next are documented in this file.

## 1.0.2.0 - 2026-12-05

### Added

- C# to IL editor via the hook editor's **Create IL from C#...** button, with editable C# source, generated IL preview, JSON copy, and direct reuse of compiled instructions.
- Support for compiling C# against private and internal target members, including private fields, methods, and types.
- Embedded `Oxide.Core.dll` reference so generated IL can call `Oxide.Core.Interface.CallHook` without a separate runtime reference.
- `foreach` rewriting for arrays, strings, `List<T>`, `IList<T>`, and `IReadOnlyList<T>`, allowing more decompiled method bodies to compile.
- `File > Github OPJ...` to download and open `Oxide.Rust/resources/Rust.opj` from any OxideMod/Oxide.Rust branch, including `ferrite`.
- `Tools > Raw Editor...` for direct project JSON editing, with search, validation, and Go to Line.
- Go to Line box and button in the raw project editor; validation errors are reported with their line number.
- Double-clicking a raw-editor validation message jumps to the reported error line.
- Disk activity meter in the SteamCMD updater.

### Changed

- The Rust Server updater now uses an editable branch combo box with `public`, `staging`, and `new-engine` options while still accepting custom Steam beta branch names.
- The hook/project tree expands and collapses nodes on a single click; the chevron remains available for normal tree toggling.
- Improved C# to IL status and help text, including guidance for unsupported constructs such as `switch` and `try/catch`.
- Removed the network transfer counter from the SteamCMD updater, leaving disk activity only.
- Bumped the application version to `1.0.2.0`.

### Fixed

- Fixed C# to IL compilation failing on private members such as `lastFetchedEfficiency`, `CanBeRecycled`, and `scrapRemainder`.
- Fixed missing `Oxide.Core` references during C# to IL compilation.
- Fixed original-body compilation failing on unsupported `foreach` exception-handler shapes.
- Fixed raw JSON editor navigation for long project files and validation errors.

## 1.0.1.0 - 2026-12-04

### Added

- Ferrite server support, including `bin` assemblies, `oxide\.oxide` runtime files, and `Oxide.Rust.Bootstrap.dll`.
- Split hook editor tabs, a Find method button, zero-based IL line numbers, and lazy C# previews.
- Beginner guide, refreshed screenshots, and updated documentation.

### Changed

- Upgraded the application and self-contained release build to .NET 11.

# MangoNotepad — Development Status Report
**Developer:** NaroTech Studio  
**Product:** MangoNotepad (Native Windows 11 Notepad Application)  
**Target Platform:** Windows 11 (x64, .NET 10, WinUI 3, Windows App SDK 2.7.2)  
**Version:** 1.0.0

---

## Verified Environment
- **OS:** Microsoft Windows 11 Pro (Build 26300, 64-bit)
- **.NET SDK:** 10.0.405 (`X:\NaroLibSpace\dotnet`)
- **VS Build Tools:** 2022 v17.14.45 (`X:\NaroLibSpace\VSBuildTools`)
- **Windows SDK:** 10.0.26100.0 (`makeappx.exe`, `makepri.exe`, `signtool.exe`)
- **NuGet Cache:** `X:\NaroLibSpace\nuget`

## Implementation Progress

| Phase | Area | Status | Notes |
|---|---|---|---|
| 1 | Environment & NaroSpace API Discovery | Completed | Verified live Identity API & OAuth/OIDC endpoints; documented missing cloud backup REST API |
| 2 | Solution, Core Models, Formats & Assets | Completed | `MangoNotepad.Core`, 21 PNG assets + multi-res `MangoNotepad.ico` generated from `Logo\Logo.png` |
| 3 | WinUI 3 Shell, Mica, Tabs & Shortcuts | Completed | Native `MicaBackdrop` (`BaseAlt`), integrated `TabView`, compact `MenuBar`, full Notepad shortcuts + `Help → Keyboard shortcuts` |
| 4 | Plain Text & Rich `.mnote` Editors | Completed | Pure `.txt` editor (encodings, line endings, line numbers, find/replace, go-to-line) + native WinUI 3 `.mnote` block editor (RTF formatting, headings, lists, checklists, editable tables, embedded/pasted/resizable images) |
| 5 | SQLite Storage, Auto-Save & Recovery | Completed | WAL SQLite (`mangonotepad.db`), integrity check, recent/pinned, search, soft delete/restore, tab sessions, closed-tab stack, crash recovery snapshots |
| 6 | NaroSpace Auth & Backup Engine | Completed | Real password/OTP auth, `/auth/me`, `/auth/logout`, PasswordVault/DPAPI vault, honest `LocalOnlyApiUnavailable` status, working `.mnbak` snapshot backup & restore |
| 7 | Settings, Printing & Polish | Completed | Windows 11 Notepad-style Settings view, native Windows `PrintManager` printing, Light/Dark/System themes |
| 8 | Installer MSIX & Portable Packaging | Completed | `Release\Installer\MangoNotepad-Setup.msix` (69.39 MB, dev-signed) & `Release\Portable\MangoNotepad-Portable.zip` (67.44 MB, self-contained) |
| 9 | Testing, Verification & Release Docs | Completed | 14/14 xUnit tests passed; Portable extract/open/restore verified live; bug found & fixed; all 6 docs written under `Release\Documentation\` |

## Known Limitations (Transparently Documented)
1. **NaroSpace Cloud Document Backup Endpoint:** `narospace-identity-api` does not yet deploy document/file backup routes (e.g. `/api/v1/backup/*`). MangoNotepad integrates real NaroSpace authentication and provides working `.mnbak` local snapshots without fabricating cloud uploads. See `Release\Documentation\API-Integration.md`.
2. **MSIX Code Signing:** `MangoNotepad-Setup.msix` is signed with a self-signed development certificate (`CN=NaroTech Studio`, public `.cer` exported beside it) for testing. Production distribution requires signing with a trusted CA certificate or Microsoft Store submission.
3. **Interactive UI & Clean-VM Tests:** Listed explicitly in `Release\Documentation\Testing-Report.md` §5.
4. **NuGet Advisory Warning:** `Microsoft.Data.Sqlite` 10.0.0 transitively references `SQLitePCLRaw.lib.e_sqlite3` 2.1.11 (`NU1903` advisory `GHSA-2m69-gcr7-jv3q`). Updating when upstream ships a patched bundle is recommended.
5. **MVVMTK0045 Compiler Warnings:** Observable fields in `DocumentTabViewModel.cs` work properly under JIT/self-contained deployment; migrating to C# `partial` properties is only needed if Native AOT is enabled later.

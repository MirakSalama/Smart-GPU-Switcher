# Smart GPU Switcher — Project Overview & Roadmap

## Windows desktop app

Run **Smart GPU Switcher.exe** on Windows 11. It runs under your normal user account and uses the Windows .NET Framework. It discovers desktop installations and Steam libraries, groups executable files by install folder, and reads existing artwork from local caches. Use **Add folder** for a portable app or an installation that discovery missed.

- Select a title in **Grid** or **List**. Choose a GPU for **Entire group**, or change an individual executable. **Undo** restores the previous GPU edit. Relaunch the affected app to use the new preference.
- **Play** opens the selected game and **Run** opens the selected app. Steam installations use Steam. If several executables could be the main program, choose one from the menu.
- **Refresh** rediscovers installations and rechecks their categories. A verified Steam product type takes priority over the folder name. The app caches these types for offline use.
- Startup and **Refresh** also fetch missing game heroes. The inspector uses the hero and the grid keeps its landscape banner when available. Open **Artwork** on the selected title to fetch again, supply a Steam app ID or store link, or choose a local landscape image. A local choice survives automatic refresh. The dedicated artwork cache is limited to 32 MB.
- **Add folder** accepts an installation folder or a Games library. You can paste its path into the Windows picker. When indexing finishes, the app selects an imported title and reveals it in the catalog.
- **Remove title** and the trash button beside an executable open a review of the affected paths. **Cancel** is the default. Confirming clears the current user's GPU preference and removes those paths from the catalog. Installed files and other Windows graphics settings are preserved.
- **Check broken entries** reviews missing executables on available fixed drives. The app rechecks each path after you approve removal. It skips unavailable locations. Add an install folder again to restore its hidden catalog entries.
- The app saves its theme, view, exclusions and startup index under **SmartGPUSwitcher** in the current user's local application data folder. Artwork is read in place.

The native source is in **Native**. Run `.\Build.ps1 -Test` to compile, run the isolated checks, and produce the executable. The notes below describe the earlier PowerShell version in **SGPUS.ps1**.

## 📌 Project Summary
**Smart GPU Switcher** is a GUI-based utility designed to streamline per-application and directory-wide GPU routing policies (Integrated iGPU vs. Dedicated dGPU) in Windows via `UserGpuPreferences`. It includes auto-categorization for games and apps, isolated rule inheritance, and dual view modes (DataGrid vs. Cards Layout).

---

## 🛠 Tech Stack & Dependencies
* **Language / Engine:** PowerShell 5.1+ / WPF (Windows Presentation Foundation)
* **UI Framework:** Native XAML (`PresentationFramework`, `PresentationCore`, `WindowsBase`)
* **Interoperability:** Win32 API (`shell32.dll`, `gdi32.dll`) via embedded C# type definitions for native EXE icon extraction
* **Storage / Registry:** `HKCU\Software\Microsoft\DirectX\UserGpuPreferences` & `HKLM\SOFTWARE\Microsoft\DirectX\UserGpuPreferences`

---

## 🎨 Implemented Features (Current State)

### UI & Styling Updates
- [x] **Dark Modern Design System:** Slate dark palette (`#0F172A`, `#1E293B`) with rounded controls and border cards.
- [x] **Visual Status Badges:** Color-coded status pills indicating GPU allocation:
  - 🟢 **Green (`#10B981`):** Power Saving (iGPU)
  - 🔵 **Blue (`#3B82F6`):** High Performance (dGPU)
  - 🩶 **Slate (`#64748B`):** Auto (Default)
- [x] **Dual Display Modes:** Toggle button to switch between structured **List View** (DataGrid) and visual **Grid View** (Icon Cards).
- [x] **Dynamic Categorization:** Automatic detection of games vs. desktop software based on executable paths and folder names.
- [x] **Dark ComboBox Theme:** Custom `ModernComboBox` control template + `ComboBoxItem` container styles for full dark-mode parity in the drop-down.
- [x] **Search / Filter Bar:** Real-time text search filtering across datagrids and icon cards (by name, executable, or path).
- [x] **Input Placeholders:** Watermark hints inside the path and search fields.

### Core Mechanics
- [x] High-resolution icon extraction per executable using GDI/Win32 interop (now with `DestroyIcon` cleanup, per-session caching, and a throttled async `DispatcherTimer` loader so the UI never freezes).
- [x] Batch removal of registry rules (now multi-hive aware: deletes from `HKCU` **and** `HKLM`, with confirmation prompt and per-entry error reporting).
- [x] Rule isolation checkbox (`CustomOverride=1`) to prevent directory inheritance overriding specific EXEs.
- [x] Logging engine writing events to `SmartGPUSwitcher.log` (auto-rotates above 512 KB).
- [x] **STA Self-Relauunch Guard:** WPF requires an STA apartment; the script relaunches itself with `-STA` when started from an MTA console.
- [x] **Right-Click Context Menu:** Per-row quick actions — set GPU mode, toggle isolation, remove rule.
- [x] **Game-Root Naming:** EXEs buried in `x64`/`Retail`/`Binaries`/`host64`-style subfolders auto-fall back to the game's root folder name for display.
- [x] **Group Highlighting:** All entries sharing the same game root (e.g. `D:\Games\Alien Isolation\...`) share one background color; isolated (`CustomOverride`) entries get a neutral slate instead.
- [x] **Game-Root Inheritance:** Setting a GPU mode propagates to every non-isolated entry under the same game root (not just same-directory siblings).
- [x] **Bulk Apply:** Select multiple rows and assign a single GPU mode to all of them at once.
- [x] **Drag & Drop:** Drop `.exe` or `.lnk` shortcuts onto the window to auto-populate the path field (shortcuts are resolved to their targets).
- [x] **Export / Import Profiles:** Save all rules to a JSON profile and re-import them (writes to `HKCU`).
- [x] **Input Validation:** Save blocks on non-existent paths and surfaces registry write failures via UI notifications (no admin escalation silently required for `HKCU`).

---

## 🚀 Known Issues & Next Steps (To Fix Later)

### 🐛 Known Issues & Refinements Needed
1. ~~**ComboBox Visual Formatting:**~~ **Fixed** — dedicated `ModernComboBox` template + `ComboBoxItem` item-container styling now provides consistent dark theme parity.
2. **Directory Synchronization Logic:** Non-isolated saves propagate to all entries sharing the same **game root** in-session; remaining gap is to rely on **folder-level registry rules** so brand-new EXEs inside a managed directory inherit automatically without re-saving.
3. ~~**Registry Exception Handling:**~~ **Fixed** — registry writes are wrapped in try/catch with explicit UI notifications (toast/messagebox), non-existent paths are rejected, and multi-hive delete includes per-entry error reporting.

### 🔮 Planned Features
- [ ] **Live Process Awareness / Tray Icon:** Watch running processes and (optionally) force-apply a rule as a game/process launches; background tray agent.
- [ ] **Per-Process GPU Meter:** Display which GPU a running process is actually using (e.g., via DXGI/diagnostic counters), alongside the configured rule.
- [ ] **Steam Library Integration:** Auto-detect installed titles + real game names (from `libraryfolders.vdf` / manifest IDs) instead of folder names.
- [ ] **Folder-Rule Authoring:** First-class UI for creating directory-wide inheritance rules (registry value name = folder path).

---

## 📁 Project Structure

```text
SmartGPUSwitcher/
│
├── SGPUS.ps1                  # Main application script (WPF XAML + Logic)
├── SmartGPUSwitcher.log       # Runtime log output
└── Smart GPU Switcher.md      # Roadmap & documentation

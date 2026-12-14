# Smart GPU Switcher 1.0.1 verification

## Rerun

Run `.\Build.ps1 -Test` in PowerShell on Windows 11 with .NET Framework 4.8. The build compiles each suite with the production sources. The catalog fixture embeds the project's Switcher.ico resource. The tests create their own files and registry keys, and the window suite uses a private desktop.

For live network coverage, set `SMARTGPU_NETWORK_ICON_EXE` in the current PowerShell session to a semicolon-separated list of full executable paths before running the build. Use a reachable executable with an embedded icon first. Include a UNC path on a mapped share and a previously cached offline path to check both. The window test reads these icons and updates the normal local icon cache. It never launches the sample programs.

## Observed results

| Check | Expected result | Windows run |
| --- | --- | --- |
| Store | Grouped changes, undo, review, exclusions and rollback work in isolation | Passed |
| Catalog | Extract a frozen icon from the fixture, recognize offline paths case-insensitively, isolate same-named files and tolerate a corrupt PNG | Passed |
| Live network | Extract and cache an icon from a mapped executable | Passed |
| Artwork | Verify matching, forced sources, local overrides and offline banners | Passed |
| Window | Verify folder import, launch fixture, preferences, filters, view changes and removal confirmation | Passed |
| Network views | Show a visible, non-generic icon for each sample in both templates | Passed for six titles, three live and three cached |

The live run included a mapped drive and its UNC share. Three absent installations used matching previously saved icons. A first encounter with an unavailable executable still requires reconnecting the share or restoring the file before the app can extract its icon. A disconnect during an active read and an unmapped, manually added UNC share were not exercised.

# Smart GPU Switcher

[Personal website](https://miraksalama.github.io/) · [Project page](https://miraksalama.github.io/smart-gpu-switcher/)

[![CI on main](https://github.com/MirakSalama/Smart-GPU-Switcher/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/MirakSalama/Smart-GPU-Switcher/actions/workflows/ci.yml?query=branch%3Amain)

Choose the Windows GPU preference for an entire game or app, or change just one executable inside its install folder.

## Download

Download **Smart-GPU-Switcher-v1.0.1.zip** from [the latest release](https://github.com/MirakSalama/Smart-GPU-Switcher/releases/latest), extract it, and open **Smart GPU Switcher.exe**. The app uses Windows 11 and .NET Framework 4.8. It runs under your Windows account.

## Using the catalog

- Choose **Games** or **Apps** and switch between the grid and list. Select a title to see its executable files.
- Set the GPU for the entire group or for individual executables. Relaunch the affected game or app to apply the preference.
- Use **Add folder** for portable installations. **Refresh** checks categories and fetches missing game artwork. Use **Artwork** to choose a local image or enter a Steam app ID.
- Connect your mapped drive or add a shared folder to load executable icons. Once loaded, network icons stay available offline. Use **Refresh** after reconnecting a drive.
- **Play** and **Run** launch the selected title. **Check broken entries** lets you review missing executables before removing their preferences.

## Build and test

On Windows, run `.\Build.ps1 -Test` from PowerShell to compile the native WPF app and run the storage, catalog, artwork and window checks. The executable is written beside the script.

Earlier builds are available as ZIPs on the [releases page](https://github.com/MirakSalama/Smart-GPU-Switcher/releases). The [release archive](RELEASES.md) lists the original payload checksums. The earlier PowerShell edition is preserved in SGPUS.ps1.

## License

The original software by Karim Salama is available under the [MIT license](LICENSE). Game artwork retrieved from Steam or supplied by a user remains subject to the terms of its respective owners.

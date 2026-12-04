# Developing the launcher

Details moved out of the README: how each part works, what each folder holds, how to build and test.

## How the launcher works

The window is laid out like a game library (Playnite, Steam): a sidebar (`launcher/SideNav.cs`) with the library by
console and each one's count, the tools (recompilers, game folders, controllers, log) and at the bottom **Menu**, which
holds every menu of the old menu bar (their shortcuts work without opening it); a header with the shown console, the
search, list or grid, rescan and Open ISO; the library as a list or a grid of covers; the selected game at the right,
its cover over a blurred copy of itself, with one big button that plays, installs or stops; the log at the bottom and a
status bar.

- **Game folders** (File > Add game folders, or drop a folder on the window): the launcher searches them and their
  subfolders for `.iso` images and extracted disc folders and recognises each game from the disc; a found disc is used
  by INSTALL without asking. Results are cached (`%LOCALAPPDATA%\port-launcher`), so a rescan (F5) only reads new or
  changed images. Each disc shows up in the library as the scan recognises it (`DiscScanner.Scan` reports it through
  `onFound`; the window redraws a few times a second with `DiscScanner.Merge`, which keeps the discs of the scan before
  until the new one reaches them). Discs without a profile show up too: their button is **Recompile**, which builds
  them with the recompiler's generic path and starts at once, without a question.
- **Covers**: your own picture (Game > Choose cover), `games/<game>/cover.png|jpg`, the disc's icon (PSP `ICON0.PNG`), or,
  when View > Download covers is on, a picture by disc serial from the recompiler's `cover_url` (`{serial}` = `SLUS-12345`;
  PS2 default: the xlenore/ps2-covers collection, as PCSX2 uses; Xbox 360: the Xbox Marketplace box art by title id;
  original Xbox: MobCat's original-xbox-game-list, whose scans of the whole case are cut to the front). Without one, a
  tile is drawn from the name. A folder with a `MicrosoftGame.config` counts as an Xbox Series dump only with a real
  title id (not the `FFFFFFFF` of sample projects such as SDL's GDK tests) and the executable it names.
- **Updates** (Updates menu): channel *Stable* (the newest release) or *Nightly* (the build of the newest commit, kept by
  CI in the `nightly` pre-release); check on start, update the launcher automatically, and optionally update the
  recompiler (git pull for a clone, the source ZIP otherwise; stable follows its newest release when it has one).

- **Themes** (View > Theme): the system's, dark, light and the named ones of `launcher/Core/Palettes.cs`. A named
  theme is seven colours (`Palettes.Make`: accent, background, surface, raised, track, muted, text); the other
  thirteen are derived. Add one there and it appears in both launchers' menus; the unit tests check that its text,
  hints, accent, links and selection are readable. The choice is saved as `theme=<id>` in `launcher.ini`.
  On Windows a new theme applies at once with the window open (`Theme.Switch` maps each colour of the old palette
  to the new one on every control; the controls that draw themselves read `Theme` at each paint), and *Same as
  Windows* follows a change of Windows' app mode. The Linux/macOS launcher does the same (`Look.Switch` in
  `launcher-avalonia/Theme.cs`; *Same as the system* follows the desktop's light or dark mode).
- **Folder questions** (where to install, where to keep or find a recompiler, game folders): Explorer's own window in
  folder mode (`FolderPicker` in `launcher/Widgets.cs`), where a path can be typed or pasted. Linux and macOS use the
  desktop's file window (`Pickers` in `launcher-avalonia/Windows.cs`).
- **Workers** (Settings > Recompilation workers), see below.

- **Log** (`launcher/LogTabs.cs`): one tab per job (installing a game, a dependency, patches, downloading or updating
  a recompiler, updating the launcher) and *General* for the rest. A recompiler's download or update runs beside an
  install, each in its own tab; the header shows the selected tab's step and progress and its **Stop** stops that job.
  The drawer is resized by its top edge (the height is saved as `log_height`) and fills the window with the expand
  button, F11 or a double click on its header.
- **Recompilers page**: It checks what each installed recompiler's channel offers (`Updater.News`); one
  with a newer commit gets **Update**, which turns into **Stop** while it runs (git is killed or the download ends; an
  extraction already started finishes). A game of a recompiler being updated waits for the update.
- **Controllers page** (`launcher/ControllersPage.cs`, `launcher/PadView.cs`; on Linux/macOS the files of the same
  names in `launcher-avalonia/`): every controller connected, in player
  order, drawn live as its model (found by `Pads.StyleOf` from SDL's gamepad type and the USB ids: Xbox 360 / One /
  Series, DualShock 3 / 4, DualSense, Switch Pro, Joy-Con, a standard pad, the raw buttons and axes of an unknown one,
  a wheel). Clicking one shows it large; a click on a part of the picture maps it. A wheel turns as far as the real
  one (`Pads.WheelDegrees`), shows its pedals, buttons and what the game gets, and has its own settings
  (`wheel_<name>.<GUID>` in input.ini, read by `port_input` over the general `wheel_*`; `wheel_linearity` is the
  steering curve). `PORT_PAD_DEMO=1` makes up controllers that move by themselves (`--shot-tab 8`,
  `PORT_PAD_DEMO_SELECT=<id>`), to see the pictures without any.
- **Audio interface** (Controllers page, Windows; `launcher/Core/AsioDrivers.cs`): a USB audio interface with
  instrument and microphone inputs, used the way [rs_asio](https://github.com/mdias/rs_asio) gives Rocksmith one. The
  page lists the ASIO drivers (`HKLM\SOFTWARE\ASIO`, both widths), opens the chosen one for a moment to read its
  channel names, rate and buffer sizes (and its maker's panel), and writes `[asio]` in input.ini: `driver`,
  `instrument1`, `instrument2`, `mic` (1-based input channels, 0 none), `output` and `output_channel` (the game's
  sound through the interface), `buffer`, `rate`. In the game `port_input` (`input/port_input.h`, "audio interfaces")
  is the ASIO host: `port_input_asio_start` opens the driver on a thread of its own (IASIO declared from its layout, no
  ASIO SDK; thiscall on 32-bit through `__fastcall`), each buffer switch fills a ring per input and empties the
  output's; the runtime reads `port_input_asio_read(source, out, frames, rate)` and writes
  `port_input_asio_write` / `_write_s16` (resampled to the interface's rate), or lets the driver pull its sound
  (`port_input_asio_pull_s16`); `port_input_asio_queued` / `_played` keep its pacing. In use today: the game's sound
  in xboxrecomp (`src/apu/apu_xaudio2.c`) and PS2Recomp (the SPU2 stream in `ps2_runtime.cpp`); the inputs wait for
  the consoles' instrument and microphone devices. `PORT_ASIO_DEMO=1` makes up two interfaces (`PORT_ASIO_DEMO_SCROLL=1`
  with `--shot-tab 8` shows the card); `input/port_input_asio_test.c` (built with `PORT_INPUT_TESTING`) runs the
  host against a driver of its own, or with a driver's name against a real interface.
- **Pages** (`launcher/Pages.cs`, `launcher-avalonia/Pages.cs`): Recompilers, Game folders, Controllers, a game's PC settings and dependencies open
  inside the main window in place of the library, with a back arrow (and Esc); patches and cheats are still a window.
- **Logo** (`launcher/Logo.cs`): drawn in vectors; `Launcher.exe --logo <folder>` writes `port-launcher.png` (copied to
  `launcher-avalonia/Assets/`) and `port-launcher.ico` (`launcher/Assets/`, the exe's icon when no game icon is given).
- **Game panel**: the arrow at its top right hides it, the thin bar left in its place brings it back (also View > Game panel).
  *In this game* lists what the game has of its own: settings off their default (`SettingsStore.Changed`) and the
  patches and cheats turned on (`PatchChoices.Active`). The cover shrinks first; the panel scrolls only past that.

PC settings and dependencies open in their own windows; the log is also in `games/<game>/setup-log.txt`.

### Recompilation workers

How many compile jobs a build runs at once. The choice is `workers` in `launcher.ini` (`Workers` in
`launcher/Core/Flow.cs`) and reaches the setup as the environment variable `PORT_WORKERS`:

| Choice | `PORT_WORKERS` | What the setup does |
| --- | --- | --- |
| Recompiler default | unset | One count for the whole build: `min(cores - 2, free RAM / gb_per_job)`, capped by `max_jobs` of `setup.json`. |
| A number | `N` (and `-Jobs N` / `--jobs N`) | Exactly N jobs; `max_jobs` is not applied. |
| Automatic | `auto` | Starts with the default count and runs each build step under the monitor of `setup/port_workers.py`. |

The monitor holds a GNU make jobserver (a named semaphore on Windows, a named pipe elsewhere) and puts it in the
step's `MAKEFLAGS`. Ninja 1.13+ and GNU make take their jobs from it when they are started without a jobs option.
Every two seconds the monitor reads the CPU in use and the free RAM: it adds a worker when every worker is busy, the
CPU is under 90% and the free RAM is above the reserve (8% of the RAM, at least 1.5 GB) plus one and a half times
`gb_per_job`, at most one every six seconds; it takes workers away when the free RAM falls under the reserve. The
most is the number of cores. Its lines in the log start with `workers:`.

What a build step finds in its environment: `PORT_JOBS` (the count, or the count the build starts with),
`PORT_WORKERS_AUTO=1` and `MAKEFLAGS` under the monitor. A recompiler's tool that starts CMake, Ninja or make takes
its jobs option from `port_workers.parallel_args()` (empty under the monitor, `--parallel N` otherwise); a tool that
passes a fixed jobs option anyway keeps working, with the starting count for the whole build. `{jobs}` in a
`setup.json` step is still replaced by the count.

### PlayStation 5 (AnyPS5)

 A decrypted dump folder (`eboot.bin` + `sce_sys/param.json`) is recognised by its title id
(`PPSA12345`) and cover (`sce_sys/icon0.png`). Every PS5 game takes the generic path: the port folder
(`.local/ports/<title id>`) links `game_files` to the dump (installer.json `"mode": "link"`, nothing is copied), and
`tools/ps5port` converts the executable and modules with the AnyPS5 relinker in a few minutes; no C++ Build Tools are
needed (setup.json `"buildtools": false`). The PC settings become AnyPS5 variables when the game starts.

### Xbox One / Series (xseriesrecomp)

 A dump folder with `MicrosoftGame.config` at its top is recognised by the title
id in that file (eight hex digits; a config without one gets an id from its own contents) and takes the generic path
too: the port folder `.local/ports/<title id>` gets `installer.json` with `"mode": "link"` and the dump is recognised
again by the SHA-256 of its `MicrosoftGame.config`. The recompiler's `tools/xsport` builds its runtime the first time
and makes a run folder of links; the PC settings (display mode, window size, picture shape, vsync, frame rate, FSR /
DLSS, input) become the runtime's variables when the game starts. The repository is private for now, so it is added
from a local folder.

## Patches and cheats

Game menu or **More...**: entries from the emulator communities' repositories or any
GitHub repository you add: [PCSX2/pcsx2_patches](https://github.com/PCSX2/pcsx2_patches) (PS2, matched by serial and
the boot executable's CRC), [CWCheat Database Plus](https://github.com/Saramagrean/CWCheat-Database-Plus-) (PSP),
[xenia-canary/game-patches](https://github.com/xenia-canary/game-patches) (Xbox 360),
[PS4-PS5-Game-Patch](https://github.com/illusion0001/PS4-PS5-Game-Patch) and
[GoldHEN_Cheat_Repository](https://github.com/GoldHEN/GoldHEN_Cheat_Repository) (PS5). For PS2 games **Apply** writes
`patches.pnach` / `cheats.pnach` next to the game and runs `tools/ps2port hotpatch`: a patch that changes code
retranslates only that function into a small library (seconds, no rebuild), the rest are memory writes the runtime
makes at boot or every frame. For PS5 games the patches of
[recomp-patches](https://github.com/batatinhafcbatatinha-pixel/recomp-patches) (our own, JSON) are written to the
game's `patches` folder and AnyPS5's `tools/ps5port` applies them to the converted modules when the game starts.
For PSP games the recomp-patches lists (`psp/<disc id>/*.toml`, `[[patches]]` tables, `PatchLibrary.PatchList`) are
joined into the game's `patches.toml`; PSPRecomp's `tools/pspport play` sees the change (the list, or a setting a
patch depends on) and translates and compiles it in before starting. CWCheat codes are listed, not applied.
Other recompilers keep the choice until they apply it.

## Linux and macOS internals

What differs from Windows:

- The setup is `setup/setup.sh` (bash) + `setup/setup_posix.py`, the same five steps as `setup.ps1`: Python 3.11+ with Tk,
  the compiler and libraries (Linux: the packages a recompiler lists for apt, dnf, pacman or zypper, installed with
  `pkexec`/`sudo`; macOS: Apple's Command Line Tools and the Homebrew packages it lists), the portable tools of
  `setup_tools.py` (CMake, Ninja, Java, Ghidra for Linux x86-64/arm64 and macOS, SHA-256 pinned; the compiler is the
  system's Clang), your game files (`installer.json` `"mode": "link"` makes `game_files` a symlink) and the build.
- Games start with `Play.sh` next to `Play.cmd`; desktop shortcuts are a `.desktop` entry (Linux: applications menu and
  desktop) or a small app on the desktop (macOS).
- A recompiler says it runs on a system with a block in its `launcher.json` (`"linux": {...}`, `"macos": {...}`: the
  executable, the packages, the dependency checks of that system; its keys replace the top-level ones there). Without it,
  and for games whose `setup.json` build steps are Windows scripts (`cmd /c ...`), the library shows **No version for
  Linux / macOS** and explains it instead of trying. `recomps.json` lists the systems of each recompiler the launcher can
  download (`"platforms"`).
- Today: PS2Recomp and xseriesrecomp (through Wine, not tried yet) declare Linux and macOS. PS2Recomp games built with `tools/ps2port` (and discs without a profile, the generic
  path) install there. Tried: a PlayStation 2 game installed and built through the launcher on Ubuntu 24.04 (WSL). macOS:
  the launcher is built, tested and started by CI; no game install has been tried on a Mac. The other recompilers
  (xboxrecomp, rexglue-ports, PSPRecomp, AnyPS5) are Windows only for now.
- The Windows graphics-card preference and the DXGI card list are Windows only; the monitor list comes from the window
  system and the refresh rates from `xrandr` (Linux).

## What is here

| Path | What |
| --- | --- |
| `launcher/Core/` | The launcher's logic shared by the Windows and the Linux/macOS programs (configuration, recompilers, library, patches, updates, per-system parts in `Platform.cs`, a small JSON reader). |
| `launcher-avalonia/` | The Linux/macOS launcher (Avalonia 11, .NET 8 NativeAOT): the same windows as `launcher/`, drawn with the same colours and icons. |
| `launcher-tests/` | C# unit tests of `launcher/Core` (run by `tests/test_launcher_core.py` and by CI on Windows, Linux and macOS). |
| `tools/package_launcher.sh` | Packages the Linux build (AppImage, `.tar.gz` with `install.sh`) and the macOS build (universal `.app` in a ZIP). |
| `launcher/` | `Launcher.exe` source (C#, .NET Framework 4.8, built by CI). Recompiler mode: finds `launcher.json` with `games_dir` in its folder or a parent (or `--root`), lists `games/*/setup.json`, `--game <id>` opens one. Kit mode: `launcher.json` next to it or built in. Library mode: one library for every recompiler installed (`%APPDATA%\port-launcher\recomps.txt`, the one it sits in added by itself; more from `recomps.json` in the Recompilers window). |
| `tools/make_bundle.py` | Builds a recompiler's player ZIP: source + `Launcher.exe` + Python (python-build-standalone, pinned) + CMake/Ninja (pins of `setup/setup_tools.py`), for a local build; releases no longer carry these bundles (each recompiler's own release workflow makes its ZIPs). |
| `setup/setup.ps1`, `setup/setup_tools.py` | The install and build steps (shared by every port). `-GameDir` = one game folder, `-ToolsDir` = shared tools, `-Source` = the disc image; `-Only python\|buildtools\|tools\|game`. |
| `setup/setup.sh`, `setup/setup_posix.py` | The same steps on Linux and macOS: `--game-dir`, `--tools-dir`, `--source`, `--only ...`, `--yes`. |
| `launcher/Core/Palettes.cs` | The themes: every palette, the derivation of a palette from seven colours, the saved choice. Change here to add or retune a theme. |
| `setup/port_workers.py` | Workers of a build: what a recompiler's tool reads (`jobs`, `parallel_args`, `auto`), the jobserver, and the monitor of free RAM and CPU (`decide` is the rule, `Monitor` applies it, `run` wraps one step). `python setup/port_workers.py status` prints what it reads from the PC. |
| `launcher/Core/GameInstall.cs` | The launcher's own game-file installer (no window, no Python): the same work as `engine.py` (ISO 9660 / XDVDFS image or folder, SHA-256 check against `installer.json`, copy with read-back check, `.disc` index), byte for byte the same output. The launcher runs it before the setup, whose game step then finds the files in place. |
| `installer.py`, `engine.py`, `media.py`, `layout.py` | Game-file installer for `Setup.cmd` run without the launcher: ISO 9660 (PS2) and XDVDFS (Xbox/360) or a folder, SHA-256 check against `installer.json`, progress, resume. `--source` starts at once. Under the launcher (`PORT_LAUNCHER=1`) the setup never opens it. |
| `prepare_folder.py` | Sector layout for an extracted folder (`game_files/.disc/`), used by the PS2 runtime instead of an ISO. |
| `runtime/` | CMake glue that makes the PS2Recomp CD readers use the extracted folder. |

A recompiler that uses it has `tools/port-installer` as a submodule, `launcher.json` at its root (shared PC settings and
tools) and per game `games/<game>/setup.json` (name, disc, steps) and `installer.json` (supported disc hashes).
launcher.json may also hold `generic` (setup.json template for discs without a profile; `play_cmd` = the Play.cmd it
writes, `play_sh` = the Play.sh for Linux / macOS), `generic_label` (regex of this console's disc labels in the library) and `deps.buildtools_gb: 0` (no C++ Build Tools).
setup.json `"pc_menu": false` says the game has no in-game F1 menu. If the
submodule folder is empty (ZIP download), the launcher writes its own copy of these scripts there.

### Settings that need the player's files (`requires_files`)

A settings group, an item or one choice of an item may declare files the player provides (an SDK's DLLs, a mod):

```json
"requires_files": {
  "id": "framegen",                      // shared by every setting that names the same id
  "key": "framegen_dir",                 // ini key the found folder is written to (default "<id>_dir"; "" = not found)
  "pt": "Arquivos ...", "en": "Files ...",   // the name on the status row
  "files": ["sl.interposer.dll", "ReShade64.dll|dxgi.dll", "sub/file.txt"],   // all in one folder; "a|b" = either
  "search": ["%ProgramFiles%/NVIDIA*", "~/Downloads/*/bin/x64", "{port}/game_files", "{repo}/.local/tools/x"]
}
```

`launcher/Core/FileRequirements.cs` looks in each search entry and its immediate subfolders (`{port}` the game's
folder, `{repo}` the recompiler, `~` the home folder, `%NAME%` a variable, `*` / `?` within one folder name; an entry
with an unknown token or unset variable is skipped). The first folder with every file wins; it is remembered as
`files_<id>` in `launcher.ini` and checked again on the launcher's start (first use) and whenever the PC settings page
opens. Until found, the settings that need it are hidden (`SettingsStore.Visible`) and such a choice is not offered
(`SettingsStore.Offered`). Each group card shows one row per requirement, "<name>: found in <folder>" or "not found",
with **Select folder...**: a picked folder is kept only when every file is in it (else a message lists the missing
ones), and the hidden settings appear at once. The folder (or empty) is written to the game's ini under `key` on
save, on a pick and before each start (`Runner.Play`), for the game's scripts to pass on. Tests:
`TestRequiresFiles*` in `launcher-tests/Tests.cs`.

## Build and test

```sh
python -m unittest discover -s tests -v
dotnet build launcher/Launcher.csproj -c Release -o build/launcher                    # Windows
dotnet publish launcher-avalonia/Launcher.Avalonia.csproj -c Release -r linux-x64 -o build/linux   # on Linux (clang, zlib1g-dev)
dotnet publish launcher-avalonia/Launcher.Avalonia.csproj -c Release -r osx-arm64 -o build/macos   # on macOS (Xcode tools)
bash tools/package_launcher.sh linux build/linux dist
```

Test aids: `Launcher.exe --root <recomp> --game <id> --shot out.png [--shot-tab N] [--theme <id>]` (`dark`, `light` or any id of `Palettes.All`) renders the window
to a PNG (tab 0 library, 1 dependencies, 2 log, 3 PC settings, 4 list view, 5 recompilers, 6 patches, 7 cheats, 8 controllers,
9 game folders); `--detect <iso or folder> out.txt` writes the
boot executable and the matching game; `--check-updates out.txt` writes what each update channel offers;
`PORT_LAUNCHER_HOME=<folder>` keeps preferences, game folders and caches there instead of the user profile; `--left`
opens the window at the left edge. The Linux/macOS launcher also has `--list out.txt` (the library after one scan, no window)
and `--install <key> --install-log out.txt [--only part]` (installs one game with every question answered yes).
A tag `v*` publishes `Launcher.exe`, `Launcher-linux-x64.AppImage`, `Launcher-linux-x64.tar.gz` and `Launcher-macos.zip`
as a release (version from the tag); every push to `main` replaces the `nightly` pre-release with the same files.

## Single-game kits (older ports)

`Install-Files.cmd` at the root of a port runs `python tools/port-installer/installer.py --config installer.json`; the files
go to `game_files/`. The ISO is never copied; after everything is verified it asks whether to delete it (default No).
CHD, BIN/CUE and encrypted images must be converted first.


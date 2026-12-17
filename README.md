# Noctera

A Windows app that reads each PC's hardware, finds what is holding it back, and explains or makes each fix, with an undo for every change. The Optimizer is the first tool in the Noctera suite.

Noctera has two worlds: the **Arena** (gaming) and the **Studio** (creative). Each has its own home, its own tools and its own Tune-up; only Suggestions and Settings are shared. The first launch asks on the home page "What do you mostly use this PC for?"; the answer is remembered, and "Enter the Studio ›" / "Enter the Arena ›" at the foot of the sidebar steps across, keeping your place where the other world has the same page. The accent follows the world: warm gold in the Studio, a cooler steel-gold in the Arena. A link to the other world's tool (a tray note, a fix) steps across by itself. The Studio uses NVIDIA Studio drivers, the Arena Game Ready.

| World | Section | Tabs |
| --- | --- | --- |
| Arena | Lobby | Ready to play (Game mode, Game Ready driver, temperature, ping) · last game, FPS gained, hours played · fixes for games only · proof, this week, Game mode · your machine · Hallmark |
| Arena | Play | Game mode · Game settings · Game reports · FPS history |
| Arena | Network | Ping check · Wi-Fi |
| Arena | Tune-up | Refine (Fixes · Start-up apps · Quiet Windows · Lighter Windows) · Health (Drivers · Heat check) · History (Before and after · Undo changes) |
| Studio | Atelier | Ready to create (Work mode, Studio driver, temperature, drive space) · your auto-saved projects and their last copy, copies this week, space freed · fixes for creative work only · proof, this week, Work mode · your machine · Hallmark |

The home page from before the Lobby and Atelier (one page for both worlds) is kept: `MainViewModel.WorldHomes = false` brings it back, and the branch `claude/classic-home` holds the app as it was.
| Studio | Create | Work mode · Your projects (auto-save, snapshots) · Recover |
| Studio | Files | Storage · Duplicates |
| Studio | Tune-up | Refine (Fixes · Clean up · Start-up apps · Lighter Windows) · Health (Drivers · Heat check) · History (Before and after · Undo changes) |

Version 0.1 contains:

| Part | What it does |
| --- | --- |
| Hardware scan | Reads the processor, graphics, memory, drives, displays and installed creative apps and games. Read-only. |
| PC Doctor | Runs the rules in `rules.json` against the scan and lists findings, greatest gains first. |
| Refine | Sets a display that is held below its refresh rate to its full rate. Saved as a restore point first. |
| Guides | Step-by-step help for fixes Noctera will not make itself, such as turning on XMP/EXPO in the BIOS. |
| Clean up | Measures temporary files, browser caches, crash reports, the Adobe media cache and shader caches, then clears the ones you tick after a second, confirming click. |
| Proof | Measured before-and-after readings: start-up time (from Windows' own boot log), a 4K processor render, memory speed, a fixed test render in Blender when it is installed, plus the screen's refresh rate, apps starting with Windows and free space on C:. The first reading (the baseline) is taken automatically the first time Noctera opens (not while a game runs). After any change made in Noctera, Home and the page suggest another reading, and the two are shown side by side with bars; run-to-run noise under 3% shows as no change. |
| Game reports | While a game runs (the same detection as Work mode), reads the graphics card (nvidia-smi), the game's busiest processor thread and temperatures every 3 seconds; when it closes after 2 minutes or more, keeps a plain-language report: a headline (Easy for your PC, Running well, Working at full power, Held back by the processor, Struggling to keep up, Ran too hot), what that means, and simple facts. **Frame-rate measurement** (off until turned on): uses Intel PresentMon (bundled, MIT licence, signature-checked in CI) to read the game's frames, giving average FPS, the 1% low and noticeable stutters. Windows only lets administrators and the built-in Performance Log Users group read those events, so turning it on adds your Windows account to that group behind one administrator prompt; it takes effect after signing out and back in. No keyboard or mouse tracking. Turning it off removes the account from the group. |
| Noctera Wrapped | Switched off for now (`OverviewViewModel.WrappedOn`), kept for a better version. When on: from 1 December to 15 January, a banner on Home opens the year on this PC as two pictures, a wide one (1200 × 675) for Discord and X and a tall one (1080 × 1920) for stories, both with the noctera mark and the site's address. It shows a title, picked from the year (more creative time than play: **Render Monk**; a frame-rate gain of 5 FPS or more: **Frame Chaser**; ten or more sessions and never hot: **Ice Cold**; little use but plenty cleaned or tuned: **Clean Freak**), then what was measured: FPS gained in a game from its first measured session of the year to its last, Windows start-up from the year's first Before-and-after reading to its latest, hours played and created, space freed, project copies and changes. Copy for Discord, Copy story and Save both. The year's totals are kept in `year-YYYY.json` as each game session and work mode ends, since the recent lists hold only the last few dozen. Nothing leaves the PC; rankings and friend comparisons would need a server and are not in this version. |
| Work modes | Two, both on from the start and fully automatic. **Game mode** (Gaming side) starts only for games; **Work mode** (Creative side) only for creative apps. Roblox Studio, Unreal Editor and Unity are creative; the Roblox player is a game; Discord, OBS, browsers and launchers start neither. Moving from a creative app to a game ends one mode, puts everything back, and starts the other. When several qualifying apps are open together (Rhino and Roblox), a card asks which goes first, or shares priority between the ticked ones (two or more); the answer is remembered for that group of apps, and **Change** on the mode page asks again. Until answered, the creative app goes first; switching the choice puts back the priority of an app that no longer goes first. Game mode's page also holds Steady Wi-Fi and the FPS overlay. When a creative app (unless unticked) or a game opens (store libraries, popular standalone games such as Roblox, and Minecraft from the official launcher, Lunar Client, Badlion, Feather, Prism, CurseForge and others, or any program that fills the screen, except browsers and video players), it gets above-normal priority, the PC switches to its fastest power plan (not on battery), and sync apps such as OneDrive and Dropbox drop to below-normal priority. When it closes, all of it is put back, except anything you changed yourself meanwhile. Closing Noctera ends it; after a crash, the next start puts things back. When the app has several windows (Rhino opens each file in its own), **Focus** puts one first: the others drop to below-normal priority and Windows' efficiency mode, which on hybrid processors (Intel 12th gen and later) keeps them off the performance cores. |
| Creative leftovers | On the Clean up page: Rhino backups (.3dmbak) and autosaves, ZBrush QuickSaves, Blender backups (.blend1…) and autosaves, Blender's default render folder, and Unreal's shared cache. Nothing is ticked for you; files go to the Recycle Bin, and only Unreal's cache (which it rebuilds) is deleted outright. |
| Weekly tune-up | Off until turned on (Clean up page). Once a week, when no game, creative app or work mode is running, clears what Clean up ticks by default, runs a fresh health check, and leaves one note by the clock: space freed and any new fixes. Recorded in Undo changes. |
| Storage | Measures a drive folder by folder (links and junctions not followed), largest first, with each folder's share and file count; open folders to look inside. Folders and files can go to the Recycle Bin (two clicks), except the drive itself, Windows, Program Files, ProgramData and AppData, or any folder holding them. |
| Shared drives (switched off for now) | Times how long each mapped network drive (and any shared folder chosen for project copies) takes to list a folder, three times, and rates the middle one: Fast, Fine, Slow, Very slow or Not reachable, with what that means for saving. Gives up after 6 seconds. |
| Recover | Lists the automatic saves Rhino, ZBrush (QuickSave), Blender, Photoshop and Illustrator left in the last two weeks, newest first: open one, show it in its folder, or keep a copy in Documents\Noctera\Recovered before the app overwrites it. Read-only otherwise. |
| Snapshots | Off until you turn on **All my projects** (every project file saved on the PC's own drives, skipping Windows, programs, AppData and the Recycle Bin) or choose folders and shared drives. **Only my files on shared drives** (on by default) keeps a network-drive save only if the file is open in an app on this PC or was opened here lately, so colleagues' saves are not copied. Each file's copies can be deleted. Each saved Rhino, Grasshopper, ZBrush, Blender, Maya, 3ds Max, Cinema 4D, Houdini, SketchUp, Substance, KeyShot, Photoshop, Illustrator, Premiere or After Effects file is copied a few seconds after the save: every 10 minutes for a day, daily for a month, weekly after, within a space limit that never removes a file's newest copy. Restoring puts the copy beside the original, never over it. Suggests folders from Rhino's and Blender's recent files. |
| Auto-save and crash guard | In Your projects: pick the files you're working on and choose every 5, 10, 15, 30 minutes or 1 hour (10 by default). A copy is taken on that timer only when the file changed, and kept even when another was taken minutes before. The crash guard (on by default) watches open creative apps every 3 seconds and copies the chosen files plus the app's newest own autosave (Rhino's AutoSave, ZBrush's QuickSave…) straight away when the app stops responding for 3 seconds, stays busy for twice its usual stretch (at least a minute), grows by 2 GB of memory within a minute, or when the PC drops below 7% free memory or slows itself for heat; each sign at most once every 10 minutes per app. Noctera copies what is on disk; unsaved work needs the app's own autosave turned on. |
| Rhino plug-in | Noctera Save (`src/Noctera.Rhino`), carried inside Noctera.exe. ADD TO RHINO in Your projects installs it into Rhino's package folder for each Rhino found (7, 8, 9): the .NET Framework 4.8 build for Rhino 7, and both builds (`net48`, `net7.0`) for Rhino 8 and 9, which load the one for the runtime they use. Built against the oldest RhinoCommon of each line (7.0, 8.0). Noctera and the plug-in talk through text files in `%LOCALAPPDATA%\Noctera\Rhino`: Noctera writes requests (auto-save interval, crash guard), the plug-in writes the model as it is now (like Export: the .3dm, its name and modified state are untouched) with a note, and Noctera moves it into the snapshot store. On its own, the plug-in keeps a copy just before heavy commands (Booleans, Make2D, Mesh, QuadRemesh, ShrinkWrap, Render, Flow…) if the model changed and the last copy is 3+ minutes old. A frozen Rhino can't write anything, so the copy before heavy commands is what covers hangs. `NocteraCopy` in Rhino makes a copy by hand. Rhino's Package Manager removes it. |
| Language | Settings › Language: English or Español, switched straight away. The app is written in English; `src/Noctera.App/Localization/es.json` holds the Spanish for each piece of text, with `{0}`-style patterns for sentences that carry numbers, names and dates. Text not in the dictionary stays in English. |
| Suggestions | The button at the bottom of the sidebar opens a page to send an idea, a problem or anything else, with an optional name or email for a reply. Only the text written there and the Noctera version are sent, to the owner's private Google Form (set in `Platform/SuggestionSender.cs`). Suggestions that can't be sent yet (offline, or no form set) are kept on the PC and sent on a later start. |
| Start-up apps | Lists what starts at sign-in (your Run keys, all-users Run keys and Startup folders), with plain advice (Steam, Discord, Spotify can wait; Windows Security, sound and mouse helpers stay) and the memory each uses now. Uses Task Manager's own on/off switch, so nothing is deleted; each change is a restore point. All-users entries need administrator rights, so the page sends you to Task Manager for those. |
| Studio driver | PC Doctor shows NVIDIA's own driver number (e.g. 560.94) and, for creators whose driver is 2–6 months old, explains Studio vs Game Ready drivers and opens NVIDIA's download page. It cannot tell which of the two is installed, and does not look up NVIDIA's latest version. |
| Temperatures | Live graphics-card temperature, clock, power and slowdown reasons (from NVIDIA's nvidia-smi) and processor speed and load (from Windows). **Heat alerts** (on by default) read the same sensors every 20 seconds in the background and send one note by the clock when the graphics card runs hot (85 °C), slows itself from heat, or nears its limit (90 °C), or when Windows holds the processor back for heat; another note comes only if it gets clearly worse. A level has to hold for about a minute, so spikes never notify. Clicking the note opens Heat check with what to do. No driver and no administrator rights: processor temperature itself is not read. |
| Game settings | Rates the PC for games (graphics card, screen resolution, memory, processor), aims for the screen's refresh rate, and sets each supported game's own settings to match, shown setting by setting before anything changes. Undo puts the game's settings file back exactly. Supported: Roblox (Graphics Quality, Maximum Frame Rate), Fortnite (each quality group, Frame Rate Limit), Minecraft Java Edition (Render and Simulation Distance, Graphics, Smooth Lighting, Max Framerate), Counter-Strike 2 (Valve's own Low to Very High preset values), and Unreal Engine games through their scalability settings: Marvel Rivals, Palworld, PUBG, Satisfactory, Hogwarts Legacy, THE FINALS, Dead by Daylight, Black Myth: Wukong, Remnant II and Ready or Not. Only games found on the PC get a card; the rest are listed as also supported. Only settings already in the game's file are changed; nothing is added. Games not on the PC are listed last. Each card folds away behind its arrow; Roblox's starts open, with its levels (see Roblox levels). **Match games automatically** (on by default) does this by itself: each game once, a few seconds after it closes, with a note by the clock; settings changed in the game afterwards are kept, and a new graphics card or screen matches it again. |
| Roblox levels | The Roblox card in Game settings has three levels. **Optimal**: the highest Graphics Quality this PC holds smoothly and the frame cap at the screen's refresh rate, with no Fast Flags. **Balanced**: Graphics Quality two levels lower, plus Fast Flags for lower texture quality (one level more on cards short of graphics memory), no anti-aliasing and no grass. **Max FPS**: Graphics Quality 1, and every flag at its lowest (textures, CSG level of detail, lighting quality, plain sky). Flags go in Roblox's `ClientAppSettings.json` (the newest player version folder, plus Bloxstrap's, Fishstrap's or Voidstrap's own list when found), only from Roblox's allowlist (since 29 September 2025); other flags in the file are kept, and they are written again after a Roblox update. One Apply writes both files and one Undo puts both back. Automatic matching keeps to the chosen level, and FPS history marks each change with its level. |
| Quiet Windows | One switch each for Windows' ads and extras in the signed-in user's registry: Start suggestions, web results in Start search, tips, lock-screen ads, Settings suggestions, File Explorer ads, the advertising ID, Copilot, Widgets and Game DVR background recording. Each switch is a restore point holding the exact previous values; turning it back on puts them back. |
| Lighter Windows | In both worlds' Tune-up › Refine, for everyday office PCs and older laptops: one switch each for window animations, see-through glass, fades and slides, shadows, Peek, window contents while dragging, and picture previews in folders. Effects are set through SystemParametersInfo (the same switches as Performance Options › Visual effects) and the rest in the signed-in user's registry; Windows' own Visual effects choice is set to Custom while any effect is off. ClearType is never touched. Each switch is a restore point holding the exact previous values. |
| FPS overlay | Off until turned on (Game reports). While a game is being reported, a small click-through badge in the chosen corner shows the live frame rate (needs Frame-rate measurement) and the graphics card's temperature and load. Shows over borderless and windowed games; exclusive full screen hides it. |
| Drivers | **NVIDIA graphics:** finds the card in NVIDIA's own driver catalog (the service behind NVIDIA's download page), compares the newest Game Ready driver (Gaming side) or Studio driver (Creative side, or the Studio switch) with the installed one, and updates it with one click: download from NVIDIA's servers only, Windows' signature check (signed by NVIDIA Corporation), then one administrator prompt that makes a system restore point and runs NVIDIA's installer quietly (`-s -noreboot`), and reads back which driver Windows now reports. **Switching kind:** the same number in both kinds is the same driver, so nothing is offered. Studio comes out after Game Ready, so the newest Studio can be older than an installed Game Ready: then a **Switch to Studio** button installs it with a clean install (`-clean`, as NVIDIA's installer does for older drivers; NVIDIA Control Panel settings reset). Noctera remembers which kind it installed, so going back offers **Switch to Game Ready**. The Studio switch is locked while a driver installs, and changing it mid-check asks NVIDIA again for the right kind. A note by the clock announces each new NVIDIA driver once. CI asks NVIDIA's service for real on every build and checks a downloaded installer's signature. **Everything else:** lists the driver updates Windows Update offers for this PC and installs the ones ticked in one administrator prompt, after a Windows restore point. |
| FPS history | Each game's average FPS and 1% low, session after session, from Game reports with Frame-rate measurement on. Marks where Game settings changed the game, and says when frames went up or down noticeably (7% or more) since then. |
| Duplicates | Finds exact copies (same size, then same SHA-256) of files of 1 MB or more in Desktop, Documents, Downloads, Pictures, Videos, Music and project folders. Skips cloud-only files and links. Extras go to the Recycle Bin after a second click; the last copy is never offered. |
| Ping check | Ping, jitter and loss to the router, the internet (1.1.1.1, 8.8.8.8) and game-server regions (the Americas, Europe, Asia, Oceania), with a plain verdict on which link is the weak one. |
| Wi-Fi | Reads the connection (band, signal, speed) and nearby networks, and says what to change: 5 GHz, moving closer, or a quieter 2.4 GHz channel. Turns off Wi-Fi power saving (a restore point), and **Steady Wi-Fi while gaming** (off until turned on) stops background scans while a game runs. **Your whole network** finds the router by name (UPnP or its login page), grades the lag when the line is busy (A to F, with Cloudflare's speed test), counts the devices on the network, and lists what to change on the router for everyone (QoS, channel, 5 GHz, updates) with where each setting usually is for that brand. It changes nothing on the router. |
| Hallmark | Home › HALLMARK (formerly PC Card) draws a 1200 × 675 picture of the PC (graphics card, processor, memory, storage, display, best game, changes made) on black marble in gold, at double resolution. Copy puts it on the clipboard for Discord; Save writes a PNG to Pictures\Noctera. |
| Weekly recap | The last seven days from what Noctera already keeps (game reports, restore points, snapshot copies, work modes): play time, top game, best FPS, hot sessions, space freed, changes and copies. Shown on Home as "This week", as a picture like the PC Card (SHARE MY WEEK), and as one note by the clock on Sunday from 6 pm (or the next start after), once a week. Settings › Weekly recap turns the note off. |
| Download page | `site/` is a static page in the app's marble and gold, in English and Spanish, published by CI to the `gh-pages` branch for GitHub Pages. Its download buttons ask GitHub's releases API for the newest Noctera-Setup, and fall back to the releases page. |
| Restore points | Every change, with what it replaced. Undo any of them in one click. Clean ups are listed too, marked as not reversible. |

Game frame rates are not measured yet: that needs a helper running as administrator.

### Which creative app you use

Noctera recognises 3D apps (Blender, Rhino, ZBrush, Maya, 3ds Max, Cinema 4D, Houdini, Substance 3D Painter, SketchUp, Fusion 360, SolidWorks, KeyShot, Modo, Marvelous Designer, Unreal Engine, Unity, Twinmotion, Lumion), design and video apps, and game launchers. It works out which one you actually use from what is open right now, then from Windows' own record of programs started from the Start menu, taskbar and desktop (last used, time in front). The list is in [`AppCatalog.cs`](src/Noctera.Core/Hardware/AppCatalog.cs).

## Run it

Download **Noctera-Setup-0.1.N.exe** from the [latest release](../../releases/latest) and run it. It installs for your Windows account only (no admin rights), adds a Start menu entry, and can start Noctera with Windows in the tray so work modes are ready. Each time Noctera starts it updates itself to the newest version, quietly, when nothing is running (not a setting). If it has been open all day, it offers the new version instead (Settings › Updates shows what's new), downloading the installer from this repository's releases and checking it against GitHub's SHA-256 before running it.

The installer is not code-signed yet, so Windows SmartScreen shows "Windows protected your PC" the first time: choose **More info › Run anyway**. Signing needs a code-signing certificate.

Prefer no installer? `Noctera.exe` in the **Noctera-win-x64** artifact of any [build](../../actions/workflows/build.yml) runs on its own. Every push to the main branch builds, tests and publishes a release.

```bash
Noctera.exe --demo
```

Demo mode shows a sample PC and changes nothing on the one it runs on.

## Build it

Needs the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0). The app runs on Windows 10 and 11; it also compiles on Linux and macOS.

```bash
dotnet test
```

```bash
dotnet run --project src/Noctera.App -- --demo
```

## How it is put together

```
src/Noctera.Core      Cross-platform: hardware model, PC Doctor rules engine, guides,
                      restore points, the marble texture. Fully unit-tested.
src/Noctera.App       Windows app (WPF): scanner (WMI, registry, display API), fixes, screens.
tests/                Tests for Noctera.Core.
build/smoke-test.ps1  Starts the app in demo mode on CI and takes screenshots of each page.
```

### Adding a PC Doctor rule

Rules live in [`src/Noctera.Core/Doctor/rules.json`](src/Noctera.Core/Doctor/rules.json). Each one says *if this hardware, then this finding*:

```json
{
  "id": "drive-nearly-full",
  "scope": "drive",
  "impact": "moderate",
  "when": [ { "fact": "drive.usedPercent", "op": "gte", "value": 90 } ],
  "title": "Drive {drive.letter} is {drive.usedPercent}% full",
  "explanation": "Only {drive.freeGb} GB is left. …",
  "fix": { "kind": "open", "label": "Review", "action": "storage-settings" }
}
```

- `scope` is `system`, `display` or `drive`. Display and drive rules run once per display or drive.
- Every condition in `when` must hold. Operators: `eq ne lt lte gt gte in contains exists`. Compare with `value`, or with another fact using `otherFact`.
- A fact Noctera could not read never triggers a finding.
- The facts available are listed in [`Facts.cs`](src/Noctera.Core/Doctor/Facts.cs).
- `fix.kind` is `automatic` (Noctera makes the change through a fix handler), `guide` (steps in [`Guides.cs`](src/Noctera.Core/Doctor/Guides.cs)), `open` (a web page or Windows setting) or `review`.

### Safety rules the code keeps

- Scanning never changes anything.
- Every automatic change goes through `FixRunner`, which saves a restore point before reporting success, and every fix handler can undo its change.
- No overclocking, voltage, fan or BIOS changes. Defender, the firewall, UAC and Windows Update are never turned off.
- Personal files are never deleted. Clean up only reaches the folders in [`CleanupCatalog.cs`](src/Noctera.Core/Cleanup/CleanupCatalog.cs), never follows links out of them, refuses personal and system folders outright, and leaves files in use alone.

## Fonts

Cormorant Garamond and Inter, both under the SIL Open Font License; the licence files are in `src/Noctera.App/Assets/Fonts`.

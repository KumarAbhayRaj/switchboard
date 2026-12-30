# Switchboard

A small Windows app for people with more than one screen and more than one pair of speakers. One click switches screens and sound. It also cleans junk, closes background apps while you play and checks your ping.

![Switchboard](docs/screenshot.png)

**[Download Switchboard.exe](https://github.com/KumarAbhayRaj/switchboard/releases/latest)** (about 100 KB, nothing to install)

## What it does

**Displays**
- Shows your screens with their own wallpapers, placed the way Windows has them.
- One-click buttons for each screen alone, each pair and "Extend to all" for every screen at once. The first screen in the button becomes the main screen.
- Every screen that is on is kept at its full resolution and its highest refresh rate. A 165 Hz monitor that Windows quietly dropped to 60 Hz gets fixed.
- After a switch you get 15 seconds to press Keep. If you don't, it goes back. You can never get stuck on a black screen.
- Right-click anywhere in Displays to rename your screens, set a highest refresh rate for a screen (handy for overclocked monitors) or hide buttons you never use.

**Sound**
- Lists your speakers, headsets and mics. Click one to make it the default.
- Volume slider. Click the speaker icon to mute.

**Clean PC**
- Clears temp files, Prefetch, recent files and File Explorer history, the Windows Update download cache, crash dumps, thumbnail and internet caches, browser caches (only browsers that are closed), the DNS cache and the Recycle Bin.
- Deletes installers (.exe .msi) in Downloads that are older than 7 days. Other files in Downloads are not touched.
- Optional: shader caches, old Windows update files, a graphics driver refresh.
- Runs hidden with a progress bar. Windows asks for admin permission once.

**Leftovers of uninstalled apps** (inside Clean PC)
- Finds folders and registry keys that uninstalled apps left behind.
- Only lists things that match no installed app, no running program and no service, and that were not used for 30 days.
- Nothing is ticked. You pick. Folders go to the Recycle Bin and registry keys are saved to a backup file before they are removed.

**Game mode**
- Closes apps that eat RAM, disk and internet while you play (Google Drive, OneDrive, WhatsApp, Phone Link and more. You choose).
- Ends by itself 1 minute after Dota 2 or GTA V closes, even if Switchboard is closed. Only the sync apps and Samsung Magician are opened again.

**Ping check**
- Pings your router, the internet and Valve's game servers in Mumbai, Chennai and Singapore. Shows delay, jitter and loss with a plain verdict.

**Update all apps**
- Runs `winget upgrade --all` in an admin terminal.

## Good to know

- Windows SmartScreen will warn you because the app is not signed with a paid certificate. Click **More info** then **Run anyway**. All the code is here to read.
- Needs Windows 10 or 11. It uses the .NET Framework that comes with Windows.
- Settings live in `%LOCALAPPDATA%\Switchboard`. Delete that folder to reset.
- The ping servers are picked for players in India. Players elsewhere still get the router and internet checks.

## Build it yourself

No tools to install. Run `build.bat`. It uses the C# compiler that ships with Windows and makes `Switchboard.exe`.

`System_Cleaner.bat` is built into the exe. A copy placed next to the exe is used instead, so you can edit what gets cleaned.

## License

MIT

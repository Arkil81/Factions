# Reporting a game crash

If Space Engineers crashes, freezes or drops you from the server, the server's own logs rarely show
why. The cause is recorded on your PC. This page says which files to collect and how to send them
to your server's admins.

**Collect the files before you start the game again.** Space Engineers deletes its crash dump
(`Minidump.dmp`) each time it starts. Each start also begins a new log, so the log of the session
that crashed stops being the newest one.

## What to collect

Collect whichever of these files exist. A crash does not always leave all of them.

| File | Where | What it is |
|---|---|---|
| `SpaceEngineers_<date>_<time>.log` | `%AppData%\SpaceEngineers` | The game log. **This is the one that matters most.** |
| `Minidump.dmp` | `%AppData%\SpaceEngineers` | The game's own crash dump, written when it catches the crash |
| `crash_<program>_<date><time>_1.dmp` or `assert_<program>_<date><time>_1.dmp` | `C:\Program Files (x86)\Steam\dumps` | Steam's crash dump, written when the game dies without catching the crash |
| `info.log` | your Pulsar folder, usually `%AppData%\Pulsar` | Pulsar's log, if you use Pulsar or the Factions UI plugin |

In these file names, `<date>` is written as year, month, day (`20261128`) and `<time>` as hours,
minutes, seconds (`213555848` means 21:35:55). Each log is named after the time the game *started*,
not the time it crashed. `<program>` is the program Steam started: `legacy.exe` if you play through
Pulsar, otherwise `spaceengineers.exe`.

### Finding the right game log

1. Press **Windows key + R**, type `%AppData%\SpaceEngineers`, and press **Enter**. A File Explorer
   window opens on the game's folder.
2. Sort the folder by **Date modified**, newest first.
3. Take the `SpaceEngineers_….log` that was last written at about the time of the crash. If you
   have not started the game since the crash, that is simply the newest one. Ignore the
   `VRageRender-DirectX11_….log` files beside it, unless an admin asks for them.

A log that just stops, with no error at the end, is still useful. It shows what the game was doing
when it died, and it tells the admins to look for a Steam dump instead.

### Steam's dumps

Open `C:\Program Files (x86)\Steam\dumps`. If you installed Steam somewhere else, it is the `dumps`
folder inside your Steam folder. Take any `.dmp` file whose name carries the date and time of the
crash. The folder can hold dumps from older crashes too, so check the time.

## Sending the files

1. Copy the files you found into one new folder.
2. Right-click the folder and choose **Compress to ZIP file** (on Windows 10, **Send to** →
   **Compressed (zipped) folder**). Dumps compress well.
3. Send the ZIP file to your server's admins, using whatever channel your server uses for bug reports.

With the files, give the admins:

- **When it happened**, with your time zone, to the minute if you can. They match it against the
  server's logs.
- **What you were doing**, for example "in supercruise towards the gas giant, two of us on one ship".
- **Whether anyone near you crashed at the same moment.** If several players crashed together,
  each of them sending their own files helps most, because the admins can compare them.

**These files are only for your server's admins.** The log carries your Steam name and ID, the
server's address, and details of your PC, and a dump holds part of the game's memory. Send them
privately, not to a public channel.

## Sooner is better

Each time Space Engineers starts, it deletes its logs that are more than three days old, and the
server's logs roll over too. Send the files on the day of the crash if you can.

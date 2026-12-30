# RL Profiles

Copy, paste, export and switch your Rocket League settings (Epic and Steam, Windows 10/11).

- **Copy my settings** puts an `RLP1.….` code in the clipboard. The other player clicks **Paste settings**.
- **Export** saves a profile (or your current settings) to a small text file you can keep on a USB stick, in the cloud or in your messages. **Import a file** brings it back, on any PC.
- Click a profile to use it in game. If the game is open, the app offers to restart it or to wait until you close it.
- Included: camera, controller, keyboard and mouse, gameplay, quick chat, sound. Video is optional in your own profiles, and is never shared or exported.

## How it works
Settings live in `Documents\My Games\Rocket League\TAGame\SaveData[Epic]\DBE_Production\<account>.save`. The app only replaces the
settings objects, with the game closed, in every copy of the save, after making a backup (the last 20 are in
`%APPDATA%\RL Profils\sauvegardes`). If it can't read the file and write it back byte for byte, it writes nothing.
No injection, no reading of the game's memory, no Internet access.

## Build
`build.bat` (nothing to install). `./test.sh` from WSL builds and runs the tests, on made-up saves.
`"RL Profiles.exe" --tagame <folder> --data <folder>` works on a copy.

Save format based on [RocketRP](https://github.com/Drogebot/RocketRP) and [nixwrap](https://github.com/nixvio64/nixwrap) (MIT).
Not affiliated with Psyonix or Epic Games.

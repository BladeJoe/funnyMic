# FunnyMic

A small tray microphone app for Windows with 16 funny voice filters and a voice changer.

**Start it:** `csharp\FunnyMic.exe` (about 70 KB, nothing to install)

## Use it

1. Start it. The mic icon appears bottom right, maybe under the `^` arrow. Drag it out to keep it visible.
2. Press the big button to turn it on. It shows which filter is live.
3. **Click a filter to hear a sample.** This does not change your voice. While the mic is on, samples don't play by themselves; press **Play sample** instead.
4. **Double-click it, or press "Use this filter",** to switch to it. The live filter has a green bar.
5. Tick **Hear myself** to listen to yourself. Use headphones, because speakers will howl.
6. The window's X only hides it. Right-click the tray icon and choose **Quit** to close it.

| Hotkey | Does |
|---|---|
| Ctrl+Alt+M | on / off |
| Ctrl+Alt+H | hear myself |
| Ctrl+Alt+N | next filter |

Keep **Even out my volume** on, so a quiet or loud mic sounds the same. Still too quiet? Raise **Mic boost**. Radio filters only open when you speak clearly above the room noise.

## Change your own voice

**My voice** changes who you sound like, and works together with every filter, also Clean. Pick a ready-made voice or move the sliders:

- **Pitch:** lower or higher.
- **Body size:** a small or a big person. This hides your own voice better than pitch alone.
- **Roughness:** a raspy, worn-out voice.

Samples play with your chosen voice too. It adds about 20 ms delay.

## Extras

- **Favorites:** select a filter and press **Favorite**. Favorites go to the top, in the window and the tray menu.
- **Filter strength:** 100% is the normal filter, lower is subtler, up to 150% is cursed.
- **Filter only while I hold:** your normal voice, and the filter only while you hold the chosen key or mouse button. The game still gets the key press too, so pick one it does not use.
- **Remove background noise:** learns steady noise (fan, hum) over a few seconds and cuts it, and quiets key clicks between words. Clicks while you talk stay. Adds 10 ms delay.
- **Filter per game:** pick a program and a filter. It switches when the game comes to the front and switches back when the game closes.
- **Start with Windows:** starts hidden in the tray. The mic turns on by itself only if it was on when the app last closed. If you move the folder, open the app once from its new place.

If the hold key does nothing in one game, that game probably runs as administrator. Run FunnyMic as administrator too.

## Make games and Discord hear the filter

Windows does not let an app change your real microphone, so you need a free "virtual cable":

1. Install **VB-CABLE** from <https://vb-audio.com/Cable/> (run the setup as administrator, then restart the PC).
2. In FunnyMic, set **Send voice to** to `CABLE Input`. It is picked automatically if it is installed.
3. In the game or Discord, choose `CABLE Output` as the microphone.
4. In Discord, turn off noise suppression (Krisp), or it will remove the radio static.

While FunnyMic is off, the cable is silent. For your normal voice, leave it on and pick **Clean**.

## Filters

Army Radio, Old Telephone, Megaphone, Potato Mic, Bad Wi-Fi, Robot, Granny, Chipmunk, Demon,
Alien, Underwater, Stadium Announcer, Drunk, Creepy Whisper, Auto-Tune Star, Ear Destroyer.

More are switched off at the bottom of `filters.txt`, because they sounded too much like these. Delete the `#` to bring one back.

The `samples` folder holds the clean voice clips. The app plays them through the real filter, at your current strength setting.
To hear your own voice in the samples, replace a clip with your own 16-bit WAV of the same name. `_default.wav` is used for filters you make yourself.

### Make your own

Add a line to `filters.txt` and restart the app. Keep the file where it is, or put a copy next to the exe.

```
My Filter = pitch 4 ; drive 3 ; echo 200 0.4 0.4
```

| Effect | Numbers | What it does |
|---|---|---|
| `pitch` | semitones, throat size, growl 0-1 (last two optional) | higher or lower voice; throat size makes it sound like a smaller or bigger person |
| `mono` | Hz, throat size | flat one-note robot voice |
| `comp` | threshold dB, ratio, boost dB | evens out loud and quiet, the broadcast sound |
| `autotune` | key 0-11 (0 = C, 9 = A), scale (0 = all notes, 1 = major, 2 = minor) | snaps your voice to notes |
| `layer` | semitones, mix | adds a second, shifted voice |
| `gain` | dB | louder or quieter |
| `hp` / `lp` | Hz | cut lows / cut highs |
| `band` | low Hz, high Hz | keeps only the tones in between, with steep edges like a real radio |
| `peak` | Hz, dB, width (1 = normal) | boost one tone |
| `gate` | none | silence while you are not talking, with no click or squelch |
| `drive` / `clip` | amount | warm / harsh distortion |
| `crush` | bits, sample rate | quality loss on purpose |
| `vibrato` | speed, depth ms | wobbly pitch |
| `trem` | speed, depth 0-1 | shaky volume |
| `chorus` | speed, depth ms, delay ms, mix | thick or metallic |
| `ring` | Hz, mix | alien / space robot |
| `vocoder` | buzz Hz, noise 0-1 | robot (`110 0`) or whisper (`0 1`) |
| `echo` | ms, repeat 0-0.9, mix | echo |
| `reverb` | size 0-0.95, mix | room |
| `stutter` | chance 0-1, ms | laggy repeats |
| `dropout` | per second, ms | voice cuts out |
| `noise`, `siren`, `breath` | level | background sound |
| `battle` | level, shouting (0 = none, 1 = normal) | distant gunfire, explosions, a passing vehicle, and far away shouts and screams from the `sounds` folder. Put your own 16-bit WAV files in there and they join in |
| `static` | level, whistle, grain on the voice | radio static that never stops, with crackles and interference |
| `hum`, `rotor` | Hz, level | electric hum, helicopter blades |
| `crackle`, `bubbles` | per second, level | vinyl pops, bubbles |
| `radio` | static, tail ms, beep Hz (0 = none) | push-to-talk click, static, squelch and beep |

## Feature ideas for later

1. **Soundboard**: airhorn, sad trombone, radio chatter or your own WAV files, on hotkeys.
2. **A hotkey per filter**, so F9 is always Army Radio.
3. **Random filter mode**: a new voice every 30 seconds.
4. **Save the last 30 seconds** to a WAV file.
5. **Filter editor**: make voices with sliders instead of editing `filters.txt`.

## Build it yourself

Run `csharp\build.bat`. It uses the compiler that comes with Windows.

# LUPS — Live Ultra Performance Station

```text
 ██╗   ██╗   ██╗   ██████╗ ███████╗    ██╗   ██████╗ ██████╗ ██╗
 ██║   ██║   ██║   ██╔══██╗██╔════╝    ██║  ██╔════╝ ██╔═══╝ ██║
 ██║   ██║   ██║   ██████╔╝███████╗    ██║  ██║   ██  █████╗  ██║
 ╚██╗ ██╔╝ ██╔╝    ██╔═══╝ ╚════██║    ██║  ██║   ██  ██╔══╝  ╚═╝
  ╚████╔╝ ██╔╝     ██║     ███████║    ██║  ╚██████╗ ███████╗ ██╗
   ╚═══╝ ╚═╝      ╚═╝     ╚══════╝    ╚═╝   ╚═════╝ ╚══════╝ ╚═╝
```

A **4-channel loop station with a master bus** for Windows, dressed as a retro green-on-black terminal. Record takes off your mic or line input, layer them across four channels, and mangle the sound with a wall of live effects — all processed in real time on the playback thread, no plugins, no drivers, no SDK required.

![LUPS main screen](screenshot.png)

---

## What it does

- **4 independent channels** — record, stop, play and layer takes on each channel while the others keep looping.
- **1-second silent count-in** when you hit record, so you never miss the downbeat.
- **STOP trims the last 0.25 s** of the take, so click artifacts from the stop button never end up in the loop.
- **Loop window** — drag START/END to choose which part of your take loops.
- **Repeat speed 0.25–4x** (varispeed) and a **pitch wheel −24..+24 semitones** on every channel.
- **Quantum pitch FX** — QDOWN / QUP / QUANTUM fire random pitch jumps every 0.25 s while playing.
- **Sidechain ducking** — route any channel's level to duck any other channel ("OFF" disables).
- **Master bus** — every channel sums into one mix with its own FX chain, EQ, filter cut, volume, output limiter and a **60-second master recorder**.
- **Everything auto-saves** — takes are written as MP3 as soon as you stop them; master takes land in `mastersex\`.
- **FILES panel** — browse saved loops and masters, delete single files or flush the whole folder.
- **Input picker** — real device names (mic, line-in, **Stereo Mix**, …) with automatic stereo downmix for stereo-only inputs.

## The front panel

| Control | What it does |
|---|---|
| `O` (big button) | Enter count-in; then RECORD the live input for up to 5 s |
| `STOP` | Store the take as a loop, trimming 0.25 s off the tail |
| `PLAY` | Loop the current take (lights up after a take is stored) |
| `START` / `END` | Loop window — play only the segment between the markers (%) |
| `PITCH` | Varispeed pitch, −24 .. +24 semitones |
| `REPEAT` | Playback-rate multiplier, 0.25x .. 4.0x (speed and pitch together) |
| QDOWN / QUP / QUANTUM | Quantum pitch FX on every 0.25 s tick |
| `VOL` | Channel volume, −12 .. 0 dB |
| `SIDE` | Sidechain source channel (duck this channel with that one) |
| ESC (keyboard) | Stop all channels |
| `RESET` | Factory reset all channels + master, back to defaults |

## Effects

Every toggle lights up solid green when active.

### Per channel

| FX | Sound |
|---|---|
| DISTORT | Soft tanh saturation, with an AMOUNT wheel |
| HELL | Hard double + clip + white-noise wall — broken speaker mode |
| REVERB | Schroeder 6-comb + 2-allpass room reverb |
| DENOIS | Spectral-subtraction noise killer (learns the quietest parts of your take, then locks) |
| DELAY | Note-synced echoes 1/2 .. 1/32 of the loop, or **PINGPONG** alternating-polarity mode |
| FLANGE | 0.8 Hz modulated delay sweep |
| TREM | 5 Hz amplitude pulse, 65% depth |
| CRUSH | 6-bit quantization + sample-hold — lo-fi 8-bit crunch |
| SIDE | Sidechain ducking (see above) |

### Master bus

| FX | Sound |
|---|---|
| DISTORT | Tanh drive on the whole mix |
| HELL | Noise distortion on the whole mix |
| LOW12 / LOW24 | 12 / 24 dB-per-octave lowpass |
| HIGH12 / HIGH24 | 12 / 24 dB-per-octave highpass |
| CUT | Shared filter cutoff for all four filters, 200 Hz – 8 kHz log sweep |
| EQ | 3-band: low-shelf 200 Hz, bell 1 kHz, high-shelf 4 kHz (±12 dB) |
| VOL | Master volume −12 .. 0 dB |
| LIMITER | Output ceiling at −0.2 dBFS (always on) |
| REC MASTER | 60-second recording of the post-FX mix → `mastersex\masterexpN.mp3` |

## Recording & files

- Takes live in `Loops\` as `ch1.1.mp3`, `ch2.1.mp3`, … — channel index + take number.
- Master takes live in `mastersex\` as `masterexp1.mp3`, `masterexp2.mp3`, …
- MP3s are encoded with the bundled **LAME 3.100.1** at 24 kbps, MPEG-2 Layer III, 22050 Hz — intentionally small and crunchy, like the rest of the vibe.

## Requirements

- Windows 7 or later (x64)
- .NET Framework 4.8 (ships with Windows 10/11)
- Any wave input device (microphone, line-in, Stereo Mix, …)
- **No SDK, no NuGet, no installer** — the whole app is VB.NET compiled with the Framework's `vbc.exe`

## Building from source

Double-click `build.bat`, or run it from a console:

```bat
build.bat
```

That invokes `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\vbc.exe` (falling back to the 32-bit Framework path) against the VB sources in this folder and produces `LooperStation.exe` next to the sources.

### Verification modes

```bat
LooperStation.exe /selftest   :: 44 DSP & pipeline tests -> selftest.txt
LooperStation.exe /autotest   :: full record/play/save/master loop -> autotest.txt
```

## Repository layout

```text
LUPS-GitHub/
├─ README.md
├─ screenshot.png
├─ build.bat                 one-click build with the Framework compiler
├─ *.vb                      all sources (engine, UI, DSP, tests)
├─ WinmmInterop.vb           waveIn/waveOut P/Invoke layer
├─ AudioEngine.vb            render engine, channel state, master bus
├─ AudioFiles.vb             WAV capture + LAME MP3 encoding
├─ Denoiser.vb               spectral subtraction denoiser
├─ DelayFx.vb                delay / ping-pong lines
├─ LoopGen.vb                loop generator & seam continuity
├─ FloatRing.vb              ring buffers used by the engine
├─ GreenTrackBar.vb          terminal-green thumb trackbar
├─ ChannelRow.vb             one channel's UI strip
├─ StationForm.vb            the main window
├─ SelfTest.vb / AutoTest.vb headless verification modes
├─ lame.exe / lame_enc.dll   LAME 3.100.1 x64 (RareWares build)
├─ LAME-NOTICE.txt           LAME licensing terms
├─ Loops/                    recorded loop takes (MP3)
└─ mastersex/                master take recordings (MP3)
```

## License notes

The LAME encoder binaries are the unmodified **LAME 3.100.1** distribution build from RareWares and remain under the **LGPL** — see `LAME-NOTICE.txt`. The rest of the project is a personal looper; use it, fork it, tweak it, plug it into your own rig.
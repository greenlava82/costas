# Troubleshooting

Start with the status lights in the top bar, beside the clock (**Radio**, **Audio**, **QRZ**, **PSK Reporter** and the
other connections). Hover for their names; click for each one's detail and **Open Diagnostics**.

## Diagnostics

**☰ › Diagnostics** shows what Costas is doing right now: version, data folder, the decoder in use, decode time and
median DT of the last slot, clock offset, audio dropouts, input level, the radio and its last transmit meters, the
state of each service, the QRZ upload queue and the country file version.

**jt9 runs** says how the decoder runs. Normally it stays running between slots. If it says *jt9 starts for each
slot*, the reason follows: usually a `jt9` from a WSJT-X version other than 2.7 or 3.0, which Costas cannot feed
directly. Decoding still works then, but portable calls show as `<...>`, decodes arrive later and SuperFox signals
are not decoded. Use the `jt9` that comes with Costas (clear **jt9 decoder** in [Settings](settings.md)) to fix it.
**jt9 starts** counts how often the decoder was started; more than two means it keeps stopping.

![Diagnostics](images/diagnostics.png)

**Save diagnostics bundle** writes a zip of the logs and settings, with your QRZ key and password removed, plus the
CAT log below as `cat-log.txt`. Attach it when you report a problem on
[GitHub Issues](https://github.com/somedudenamedtony/costas/issues).

### CAT log

The **CAT log** tab lists every command Costas sent to the radio and what came back, newest at the bottom, with times in
UTC. It covers radios controlled through Hamlib (rigctld, including FLRig and other network models) and DXLab
Commander; with no radio set up, or a VOX-only radio, there is nothing to log.

```
21:59:16.120 control  > f  < get_freq: | Frequency: 14074000 | RPRT 0  (35 ms)
21:59:16.640 meters   > l SWR  < get_level: SWR | 1.2 | RPRT 0  (18 ms)
21:59:21.010 reads    > t  ! no answer in time  (5000 ms)
21:59:21.300 rigctld  rig_open: error = IO error
```

- `>` is the command sent and `<` the answer. `!` marks a command that failed, with the reason.
- **control** carries frequency, mode and PTT changes, **meters** the readings while you transmit, and **reads** the
  regular frequency and PTT reads. **rigctld** lines are messages Hamlib wrote on its own, such as why it could not
  open the radio's port. **shared** lines are other programs using [Share the radio](settings.md#share-the-radio):
  each one connecting and leaving, and every command Costas refused because it would have changed the radio.
- The list follows the radio while the tab is open. **Pause** stops it moving so you can read or select lines; **Copy**
  puts the whole log on the clipboard; **Clear** empties it.

The log keeps the last 2,000 lines in memory only. Nothing is written to disk and it starts empty each time Costas
starts, so open it, or save a bundle, while the problem is happening.

## The radio

### "Radio not connected · No radio set up"

![No radio set up](images/no-radio.png)

Costas has no radio configured, so it receives nothing and refuses to transmit. Click **Station setup** in the
banner and go through the [Radio step](setup.md#2-radio-cat-and-ptt).

### The radio was switched off while Costas was open

Many radios (the FT-710, FT-991A, IC-7300 and others) take their USB audio and serial port with them when they are
switched off. Costas shows **Radio** and **Audio** red, and may say "The audio output stopped (The audio device has been
disconnected…)". Leave Costas open and switch the radio back on: within about 15 seconds of Windows finding the radio
again, Costas reopens the audio input and output and reconnects to the radio by itself, and the message goes away.
This also works when Costas was started with the radio off. Nothing is sent when the radio comes back.

If it does not come back, the radio may now be on a different USB socket or COM port (Windows gives it a new name):
open **Station setup** and pick the radio's devices again.

### Test connection says "No serial ports were found"

Windows does not see the radio's USB serial port. Check the USB cable, that the radio is on, and that the radio's USB
driver is installed (for Icom, the *Icom USB driver*; for Yaesu, the *Virtual COM port driver*). In Windows Device
Manager the radio should appear under **Ports (COM & LPT)**.

### Test connection says "No answer from the radio"

The port opens but the radio does not reply.

- Check the **Model** is right.
- Set **Speed (baud)** to match the radio's CAT/CI-V baud rate menu, or leave it on **Automatic**.
- Icom: **CI-V USB Echo Back** must be **OFF**. If the radio's CI-V address is not the model's default, enter it in
  **Hamlib settings**, for example `civaddr=0x94`.
- Close any other program that uses the port: WSJT-X, JTDX, Flrig, N1MM+, the radio maker's utility. Only one
  program can open a COM port.
- FlexRadio with SmartSDR CAT COM ports: choose **Kenwood › TS-2000**, not **FlexRadio › 6xxx**. Hamlib's FlexRadio
  6xxx model only connects over the network, so it never talks to a COM port. See
  [FlexRadio in Station setup](setup.md).

### The radio does not key, or keys but sends nothing

Use [Station setup › Transmit test](setup.md#4-transmit-test) into a dummy load:

- **No TX at all**: check **Transmit (PTT)**. Most USB radios want **CAT command**. If your interface keys with a
  serial line, choose **RTS** or **DTR**. With **VOX**, VOX must be on in the radio.
- **TX light on, no power out**: the audio is not reaching the radio. Check **Output (audio to the radio)** is the
  radio's USB audio device. Set the radio's data mode input to USB (on an IC-7300: *DATA MOD* = *USB*) and use USB-D
  mode. On an FT-710: *DATA MOD SOURCE* = *REAR*, *REAR SELECT* = *USB*, and DATA-U mode. If the output device is muted
  or at zero volume in Windows, Costas refuses to transmit and says so; unmute it and set its volume to 100.
- **Meters read "≤5 W"**: some radios (the FT-710 among them) cannot report less than 5 W, so "≤5 W" while the radio's
  own PO meter reads 0 means no power is going out. Check the audio as above.
- **"PTT release failed … RPRT -1" or "rigctld lost its connection to the radio"**: Hamlib lost the radio's serial
  port, usually because the radio's USB connection dropped. Costas restarts rigctld to reconnect. If it happens while
  transmitting, RF is probably getting into the USB cable: test at low power, add clip-on ferrites at both ends of the
  USB cable, check the antenna's choke or ground, and turn off Windows' USB selective suspend.
  If you had already exchanged reports, Costas keeps the contact: the other station's `RR73` still logs it, and
  ++ctrl+r++ sends your last message again once the radio is back.
- **Transmit stops a few seconds in at high power, with "PTT release failed" or "rigctld is not running"**: RF is
  getting into the CAT (USB) cable and garbling the radio's replies. Costas now shrugs off an odd unanswered read while
  it transmits: only three in a row, a refused command or rigctld stopping ends the transmission, and the live meters
  pause for 15 s after a failed meter read so the cable carries less. If it still stops, fix the RF: clip-on ferrites
  on the USB cable at both ends (several turns through a mix-31 core works best on HF), a common-mode choke at the
  antenna feed point, a short USB cable straight to the computer (no hub), and Windows' USB selective suspend off.
  Dropping the power until it stops cutting out confirms it is RF. The log (☰ › Report a problem…) shows each
  failed read as "Radio read failed".
- **"The radio did not answer the transmit command within 2 s"**: Costas waits for the radio to confirm it has keyed
  before any audio goes out, so a slow answer starts the message a little late instead of cutting off its start. No
  answer at all means the radio link is stuck: check the USB cable and the radio indicator, then try again.
- **Audio lists blank in Station setup**: the saved device is not plugged in right now (the radio is off, or its USB
  dropped). Costas keeps your choice and finds the device again, by name if Windows gives it a new id.
- **"The radio cannot report whether it transmitted"**: some radios do not report PTT state over CAT. Watch the TX
  light instead.

### SWR or ALC warning after a transmission

The meters in the bottom bar (or on an instrument skin's faceplate) show SWR in orange or red, or ALC as *High*. Hover
for advice.

- **SWR 2 or more**: check the antenna and tuner. At 3 or more, fix it before sending again. If the SWR stays at 3 or more while Costas sends, it stops the transmission itself and the bottom bar says *Transmit stopped: SWR …* (Settings › Transmitting turns this off).
- **ALC 50% or more**: the audio is overdriving the radio and the signal will be distorted. With automatic
  level on, Costas has already lowered its level for the next transmission and the advice says by how much; it
  settles within a few transmissions. With it off, lower **Settings › Transmitting › Audio level** or the radio's USB
  audio input level until ALC barely moves.

### Automatic level keeps rising but ALC never moves

Automatic level stops 6 dB above the level you typed in Settings. If ALC still reads nothing there, the audio may not
be reaching the radio: check the audio output device in Station setup, that the radio takes its transmit audio from
USB in data mode, and the radio's USB audio input level. The app log notes when the level reaches its highest.

### The radio keys but sends no audio (no power out)

Look at **Settings › Transmitting › Audio level**. If it reads -40 dB or close to it, automatic level was walked down by a
fault in versions before 0.1.0.336 that sometimes read the SWR meter as ALC. Later versions clear such levels when
they start; you can also type your usual level (for example -6) there and press Save. If the level looks normal, check the
audio output device in Station setup and that the radio takes its transmit audio from USB in data mode.

### The FlexRadio amplifier or tuner button doesn't appear

Open **Settings › Station** and read the line under **FlexRadio amp and tuner**; it says what is wrong. The usual causes:

- **Nothing under the box:** no address is set. Type the radio's IP address and press Save
  ([FlexRadio amplifier and tuner](settings.md#flexradio-amp-and-tuner)).
- **Could not reach the radio:** check the address against SmartSDR (**Settings › Radio Setup › Network**). The
  radio's address may have changed if the router hands out addresses; reserve one for it. The computer and the radio
  must be on the same network (not a guest Wi-Fi, and not through a VPN).
- **Connected, but it reports no amplifier or tuner:** they aren't paired with the radio. Pair them in SmartSDR first;
  Costas sees what SmartSDR sees.
- **Not while replaying recordings:** Costas was started with `--simulate`, which never connects.

If the button is there but a click does nothing, look under the buttons for the reason, then save a diagnostics bundle
(**☰ › Diagnostics**) and send it with a problem report. The log in it has what the radio said.

### After a band change the dial is a few hundred hertz off

Some radios, such as the FTDX10, move the dial when the mode changes to DATA-U, so a band change could land on
7.073 300 instead of 7.074 000. Costas now sets the frequency, then the mode, then the frequency again, so the dial ends
where it should. If you change the mode on the radio yourself afterwards, the radio may move the dial again: pick the
band again in Costas to put it back.

## Receiving

### No decodes

If nothing has decoded for two slots, the [Why it's quiet](operate.md#why-its-quiet) line on the Operate screen
already says what Costas thinks is wrong:

| The line says | What to do |
| --- | --- |
| *no audio is arriving from the radio's sound device* | Check the USB cable and that the radio is on; close any program holding the device |
| *the radio's sound device sends only silence* | Turn up the radio's USB audio output and check it is not muted, in the radio or in Windows |
| *the receive audio is too quiet* | Turn up the radio's USB audio output or the computer's recording level until Setup's input meter sits in the shaded band |
| *the receive audio is clipping* | Turn the same levels down |
| *the dial is on 14.090, not the usual FT8 frequency* | Click **Go to 14.074**, or tune back yourself. Ignore it if you moved on purpose (a DXpedition off the usual frequency) and are waiting for it |
| *the radio is in LSB, and FT8 needs USB data* | Set USB data (DATA-U, USB-D) on the radio, or click **Go to 14.074**, which sets it |
| *the decoder (jt9) is not running* or *is not working* | Open Diagnostics for the decoder's state. *jt9 not found*: clear **jt9 decoder** in Settings › Advanced to use the copy that comes with Costas, or reinstall Costas. On Linux older than Debian 13 or Ubuntu 24.04, install `wsjtx` |
| *your clock is 3.1 s off* | Sync the computer's clock, or turn on **Clock correction** in Settings › Transmitting |
| *Audio, dial, radio mode, decoder and clock look right* | The band may simply be quiet or closed. Try another band; the band menu shows where stations near you are heard |

If there is no line, or it does not help:

1. Check **Audio** is green and the input is the radio's USB audio device (Station setup › Audio). The input meter
   should sit in the shaded band.
2. Check the radio is on an FT8 frequency (14.074 MHz on 20 m) in USB or USB-D, with a wide enough filter (about
   3 kHz).
3. Check your clock. **Raw decodes › DT** should be near 0. If decodes appear but DT is large, or nothing decodes on
   a busy band, sync the Windows clock (**Settings › Time & language › Date & time › Sync now**).
4. If another program has the audio device in exclusive mode, close it. In Windows sound settings you can also untick
   *Allow applications to take exclusive control of this device* for the radio's device.

### The status line says the receive audio is silent or clipping

Costas keeps an ear on the radio's audio while it runs. When something is clearly wrong for half a minute of receiving
(time spent transmitting does not count), the status line says so in amber:

| Message | Cause and fix |
| --- | --- |
| *No audio is arriving from the radio's sound device* | The USB cable came loose, the radio or PC went to sleep, or another program took the device. Check the cable and the radio; Costas reopens the device when it comes back |
| *The radio's sound device sends only silence* | The radio's USB audio output is turned down to zero or muted, or Windows muted the recording device |
| *The receive audio is clipping* | The audio is too loud and being cut off, which costs decodes. Turn down the radio's USB audio output level or the computer's recording level until the Setup input meter sits in the shaded band |

The message goes away by itself five seconds after the audio is good again. A quiet band is not reported.

### Everyone shows as "New call"

Costas does not know your log yet. Add your QRZ logbook API key in [Settings › Logbooks › QRZ](settings.md#qrz) and press
**Sync with QRZ now** in the Log view, or import an ADIF file from your previous logger.

## Transmitting is refused

| Message | Cause and fix |
| --- | --- |
| *Your clock is off by 2.4 s. Transmitting is blocked above 2 s.* | Sync the Windows clock. With **Clock correction** on, Costas fixes this itself once a time server answers; if it cannot reach one, or the clock is off by more than a minute, it can't. The limit is in Settings › Transmitting › Clock limit |
| *Stopped by watchdog* | You had not touched the app for 6 minutes (3 from the phone). Any contact being answered was finished first. Click Call or Call CQ again |
| *Not sent: your General licence allows data on 20 m only on 14.025-14.150 MHz, and this signal would take …* | The signal (dial plus audio offset, plus its width) is outside the part of the band where your US licence class may send data. Tune or move the offset back inside the limits it gives; Costas never moves it for you. If the class is wrong, or you are licensed outside the US, change **Settings › Station › US licence class** (Not US checks only the band limits) |
| *Not sent: your Technician licence doesn't allow data on 20 m, so the band is receive only for you* | A Technician may send FT8 and other data only on 10 m (28.000 to 28.300 MHz), 6 m and 2 m. You can listen on the band; to transmit, change band. If you hold a higher class, choose it in **Settings › Station › US licence class** |
| *… cannot be sent …* | The message cannot be encoded exactly as shown, for example a callsign or free text FT8 cannot carry. Costas never changes a message silently; shorten or change it |
| No radio set up | See *Radio not connected* above |

![A transmission refused by the licence class](images/refused-licence-class.png)

## QRZ

| Problem | Fix |
| --- | --- |
| *The QRZ logbook key was refused* | Copy the API key again from your QRZ Logbook's Settings. It belongs to one logbook; check it is the logbook for your current callsign |
| Names and locations never appear | Lookups need your QRZ **username and password**, not the API key. Full details need a QRZ XML subscription |
| *Upload failed · Retry* | Click **Retry** in Worked this session. *Waiting to upload · retrying* means Costas is still retrying by itself |
| *QRZ refused the contact* | Diagnostics shows the reason QRZ gave. A contact already in your QRZ logbook is one common cause |

Costas works fine without QRZ: the list then ranks by signal only.

## eQSL

**Sync inbox now / test login** in Settings › Logbooks › eQSL shows what eQSL itself answered, in quotes.

| Problem | Fix |
| --- | --- |
| *eQSL said "Error: No such Username/Password found"* | The username is your eQSL callsign. Check it and the password by signing in at eqsl.cc |
| *eQSL said "Error: No such Callsign found"* | eQSL has no account for that username. Use the callsign your eQSL account is under |
| A message about QTH or multiple accounts | Copy the **QTH nickname** exactly from your eQSL account. It is needed when one callsign has several locations |
| *eQSL: 0 inbox cards* | The login worked and your eQSL inbox is empty |

## PSK Reporter shows "unavailable"

The live feed uses MQTT over TLS on TCP port 1884 (`mqtt.pskreporter.info`). Some networks and firewalls block it.
Costas then falls back to querying PSK Reporter every 5 minutes, shown as *PSK Reporter · updated 6 min ago*. If both fail, Chance comes from the signal alone and
Reach stays empty; everything else still works.

## The status line says "Something went wrong"

Costas hit an error it did not expect, for example from a driver. It stops transmitting as a precaution and keeps
running. Carry on, and if it happens again, save a diagnostics bundle (**☰ › Diagnostics**) and report it as below.

## Windows says "Windows protected your PC"

SmartScreen shows this for programs it does not know, and Costas is not code-signed yet (*Unknown publisher*).
Click **More info**, then **Run anyway**. See [Install](install.md#download).

## Windows says the app was blocked, with no "Run anyway" {#smart-app-control}

Windows 11's **Smart App Control** (Windows Security › App & browser control) blocks programs that are not
code-signed, and unlike SmartScreen it offers no way past. Costas is not signed yet, so on a PC with Smart App Control
on, the installer, Costas itself or an update can be blocked: you see *"Smart App Control blocked an app that may be
unsafe"*, or Costas simply does not open.

- Until signed releases are out, Costas runs on such a PC only with Smart App Control switched **off** in Windows
  Security. Windows does not let you switch it back on without resetting the PC, so decide with that in mind.
- Development builds (**Settings › Updates › Update channel**) are signed only when a release is; on a PC with Smart App Control
  stay on releases.

## An update shows no Updating Costas window

Costas closes, a minute or so passes, and it opens again with no **Updating Costas** window in between. That is
usually an old copy installed for all users in `C:\Program Files\Costas\` starting from an old Start menu or desktop
shortcut: it is too old to have that window, and it reinstalls the current Costas in full. Click **Remove old copy**
in the bar Costas shows, or remove the Costas with the old version number in **Settings › Apps**. Unpin any taskbar
icon that opened the old copy and pin Costas again once it is running.

## Costas does not open after an update {#costas-does-not-open-after-an-update}

The *Updating Costas* window changes to **Costas did not open** and brings you here when the new version has not
appeared within a few minutes.

1. Start Costas from the Start menu. If it opens, the update was only slow; nothing more is needed. If it opens as
   the **old** version, the update bar says the update did not install; try it once more.
2. If Windows blocks it, see [Smart App Control](#smart-app-control) above. An antivirus program can do the same:
   look in its quarantine for `Costas.dll` or `Costas.exe`.
3. Otherwise download the installer from the [latest release](https://github.com/somedudenamedtony/costas/releases/latest)
   and run it over the top. Your log and settings are kept; they live in a different folder from the program.
4. Still stuck: the update log is in `%LocalAppData%\Costas\logs`. Send it with a note through GitHub Issues.

## Starting Costas does nothing

Only one copy of Costas runs at a time, because two would fight over the radio, the sound card and the log. Starting
it again brings the open window to the front instead. If no window appears, Costas may still be closing, or stuck:
wait a few seconds and try again, or end **Costas** in Task Manager.

## The status line says settings could not be read or saved

Costas keeps a copy of your settings from the previous save. If the settings file is damaged it starts from that copy
and says so; the damaged file is kept as `settings.json.bad` in the data folder. If settings cannot be saved
(another program, such as a sync client or antivirus scan, holds the file), your changes still apply until Costas
closes and it tries again on the next change. See also [Backups](log.md#backups).

## Report a problem or send feedback

**☰ › Report a problem…** sends a note straight to the developer: a bug, something confusing, or an idea.

![Report a problem](images/report-a-problem.png)

Write what you were doing, what you expected and what happened instead. Your radio model helps too. Then choose what
goes with it:

- **Your email** (optional). Fill it in if you would like a reply; leave it empty to send anonymously.
- **Include the app version and operating system** (ticked). One line such as *Costas 0.1.0.280 · Windows 11 · X64*.
- **Include the recent log** (not ticked). The last 200 lines of Costas's own log. It is the most useful thing for a
  bug, but it can contain your callsign, frequencies and the stations you worked, so it is only added when you tick it.
  Passwords and API keys are removed first.

Nothing else is sent: not your log of contacts, your settings, or your callsign unless you type it or tick the log.

**Send** delivers the report over the internet in a second or two; you need to be online. **Open in email** opens your
own mail program with the report filled in, so you can read it and send it yourself (the log is too long for that
route; use **Copy** and paste it in). **Copy** puts the whole report on the clipboard for an email or a GitHub issue.

## Still stuck

Use **☰ › Report a problem…**, or open an issue on [GitHub](https://github.com/somedudenamedtony/costas/issues) with
what you did, what you expected, what happened, your radio model, and the diagnostics bundle.

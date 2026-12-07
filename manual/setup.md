# First-run setup

The first time Costas starts it opens **Set up Costas**: six steps listed down the left. Every step can be skipped
with **Next** and revisited later from the menu (**☰ › Station setup**), so you can start receiving before
everything is connected.

Before you start, have the radio on, connected to the PC by USB, and tuned to an FT8 frequency such as 14.074 MHz
(USB or USB-D mode).

## 1. Station

![Setup step 1: Station](images/setup-1-station.png)

- **Callsign**: your call, as you send it on the air.
- **Grid**: your Maidenhead locator, 4 or 6 characters (for example `DN40` or `DN40dd`). It is sent in your
  messages and used to work out distance and bearing and to centre the maps.
- **Show distances in kilometres**: miles otherwise.

The step passes when both the callsign and grid are valid.

## 2. Radio (CAT and PTT)

![Setup step 2: Radio](images/setup-2-radio.png)

Costas controls the radio through Hamlib, the same library WSJT-X uses.

| Field | What to choose |
| --- | --- |
| **Manufacturer** and **Model** | Your radio, from Hamlib's list (for example Icom › IC-7300) |
| **Port** | The radio's COM port. Leave it on **Find automatically** and Costas tries every port at once |
| **Speed (baud)** | **Automatic** tries the common rates. Or pick the rate set in the radio's menu |
| **Transmit (PTT)** | How the radio is keyed, below |
| **PTT port** | Only for RTS or DTR keying: the serial port whose line keys the radio, if it is not the CAT port |
| **Hamlib settings** | Optional. Extra Hamlib settings as `name=value` pairs separated by commas, below |

### Find my radio

Not sure of the model, port or speed? Plug the radio in, switch it on and press **Find my radio**. Costas asks every
serial port, at 38400, 19200, 115200, 9600 and 4800 baud, which radio is there, then fills in the manufacturer, model,
port and speed, and tests the connection. It shows what it found, for example
*Found Icom IC-7300 on COM3 at 115200 baud, CI-V address 94h*.

- **Kenwood, Yaesu and Elecraft** radios are asked with the CAT command `ID;`. Recent Yaesu (FT-710, FTX-1, FT-991A, FTDX10,
  FTDX101 and others), Kenwood (TS-480, TS-590S and SG, TS-890S, TS-990S, TS-2000) and Elecraft (K3, K3S, KX2, KX3, K4)
  radios answer it.
- **Icom** radios are asked for their CI-V transceiver ID. If you changed the radio's CI-V address from the factory
  one, Costas fills in **Hamlib settings** with `civaddr=` and the address it answered on (it only changes that box
  when it is empty or holds nothing but a CI-V address).
- It only asks questions: it never tunes, switches or keys the radio, and keeps the port's RTS and DTR lines off.
  It takes about 4 seconds for each port; **Stop** ends it.
- A port another program holds (WSJT-X, flrig, the radio's own software) is named so you can close that program.
- Older radios (FT-817, FT-857, FT-897, older Icoms without the ID command) and radios set to hardware handshaking
  do not answer this question. Choose the model by hand and press **Test connection**, which also finds the port and
  speed.

### Yaesu FTX-1

Choose **Yaesu › FTX-1**, or let **Find my radio** find it (every FTX-1 answers the same, whichever head it has).
Use the radio's **Enhanced** COM port (CAT-1) with the speed set in its **CAT-1 RATE** menu (38400 by default), and
set **RADIO SETTING › MODE DATA › MOD SOURCE** to **USB** so transmit audio comes from the computer. Costas keys the
radio over CAT and uses DATA-U.

- **Windows:** Costas brings two copies of Hamlib. The FTX-1 needs Hamlib 4.7 or newer, so Costas runs it on the
  Hamlib 4.7.2 it includes; every other radio stays on Hamlib 4.6.5, because Hamlib 4.7.1 and later slow the FT-710
  down. If you set a **Hamlib folder** in **Settings › Advanced**, that copy is used for every radio, the FTX-1 too.
- **Linux:** Costas uses the Hamlib your distribution installs, and many still package an older one without the
  FTX-1. Setup then says the FTX-1 needs Hamlib 4.7 or newer. Install a newer Hamlib and choose its folder in
  **Settings › Advanced › Hamlib folder**.
- **Power:** on the field head alone (up to 6 W on its battery, 10 W on 12 V), Hamlib reads and sets the power as a
  share of the head's own maximum but turns it into watts as if the radio gave 100 W. Rather than show 100 W for 10 W
  or set 0.5 W when you ask for 5 W, Costas leaves the power box and the power meter off. Type the head's top power
  (10, or 6 on the battery) in **Settings › Station › Radio's top power** to use the power box. With the Optima/SPA-1
  amplifier (5 to 100 W) power works as on other radios.
- **Tune** starts the tuner only with the Optima/SPA-1; the field head has none.
- Hamlib lists the FTX-1 as Beta. Costas has been checked against Yaesu's FTX-1 CAT manual (frequency, DATA-U mode,
  CAT PTT, ALC, SWR and power meters), not yet on a real FTX-1. If something does not work, please report it with
  **☰ › Report a problem**.

If Hamlib Launcher or another program already runs rigctld, choose **Hamlib › NET rigctl**.
Enter its listening address in **Server (host:port)**, for example `127.0.0.1:4532` for a server
on this PC. Keep the launcher running: it owns the radio's COM port and sets the radio model
and baud rate. Costas connects over TCP, so it does not check or scan COM ports or baud rates.

If flrig controls the radio, choose **FLRig** as the manufacturer, then enter flrig's XML-RPC address in
**Flrig server (host:port)**. Costas fills in flrig's default, `127.0.0.1:12345`; change it when flrig
runs on another PC or listens on another port (flrig's *Config › Setup › Server* page shows both).
Keep flrig running: it owns the radio's COM port. TRXManager and ACLog work the same way.

If you use the DXLab Suite, choose **DXLab** as the manufacturer and **Commander (DX Lab Suite)** as the model, and keep
Commander running: it owns the radio's COM port, so DXKeeper, SpotCollector and DXView keep following the radio while
Costas works. The address is `127.0.0.1:52002`, which is Commander's *Base Port* (52000 by default, on Commander's
*Network Service* settings) plus 2. Set **Transmit (PTT)** to **CAT command** to key through Commander, or to VOX.
Commander has no power, meter or tuner commands, so Costas cannot read power or meters or start the tuner through it.

**FlexRadio (6000 and 8000 series): one click.** When a FlexRadio is on your network, the Radio step shows it at the
top under **Found on your network**, for example *FLEX-8600 “Shack” at 192.168.1.20*. Press **Use this radio**. Costas
asks the radio which slice you transmit on, chooses Hamlib's **SmartSDR Slice** model for it with the radio's address,
sets **Transmit (PTT)** to **CAT command**, picks the DAX audio devices (SmartSDR DAX's *DAX Audio RX* and *DAX Audio TX*
on Windows, RimuDAX's *rimu.dax.rx1* and *rimu.dax.tx* on Linux) and runs **Test connection**. Nothing is transmitted.
Start SmartSDR (or RimuSDR) and its DAX first so the slice and audio devices exist. If no radio shows up (a firewall
can block the radio's announcements, which arrive on UDP port 4992, or the radio is on another network), set it up
by hand as below. On Linux with a firewall such as ufw, `sudo ufw allow 4992/udp` lets them through.

By hand: if you made COM ports in **SmartSDR CAT**, choose
**Kenwood › TS-2000** and the SmartSDR CAT port as **Port**. SmartSDR CAT's COM ports answer as a TS-2000, and their
baud rate does not matter. If you also made a PTT port in SmartSDR CAT, choose **RTS line on a serial port** under
**Transmit (PTT)** and pick it as **PTT port**; otherwise leave **CAT command**. Hamlib's own **FlexRadio › 6xxx**
model connects only over the network, to a TCP port set up in SmartSDR CAT, so Costas shows an address box for it
instead of a COM port. The **SmartSDR Slice A** to **H** models talk to the radio itself: enter the radio's IP address
with port `4992`.

FlexRadio on Linux, with RimuSDR instead of SmartSDR: **Use this radio** does all of this; by hand, Costas needs
RimuSDR's audio devices and a way to control the radio.

1. In RimuSDR, put the slice you operate on DAX channel **1** and turn its **DAX** button on.
2. In RimuDAX, choose **DAX** mode (not TCI) with **TX** and **RX1** enabled. Its audio devices exist only in DAX mode.
3. Radio control, either way:
    - **Straight to the radio (simplest)**: choose **FlexRadio › SmartSDR Slice A** (B, C… for another slice) and enter
      the radio's IP address with port `4992`, for example `192.168.1.20:4992`. Nothing else needs to run. Leave
      **Transmit (PTT)** on **CAT command**. These models need Hamlib 4.6 or newer (Debian 13 and Ubuntu 25.04 have it).
    - **Through RimuCAT**: in RimuCAT, add a port with protocol **Hamlib** (TCP port `4532`) for that slice and keep
      RimuCAT running. In Costas, choose **Hamlib › NET rigctl** with `127.0.0.1:4532` and **CAT command**. If Test
      connection says *Nothing is listening*, that port is not set up or RimuCAT is not running. If it says the address
      *accepted the connection* but the radio did not answer, RimuCAT is there but not answering Hamlib: use the
      direct route above.
4. In the audio step, choose **rimu.dax.rx1 (PulseAudio)** as **Input** and **rimu.dax.tx (PulseAudio)** as
   **Output**. With the default devices, Costas transmits into your speakers while the radio, keyed, sends silence.

Costas does not speak TCI, so the "TCI Client" choice other programs offer for RimuDAX's TCI mode is not used.

A PowerGenius XL amplifier or TunerGenius XL tuner paired with the radio works with any of these: after setup, type the
radio's IP address in **Settings › Station › FlexRadio amp and tuner**
([how](settings.md#flexradio-amp-and-tuner)).

PTT choices:

- **CAT command (most radios with USB)**: Costas tells the radio to transmit over the same cable. Use this for an
  IC-7300, IC-705, FT-991A, TS-590 and most modern radios.
- **RTS line on a serial port** or **DTR line on a serial port**: for interfaces that key with a serial control line.
  If the interface has its own COM port for keying (a separate PTT cable, or the second port some radios and
  interfaces add), choose it in **PTT port**. Otherwise leave **Same as the CAT port**.
- **VOX (the radio keys on audio)**: the radio keys itself when audio arrives. Turn VOX on in the radio.

**Hamlib settings** is for radios that need more than the model and port. The common one is an Icom radio whose CI-V
address has been changed in its menu: enter `civaddr=` and the address, for example `civaddr=0x94` (the IC-7300's
default is 0x94, so you only need this if yours is different). Separate several settings with commas, for example
`civaddr=0x94,retry=3`. Leave it empty if you don't need it.

**Switch the radio on when Costas starts** and **Switch the radio off when Costas closes** (both off) are for a radio on
a serial or USB port; they are hidden for network models such as FLRig, whose own program owns the radio.

- Switching on asks Hamlib to wake the radio as it connects (Hamlib's `auto_power_on`), on start-up and whenever the
  radio is set up again. It works on Icom, Yaesu and Kenwood radios whose CAT port still answers while the radio is
  off. Many radios' USB ports go dark when the radio is switched off, so those can be switched off this way but not on.
  Start-up waits up to 30 seconds for the radio to wake.
- Switching off sends Hamlib's `set_powerstat 0` as Costas closes, after any transmission has stopped. It is skipped
  when Costas closes to install an update (it reopens straight away), and Costas waits at most 5 seconds for the radio.
- Neither ever keys the radio.

Press **Test connection**. Costas checks each part in turn and shows a ✓ or ✗ line for each, with what to fix:

![Test connection with no radio plugged in](images/setup-2-radio-test.png)

When it works you see the radio's dial frequency and mode read back, for example
*The radio answered: 14.074.000 MHz USB-D*. **Test connection never keys the radio.** Keying is checked in step 4.

If you press **Next** with the port still on **Find automatically**, Costas runs the test for you first, because a
radio with no port cannot be opened. If it still cannot find the radio, the results stay on screen; press **Next**
again to carry on and set the radio up later.

!!! tip "Close other radio programs first"
    Only one program can use a COM port at a time. If WSJT-X, JTDX, Flrig, N1MM+ or the radio maker's own utility is
    running, close it before you test. When Costas searches every port it names any port another program is holding.
    The exception is a program you chose as the radio (flrig, DXLab Commander, or a rigctld server for NET rigctl): keep
    that one running.
    A logger or rotator program that only needs to follow the radio can read it through Costas instead: see
    [Share the radio](settings.md#share-the-radio).

**No CAT cable?** Tick **My radio has no CAT control: use audio and VOX only**. Costas then cannot read or set the
frequency, and keys the radio by VOX. Set the radio to the right frequency yourself.

## 3. Audio

![Setup step 3: Audio](images/setup-3-audio.png)

- **Input (audio from the radio)**: the radio's USB audio device, usually named *USB Audio CODEC* or after the radio.
- **Output (audio to the radio)**: the same device's output.

Choose the radio's device, not the computer's speakers or microphone. Costas never picks the Windows default
device by itself.

On Linux the list also has every PulseAudio or PipeWire device by name, marked **(PulseAudio)**: the radio's sound
card when PipeWire or PulseAudio holds it, and virtual devices other programs make, such as an SDR program's DAX
channels. **pulse**, **pipewire** and **default** mean "whatever the desktop's default is", usually the speakers, so
avoid them for the output.

Once you choose an input, the **Input level** meter moves. Aim for the shaded band (about -40 to -10 dBFS) with the
radio on a busy FT8 frequency. The text beside it tells you what it sees:

| Message | What to do |
| --- | --- |
| No audio is arriving from this device | It may be unplugged, or another program has it in exclusive mode |
| The device sends only silence | Wrong device, or the radio's USB audio output level is at zero |
| Too quiet | Turn up the radio's USB audio output level, or the computer's recording level (Windows Sound settings, or your Linux desktop's sound settings) |
| Too loud / Clipping | Turn either of those down |
| Good level | Hold it there for 5 seconds and the input passes |

**Check output** plays one second of silence to the output device to prove it opens. Nothing goes on the air.

## 4. Transmit test

![Setup step 4: Transmit test](images/setup-4-transmit-test.png)

!!! danger "This step transmits"
    Connect a dummy load or turn the power right down, and make sure the frequency is clear.

**Send test tone** keys the radio and sends a steady 1500 Hz tone for 2 seconds. Watch the radio's TX light and
power meter. Afterwards Costas shows whether the radio reported transmitting, and the ALC and SWR it read during
the tone, with a warning if either is high. Tick **The radio transmitted** if it did. You can skip this step.

With **Settings › Transmitting › Adjust automatically from the radio's ALC** on (the default), Costas uses the ALC
from this tone and every later transmission to set its own audio level, so you do not need to adjust it. With it off,
if ALC moves a lot, lower **Settings › Transmitting › Audio level** or the radio's USB audio input level until it
barely moves.

## 5. Clock check

![Setup step 5: Clock check](images/setup-5-clock.png)

FT8 needs your PC clock within about a second of UTC. Costas measures the offset against internet time. It never
changes your clock. Under 0.5 s is fine. If it is off by up to a minute, Costas corrects for it inside the app
(**Settings › Transmitting › Clock correction**), so you can carry on, though syncing the clock is still better: open
**Windows Settings › Time & language › Date & time** and press **Sync now**. Offline is fine too: once decodes arrive,
Costas estimates the offset from them, but it only corrects from internet time.

Transmitting is blocked while the clock is off by more than 2 seconds (the limit can be changed in
**Settings › Transmitting › Clock limit**).

## 6. QRZ and PSK Reporter

![Setup step 6: QRZ and PSK Reporter](images/setup-6-qrz.png)

All optional. QRZ has two separate services with two separate sign-ins:

- **QRZ logbook API key**: lets Costas read what you have worked and confirmed (so it knows what you need), and
  upload new contacts. Find it on qrz.com: open your Logbook, then its **Settings**, and copy the **API access key**.
  Press **Test key**.
- **QRZ username and password**: used only for callsign lookups (name, city, state, grid of other stations). The API
  key cannot do lookups. Full details need a QRZ XML subscription; without one QRZ returns fewer fields. Press
  **Test login**.
- **Upload the stations I hear to PSK Reporter**: shares your reception reports with other operators.

Your key and password are stored in Windows Credential Manager, never in a settings file or log.

Press **Finish**. If a logbook key was given, the first sync with QRZ starts and shows a progress count.

## After setup

The main window opens on [the Operate screen](operate.md). Within a slot or two you should see decodes. The status
lights in the top bar, beside the clock, show one dot each for **Radio**, **Audio**, **QRZ**, **PSK Reporter** and the
other connections: green for working. Hover for their names; click for the details and Diagnostics.

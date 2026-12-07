# WSPR

!!! note "Preview"
    WSPR is new. Receiving and reporting to WSPRnet have been tried on the air; the beacon's automatic power has only
    been tried on a simulated radio. Put the radio on a dummy load for your first beacon, and keep **Halt Tx** (Esc)
    in reach.

WSPR ("whisper") is a beacon mode for finding out which paths are open. Stations send their call, grid and power in a
2-minute transmission, very slowly, and receivers all over the world decode them far below the noise and report them
to [WSPRnet](https://www.wsprnet.org/). There are no contacts and nothing is logged.

Pick **WSPR** in the **Mode** menu. Costas tunes the radio to the band's WSPR frequency (14.0956 MHz on 20 m) in the
same data mode it uses for FT8, and the WSPR screen takes the place of Operate.

![The WSPR screen](images/wspr.png)

## Receiving

Costas decodes every 2-minute slot that starts on an even minute, with `wsprd` from WSJT-X (installed with Costas).
The **Heard** list shows each station: the time (UTC), band, call, grid, signal-to-noise ratio, drift, distance, the
power it reported, and its audio frequency. A slot that the band or dial changed during is dropped, as in FT8.

A station with a compound call or a 6-character grid sends part of its message with a short hashed form of its call.
Costas fills in the call once it has heard the station's full call; until then the row shows `<...>` and is not reported
to WSPRnet.

## Reporting what you hear to WSPRnet

Turn on **Settings › PSK Reporter and RBN › WSPRnet › Report the WSPR signals I hear to WSPRnet**. It is off until you
turn it on, and it is set for each station profile. Spots go to wsprnet.org under the callsign and grid of that
profile, a few at a time after each slot, and are kept and sent again later when WSPRnet cannot be reached. The line
above the Heard list says how many have been sent. Nothing is sent while Costas replays recordings.

## Sending a beacon

The beacon never starts by itself, and each **Start beacon** sends **one** transmission: Costas waits for the next
2-minute slot, sends for just under 2 minutes, and stops. Press **Start beacon** again to send another. **Stop
beacon**, **Halt Tx** (Esc) or a radio or audio fault stops it at once, and every transmit guard the other modes have
applies: band limits for your licence class, the clock check, and the Tx watchdog.

The message carries your callsign, your grid and the power you choose. A 6-character grid or a compound call (with a
`/`) needs a second message type, which Costas alternates the way WSJT-X does; tick **Prefer type 1 messages** to send
only the 4-character grid. A call or grid that cannot be sent exactly as shown is refused with the reason, never
changed.

### Power

Pick **Power** from the list WSPR allows, such as *500 mW (27 dBm)*. New station profiles start at 500 mW. That value
is what your message reports, and Costas sets the radio to give it:

- The radio is set to the whole watts at or just above the power, never below its lowest setting, and the rest is
  taken off the audio (up to 30 dB). For example, 500 mW on a radio whose lowest setting is 5 W is 5 W and 10 dB less
  audio. Its earlier power setting is put back when the beacon stops.
- The beacon does not start when the radio cannot reach the power, does not report its power, or does not confirm the
  watts Costas asked for. It says why and leaves the radio as it was. (This came from the air: a radio that ignored a
  request for 4 W stayed at 50 W.)
- This is worked out, not measured: the radio's meter cannot read such low power. It holds when **Transmit level** is
  set so the radio's ALC barely moves at full power, as for FT8. When the meter does read above its floor and shows
  more than the estimate, the screen warns that the audio is overdriving the radio.
- After a transmission whose measured power rounds to a different allowed value, a button offers to report that value
  instead. Only your click changes it.

To set the radio power and audio attenuation yourself, open **Advanced** and tick **Set radio power and attenuation
myself**. The message then reports the power you chose, whatever those settings give.

**Audio offset** places the signal inside the 200 Hz WSPR window (1400 to 1600 Hz). Settings can be changed while the
beacon is stopped.

## On the phone

The phone remote can switch the station to WSPR. Its WSPR card shows the beacon's state and power and starts or stops
the beacon, and the **Decodes** tab lists what was heard. While the beacon is on, the phone asks you to stop it before a
band or mode change.

## Leaving WSPR

Changing band or mode while the beacon is on asks first, then stops the beacon. Choose another mode in the **Mode**
menu to go back to the Operate screen.

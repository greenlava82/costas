# Making contacts

Costas runs the standard FT8 exchange for you, the same messages WSJT-X sends, so other stations cannot tell the
difference. You start every contact. The one exception is [Auto-call](operate.md#auto-call), which you switch on yourself: it then calls
down Next in line until you stop it or the watchdog does.

## Calling a station

Pick a station in **Next in line** and click **Call** (or double-click it, or select it and press ++enter++).
You can also double-click a CQ in [Raw decodes](raw-decodes.md).

If you click **Call** after your slot has started, the call still goes out in that slot, leaving out the part of the
message already past, up to 3 seconds late (FT4: never more than 3 seconds). Change this with **Late start for a click**
in [Settings › Contacts](settings.md#contacts). Later than that, it waits for your next slot.

### Switching to another station

Clicking **Call** on another station during a contact (FT8 and FT4) ends the contact you are in first: it is abandoned
as with **Abandon** and nothing is logged, unless it was already logged. A message to the old station that is on the
air is cut off, and the new station is called in this slot if there is still time, otherwise in your next slot.

During a contact a double-click on a row does nothing, so a stray double-click cannot end your contact. To make a
double-click switch stations as **Call** does, turn on **Double-click** in
[Settings › Contacts](settings.md#contacts). It works in Next in line and Repeats. ++enter++ never switches.
PSK and RTTY are unchanged.

The top card becomes the contact panel, and the red **ON AIR** banner shows while you transmit:

![Calling a station: on the air](images/contact-on-air.png)

| Part | What it shows |
| --- | --- |
| Caption | *Calling*, then *Contact in progress*, then *Logged* (or *Abandoned*, *No reply*, *In another contact*) |
| Callsign and need tag | Who you are working, and why you wanted them |
| Subline | Name from QRZ (once the lookup arrives), country or state, distance |
| **You sent** / **You received** | The signal reports, as they are exchanged |
| **Resend** | Sends the current step again in your next slot. ++ctrl+r++ |
| **Log now** | Logs the contact as it stands. Enabled once both reports are exchanged. ++ctrl+l++ |
| **Abandon (Esc)** | Stops transmitting and ends the contact without logging it |

### The conversation strip

Under the callsign, five boxes show the exchange. Yours sit higher, theirs lower:

![A contact in progress](images/contact-in-progress.png)

| Box | Means |
| --- | --- |
| Solid tinted | Done: *You · sent 20:04:45* or *F5RXL · received 20:05:00*, with the message |
| Red | Sending now, with seconds left |
| Outlined | What Costas is waiting for, and when it is expected |
| Dashed | Still to come |
| ×2 | That step was sent or received more than once |

If you need to jump ahead or back, click one of **your** upcoming boxes: Costas sends that message next.

A typical contact answering a CQ:

1. You: `F5RXL W7LIT DN40` (your grid, unless you turned **Send my grid** off)
2. Them: `W7LIT F5RXL -13`
3. You: `F5RXL W7LIT R-03`
4. Them: `W7LIT F5RXL RR73`. The contact is logged (and uploaded to QRZ) at this point.
5. You: `F5RXL W7LIT 73`, sent once as a courtesy (or `RR73`, see **Last message when answering** in
   [Settings](settings.md#transmitting)).

When the other station does not answer, Costas tries again, and gives up after the number of tries set in
**Settings › Contacts › Give up after** (4 by default). If they repeat themselves, Costas steps back and resends
what they missed.

If the station you called answers someone else before it has replied to you (it sends its report or grid to another
call), Costas stops calling it straight away. The panel shows *In another contact* for one slot with the reason under
the callsign, for example *F5RXL answered K1ABC instead. Stopped calling.* If you call a station that is already
exchanging reports with someone else, Costas sends nothing and the panel says *F5RXL is in a contact with K1ABC. Not
calling.* If they come back to you within 5 minutes, they
show in the Calling you bar with a **Resume** button, as below. A station that only signs off an earlier contact
(RR73, 73) or calls CQ again does not end your call.

To keep calling instead, as WSJT-X does, tick **Settings › Contacts › Station is busy › Keep calling a station
that is working someone else**. Costas then calls a station even when it is in another contact, and keeps calling one
that answers someone else, until it answers you, **Give up after** is reached, or you stop. Raise **Give up after** if
you want to wait out a whole contact.

After logging, the panel shows *Logged* for one slot and then goes back to the idle card and the band summary (or band strip on a small window). The station drops out
of Next in line (it is now worked on this band) and your tallies update:

![After logging](images/after-logging.png)

A **Logged** notice also appears in the bottom-right corner of the window, over the right-hand column so it never
covers the contact panel or Next in line. It names the call, what it was new for, where it is, the band and mode, the
power logged and the reports, and closes itself after 5 seconds with a bar counting down. Resting the pointer on it keeps it open;
**✕** closes it at once. It never takes the keyboard, so ++esc++ still halts. When you are running CQ and the next
caller takes over the panel straight away, the notice is how you see the last contact went in the log.

Click the notice to correct the contact before it leaves your PC: it opens in place with the call, grid, reports, name,
power and comment. **Save** stores the change and then sends it; **Cancel** sends it as logged. The contact is in your local
log from the start, but the upload to QRZ, eQSL and LoTW and the WSJT-X UDP "logged" message (GridTracker, other
loggers) wait until the notice closes, about 5 seconds, or for as long as the editor is open. An open editor does not
time out. If Costas closes while a contact is held, it is sent on exit.

## Calling CQ

Click **Call CQ** (or press ++ctrl+q++). Costas calls CQ in the parity set in **Settings › Contacts › Call CQ in**
(even or odd slots) until you click **Stop CQ**. A contact that has just ended (*Logged*, *No reply* and so on) leaves
the panel as soon as you click, so the boxes are clear for your CQ. A contact still in progress is kept and finished
first.

To call a part of the world, pick it in the dropdown beside **Call CQ**: **CQ** for everyone, **CQ DX** for stations
outside your country, **CQ NA**, **CQ EU** and the other continents, or **CQ POTA**. It applies from your next CQ,
and is the same setting as **Settings › Contacts › CQ**. The bottom of the same dropdown starts a
[contest](contests.md), which changes the exchange as well as the CQ.

When someone answers, Costas starts the contact with the first caller. Anyone else who calls you meanwhile waits in
the **Calling you** bar.

While nobody answers, the contact card counts your CQs: *Calling CQ · 5 with no answer*, and the status line reads
*Calling CQ. 5 CQs with no answer.* The count goes back to zero when a station answers (or you call one) and when
you start a new CQ run. It counts FT8 and FT4 CQs.

Calls on your [block list](#blocking-a-call) are never answered: Costas keeps calling CQ as if they had not called.

## Blocking a call

Some stations call you again and again on the same band. To stop working one there, click its call in Next in line
and choose **Block on 20 m** (your current band) in its details. The call leaves the station list, Next in line and
**Calling you** at once, Costas never answers it when you call CQ, and Auto-call and Call when free skip it. Portable
forms of the call (*ON4XYZ/P*) are blocked with it.

Raw decodes, the decode journal, ALL.TXT, PSK Reporter and other programs still get everything heard, so nothing is
hidden from your records. A contact already under way when you block the call carries on to its end, and you can
still call a blocked station yourself from Raw decodes.

To block a call on every band, in one mode only, or to unblock it, use
[Settings › Blocked calls](settings.md#blocked-calls).

## The Calling you bar

When a station calls you and you have not answered, a bar is pinned above the top card, outside the scrolling area,
so you cannot miss it:

![Calling you, during a contact](images/calling-you.png)

Each caller shows callsign, where, need tag and *Called you at 20:07:15 · +25*. Up to 5 callers, oldest first.

- While you are in a contact the button reads **Answer after this contact**. Click it and Costas answers that
  station as soon as the current contact ends (the button then reads *Will answer after this contact*).
- When you are not in a contact it reads **Answer** and answers in your next slot.
- To leave a caller unanswered, click the **✕** beside its button. Costas sends nothing; the station just leaves the
  bar, and **Answer all in turn** skips it. It stays off while it keeps calling you. If it goes quiet for 2 minutes
  and then calls you again, it comes back. Calling it yourself, or it answering your CQ, works it as usual. A late
  RR73 from a contact you stopped is still logged.

The same station also appears in Next in line with *Calling you* under Doing now and an **Answer** button, which does
the same thing.

**Answer all in turn**: tick **Settings › Contacts › Calling you › Answer all in turn** and, after each logged
contact, Costas answers the caller that has waited longest without a click, then the next, until nobody is left
waiting. A caller you marked **Answer after this contact** still goes first. It only moves on after a contact is
logged: if a station stops answering, Costas goes back to what it was doing and leaves the rest for you. Halt Tx stops
it, and so does the Tx watchdog when you have not touched Costas for its set time. It is off by default.

**Chime**: **Settings › Contacts › Calling you › Chime when a new station calls me** plays a short sound when a new
caller appears. It is off by default. It plays on the computer's default speakers, and stays silent if the default
device is the radio's audio device, so it can never go out over the air.

### Late replies and Resume

If you stop a contact (Abandon, Halt, or it ended with no reply, by the watchdog or because they answered someone else) and that station then replies
within 5 minutes, it shows in the bar with *Replied after you stopped: W7LIT K1ABC R-13* and a **Resume** button:

![A late reply with Resume](images/calling-you-resume.png)

Nothing is sent until you press **Resume**. Resume picks the contact up where it was, as if their late message had
arrived in time: a late RR73 logs the contact and sends 73, a late report gets your R-report.

## Working a DXpedition (Fox/Hound)

Many DXpeditions run **Fox/Hound**: the DXpedition (the Fox) transmits below 1000 Hz, in the first slot of each pair,
and works several callers (Hounds) at once. Hounds call above 1000 Hz and must follow its rules, or the Fox never
hears them. Costas spots a Fox when it sends a multi-answer message such as `K1ABC RR73; W7LIT <KH1X> -12`, or
two messages in the same slot on different frequencies (one per stream). Its row in Next in line (and Repeats)
gets a purple **Fox · Hound** tag under the call, and Doing now reads *DXpedition (Fox/Hound), working Hounds*.
There is nothing to switch on:

1. Tune the radio to the DXpedition's frequency (they usually announce it; it is rarely the standard FT8 one).
2. Click **Call** on the Fox. Costas works it the way WSJT-X's Hound mode does, and every other station as usual:

| Step | Who | Message | |
| --- | --- | --- | --- |
| 1 | You | `KH1X W7LIT DN40` | Repeated on your own offset, always 1000 Hz or more |
| 2 | Fox | `W7LIT KH1X -12`, or `K1ABC RR73; W7LIT <KH1X> -12` | |
| 3 | You | `KH1X W7LIT R-08` | On the **Fox's** frequency; the report is how strong the Fox was when it answered you |
| 4 | Fox | `W7LIT KH1X RR73`, or `W7LIT RR73; K1ABC <KH1X> -12` | Logged. You send nothing after it |

While you work a Fox, the contact card shows a purple **HOUND MODE** chip beside the call, and a Hound banner under
the station's details. Its first line has the figures: where the Fox is, where you are calling and how long is left,
for example *Fox at 612 Hz · You call at 1700 Hz, every slot · 1:24 left*. Once the Fox answers it reads
*Fox answered at 732 Hz · Your report goes at 732 Hz · Its RR73 logs it*. The strip has four boxes instead of five,
because a Hound sends no 73. The phone remote shows the same chip and banner, and the Fox tag on its rows.

Costas **keeps sending your call every slot** while it waits for the Fox, just as WSJT-X does: that is how the Fox
finds you among the other Hounds. Leave it running; you don't need to click anything until the 2 minutes are up.

- If the Fox doesn't answer within 2 minutes, Costas stops calling and says so. Click **Call** again to keep trying,
  as WSJT-X asks you to re-enable Tx every 2 minutes. To keep calling without waiting for the time to run out, click
  **Keep calling** on the contact card (or on the phone) while Costas is still calling: the 2 minutes start again from
  that moment, and the click also counts as input for the Tx watchdog.
- Once the Fox has sent your report, Costas keeps sending R-reports until its RR73 arrives, for up to 11 slots
  after its latest report.
- A Fox is always working someone, so Costas doesn't stop calling it when it answers other Hounds.
- A Fox that has only been calling CQ looks like any other station, so if you click **Call** then, Costas starts
  the ordinary way. As soon as the Fox shows its signs while you are still calling, the contact switches to Hound
  mode: your calls move to 1000 Hz or above and the 2-minute calling limit starts. Fox/Hound DXpeditions send
  multi-answer messages nearly every slot, so this is rarely more than a moment.
- Your R-report goes out below 1000 Hz. On some radios very low audio lets harmonics through; keep the transmit
  audio clean (the automatic level helps), and watch the ALC warning.

### SuperFox DXpeditions

Most big DXpeditions now run **SuperFox**: one wide signal near 750 Hz that answers up to nine Hounds at once, in
place of separate streams. The ordinary FT8 decode can't read it, so on FT8 Costas also listens for a SuperFox in
every slot a Fox could be sending in (the ones starting at :00 and :30) whenever you are not in a contact or calling
CQ. There is nothing to switch on.

- A SuperFox station appears in the list with a **SuperFox · Hound** tag, and its answers show in Raw decodes like
  any other message.
- Click **Call** and Costas works it the Hound way, as above, with one difference: your report goes out on the
  frequency you have been calling on. A SuperFox does not move its Hounds, and neither does WSJT-X.
- The banner reads *SuperFox at 750 Hz · You call at 1700 Hz, every slot · 1:24 left*, then *SuperFox answered ·
  Your report goes at 1700 Hz · Its RR73 logs it*.
- Tune to the frequency the DXpedition announced. SuperFox runs away from the usual FT8 frequencies.
- **The signature.** A SuperFox signal carries a code that proves it is the real DXpedition and not a pirate using
  its call. Costas checks it with the same online service WSJT-X uses (9dx.cc), sending only the DXpedition's call,
  the time and the code. The tag then reads **SuperFox ✓ · Hound** when it checks out, or **SuperFox ✗ not
  verified** when it doesn't; in that case compare the frequency with the DXpedition's own announcement before you
  call. Until a check comes back (or with no internet) the tag stays **SuperFox · Hound**. The check never changes
  who is called. Turn it off under Settings › Who to call › DXpeditions.
- It needs the `jt9` that comes with Costas, kept running between slots (the normal case; see **jt9 runs** in
  [Troubleshooting](troubleshooting.md)).
- This has been checked against a SuperFox signal made with WSJT-X's own test tool, not yet against a DXpedition on
  the air. Please [report](troubleshooting.md) how it goes.

## Halting

**Halt (Esc)** in the ON AIR banner at the top, which shows whenever you transmit, and the ++esc++ key both drop PTT
immediately and stop the sequence.

Before both reports have been exchanged, ++esc++ abandons the contact at once. After that, the first ++esc++ only stops
transmitting: Costas keeps the contact and keeps listening, so if the other station's RR73 or 73 arrives the contact is
logged (with automatic logging on) and nothing more is sent. ++ctrl+r++ carries on transmitting where you left off, and a
second ++esc++ abandons the contact. A stray key press does not lose a nearly complete contact.

Clicking **Call CQ** after the first ++esc++ clears that contact from the panel and starts your CQ. Costas still listens
for the other station for 5 minutes: if their RR73 or 73 arrives, the contact is logged (with automatic logging on) and
the **Logged** notice appears, with nothing sent to them and your CQ carrying on. If they send their report again
instead, Costas answers it like any caller to your CQ.

## Safety guards

These are always on:

| Guard | What happens |
| --- | --- |
| **Watchdog** | If you have not touched the app (key or click) for 6 minutes (**Settings › Transmitting › Watchdog**), transmitting stops: *Stopped by watchdog*. A contact the other station is already answering is finished first; CQ does not start again after it |
| **Clock** | Transmitting is refused while your clock is off by more than 2 s (**Clock limit**) |
| **Band edge** | Costas will not transmit outside the band's limits for the dial frequency and offset |
| **Faults** | Any radio or audio error releases PTT at once |
| **No radio** | With no radio set up, transmit is refused and the radio indicator says why |
| **Exact messages** | If a message cannot be encoded exactly as shown (for example an unusual callsign or a free text with characters FT8 cannot carry), Costas refuses to send it and says why, rather than changing it |
| **Meters** | Power out, ALC and SWR from the radio show in the bottom bar while you transmit and stay after it. A high SWR (orange at 2, red at 3) or ALC reading is coloured, with advice when you hover |

## Logging

With **Settings › Contacts › Logging › Log each contact automatically when it completes** on (the default),
contacts are logged when the exchange completes. Otherwise use **Log now**. Either way the contact goes to the local
log and, if set up, to your QRZ logbook. See [Log, QRZ and ADIF](log.md).

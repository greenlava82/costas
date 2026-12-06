# 09 · Next up

Proposal list as of 2026-10-16, for the owner to choose from. Nothing here is approved or scheduled until the owner picks it. Living copy: https://claude.ai/code/artifact/47282a3b-f3bf-40f3-8ad8-756f15f6a2b7

## Top picks

Do these five next: two fix things that cost contacts or hide controls today, one turns untested work into known-good, and two add capability operators will notice. Sizes: S = a small PR, M = a normal feature PR, L = several PRs.

1. **Fix the Operate screen at the default window size (S).** At 1440x900 the Next in line and Repeats columns take 1,148 px, so "Doing now" has no width and the Call button is cut off (bug-hunt U4). It is the first thing a new user sees.
2. **Contact-flow fixes that lose QSOs (M).** An RR73 on the last retry is thrown away and the contact is not logged (T4); logging runs on the slot thread and can hold PTT past the audio (T3); clicking a station now calling CQ can send an old R-report (T8); compound calls like PJ4/K1ABC can't be clicked (T7, T11).
3. **One on-air test session with a checklist (S).** Auto ALC thresholds, follow-the-radio's-band, FLRig, decode timing and the PSK/RTTY branch are all untested on the FT-710. A one-page checklist plus a Diagnostics "save test report" button turns one evening on the air into a list of real fixes.
4. **Ask before abandoning a contact (S).** Band and mode menus, dial changes and Hunt "Go to 40 m" end a contact or CQ without asking, while the phone remote asks. Pair it with the owner's Esc decision so Esc in a text box stops ending QSOs.
5. **SuperFox decoding, which unlocks SuperHound (M).** Done 2026-11-14: Costas watches for a SuperFox in every Fox slot and works it the Hound way. Not yet tried on a DXpedition on the air.

## UX polish

These keep the current layout and fix what makes it awkward. Ordered by how often an operator hits them.

| # | Item | Why it helps | Size |
| --- | --- | --- | --- |
| U1 | Operate screen fits at 1440x900 and narrower | Call button and "Doing now" are cut off at the default size today | S |
| U2 | Ask before a band, mode, dial or Hunt "Go to" change ends a contact | Matches the phone remote; no surprise lost QSOs | S |
| U3 | Esc in a text box no longer ends the contact (owner's call) | Clearing Log search currently abandons a QSO | S |
| U4 | Countdowns that tick: contact card "N s left", Repeats, "Went quiet N s ago" | They freeze between updates and read as stale | S |
| U5 | ~~"Hide stations I've already worked on this band" actually hides them~~ Done (issue #205): the dead checkbox is now **Show Repeats**, which hides the Repeats card on the desk and phone | The setting existed but did nothing | S |
| U6 | Status line gets a tooltip and room at narrow widths | Fault messages are cut to ~110 px and unreadable | S |
| U7 | Remember window position and maximized state; keep it on a visible screen | Costas can reopen off-screen or at -32000 after closing minimized | S |
| U8 | One copy at a time, and a visible error if start-up fails | A second copy fights over the COM port; a locked database just means Costas doesn't open | S |
| U9 | ~~Phone remote keeps the phone screen awake during a contact~~ Done 2026-12-04: **Keep screen on** (While operating, Always, Never); a wake lock over https, a silent canvas video over http. The http fallback kept an iPhone awake (owner's test, 2026-12-05) | iPhone auto-lock drops the connection and halts Tx mid-QSO | S |
| U10 | Units and band names right everywhere ("300 miles" in km mode, raw band keys) | Small, but visible on every tooltip | S |
| U11 | Colours update when Windows switches light/dark | Some brushes stay on the old theme until restart | S |
| U12 | Faster Log search and no empty-callsign edits | Search re-queries up to 5,000 rows per keystroke | S |

## New capabilities

Ordered by value to an FT8 operator against effort. Anything that changes what goes on air (C3, C6) needs the owner's sign-off on the exact behaviour before building.

| # | Item | Why it helps | Size |
| --- | --- | --- | --- |
| C1 | SuperFox decoding, then SuperHound | Done 2026-11-14 (signature check and an on-air try still open) | M |
| C2 | Club Log real-time upload | Club Log already feeds the Rarity meter; uploading closes the loop for DXCC tracking and OQRS | S |
| C3 | Compound and portable calls (type 4 messages) | VE3/W7LIT as your own call, or answering PJ4/K1ABC, fails today | M |
| C4 | ~~DX cluster and RBN spots, display only, beside POTA spots~~ Done 2026-11-18: DX cluster spots (one operator-chosen node, off by default) on station rows, details and the Awards view, with an explicit Go to; RBN was already in. Live node capture and the SET/FT8 question still open (V-DXC2, owner question 7) | Shows rare stations on other bands before they show up on the waterfall | M |
| C5 | ~~Band advice line: "15 m is open to Europe for you"~~ built 2026-11-18, removed 2026-11-30 at the owner's request (`04-domain-logic.md` section 14a) | Already in the spec; builds on Other bands right now and the neighbour data | S |
| C6 | ~~Contest exchanges (ARRL RTTY Roundup, Field Day, WW Digi)~~ FT8/FT4 contests built 2026-11-07 (Roundup, Field Day, WW Digi, ARRL Digi); next: the Roundup in real RTTY | Contest CQs are only parked in Watching today; weekends are when FT8 is busiest | L |
| C7 | More rigs: OmniRig and TCI (SunSDR, ANAN) | In the spec's v1.x list; TCI also carries audio, so no sound-card setup | M each |
| C8 | ~~Automatic log backup and per-profile ADIF export with QSL state~~ (done 2026-11-18, D26): daily database copies (D24), an ADIF copy of the log in the backups folder kept current, and an export split by station callsign with LoTW, eQSL and QRZ sent and received plus the paper QSL and Club Log fields an imported record carried. Left: Club Log and Wavelog / Cloudlog upload state have no column, so a contact Costas sent there itself is not marked sent | Protects the log; today's export mixes profiles and drops QSL status | S |
| C9 | Audio device comes back after USB re-plug or sleep | Today a reconnected sound card needs a Costas restart | S |
| C10 | ~~Linux transmit~~ (turned on 2026-10-31, D17); a Linux user checking it with a real radio | Ends the preview label | S |
| C11 | ~~Desktop notifications for Hunt alerts and callers~~ Done 2026-11-18 (owner request): Windows toasts and Linux D-Bus, merged and rate-limited, background only by default; the Windows toast still to be checked by hand | Hunt alerts reach the operator while another program is in front | M |
| C12 | ~~Licence-class transmit lockout~~ Done 2026-11-18 (owner request): a US licence class per station profile, and Transmit, Tune and CQ refused outside its data segments | A General or Technician could be let through onto frequencies their licence does not allow | S |
| C13 | Home Assistant integration (owner request 2026-11-21): Costas publishes an on-air session, transmitting, band, mode and dial to Home Assistant over MQTT discovery, and accepts Halt TX and Inhibit TX back (never commands that start transmission). Phase 1 is the pump interlock; then a pre-TX interlock, then telemetry and QSO/alert events. Spec: https://claude.ai/artifact/4WPuoyHDmfMrKVYVujES2u. Build plan: https://claude.ai/artifact/CECv5wm95A4EafE9b63Pee | RF from the shack trips household loads (the owner's fish pump); Home Assistant can switch them off for exactly the length of an operating session, not every FT8 over | L |

## Reliability and finishing

These aren't new features, but each one is a known gap from the bug hunts or work waiting on the radio.

| # | Item | Why it helps | Size |
| --- | --- | --- | --- |
| R1 | Contact-engine fixes T3, T4, T5, T7, T8, T9, T11 from the main bug hunt | Lost logs on the last retry, PTT held during logging, stale reports, unrecognised Fox calls ended early | M |
| R2 | On-air test checklist and Diagnostics test report | Auto ALC, follow band, FLRig and decode timing have never run on the FT-710 | S |
| R3 | PSK/RTTY branch: owner's on-air test, then merge into main | Built and bug-hunted; needs the small waterfall merge from PR #82. Three bugs still open (CW in PSK channel, close RTTY stations merge, no recordings) | M |
| R4 | Log data fixes: Awards honour "confirmed by", UTF-8 ADIF names, QRZ errors not cached as misses, QRZ upload status returns to OK | Wrong award counts and dropped imports are hard to spot | S |
| R5 | Clock guard retries SNTP after a failure and uses Setup's clock check | A fixed clock can stay blocked for up to an hour | S |
| R6 | Settings that fail to load don't stop start-up | A hand-edited or locked settings file means Costas won't open | S |

The item codes (T3, U4, D10 and so on) refer to the main and PSK/RTTY bug-hunt reports kept in the project's shared files (`reviews/main-bug-hunt.md`, `reviews/psk-rtty-bug-hunt.md`).

## Done since this list

- **"Why is it quiet" readout** (owner request 2026-11-18): done 2026-11-18. After two empty slots the Operate screen and the phone say the likeliest reason (audio, dial, radio mode, decoder, clock) with a Go to button for a frequency fix. See `02-ui-spec.md` "Why it's quiet".

## Left out on purpose

- **Already rejected:** the "Why it didn't finish" replay, the Ctrl+K command bar, and standalone audio-offset or waterfall panels.
- **Decided by the owner on October 20:** new POTA parks rank higher and in-app clock correction is built. The Fake It split stays off (not re-proposed).
- **Dropped by the owner on October 13:** PSK Reporter graph, Hamlib error, globe spin, About box.
- **Settled:** no first-run metrics notice, no extra wait cycles, waterfall/settings/log editing stay desk-only on the phone, Halt Tx stays in the bottom bar on the phone in portrait; in wider layouts (phone landscape, tablet, browser) it sits at the right of the top bar (owner decision 2026-11-25).
- **Not planned yet:** other modes (Q65, MSK144; WSPR moved to `10-wspr.md`, D29), macOS builds and translations stay in the spec's "later" list.

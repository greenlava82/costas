# MQTT publishing

Costas can publish what your station is doing to an MQTT broker. Home Assistant, Node-RED, OpenHAB, or a short script
of your own can then react: switch off something that RF upsets while you are on the air, light an ON AIR sign at
the shack door, or notify your phone when a contact is logged.

Publishing goes **one way only**. Costas publishes and never subscribes, so nothing on the broker can change Costas or
make it transmit. It is off until you turn it on, and off while Costas replays recordings (`--simulate`).

!!! note "Untested on the air"
    MQTT publishing has been tested against a test broker but not yet with a real radio. The dashboard sensors' discovery and payloads were checked in a real Home Assistant.

## Turning it on

1. Open **Settings › MQTT** and tick **Publish station events to an MQTT broker**.
2. Enter the broker's address and port (1883 for plain, 8883 for TLS), and a user name and password if the broker
   needs them. The password is kept in the system's credential store, never in the settings file.
3. Press **Test connection**. Costas connects, publishes one test message and says how long it took, or what went
   wrong in plain words ("The broker refused the user name or password", "Nothing answered at ... Is the broker
   running?").
4. Press **Save**. The **MQTT** light in the top bar shows the connection.

![Settings: MQTT](images/settings-mqtt.png)

With Home Assistant's Mosquitto broker app, use your Home Assistant address and a Home Assistant user.

## The on-air session

Costas publishes two different "on the air" signals:

- **Session** (`session`): starts when Costas is about to transmit (a message queued for a slot, a PSK or RTTY over,
  or Tune) and stays on across every over. It ends after a set time without transmitting (5 minutes by default), and
  at most after a set length (4 hours by default) as a failsafe. Use this one to switch loads: it changes twice per
  operating session, not every 15 seconds.
- **Transmitting** (`tx`): follows PTT exactly. Use it for an ON AIR light, not for switching loads.

The session also ends when the radio connection is lost or Costas closes. Each end carries a reason.

Because nothing comes back from the broker, Costas does not wait for anything before it transmits. The first over of
a session starts as soon as Costas keys, and a load switched by the session turns off a moment later.

## Home Assistant

With **Announce Costas to Home Assistant** ticked (the default), Home Assistant shows a **Costas &lt;callsign&gt;**
device with these entities, without any setup on the Home Assistant side:

| Entity | Type | What it shows |
| --- | --- | --- |
| `binary_sensor.costas_<id>_session_active` | Running | The on-air session |
| `binary_sensor.costas_<id>_transmitting` | Running | PTT keyed |
| `binary_sensor.costas_<id>_rig_connected` | Connectivity | The radio answers CAT |
| `sensor.costas_<id>_state` | Enum | idle, listening, calling_cq, in_qso |
| `sensor.costas_<id>_band` | Text | 20m, 40m, ... |
| `sensor.costas_<id>_frequency` | Frequency | Dial frequency |
| `sensor.costas_<id>_mode` | Text | FT8, FT4, PSK31, RTTY, ... |
| `sensor.costas_<id>_session_end_reason` | Enum | none, idle_timeout, max_length, rig_lost, app_closed |
| `event.costas_<id>_session_event` | Event | session_started, session_ended |
| `event.costas_<id>_qso_event` | Event | qso_logged, new_dxcc |

With **Publish each logged contact and logbook statistics** ticked (the default) the device also has the dashboard
sensors described in [Dashboard statistics](#dashboard-statistics).

`<id>` is your station id, normally your callsign in lower case (`w7lit`). It is set the first time you turn
publishing on and then kept, so switching station profile does not move the topics or create a second device.

The whole device shows as unavailable when Costas closes, crashes, freezes or loses the network. **Treat unavailable
the same as off** in automations that switch loads, so a crash never leaves something off for good.

A simple automation that turns a plug off for the session and back on afterwards:

```yaml
triggers:
  - trigger: state
    entity_id: binary_sensor.costas_w7lit_session_active
    to: "on"
    id: "on"
  - trigger: state
    entity_id: binary_sensor.costas_w7lit_session_active
    from: "on"
    id: "off"
actions:
  - choose:
      - conditions: [{ condition: trigger, id: "on" }]
        sequence: [{ action: switch.turn_off, target: { entity_id: switch.pump } }]
      - conditions: [{ condition: trigger, id: "off" }]
        sequence:
          - delay: "00:00:15"
          - action: switch.turn_on
            target: { entity_id: switch.pump }
```

The 15 second delay covers an over still finishing when the radio connection drops. Leaving `from: "on"` without a
`to:` makes the plug come back on when the session goes off or unavailable.

## Dashboard statistics

Costas counts these from its own log, the same log it syncs with QRZ, so they are right after Home Assistant or Costas
restarts and need no templates or counting on the Home Assistant side. Contacts are those of the current profile's
callsign, as on the Log page.

- **Today** is the current UTC day, and resets at 00:00 UTC. **Week** is the last 7 UTC days, today included.
- They update a moment after a contact is logged, edited, imported or synced, when a session starts or ends, and at
  UTC midnight. The PSK Reporter count is refreshed once a minute and the session length when its minute changes.
- They stay available with their last values while the radio is disconnected. Like everything else on the device
  they show unavailable while Costas is closed.
- Every count has `state_class: measurement`, so Home Assistant keeps long-term statistics for it.
- Attributes stay under 8 KB per entity (Home Assistant's recorder stops storing attributes at 16 KB). Times are ISO
  8601 UTC, distances kilometres (Home Assistant shows miles if your system uses them).

| Entity | State | Unit / class | Attributes |
| --- | --- | --- | --- |
| `sensor.costas_<id>_qsos_today` | Contacts this UTC day | QSOs | |
| `sensor.costas_<id>_qsos_week` | Contacts over the last 7 UTC days | QSOs | |
| `sensor.costas_<id>_qsos_total` | Contacts in the log | QSOs | |
| `sensor.costas_<id>_dxcc_worked_total` | DXCC entities worked, all time | entities | |
| `sensor.costas_<id>_new_dxcc_today` | Entities worked today for the first time ever | entities | `entities`: list of `{dxcc, country, call, ts}`, oldest first |
| `sensor.costas_<id>_farthest_today` | Distance to today's farthest contact (unknown with none) | km, distance | `call`, `country`, `grid`, `ts` |
| `sensor.costas_<id>_session_duration` | Minutes in the on-air session, 0 with none | min, duration | |
| `sensor.costas_<id>_recent_qsos` | Time of the latest contact | timestamp | `qsos`: the last 10 contacts, newest first |
| `sensor.costas_<id>_daily_qsos` | Contacts today | QSOs | `days`: the last 7 UTC days, oldest first, each `{date, total, by_band}` |
| `sensor.costas_<id>_worked_week_map` | Unique grids worked this week | grids | `points`: stations worked this week, newest first, each `{call, lat, lon, country, band, ts}` |
| `sensor.costas_<id>_qrz_sync` | `ok`, `pending`, `error` or `disabled` | enum | `last_sync_ts`, `pending_count`, `last_error` |
| `sensor.costas_<id>_psk_spots_15m` | PSK Reporter spots of your signal in the last 15 minutes | spots | `farthest_km`, `farthest_reporter`, `farthest_grid` |

Each contact in `recent_qsos` (and in the `qso_logged` and `new_dxcc` events) has `call`, `band`, `mode`,
`frequency_hz`, `ts`, `country`, `dxcc` (the ADIF entity code), `state_or_region`, `grid`, `lat`, `lon`,
`distance_km`, `is_new_dxcc` (the first contact ever with that entity), `rst_sent`, `rst_rcvd` and `qrz_synced`.
Fields Costas does not know are `null`. The position is the centre of the contact's grid, or of its country when no
grid was logged.

Notes on a few of them:

- `worked_week_map` sends at most 200 points and only as many as fit in 8 KB (usually 70 to 90 stations), keeping
  the newest. Its state still counts every grid worked this week.
- `new_dxcc_today` and `daily_qsos` by band count each contact's entity and band as logged; entities the country file
  does not list are not counted, as on the Awards page.
- `qrz_sync` is `disabled` without a QRZ logbook key, `error` while the QRZ light in the top bar shows a
  failure (`last_error` says what), `pending` while contacts wait to upload, else `ok`. `last_sync_ts` is the last
  logbook download.
- `psk_spots_15m` counts PSK Reporter spots only (not Reverse Beacon Network or cluster spots). PSK Reporter keeps one
  spot per receiver, band and 5 minutes.

### A "new country" notification

```yaml
triggers:
  - trigger: state
    entity_id: event.costas_w7lit_qso_event
    attribute: event_type
    to: new_dxcc
actions:
  - action: notify.mobile_app_my_phone
    data:
      title: New country worked
      message: >-
        {{ trigger.to_state.attributes.country }} with {{ trigger.to_state.attributes.call }}
        on {{ trigger.to_state.attributes.band }}
```

Every new entity's `new_dxcc` event comes right after its `qso_logged` event, so this triggers for each one.

### Example dashboard

A status bar, stat tiles, the recent contacts as a table and a contacts-per-day chart, all with Home Assistant's own
cards. Replace `w7lit` with your station id.

```yaml
type: sections
sections:
  - type: grid
    cards:
      - type: glance
        title: Station
        columns: 5
        entities:
          - entity: binary_sensor.costas_w7lit_session_active
            name: On air
          - entity: binary_sensor.costas_w7lit_transmitting
            name: TX
          - entity: sensor.costas_w7lit_band
          - entity: sensor.costas_w7lit_mode
          - entity: sensor.costas_w7lit_frequency
      - type: tile
        entity: sensor.costas_w7lit_qsos_today
      - type: tile
        entity: sensor.costas_w7lit_qsos_week
      - type: tile
        entity: sensor.costas_w7lit_dxcc_worked_total
      - type: tile
        entity: sensor.costas_w7lit_new_dxcc_today
      - type: tile
        entity: sensor.costas_w7lit_farthest_today
      - type: tile
        entity: sensor.costas_w7lit_session_duration
      - type: tile
        entity: sensor.costas_w7lit_qrz_sync
      - type: tile
        entity: sensor.costas_w7lit_psk_spots_15m
  - type: grid
    cards:
      - type: markdown
        title: Recent contacts
        content: >-
          | UTC | Call | Band | Mode | Country | km | |

          |---|---|---|---|---|---:|---|

          {% for q in state_attr('sensor.costas_w7lit_recent_qsos', 'qsos') or [] -%}

          | {{ q.ts[11:16] }} | {{ q.call }} | {{ q.band }} | {{ q.mode }} | {{ q.country or '' }} | {{ q.distance_km or '' }} | {{ '🆕' if q.is_new_dxcc }} |

          {% endfor %}
      - type: statistics-graph
        title: Contacts per day
        entities:
          - sensor.costas_w7lit_qsos_today
        stat_types: [max]
        period: day
        days_to_show: 7
        chart_type: bar
```

The statistics graph reads Home Assistant's own long-term statistics, so it fills in over the first week. For the
chart split by band straight away, [ApexCharts card](https://github.com/RomRider/apexcharts-card) (from HACS) can read
the `days` attribute, one series per band:

```yaml
type: custom:apexcharts-card
header: { show: true, title: Contacts per day }
graph_span: 7d
span: { end: day }
stacked: true
series:
  - entity: sensor.costas_w7lit_daily_qsos
    name: 20m
    type: column
    data_generator: |
      return entity.attributes.days.map(d => [new Date(d.date + "T12:00:00Z").getTime(), d.by_band["20m"] || 0]);
  - entity: sensor.costas_w7lit_daily_qsos
    name: 40m
    type: column
    data_generator: |
      return entity.attributes.days.map(d => [new Date(d.date + "T12:00:00Z").getTime(), d.by_band["40m"] || 0]);
```

Home Assistant's own map card plots entities rather than a list of points, so for the worked map use a custom card
that can read a list of `lat`/`lon` points from an attribute, pointed at `sensor.costas_w7lit_worked_week_map`.

## Topics and payloads

Everything is under `costas/<id>/`. Any MQTT client can read these topics; the format is meant to stay stable.

| Topic | Retained | Payload |
| --- | --- | --- |
| `costas/<id>/availability` | Yes | `online`, or `offline` (also the last will, sent by the broker if Costas disappears) |
| `costas/<id>/session` | Yes | JSON, see below |
| `costas/<id>/tx` | Yes | `ON` or `OFF` |
| `costas/<id>/state` | Yes | JSON, see below |
| `costas/<id>/event/session` | No | JSON event |
| `costas/<id>/event/qso` | No | JSON event (if **Publish each logged contact and logbook statistics** is ticked) |
| `costas/<id>/stats` | Yes | `{"qsos_today":12,"qsos_week":84,"qsos_total":4321,"dxcc_worked_total":151}` |
| `costas/<id>/stats/<sensor>` | Yes | `{"state":…,"attributes":{…}}` for `new_dxcc_today`, `farthest_today`, `session_duration` (no attributes), `recent_qsos`, `daily_qsos`, `worked_week_map`, `qrz_sync`, `psk_spots_15m` |
| `homeassistant/device/costas_<id>/config` | Yes | Home Assistant discovery (if ticked) |

Session:

```json
{"state":"on","id":"3f9a1c0b7d2e","since":"2026-11-24T18:00:05Z","reason":null,"transmitting":true}
```

`reason` is the last session's end reason while no session is running: `idle_timeout`, `max_length`, `rig_lost` or
`app_closed`.

State:

```json
{"callsign":"W7LIT","rig_connected":true,"state":"calling_cq","band":"20m","frequency":14074000,"mode":"FT8"}
```

Events:

```json
{"event_type":"session_started","session_id":"3f9a1c0b7d2e","reason":null,"ts":"2026-11-24T18:00:05Z"}
{"event_type":"session_ended","session_id":"3f9a1c0b7d2e","reason":"idle_timeout","ts":"2026-11-24T19:42:10Z"}
{"event_type":"qso_logged","call":"KP4JRS","band":"20m","mode":"FT8","frequency":14074000,"ts":"2026-11-24T18:03:40Z","frequency_hz":14075180,"country":"Puerto Rico","dxcc":202,"state_or_region":null,"grid":"FK68","lat":18.5,"lon":-65,"distance_km":4893,"is_new_dxcc":true,"rst_sent":"-10","rst_rcvd":"-12","qrz_synced":false}
```

A `new_dxcc` event with the same fields follows the `qso_logged` event of a contact with a new entity. `frequency`
is the dial frequency, `frequency_hz` the logged frequency (dial plus audio offset).

Times are UTC. Frequencies are in hertz.

How Costas keeps the retained topics honest:

- On every connect it publishes its current state first and only then `online`, so a value left over from a crash is
  replaced before anything sees Costas as available.
- It republishes `session`, `tx` and `state` every 30 seconds. Home Assistant's session and transmitting sensors go
  unavailable after 90 seconds without one, which catches a Costas that has frozen.
- While the broker is unreachable Costas keeps operating normally, retries from 1 second up to once a minute, and
  publishes only the latest state when it reconnects. Events from while it was offline are dropped, not sent late.
- It closes cleanly: the session ends with `app_closed`, `tx` goes `OFF`, then `offline`.

## Privacy

Nothing leaves your network unless you point Costas at a broker elsewhere. Contacts and the logbook statistics are
published only with **Publish each logged contact and logbook statistics** ticked; untick it and Costas removes the
statistics from the broker and the sensors from Home Assistant. Your own grid square is not published.

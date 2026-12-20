# HASS Connect engineering review

20 December 2026. Reviewed the Windows app, Core, Home Assistant client, updater,
tests, packaging and build workflow at `4a5eab2` with the local camera changes.
The review combined a source inventory with closer inspection of the paths that
run when the app sits in the tray, opens a camera, sends an action or refreshes
a tile. The measurements below are local.

## Changes in the local build

| Area | Finding and change |
| --- | --- |
| Camera controls | A gate click showed a confirmation dialog and a success banner even though the button already reports the gate state. Each camera button now has a **Require confirmation** switch. Existing covers default to on. Camera actions no longer show a success banner. |
| Gate state | After sending, the viewer briefly reported the state as unavailable while waiting for the next poll. It now says **Checking…** until a reading arrives. The app still serializes commands, checks the direction again and rejects a changed action. A timeout asks the user to check the gate before trying again. |
| Quick access | Opening the tray or refreshing after a command requested the entire state list. The client now reads each distinct requested entity with up to four requests at once and one shared deadline. The picker still uses full discovery. A missing entity leaves other readings intact. |
| App in the tray | The main window refreshed hidden settings pages, including a drive scan and a copy of the sensor readings. It now refreshes these pages when shown. The camera, media player and tray still receive updates. The tray skips unchanged tooltips. |
| Notifications | An empty image string could trigger a request to the server root and a misleading image error. The parser now treats blank images as absent. The sound preference names Windows notifications explicitly. |

## Measurements

The test installation had 3,557 entities. The full response contained
2,055,678 bytes. The previous client streamed the result and could stop after
the final requested entity, about 1.89 MB into this sample. The eight selected
responses totalled 5,934 bytes before HTTP headers.

The table shows elapsed milliseconds for the same eight tiles on the same LAN
using the previous and updated Home Assistant client assemblies. Each client
made one warmup call and five measured calls. The measurement includes reading
and parsing responses. It excludes drawing the window.

| Client | Five runs in ms | Median in ms |
| --- | --- | ---: |
| Previous | 37.6, 29.5, 42.7, 30.4, 30.7 | 30.7 |
| Updated | 2.1, 2.4, 1.8, 1.8, 1.8 | 1.8 |

The tradeoff is more HTTP requests. A simulated full tray of 16 tiles with a
40 ms response delay checks that no more than four requests run at once.
Performance on a remote network still depends on the connection.

## Follow up in 0.12.0

The [native checks](development.md#isolated-ui-checks) use a disposable profile
and a loopback server. These timings illustrate the original issue. The tests
assert the order of operations so a slow machine can still pass.

| Area | Evidence and result |
| --- | --- |
| Sensor reports | The test held a configuration response for 750 ms. Saving a sensor choice took 782 ms before the change. It finished in 20 ms while the response was still held after the change. The reporting loop releases the settings lock during network work. It discards stale results when a choice or connection changes. |
| Camera actions | A simulated gate accepted one request from a rapid double click. Changing the reported direction before the next click sent no command. Two alerts left a manual camera view open. |
| Quick access | The dialog, search timer, selection and camera action controls live in `Views/QuickActionEditor`. The tray owns its shortcuts and live state. Tests switch entities, cancel a pending search and edit a saved action with discovery offline. |
| Album art | Loading 100 rows showing 20 covers at the same size made 80 requests before sharing and 20 after. Cancelling one row no longer cancels the load for another row. The last reader cancels an unfinished download. |

## Checks and limits

The review covered the Release build, version checks, .NET tests, two camera
player tests and the native Windows UI suite. A live editor check saved the gate
preference, reopened it and compared the settings. Only that camera action
changed. Gate state and capability tests used simulated readings. No physical
gate command was sent.

The review covered the existing notification queue, settings backup and
recovery, command permissions, update checks and installer workflow in source.
The review did not run a real power command, induce a network outage, install
an update bundle or exercise a clean Windows installation.

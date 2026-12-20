<p align="center">
  <img src="src/HassConnect.App/Assets/hass-connect-icon.svg" width="128" height="128" alt="HASS Connect logo">
</p>

<h1 align="center">HASS Connect</h1>

<p align="center">
  Connect your Windows PC to <a href="https://www.home-assistant.io/">Home Assistant</a>.
</p>

<p align="center">
  <a href="https://github.com/alphasixtyfive/HASSConnect/releases/latest"><strong>Download for Windows</strong></a>
  &nbsp; · &nbsp;
  <a href="docs/notifications.md">Notification examples</a>
  &nbsp; · &nbsp;
  <a href="docs/commands.md">PC commands</a>
  &nbsp; · &nbsp;
  <a href="docs/custom-commands.md">Custom commands</a>
  &nbsp; · &nbsp;
  <a href="https://github.com/alphasixtyfive/HASSConnect/issues">Report an issue</a>
</p>

Report useful PC status, show Home Assistant notifications in Windows, and run the PC
actions you choose. HASS Connect stays in the tray and uses Home Assistant’s
[Mobile App integration](https://www.home-assistant.io/integrations/mobile_app/).
No MQTT broker or custom integration is required.

Use Quick Access to control devices from the tray. Open a [live camera](#camera-popups)
or the [media player](#media-player-popup) in its own window, or create a
[desktop shortcut](#desktop-shortcuts) for one you use often.

## Getting started

HASS Connect supports Windows 11 x64. Download Setup from the
[latest release](https://github.com/alphasixtyfive/HASSConnect/releases/latest).

Setup downloads the Microsoft runtimes it needs, so the first installation requires an
internet connection. The installer is currently unsigned, and Windows may show an
unknown-publisher warning.

1. Run the installer, then open **HASS Connect** from Start.
2. Open **Settings**, enter your Home Assistant address and a long-lived access token, then connect.
3. Enable the sensors and notifications you want.

In Home Assistant, open your profile and select **Security** to create a long-lived access token.
Closing the window keeps the app in the tray. Click the tray icon for your quick actions,
or right-click it to open the app, open Home Assistant, or quit.

To change servers, use **Settings → Reset connection**, then enter the new address and
token. Your local choices stay; the previous device remains in Home Assistant.

## Screenshots

<table>
  <tr>
    <td><a href="docs/images/sensors.png"><img src="docs/images/sensors.png" width="390" alt="HASS Connect Sensors page"></a></td>
    <td><a href="docs/images/quick-access.png"><img src="docs/images/quick-access.png" width="390" alt="HASS Connect Quick access settings"></a></td>
  </tr>
  <tr>
    <td align="center"><strong>Sensors</strong></td>
    <td align="center"><strong>Quick access</strong></td>
  </tr>
  <tr>
    <td><a href="docs/images/controls.png"><img src="docs/images/controls.png" width="390" alt="HASS Connect Controls page"></a></td>
    <td><a href="docs/images/custom-command-editor.png"><img src="docs/images/custom-command-editor.png" width="390" alt="HASS Connect custom-command editor"></a></td>
  </tr>
  <tr>
    <td align="center"><strong>PC controls</strong></td>
    <td align="center"><strong>Trusted custom commands</strong></td>
  </tr>
</table>

## Sensors

All sensors are off by default. Enabled sensors report every 15 seconds.

| Sensor | Reports |
| --- | --- |
| CPU usage | Processor use across all cores |
| Memory usage | Physical memory in use |
| Idle time | Time since keyboard or mouse input |
| Uptime | Time since Windows started |
| Session locked | Whether the current Windows session is locked |
| Display state | On, dimmed or off for the current session |
| Last seen | Timestamp of the latest report |
| Microphone / webcam | Whether an application is using the device |
| Battery level | Charge remaining, where a battery is present |
| Battery charging | Whether the system battery is charging |
| Storage | One switch per fixed disk, with usage and free-space entities |
| IP address | Local IPv4 address used to reach Home Assistant |
| Network adapter | Adapter used for that connection |
| Download / upload speed | Total traffic on that adapter, in Mbit/s |

Sensors can be disabled in either the app or HA. **Enable sensors** pauses reporting
without changing your selections. You can change selections while paused or offline;
they are applied when reporting resumes. The Sensors page shows when readings were last
updated. HA retains the last values while the PC is offline;
enable **Last seen** and add a [freshness condition](docs/sensors.md#guard-automations-against-stale-readings)
before automating on CPU usage, idle time or other readings.

## Notifications

Enable notifications, then use the notify action created for your PC:

```yaml
action: notify.mobile_app_your_pc
data:
  message: Motion at the front door
  data:
    tag: front-door
    image: /media/local/camera/snapshots/front-door.jpg
    url: /dashboard-cameras/front-door
    action_data:
      alert_id: front-door-001
    actions:
      - action: URI
        title: Open camera
        uri: /dashboard-cameras/front-door
      - action: CONFIRM_FRONT_DOOR
        title: Confirm
```

Use an existing snapshot and your dashboard’s path. Reusing a tag replaces the
previous alert. Action buttons return `mobile_app_notification_action` to HA with
the alert context; URI buttons and `url` notification-body links open the browser.

[Notification examples](docs/notifications.md) cover clearing alerts, images and click events.
The app must be running and connected. Windows Do not disturb can suppress banners.

## Controls

PC control is off until you enable it. The built-in commands can lock, sleep, shut down or
restart the PC, turn its displays off or wake them, and control media or volume. Each command has its own switch.

For anything else, create a custom command by choosing a local `.exe`, `.bat`, `.cmd` or
`.ps1` file on the PC. `.exe` commands can also have fixed arguments. Home Assistant can
trigger the saved command but cannot change what it runs. See
the [PC command reference](docs/commands.md) and [custom-command guide](docs/custom-commands.md).

## Quick access

Open **Quick access** in the app to add up to 16 Home Assistant actions. Search by
name or entity ID and choose an action and icon. Search the icon picker by name
or browse categories such as **Lighting** and **Media**. Use a row’s **More**
menu to move it up or down.
Lights, switches, fans and toggle helpers support toggle, on and off; scripts, scenes and
buttons support run. Covers offer the actions supported by each device, including toggle
when both open and close are available. Add a **Brightness slider** for a dimmable
light or a **Volume slider** for a media player that supports absolute volume.
Tiles follow the order you set in Quick access. In **Auto**, buttons take one
column and sliders span two. Choose **Compact** or **Wide** to set the width of
any tile. Sliders show the current percentage. Setting brightness to 0% turns the
light off.

<img src="docs/images/quick-access-sliders.png" width="360" alt="Quick access with Hall lights, Blinds, a brightness slider and a volume slider">

Click the tray icon or set a keyboard shortcut on the Quick access page. Tab moves
between controls, and the arrow keys adjust a focused slider. The popup stays open
after an action and shows the latest state reported by Home Assistant. Click away
or press Escape to close it.

## Media player popup

Add a media player in **Quick access** and choose **Open player**. While music
plays, compact tiles show the title and **Wide** tiles also show the artist.
Hover over either size for playback and volume details when available.
Click the tile to open the player or browse for something else to play. Volume changes as you
drag the slider. When you seek through a track, playback jumps on release.

The available controls depend on the device and what’s playing. For a single live
radio station, **Previous**, **Next**, **Shuffle** and **Repeat** are disabled.
Music Assistant queues with more than one item keep their supported controls.
In **Browse**, press **Ctrl+F** to focus the search or folder filter.

<p align="center">
  <a href="docs/images/media-player.png"><img src="docs/images/media-player.png" width="580" alt="HASS Connect playing Breathe by The Prodigy with the artist’s albums open in Browse"></a>
</p>

Choose **Mini player** in the title bar when you just want the playback controls.
**Show library** takes you back to the folder you were browsing.

<p align="center">
  <a href="docs/images/mini-player.png"><img src="docs/images/mini-player.png" width="420" alt="HASS Connect mini player with The Prodigy playing"></a>
</p>

## Camera popups

Add a camera in **Quick access** and choose **View live**. You can open its live
feed from the tray while you work. Edit the tile to put useful buttons next to
the feed, such as a porch light. Each camera button has a **Require
confirmation** setting. It starts on for covers, including gates. Compatible
local go2rtc streams support two-way audio.

A Home Assistant alert can also open the camera. You can choose to have the
window pop up automatically when someone rings the doorbell. [Set up live camera
notifications](docs/notifications.md#live-camera-notifications).

## Desktop shortcuts

In **Quick access**, open **More** on a player or camera tile and choose
**Create desktop shortcut**. The Windows dialog suggests the tile’s name and
opens on the Desktop. Choose **Create**, then double-click the shortcut
whenever you want to open that player or camera directly.

## Move settings to another PC

Under **Settings → General → Settings file**, open **Transfer** and choose **Export
settings** to save a JSON file. Choose **Import settings** on the other PC and confirm to replace its appearance, sensor
choices, notification sound and Quick access actions. Connect each PC to Home
Assistant with its own pairing. The export contains only the preferences listed
above. Quick access actions refer to their original Home Assistant entity IDs.

## Privacy and updates

Credentials are encrypted for your Windows account. Settings and logs stay in
`%LOCALAPPDATA%/HassConnect`. No location updates are sent. Home Assistant may create
a device tracker during registration; you can disable it.

The **Updates** section checks GitHub automatically. Select **Get update** to download
and verify Setup, then select **Update** in Setup to install it.

[MIT License](LICENSE) · By [alphasixtyfive](https://github.com/alphasixtyfive)

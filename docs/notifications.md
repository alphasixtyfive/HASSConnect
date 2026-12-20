# Notifications

<img src="images/notifications.png" width="720" alt="HASS Connect Notifications page">

Enable notifications on the Notifications page. HASS Connect receives messages over Home Assistant's WebSocket connection and displays native Windows notifications. No MQTT broker, cloud relay or custom Home Assistant integration is required.

The app must remain running, including in the tray, with the PC awake and connected. Messages are not queued while offline. Windows notification settings and Do not disturb control whether a banner or sound appears. The **Send test** button checks local Windows delivery; sending from Home Assistant checks the full connection.

Turn on **Only show while active** to pause incoming alerts and automatic
camera popups when Windows is locked, the display is off, or five minutes have
passed since your last input. The check runs on the PC. Home Assistant automations
can use the shared **Session locked**, **Display state**, and **Idle time** sensors
to decide whether to send an alert. Use **Last seen** to [check for recent sensor
reports](sensors.md#guard-automations-against-stale-readings).

The connection recovers automatically if Home Assistant is unavailable at startup or
temporarily disconnects. A rejected access token requires an update in Settings.

Windows registration supplies the **HASS Connect** sender name and small header
icon automatically. No app certificate or identity package is needed.

## Send from Home Assistant

Use the notify action created for this device. For a device named DESKTOP:

```yaml
action: notify.mobile_app_desktop
data:
  title: Home Assistant
  message: The laundry is finished.
```

The actual action name follows the registered device name. Look in the Actions tab of Developer Tools if it differs.

For an alert that should remain prominent until it is dismissed, add
`persistent: true`. HASS Connect uses Windows' reminder presentation and does not
apply its normal 24-hour expiry:

```yaml
action: notify.mobile_app_desktop
data:
  title: Oven
  message: Check the oven.
  data:
    persistent: true
```

Windows notification settings and Focus still have final control over how the
alert appears. Closing HASS Connect or restarting the app or Windows clears it.

## Images and action buttons

Images and action buttons are supported automatically when included in a message:

```yaml
action: notify.mobile_app_desktop
data:
  title: Front door
  message: Someone is at the door.
  data:
    image: /local/front-door.jpg
    actions:
      - action: HASS_CONNECT_DOOR_ACKNOWLEDGE
        title: Acknowledge
      - action: HASS_CONNECT_DOOR_LATER
        title: Later
```

The example uses an existing `/config/www/front-door.jpg` file; it does not capture
a new camera snapshot. For an image in Home Assistant's Media browser, use its
authenticated path, for example `/media/local/camera/snapshots/front-door.jpg`.
Omit the temporary `?authSig=...` query: HASS Connect supplies the saved token when
fetching from the configured Home Assistant server.

Action buttons emit `mobile_app_notification_action` in Home Assistant with the selected identifier in `event.data.action`. Use that event to trigger an automation. Buttons work while HASS Connect is running. URI buttons open HTTP(S) links in the default browser; paths beginning with `/` resolve against the configured HA server. Inline replies and local PC commands are not supported.

Clicking the notification body opens HASS Connect by default. To open a dashboard or
web page instead, set `data.url` in the automation:

```yaml
action: notify.mobile_app_desktop
data:
  title: Front door
  message: Someone is at the door.
  data:
    image: /local/front-door.jpg
    url: https://home.example/dashboard-cameras/front-door
```

Use a full HTTP(S) URL, or a Home Assistant path beginning with `/` such as
`/dashboard-cameras/front-door`; relative paths resolve against the configured HA
server. Clicking anywhere on the notification body, including its image, opens the
page in the default browser. Custom application protocols and URLs containing
embedded credentials are rejected. Body links and action buttons run once and
expire after 24 hours or when the app restarts.

## Live camera notifications

Send `camera_entity_id` to open the live camera when you click the snapshot
or the notification text. Leave out `url`, since it opens a browser instead.
Set `camera_button: false` to skip the **View live** button and leave room for
up to three actions of your own.

```yaml
action: notify.mobile_app_desktop
data:
  message: Motion on the driveway
  data:
    image: /media/local/camera/snapshots/driveway.jpg
    camera_entity_id: camera.driveway
    camera_button: false
```

For an automatic popup, enable **Allow automatic camera popups** in HASS
Connect’s Notifications settings and send `camera_popup: true`:

```yaml
action: notify.mobile_app_desktop
data:
  title: Front door
  message: Someone rang the bell.
  data:
    tag: doorbell-front-door
    image: /local/front-door.jpg
    camera_entity_id: camera.front_door
    camera_popup: true
    camera_muted: true
    camera_timeout_seconds: 30
```

`image` is the optional still image. The viewer can show it while opening the
stream. `camera_entity_id` selects the live camera from the PC’s connected Home
Assistant instance. Without `camera_popup: true`, or with automatic popups off on
the PC, the message appears as a Windows notification. By default it includes
**View live** and up to two more buttons. A Home Assistant dashboard button can call the same
notify action to open the camera on the selected PC.

Both options below apply only to automatic popups.

- `camera_muted: true` starts the camera with its speaker off. Click the speaker
  icon to listen. Sound starts on by default.
- `camera_timeout_seconds` closes the popup after 1 to 3600 whole seconds. Omit
  it to leave the window open. Another alert for the same camera restarts the
  countdown and preserves your audio controls. If you’re talking or using a
  camera action when time runs out, the countdown starts again.

To open a camera from the tray without a notification, add a camera tile under
**Quick access** and choose **View live**. Opening another camera uses the same
window. Opening a camera manually cancels the countdown. Alerts for that camera
leave the manual view open. Closing the window stops the stream.

To add a button to a camera, edit its tile in **Quick access** and go to
**Camera actions**. Choose **Add action**, select a Home Assistant entity, and
choose what it does.
For example, select a gate cover and choose **Open**. The button appears on
that camera from either launch path. It shows the gate’s state and offers
**Close gate** when the gate is open and supports closing. If you configure a
separate **Close** button for the same gate, each button keeps its own direction.
Multiple buttons appear in the **Actions** menu.

In **Quick access**, edit a camera tile, then edit a button under **Camera
actions**. Set **Require confirmation** for that button. It defaults to on for
covers and off for other actions. With confirmation off, a single click can
move the gate. The setting applies to both directions on a shared button.
HASS Connect checks the direction and capabilities again before sending.
The button shows the reported state. A warning appears if the action has
changed or fails.

The microphone starts muted. Use the speaker icon to toggle camera sound or
the microphone icon to start talking. The live video
keeps playing while the microphone connects, and the status shows when it is on.
Switching cameras, reconnecting, or closing the popup mutes the microphone. For low-latency voice, the
local go2rtc stream name must match the camera entity’s name after `camera.` and
offer PCMU on RTSP port 8554. When go2rtc playback is unavailable, the viewer
uses audio from the HLS feed if present. HLS video can lag behind go2rtc audio.

The app supports up to three action buttons. PNG, JPEG and GIF images are limited
to 5 MB and a five-second download timeout. Redirects are not followed. Image
failures fall back to a text notification and add a credential-free diagnostic log
entry. Home Assistant credentials are sent only to the configured Home Assistant
origin, never to an external image host.

Downloaded images are cached locally and passed to Windows as file URIs. The
snapshot occupies the large image area; the sender icon stays in the header.
Use an image URL in YAML, not a Windows file path.

Notification preferences are independent of Enable sensors. Turning notifications off stops the receiver and preserves the sound choice.

## PC control

Open **Controls** and turn on **Enable PC control** to accept selected commands.
See the [PC command reference](commands.md) for payloads, safety behavior, Windows
implementation details and the phone-friendly dashboard.

## Desktop activation

Windows delivers clicks through the native notification callback. No URI handler
or app chooser is involved. A second launch is redirected to the running app.
Buttons carry random, one-use tokens; Home Assistant action names and credentials
are never included in notification activation arguments. Unknown or expired tokens
are ignored.

## Replace, clear and identify alerts

Use the same `data.tag` to replace a previous alert. Tags are case-sensitive and
limited to 256 characters. Replacing or clearing an alert invalidates its old buttons.

```yaml
action: notify.mobile_app_desktop
data:
  message: Motion detected
  data:
    tag: kitchen-motion
    image: /media/local/camera/snapshots/latest-kitchen.jpg
    action_data:
      alert_id: kitchen-alert-001
      camera: camera.kitchen_side
    actions:
      - action: URI
        title: Open camera
        uri: /dashboard-cameras/kitchen
      - action: CONFIRM_KITCHEN
        title: Confirm
```

Use your actual image path and dashboard URL. URI buttons open a page and do not
fire an HA event. Other buttons return `action`, `device_id`, `tag`, a generated
`notification_id`, and the supplied object under `action_data` in the
`mobile_app_notification_action` event. The generated ID distinguishes deliveries;
use your own `alert_id` to correlate the click with a camera event.

Clear a tagged notification without another banner:

```yaml
action: notify.mobile_app_desktop
data:
  message: clear_notification
  data:
    tag: kitchen-motion
```

When an action fails, the app updates its status and attempts to show an **Action
not confirmed** notification. Windows DND can suppress its banner. Actions are not
automatically retried: a timed-out request might have reached HA already. Successful
delivery means HA accepted the event, not that its automation completed.

References: [Windows notification management](https://learn.microsoft.com/en-us/windows/apps/develop/notifications/app-notifications/manage-app-notifications),
[HA actionable notifications](https://companion.home-assistant.io/docs/notifications/actionable-notifications/).

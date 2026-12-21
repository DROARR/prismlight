# PrismLight

PrismLight is a lightweight Windows tray app that runs one lighting effect across every RGB device in your PC: motherboard, GPU, AIO, RAM, fans, keyboard and mouse. It can also bring in your **Philips Hue** rooms, zones and entertainment areas, streaming them like Hue Sync, so one effect can run through the whole house.

```
PrismLight (effects, tray, Hue)  ──SDK──►  OpenRGB server (hardware drivers)  ──►  motherboard, GPU, AIO, RAM, keyboard, mouse, fans
                                 ──HTTP─►  Hue Bridge                          ──►  Hue lights
```

PrismLight doesn't talk to hardware directly. It uses [OpenRGB](https://openrgb.org) as the hardware layer, so it supports whatever OpenRGB supports. PrismLight provides the effects, the device ordering, the Hue integration and a small tray UI. It's a single exe of about 1.4 MB, and effects take well under 0.1 ms per frame.

## Effects (72)

- **Scenes** (calm, nature-inspired looks that make the PC pretty): Forest, Jungle, Snowcap Mountains, Sunset Beach, Golden Hour, Coral Reef, Arctic Night, Cherry Blossom, Autumn Woods, Desert Dunes, Lavender Fields, Spring Meadow, Volcano, Galaxy, Ice Cave, Neon City
- **Holidays:** Halloween, Haunted House, Pumpkin Patch, Christmas (a multicolour string that cycles through Steady, Chase, Glow, Sparkle and Twinkle), Christmas Red & Green, Candy Cane, Holiday Lights, Winter Wonderland, St. Patrick's, New Year's, Valentine's, Fourth of July. They're designed to look good on slow-updating outdoor Hue lights too.
- **Flowing:** Rainbow Wave, Color Wave, Comet, Dual Comet, Scanner, Meteor Rain, Marquee, Color Wipe, Ripple, Rainbow Spin, Bouncing Balls
- **Ambient:** Aurora, Ocean, Fire (burns upward on keyboards), Candle, Lava Lamp, Plasma, Starfield, Digital Rain, Heartbeat, Synthwave, Sunset, Sparkle, Holiday Lights, Dissolve, Thunderstorm
- **Party:** Party, Police, Fireworks, Cyber Glitch
- **Reactive:** Screen Ambient (follows your monitor's colours, like Hue Sync) with Hue Sync-style intensity levels (Subtle, Moderate, High, Intense) plus sliders for responsiveness, colour boost, brightness dynamics and flash, and a choice of display, Music Spectrum (a bar graph on keyboards), Bass Pulse, VU Meter, Beat Flash, CPU Load Meter
- **Basic:** Static, Gradient, Breathing, Color Shift, Pulse, Spectrum Cycle, Strobe, Off

By default one effect **flows across the chain** of devices in the order you choose. Turn on **Repeat on each device** (on the Effects tab, in the tray menu, or with `--repeat on`) and every PC part and Hue room runs the whole effect on its own instead.

Every effect has speed, brightness, two colours and a reverse option. You can also switch effects and brightness from the tray icon's right-click menu. A live preview shows every device, and a demo layout lets you browse effects before any hardware is connected.

## Zones: build your own groups of lights

PrismLight starts with **no zones**. A zone is a group of lights you build and name, such as "PC", "Outside" or "Guest Room". Each zone runs its own effect, colours, speed, brightness and schedule, all at the same time, for example **Christmas on the outside lights** while the **PC runs Sunset Beach**.

1. On the **Effects** tab, click **+ New zone** and give it a name.
2. Tick the lights that belong to it:
   - **PC parts:** use **Lights…**.
   - **Hue rooms:** on the **Philips Hue** tab, pick the same zone and tick its rooms, zones or entertainment areas.
3. On the **Effects** tab, pick the zone and choose its effect.

How zones behave:
- **The same list everywhere:** every zone dropdown shows exactly the zones you've built.
- **Lights not in any zone are left alone.**
- **On/off switch:** every zone has an **On** switch, next to the zone picker, at the top of the tray menu, or `--zone NAME --on|--off|--toggle` from the command line. Switching a zone off makes PrismLight let go of its lights completely: Hue streaming stops and the lights fade back to how they were before PrismLight took them over.
- **Tray and command line:** the tray menu has a submenu per zone, and the command line takes `--zone NAME`, for example `PrismLight.exe --zone Outside --effect Halloween`.
- **Shared Hue lights:** a Hue light can only be in one zone. If it's in several ticked Hue rooms, the first one in the device order wins (⚠ marks these).

### Schedules

Pick a zone on the Effects tab and click **Schedule…**:

- **On:** at sunset (with an offset in minutes) or at a set time.
- **Off:** at a set time or at sunrise. When a zone turns off, its lights switch off once and are then left alone, so your Hue app and automations work normally until it turns back on.
- **Effect by date:** off for new zones. Turn it on for things like Halloween in October, Christmas from Nov 25 to Jan 6, New Year's, Valentine's, St. Patrick's and Fourth of July. On other dates the zone uses its own effect.
- **Rotation:** a date rule can list several effects (*Pick effects for the selected row*), and the zone cycles through them, for example Christmas, Candy Cane and Holiday Lights every 15 minutes. An everyday rotation covers all other dates.

Sunset times are calculated on your PC from a city you pick in a built-in list (or coordinates you type). Your location is never sent anywhere.
## Setup

1. **Stop vendor lighting apps from fighting over the LEDs.** Disable or uninstall the lighting parts of Armoury Crate, NZXT CAM, iCUE, Mystic Light, RGB Fusion and similar apps. In Windows Settings, go to Personalization, then **Dynamic Lighting**, and turn off "Use Dynamic Lighting on my devices".
2. **Install OpenRGB** from https://openrgb.org. Run it as administrator once and confirm your devices show up. RAM lighting also needs the free PawnIO driver: `winget install namazso.PawnIO`.
3. **Run `PrismLight.exe`.** On the **Settings** tab, tick "Start PrismLight with Windows". Then either:
   - browse to `OpenRGB.exe`, and PrismLight starts it as a hidden background server (without admin rights, so no RAM), or
   - run `tools/install-startup-task.ps1` once as administrator. It creates a sign-in task that starts OpenRGB **as administrator** (RAM works) and stops Armoury Crate's lighting services, with no UAC prompt at each sign-in.
4. On the **Devices** tab, untick devices you don't want controlled, and use ▲/▼ to set the order effects travel in, for example RAM → motherboard → GPU → fans → keyboard → mouse.
5. **Lights on motherboard ARGB headers** show as 0 LEDs until you set a size. Run `PrismLight.exe --identify` to light each header in its own colour and see which one a light is on, then enter its LED count on the Devices tab under **LED counts…**. PrismLight remembers these and re-applies them every time it connects.

### Notes

- **Windows Dynamic Lighting keyboards** (HID LampArray, such as ROG keyboards on the Omni receiver) fall back to their own built-in effect whenever Windows or the keyboard resets. PrismLight takes them back on connect and every 15 seconds. Dynamic Lighting must be **off** in Windows Settings.
- **NZXT Kraken with an LCD:** keep NZXT CAM running for the pump and stats screen. If CAM and PrismLight fight over the NZXT RGB & Fan Controller, untick it in PrismLight.

## Command line

The running instance can be controlled from scripts, hotkeys or a Stream Deck:

```
PrismLight.exe --effect "Aurora" --brightness 60 --speed 40 --color1 FF0000 --color2 0000FF --show
```

Effect names can be shortened, for example `--effect rain` for Rainbow Wave. Other options: `--devices` writes the devices OpenRGB detects to `devices.txt`, `--identify [n]` runs the header colour test, and `--selftest` checks every effect.

## Philips Hue

**Option 1: keep the Hue Sync app** for your room lights and pick **Screen Ambient** in PrismLight. Both follow the screen, so the PC and the room match.

**Option 2: let PrismLight drive your Hue lights** with the same effects as the PC.

1. On the Philips Hue tab, click *Find bridge*, then click *Pair* and press the round button on the bridge. PrismLight keeps trying for 60 seconds, so the order doesn't matter.
2. Tick the **rooms, zones and entertainment areas** you want, and enable "Send PrismLight effects…".
3. Each ticked group becomes a device on the **Devices** tab. Order them there, and flowing effects travel from the PC through the house, for example PC → Game Room → Stair Case → Living room.

How the groups are updated:

| Group | Update method | Best for |
|---|---|---|
| Entertainment area | Streamed about 25 times a second, like Hue Sync. Lights are placed by their stored positions, so Screen Ambient knows left from right. | Any effect |
| Room or zone | Shares the bridge's limit of about 10 updates per second | Slow effects such as Aurora, Lava Lamp or Ocean |

- **One entertainment area streams at a time,** and not while Hue Sync is syncing.
- **For more smooth rooms,** create more entertainment areas in the Hue app (up to 10 lights each) and switch between them.
- **Shared lights:** a light that's in several ticked groups is only controlled once, by the first group in the order.

## Tested with

ASUS ROG Strix X870-A (Aura USB, including an ARGB header), Gigabyte AORUS RTX 5090 Master Ice, NZXT RGB & Fan Controller, G.Skill Trident Z5 RAM (via PawnIO), ROG keyboard on the Omni receiver (LampArray), ROG Keris Wireless AimPoint mouse and Sony DualSense. The NZXT Kraken 2023 wasn't detected by OpenRGB in this setup. Whether a given device works depends on OpenRGB; newer GPUs and keyboards may need OpenRGB's experimental build.

## Build

Requires the .NET 11 SDK.

```
dotnet publish PrismLight -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist
```

- `PrismLight.exe --selftest` renders every effect headlessly and writes `selftest.txt`
- `PrismLight.exe --hue-zone-test [room] [--pc-room id]` (with PrismLight closed) moves a Hue room between your first two zones against the real bridge and checks the lights keep updating after each step, writing `hue-zone-test.txt`. Nothing is saved.
- Troubleshooting log: `Documents\PrismLight\prismlight.log` records layout changes, Hue streaming starts and stops, and errors. A watchdog restarts the Hue sender if it ever stalls.
- Settings are saved in `Documents\PrismLight\settings.json`. Older versions used `%APPDATA%`, and those settings move over automatically. Each save keeps a `settings.json.previous` backup.
- To add an effect, subclass `Effect` in `PrismLight/Effects.cs` and register it in `EffectRegistry`

## License

MIT

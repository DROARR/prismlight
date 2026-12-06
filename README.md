# PrismLight

PrismLight is a lightweight Windows tray app that runs one lighting effect across every RGB device in your PC: motherboard, GPU, AIO, RAM, fans, keyboard and mouse. It can also drive **Philips Hue** lights as part of the same effect.

```
PrismLight (effects, tray, Hue)  ──SDK──►  OpenRGB server (hardware drivers)  ──►  motherboard, GPU, AIO, RAM, keyboard, mouse, fans
                                 ──HTTP─►  Hue Bridge                          ──►  Hue lights
```

PrismLight doesn't talk to hardware directly. It uses [OpenRGB](https://openrgb.org) as the hardware layer, so it supports whatever OpenRGB supports. PrismLight provides the effects, the device ordering, the Hue integration and a small tray UI. It's a single exe of about 1.4 MB, and effects take well under 0.1 ms per frame.

## Effects (24)

- **Flowing**, travelling across all devices in an order you choose: Rainbow Wave, Color Wave, Comet, Ripple, Police
- **Ambient:** Aurora, Ocean, Fire (burns upward on keyboards), Candle, Lava Lamp, Plasma, Starfield, Digital Rain, Heartbeat
- **Reactive:** Screen Ambient (follows your monitor's colours, like Hue Sync), Music Spectrum (a bar graph on keyboards), Bass Pulse, CPU Load Meter
- **Basic:** Static, Gradient, Breathing, Spectrum Cycle, Strobe, Off

Every effect has speed, brightness, two colours and a reverse option. You can also switch effects and brightness from the tray icon's right-click menu. A live preview shows every device, and a demo layout lets you browse effects before any hardware is connected.

## Setup

1. **Stop vendor lighting apps from fighting over the LEDs.** Disable or uninstall the lighting parts of Armoury Crate, NZXT CAM, iCUE, Mystic Light, RGB Fusion and similar apps. In Windows Settings, go to Personalization, then **Dynamic Lighting**, and turn off "Use Dynamic Lighting on my devices".
2. **Install OpenRGB** from https://openrgb.org. Run it as administrator once (RAM and GPU control need SMBus access) and confirm your devices show up.
3. **Run `PrismLight.exe`.** On the **Settings** tab, browse to `OpenRGB.exe`. PrismLight then starts OpenRGB as a hidden background server automatically. You can tick "Start PrismLight with Windows".
4. On the **Devices** tab, untick devices you don't want controlled, and use ▲/▼ to set the order effects travel in, for example RAM → motherboard → GPU → AIO → fans → keyboard → mouse.

## Philips Hue

1. **Keep using the Hue Sync app** for your room lights and pick **Screen Ambient** in PrismLight. Both follow the screen, so the PC and the room match.
2. **Or let PrismLight drive the Hue lights.** On the Philips Hue tab, click *Find bridge*, press the button on the bridge, then click *Pair*. Tick the lights you want and enable "Send PrismLight effects…". The Hue lights then act as one more device at the end of the chain. Stop syncing in the Hue Sync app first, because it takes control of the lights during a sync. Hue updates are capped at about 9 per second, the bridge's limit.

## Tested with

ASUS ROG motherboard (Aura USB), Gigabyte RTX 50-series GPU, NZXT Kraken + NZXT RGB & Fan Controller, G.Skill Trident Z5 RAM, ROG Keris mouse and ROG keyboard. Whether a given device works depends on OpenRGB. Newer GPUs and keyboards may need OpenRGB's experimental build.

## Build

Requires the .NET 11 SDK.

```
dotnet publish PrismLight -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist
```

- `PrismLight.exe --selftest` renders every effect headlessly and writes `selftest.txt`
- Settings are saved in `%APPDATA%\PrismLight\settings.json`
- To add an effect, subclass `Effect` in `PrismLight/Effects.cs` and register it in `EffectRegistry`

## License

MIT

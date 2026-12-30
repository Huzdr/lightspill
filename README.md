<p align="center"><img src="docs/cover.webp" width="100%" alt="Lightspill: a monitor whose picture spills its colors onto the wall behind it"></p>
<h1 align="center">Lightspill</h1>
<p align="center">Ambient light for your monitor on Windows. The colors at the edges of the screen continue on the wall behind it.</p>
<p align="center"><a href="https://github.com/Huzdr/lightspill/releases/latest"><b>Download</b></a> &nbsp;&nbsp;&nbsp; <a href="#set-up">Set up</a> &nbsp;&nbsp;&nbsp; <a href="#українською">Українською</a></p>

![The Lightspill window: lights on the left, the live screen and the strip in the middle, the Yeelight lamp on the right](docs/window.webp)

Lightspill watches the edges of the screen and sends their colors to an LED strip behind it. The window shows the light as it is right now: the picture, every LED and the glow around them.

## Download

Get `Lightspill.exe` from the [latest release](https://github.com/Huzdr/lightspill/releases/latest). It is one file with nothing to install. Put it in a folder you can write to, because it keeps its settings next to itself.

The exe is not signed, so SmartScreen may show a warning. Choose **More info**, then **Run anyway**, or [build it yourself](#build).

You need:

- Windows 10 1803 or newer, 64-bit
- an addressable LED strip (WS2812B and similar) on an Arduino or another controller running [Adalight](https://github.com/adafruit/Adalight) firmware, connected over USB

## Set up

Everything is on the **Strip** panel.

1. Choose the port of your controller. The baud rate must match the firmware.
2. Enter how many LEDs you have on each side. Use 0 for a side without a strip.
3. Turn on **Test**. The strip should look like the picture in the window. If it does not, change where the strip starts, its direction or the color order.

![The strip test: red on the left, green on top, blue on the right](docs/test.webp)

## What it does

- **Four modes:** screen, steady color, breathing and rainbow, with color, speed and brightness.
- **Boost for dark scenes:** dim colors of the screen get brighter while black stays black.
- **Any layout:** one to four sides, any starting corner, either direction, an offset for strips that start mid-side.
- **Full screen capture** through DXGI Desktop Duplication. The graphics card shrinks the picture, so the processor does very little.
- **Black bars** in films are detected and skipped.
- **Yeelight Screen Light Bar Pro** can join in: see [below](#yeelight-light-bar).
- **Reconnects by itself** after the cable is unplugged, the display mode changes or the PC wakes up.
- English and Ukrainian interface.

## Yeelight light bar

Lightspill can drive a Yeelight Screen Light Bar Pro together with the strip.

1. In the Yeelight app, open the lamp and turn on **LAN Control**.
2. In Lightspill, turn on **Yeelight**. The lamp is found by itself.

- **Front light** switches the white light on and off, here or in the tray menu. While it is on, set its brightness and color temperature (2700–6500 K).
- **Back light** follows the middle of the top side in every mode, shows its own color, or stays as you set it with the remote.

When you turn the lamp off in Lightspill or exit, the back light returns to the color it had before. It goes dark when the PC sleeps or shuts down, unless you chose to leave it alone.

## Limits

- The light bar shows one color at a time. Only the Screen Light Bar Pro (`lamp15`) has been tested, and Lightspill uses the first suitable lamp it finds.
- The light bar accepts only a few programs at a time. Turn off screen sync and effects in Yeelight Station while Lightspill drives the lamp.
- Protected video (Netflix and similar) can be captured as black, so the strip stays dark.
- Rotated monitors are not supported yet.
- HDR is converted to normal colors with a fixed white level and has not been tested on an HDR display.
- Long strips on a slow port run at a lower frame rate: 300 LEDs at 115200 baud give about 10 fps. Use a faster baud rate if your firmware allows it.

## Build

Needs the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0).

```
dotnet publish src -c Release -o app
```

`Lightspill.exe --selftest` checks the layout, the packets and live capture. It shows full-screen color patterns for about 20 seconds and writes `selftest.txt` next to the exe. The strip is not touched.

## Українською

Підсвітка монітора для Windows. Lightspill дивиться на краї екрана і передає їхні кольори на світлодіодну стрічку за ним.

**Завантажити:** `Lightspill.exe` з [останнього релізу](https://github.com/Huzdr/lightspill/releases/latest). Це один файл, встановлювати нічого не треба. Поклади його в теку, куди можна писати: налаштування лежать поруч. Файл не підписаний, тому SmartScreen може попередити: натисни **Докладніше**, потім **Усе одно запустити**.

**Потрібно:** Windows 10 1803 або новіша (64 біти) і адресна стрічка (WS2812B чи схожа) на Arduino або іншому контролері з прошивкою [Adalight](https://github.com/adafruit/Adalight).

**Налаштувати:**

1. На панелі **Стрічка** вибери порт контролера.
2. Впиши кількість діодів на кожній стороні, 0 там, де стрічки нема.
3. Увімкни **Перевірку**. Стрічка має збігтися з малюнком у вікні. Якщо ні, зміни початок, напрямок або порядок кольорів.
4. На панелі **Підсвітка** вибери режим.

**Лампа Yeelight Screen Light Bar Pro:** увімкни для неї **LAN Control** у застосунку Yeelight, а потім саму лампу на панелі **Yeelight**. Переднє світло вмикається там само або в меню біля годинника, а поки воно горить, можна змінити його яскравість і температуру. Задня підсвітка повторює середину верху стрічки, світить своїм кольором або лишається без змін. Після виходу Lightspill повертає їй попередній колір.

**Обмеження:** захищене відео (Netflix тощо) може захоплюватись чорним, повернуті монітори поки не підтримуються, HDR на справжньому HDR-екрані не перевірено.

## License

[MIT](LICENSE). Bundled libraries are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

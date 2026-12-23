![Zonix](Assets/logo-wide.png)

Zonix is a sound mixer for Windows. Every speaker or headset is a **zone**, and you choose which zone each app
or Chrome tab plays in. For example: games on your headset, Spotify on your speakers.

## Start

You need Windows 10 or 11 (64-bit). Nothing else has to be installed.

1. Put the `publish` folder where you want to keep it, for example `Documents\Zonix`. Keep `Zonix.exe` and
   `chrome-extension` together.
2. Open `Zonix.exe`.

Windows may say "Windows protected your PC", because the file isn't signed with a paid certificate. If you built it
yourself, choose **More info**, then **Run anyway**. With Smart App Control on, Windows can block it completely.

## Use

| You want to | Do this |
| --- | --- |
| Move an app | Drag its card to another zone, or use the list on the card |
| Change volume or mute | Use the slider or speaker button on the card |
| Silence everything | **Mute all**. Pressing it again leaves devices muted that were already muted |
| Keep different setups | Choose a profile (Everyday, Gaming, Work, Music). It remembers every change you make while it's active |
| Use keyboard shortcuts | **Settings**, click a box, press the keys, for example Ctrl+Alt+1 |
| Hide Zonix | Minimize it. It stays next to the clock, maybe behind the **^** arrow |
| Start with Windows | **Settings**, **Start with Windows, in the tray** |
| Close Zonix | The **X** button, or right-click the tray icon and choose **Exit** |

After you close Zonix, apps stay on the device you chose, because Windows remembers that. Profiles, shortcuts and
Chrome tabs only work while Zonix is running.

## MicZone

Choose **MicZone** at the top to pick a microphone, set its volume, mute it, and see how loud it is.

- **Volume and mute belong to Windows**, so they normally count for every app that uses that microphone, and they stay
  after you close Zonix. A few apps change the volume themselves.
- **Your choice of microphone is for Zonix only.** Discord and games keep their own microphone setting.
- **Privacy.** To measure the level, Zonix opens the microphone while you see the MicZone page, and Windows shows its
  microphone icon. The sound is measured and dropped right away. It is never recorded, saved or sent.
- **Bluetooth headsets** may play sound in lower quality while their microphone is on, so Zonix asks first.

## SoundDeck

Choose **SoundDeck** at the top for a board of sound buttons.

| You want to | Do this |
| --- | --- |
| Add sounds | **Add sounds**, or drop MP3, WAV, FLAC or OGG files on the page |
| Play or stop | Click the button, or the square on it. **Stop all** stops everything |
| Change the volume | Use the slider on the button |
| Change the name, category or picture | Click the pencil |
| Play it with a key | Click the pencil, then the **Shortcut** box, and press for example F6 or Ctrl+Alt+1 |
| Stop everything with a key | **Settings**, **Stop all SoundDeck sounds** |
| Play it on another device | Click the pencil and choose it under **Plays on** |
| Repeat a sound | Click the pencil, then **Repeat until I stop it**. Play it again to stop it |
| Change the order | Drag a button onto another one, or use **Earlier** and **Later** |
| Keep different boards | **New collection**. One sound can be in several collections |

Zonix keeps its own copy of each sound, so you can move or delete the original. Several sounds can play at once, each on
its own device. If that device is disconnected while a sound plays, the sound stops. Until the device is back, the sound
plays on the Windows default. Zonix doesn't send sounds to voice chat.

**A single key such as F6 stops working in games and other apps while Zonix runs.** It also doesn't react while you hold
Ctrl, Alt or Shift. F12 alone can't be used, because Windows keeps it.

## Chrome tabs

In Zonix, choose **Chrome tabs**. A small window with three steps stays on top while you work in Chrome:

1. **Open Chrome** opens the extensions page (`chrome://extensions`). Turn on **Developer mode** there.
2. **Copy the folder**. In Chrome, click **Load unpacked**, press Ctrl+V and click **Select Folder**.
3. **Connect Chrome**. A page opens and connects by itself. Click its two **Allow** buttons.

When a tab needs it, the card says **One click needed**: open that tab and click the Zonix icon in Chrome.

If you move the Zonix folder, load the extension again from the new place.

**Privacy.** The extension only talks to Zonix on your own PC (`127.0.0.1`), with a pairing code. Chrome asks for the
microphone because it hides the names of speakers without it. The extension never listens to it.

| Chrome permission | Why |
| --- | --- |
| `activeTab`, `tabCapture`, `offscreen` | Play a tab on another device after you click the extension |
| `scripting`, and website access (optional) | See tab names, and change the players on a page |
| `storage`, `alarms` | Remember the pairing code, and reconnect to Zonix |
| Microphone (optional) | See the names of your speakers and headphones |

## Known limits

- **Moving apps uses a hidden part of Windows** that Microsoft doesn't document. A Windows update could break it.
  Volume and mute would still work, and Zonix tells you when a move fails.
- **Some apps choose their own device** (such as Discord). Change it in the app's own settings.
- **Some apps only move after a restart**, or when they play the next sound.
- **Windows system sounds** can't be moved.
- **Most Chrome tabs need one click** before they can move. This is a Chrome rule, and it lasts until you close the tab.
  Tabs without that click have no moving level bar.
- **Shortcuts** need two of Ctrl, Alt and Shift, except for sounds. A game that runs as administrator, or that takes over the keyboard,
  may block them.
- **Two devices with exactly the same name** can't be told apart in Chrome. Rename one in Windows sound settings.

Zonix never puts code into other programs. It only uses Windows audio functions from outside.

## Where files are

- Settings: `%AppData%\Zonix\settings.json`
- SoundDeck: `%AppData%\Zonix\sounddeck.json`, with the sounds in `%AppData%\Zonix\Sounds`
- Error log: `%LocalAppData%\Zonix\logs`

To remove Zonix: turn off **Start with Windows**, close it, then delete its folder and the two folders above. Remove the
extension in `chrome://extensions`. To undo moved apps, use Windows **Settings > System > Sound > Volume mixer > Reset**.

## For developers

You need the .NET 10 SDK or newer.

```powershell
dotnet build
dotnet test
dotnet publish zonix.csproj -p:PublishProfile=win-x64   # makes publish\Zonix.exe
powershell -File Assets\make-icons.ps1                  # after changing Themes\Logo.xaml
```

| Folder | Contents |
| --- | --- |
| `Audio` | Everything that talks to Windows audio, on its own thread |
| `Browser`, `chrome-extension` | The local connection to Chrome, and the extension |
| `Profiles`, `Hotkeys`, `Services` | Rules and profiles, shortcuts, settings, startup and the log |
| `Soundboard` | SoundDeck's library of sounds and collections |
| `ViewModels`, `Views`, `Controls`, `Themes` | The window |

App routing is based on EarTrumpet. See [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).

# IP Messenger

A messenger for the local network, without a server. It also works with people who use the original [IP Messenger](https://ipmsg.org).

The newest `.exe` is under [Releases](https://github.com/jaganedits/ip-messenger/releases/latest).

## Install

1. Download `IPMessenger.exe` and open it (64-bit Windows 10 or 11). Windows may warn that it doesn't know the app, because it is not signed. If you got the file from someone you trust, click **More info**, then **Run anyway**.
2. Click **Install**. The app gets its own place on the PC, an icon in the Start menu and a line in Windows' **Installed apps**. It also starts with Windows and brings in your old messages from the original IP Messenger. Untick what you don't want. You can delete the downloaded file then.
3. You can keep the original IP Messenger. If it is open when this app starts, the app asks if it should close it. Click **Yes**, or colleagues on the original see you twice, once for each app. **No** keeps both open. To change that later, open the settings of this app, then **Network**, and switch off **I also use the original IP Messenger on this PC**.
4. If the Windows firewall asks, allow **Private networks**. Without this, nobody can find you.
5. Click the settings icon (two sliders), and enter your name and group. Everything there saves by itself.

## Use

- **Send:** click a person, type, press Enter. Shift+Enter starts a new line.
- **Reply, copy or forward:** point at a message and click the arrow next to it, or right-click the message. To forward, choose people and click **Send**. The pop-up has an icon to copy.
- **Favourites:** in the same menu, choose **Star**. In the history, click the star next to the search box to see only messages with a star.
- **Pop-up:** it shows who wrote. Answer in it with Enter, or click the speech bubble to open the chat.
- **Emoji:** click the smiley, or press the Windows key and the full stop.
- **Send to several people:** hold Ctrl or Shift and click them, or click the people icon next to a group. If you already wrote something, click another person: it comes along.
- **Files and pictures:** use the paperclip, drop files on the chat, or paste a picture with Ctrl+V. For a whole folder, open it and click **Open** without choosing a file.
- **Mark a screenshot:** click the capture button and choose a part of the screen. Draw a box, a line or an arrow with a note, then click **OK**. The pencil next to an attached picture does the same.
- **Copy a screenshot:** click **Copy** while marking, or right-click a picture in the chat. Then paste it in another app.
- **Chats and Groups:** the two icons at the top left. Groups lists people under their group.
- **Pin a person:** open the chat and click the pin at the top right. They stay at the top of the list.
- **Away:** click your own picture at the bottom left and choose a message.
- **Ticks:** one = waiting, two grey = arrived, two blue = read. People on the original IP Messenger always stay grey.
- **Light or dark:** click the settings icon (two sliders), then **General**, and choose the **Theme**.
- **Closing the window** keeps the app running near the clock. To stop it, right-click its icon there and choose **Exit**.

## Update

When there is a new version, a card for it shows below the list of people. Click **Update**, and the app updates, closes and opens again by itself. You can also look yourself: click the settings icon (two sliders), then **About**, **Check for updates** and **Update now**.

If the update fails, do it by hand, as below.

Version 1.0.2 and older don't have this button. To update by hand:

1. Right-click the app's icon near the clock and choose **Exit**.
2. Download the new `IPMessenger.exe`, open it and click **Install**.

Your messages, pictures and settings stay. They are in `Documents\IP Messenger`, not in the `.exe`.
Your version, and what is new in it, is on the **About** page of the settings.

## Uninstall

Open Windows' **Settings**, **Apps**, **Installed apps**, find **IP Messenger**, and click **Uninstall**. Your messages, pictures and settings stay in `Documents\IP Messenger`. Delete that folder if you don't want them.

## For developers

Needs the .NET 10 SDK. Run the checks with `dotnet run --project Check`.

To release a new version, for example 1.1.0, write it in `<Version>` in `IPMessenger.csproj`, commit and push the change, then run the commands below. The app compares that number with the release, and only accepts a file named `IPMessenger.exe`.

```powershell
dotnet publish IPMessenger -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o "publish\For colleagues"
gh release create v1.1.0 "publish\For colleagues\IPMessenger.exe" --title "IP Messenger 1.1.0" --notes "What is new"
```

## Licence

[MIT](LICENSE). You may use, change and share the code, as long as the copyright note stays in it.

This is a separate app, not the official IP Messenger. That one is made by Hiroaki Shirouzu and FastCopy Lab, at [ipmsg.org](https://ipmsg.org).

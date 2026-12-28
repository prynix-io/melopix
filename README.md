# MeloPix

**Music & photo transfer for iPhone and iPad.** A free Windows program that works without opening iTunes.

English · [ไทย](README.th.md)

**[⬇ Download MeloPix.exe](https://github.com/prynix-io/melopix/releases)** · Windows 10 and 11, 64-bit · nothing to install · beta

![Adding songs in MeloPix](docs/add-songs.png)

- **Send MP3s to the Music app** over a USB cable. Fix names and set the order first.
- **Edit or delete songs** that are already on the device.
- **Copy photos and videos to the PC**, sorted by month. Photos you already have are skipped, even under another name.
- **Send photos to the Library** over Wi-Fi, like photos you took yourself.

It copies only what you choose. It never deletes anything unless you ask it to.

![Copying photos to the PC](docs/photos.png)

## Before you use it

- **This is a beta.** It has been tested with one iPhone on iOS 27.3 and one iPad on iPadOS 27.2.1. The iPad received one test song. Other versions may not work. Keep your original files, and send one song first.
- **MeloPix never asks for administrator rights.** Windows can ask for them at two moments: when you install Apple's driver, and when you first send photos over Wi-Fi and allow the program in Windows Firewall.
- **It uses a sync method that Apple doesn't document.** An iOS update can break it.
- **Don't sync music to the same device with iTunes afterwards.** iTunes may replace all the music on it.
- **The .exe isn't signed yet**, so Windows may warn about an unknown publisher. Download it only from this page. Each release lists its SHA-256, so you can check your copy:

  ```powershell
  Get-FileHash .\MeloPix.exe
  ```

## Privacy

No account, no ads, no tracking. MeloPix doesn't contact the internet by itself: links open in your browser when you click them. Songs travel over the cable, and photos over the cable or your own network. A log with song names stays on your PC, in `%LOCALAPPDATA%\MeloPix\log.txt`.

## Support MeloPix

MeloPix is free and nothing in it is locked. If it helps you, you can [leave a tip on Ko-fi](https://ko-fi.com/prynix). It is optional and unlocks nothing. [Reporting a problem](https://github.com/prynix-io/melopix/issues) or telling a friend helps too.

## What you need

- Windows 10 or 11, 64-bit
- A USB cable that carries data (some charging cables don't)
- **Apple Mobile Device Support**, Apple's driver. The iTunes program itself isn't needed.
- An iPhone or iPad with **Sync Library** turned off in its Music settings. If it has never received songs from a computer, the program sets it up once

### If iTunes is already on the PC

You're ready. To remove iTunes and keep the driver, open Windows Settings > Apps and uninstall only **iTunes**. Keep **Apple Mobile Device Support**.

### If iTunes isn't on the PC

1. Open this program. The top of the window says **Apple's driver is missing**.
2. Click **Download from Apple**. Your browser downloads the iTunes installer from apple.com (about 200 MB).
3. Install it. You don't need to open iTunes.
4. Connect the iPhone. It shows up in the window by itself. If it doesn't, restart the PC.

iTunes and Apple Devices from the Microsoft Store haven't been tested with this program.

### If the iPhone or iPad has never received songs from a computer

The top of the window says **needs a one-time setup**. iTunes isn't needed for this.

1. Click **Set up iPhone** (or **Set up iPad**), read the message, and click the button in it to confirm.
2. Keep the cable plugged in until the top of the window shows **Connected**. It takes a few seconds.

Music that is already on the device stays. After the setup, don't sync the device with iTunes or Apple Devices, because they can remove the songs you sent with this program. The program can't undo the setup.

## First start

1. Open `MeloPix.exe`. There is nothing to install, and you can keep it in any folder. The first start can be slow.
   - In the project folder you can double-click `startup.bat` instead. It builds the .exe first if it isn't there (this needs the .NET 10 SDK).
2. Windows may warn about an unknown publisher, because the file has no digital signature. If you trust where you got it, click **More info**, then **Run anyway**.
3. Close iTunes, Apple Devices and 3uTools.
4. Connect the iPhone and unlock it. If it asks, tap **Trust** and enter its passcode.
5. When the top of the window shows the iPhone's name, free space and number of songs, you can start.

## Send songs

1. Drag files or folders into the window, or click **Add files** or **Add folder**.
2. Check the names. If a yellow bar appears, see "Names look wrong" below.
   - The top right shows how many songs are duplicates. They stay in the list but aren't sent.
3. Fix names and set the order if you like. Songs whose track numbers have the same color belong to the same album.
4. Click **Send … songs to iPhone**. Keep the cable plugged in until it is done.
5. **Sent** means the program read the song back from the iPhone and found it there.

**Stop sending** finishes the songs already on their way (up to 20), then stops. The rest stay in the list, and **Send** continues with them. Don't pull the cable to stop.

The files on your PC are never changed. Your edits go only into the copies sent to the iPhone.

### Listen to a song

Click **▶** in front of a song, on either tab. Nothing extra has to be installed.

- Click the button again to pause. The bar at the bottom shows where the song is: drag or click the line to jump, set the volume, or close it with **×**. It closes by itself when the song ends.
- One song plays at a time. Playing a song doesn't select or change it.
- Under **Songs on iPhone**, the program first copies the song to a temporary folder on the PC, so keep the cable plugged in. The copy is deleted afterwards, and nothing on the iPhone changes.
- **▶** is gray while the iPhone is being changed, and for songs that aren't downloaded to the iPhone, such as many marked **From Apple**.

### Edit songs

- Double-click a title, artist or album in the table, or select a song and edit it on the right.
- To edit several songs together, select them with Ctrl or Shift. **Mixed** means the songs have different values. They stay as they are unless you type something.
- **Ctrl+Z** undoes the last change to the list: edits, order, removed or added songs, even **Clear all**. **Ctrl+Y** does it again. The arrow button next to **Add folder** does the same as Ctrl+Z. Sending starts a new history. It doesn't work under **Songs on iPhone**, where you use **Restore original** instead.
- The program warns you before it closes if you have changes that were not sent or saved.
- **Restore from file** drops your edits to the selected songs.
- Songs that were already sent can be edited under **Songs on iPhone**.
- **Remove** takes the selected songs off the list. **Clear all** empties the whole list, including songs hidden by a filter, and asks first. Neither one deletes files on the PC or songs on the iPhone.
- Songs without an artist or album are sent as `Unknown Artist` and `Unknown Album`.

### Names look wrong

Names stored as Unicode show correctly in every language. Older files can have two problems:

- **Strange letters such as `Êàëèíêà`.** The file doesn't say which language it is in. The yellow bar tells you how many songs have this. Click **Select them**, then choose the language under **Names look wrong? Read them as**. If the songs are in different languages, select and change them one group at a time. **As stored** goes back to the original letters.
- **`????`.** Another program lost the letters when it saved the file, so they can't be brought back. This program takes the title and artist from the file name instead. Type the album yourself.

Names that are clearly Thai are fixed as soon as you add the songs. The yellow bar shows how many, and **Undo** takes it back.

### Sort and filter

This works on both tabs.

- **Sort:** click a column name. Click again to reverse the order.
- **Filter:** click the funnel in a column header, then type part of a name or tick values. You can filter several columns at once. **Clear filter** shows every song again.
- **Edit a whole group:** filter it, click one row, press Ctrl+A, then edit on the right.

While a filter is on, only the songs you can see are sent, saved or edited, and the button says so, for example **Send 23 shown to iPhone**. **Clear all** is the exception.

Sorting doesn't change track numbers that came from the file or that you typed. It changes them only in albums the program numbered itself. To number songs in a new order, drag the rows or use the arrow buttons.

### Choose how titles look on the iPhone

The Songs list in Music is alphabetical by title. **Title format on iPhone** sets what the title says.

- The default is the plain `Title`. Music shows the artist below it.
- Choose `Artist - Title` to keep songs by the same artist together in that list.
- You can type your own format with `Artist`, `Album Artist`, `Title`, `Album`, `Track` and `Year`. It must include `Title`, for example `Track. Title (Artist)`.
- Parts a song has no value for are left out.
- The text next to the box shows a real example. The program remembers your choice.

The format applies to songs you send from then on, not to songs already on the iPhone.

### Play songs in the order you want

Music plays an album by track number. For songs from different albums:

1. Select the songs and type one album name on the right. If the artists differ, the program sets the album artist to `Various Artists`, because Music would otherwise split the album.
2. If the files already had the same album name but the songs have different colors, click **Combine into one album**.
3. Drag the rows or use the arrow buttons. The track numbers follow.
4. On the iPhone, open that album and play it with shuffle off.

## Edit or delete songs already on the iPhone

**Songs on iPhone** lists every song on the phone, exactly as it is stored there. **Nothing changes on the iPhone until you click Save or Delete.**

1. Tick the songs you want to change. The box in the header ticks all of them, or none. Clicking a row anywhere else ticks only that row.
2. Edit on the right. With several songs ticked, what you type applies to all of them. You can also double-click a name in the table.
3. Names you changed turn brown, and the status says **Not saved yet**. Point at a name to see what the iPhone has now.
4. Click **Save … songs to iPhone** and confirm. This saves every changed song, ticked or not. It takes about 6 seconds per song. Keep the cable plugged in. **Stop after this song** ends it early.

**Songs without an artist:** if the title looks like `Artist - Title`, click **Fill in artist for …**. It fills in the ticked songs, or all of them if none is ticked. Look at the names before you save, above all those marked **Check artist**.

**Refresh** (or F5) reads the iPhone again, for example after you deleted songs in the Music app. Changes you haven't saved stay.

- You can also change genre, year and track number, but a genre can't be made empty again.
- **Genre** has a list on both tabs: genres already on the iPhone first, then common ones. Click the arrow, or type a part such as `kp` and press Enter for K-Pop. You can also type a genre of your own. Music shows every spelling as its own genre, so pick from the list when you can.
- When you unplug the iPhone, the table empties. Changes you haven't saved are kept while the program is open, and come back when you connect the same iPhone.
- A song without an album gets the artist's name as its album. You can change that before saving.
- The program saves one song at a time and reads it back. It stops at once if anything about another song changed.
- **Be sure of artist names before you save.** Once several songs share an artist, the program no longer lets you change that artist, because the iPhone would rename it on all of them. Other fields can still be changed.
- The old names are written to `%LOCALAPPDATA%\MeloPix\log.txt`.

### What the statuses mean

| Status | Meaning | What to do |
|---|---|---|
| No change | The row shows exactly what is on the iPhone | Nothing |
| From Apple | The song came with your Apple Account, such as a purchase, not from a PC | It can't be edited here. Delete it in the Music app |
| No artist | The iPhone has no artist for this song | Type one, or click **Fill in artist for …** |
| Not saved yet | You changed this song here, but not on the iPhone | Save |
| Check artist | Not saved yet. The artist was read from the title and may be wrong | Check it, then save |
| Enter … / Spell as … | Something is missing or spelled differently from what the iPhone has | Type what it asks for |
| Save failed | Saving stopped at this song | Read the reason below the table, then save again |

The same list is on the right of the window while no song is ticked.

### Delete songs

1. Tick the songs. To delete everything, use the box in the header.
2. Click **Delete** at the bottom right, or press the Delete key.
3. Check the names in the question, then click **Delete**. Keep the cable plugged in until it is done.

- **This can't be undone.** The songs also leave the iPhone's playlists. Files on the PC are not deleted, but a song that is only on the iPhone is gone for good.
- The program reads the iPhone again afterwards. It stops at once if another song is missing or changed.
- More than 20 songs are deleted in groups of 20. **Stop deleting** ends it after the current group.
- Songs marked **From Apple** can only be deleted in the Music app: touch and hold the song or its album, tap **Delete from Library**, then click **Refresh** here. If you tick them together with other songs, only the others are deleted.
- Deleted titles are written to `%LOCALAPPDATA%\MeloPix\log.txt`.

## Copy photos to the PC

**Photos on iPhone** lists the photos and videos on the device. This only reads. Nothing on the iPhone changes.

1. Open the tab and wait for the list. With thousands of photos it can take a minute.
2. Click **Tick all**, or tick months, albums or single photos. Photos that iTunes put on the device are in groups of their own.
3. Click **Copy to PC** and choose a folder. Keep the cable plugged in.

- The right side shows the photos of everything you ticked, under the name of each folder, and those of the folder you clicked last.
- Files keep the name the Photos app has for them, and go into a folder per month (`202612__`) or per iTunes album.
- **Photos already in the chosen folder or its subfolders are skipped, even under another name.** The program compares the contents. So you can tick everything each month and only new photos arrive. Choose the same folder every time: the program offers the last one. Inside it you can move and rename files as you like.
- You get each photo as the Photos app shows it. Tick **Also keep the originals** to get the version from before edits as well.
- Photos that are only in iCloud can't be copied. The program tells you how many.

## Send photos to the iPhone

The photos end up in the Library, like photos you took yourself: you can edit and delete them on the device. They travel over Wi-Fi, because the device only lets one of its own apps, here Safari, save photos like that.

1. Put the iPhone and the PC on the same Wi-Fi. Also connect the cable if you want the program to skip duplicates and check the result.
2. Open **Add photos** and drop photos, videos or folders into the window.
3. Click **Send … to iPhone**. If Windows Firewall asks, allow the program.
4. Scan the code with the iPhone's camera and tap the link.
5. Safari warns that the connection is not private, because the page comes from your PC and not from a website. Tap **Show Details**, then **visit this website**, and confirm with **Visit Website**. Only do this right after scanning the code in this program.
6. Tap **Save** on the page, then **Save Images** or **Save Items**. Many photos come in several sets.
7. Wait for **Finished**. Then you can close the page.

**Quick guide with pictures** shows these steps one by one in a window of its own.

- **Photos already on the iPhone are skipped, even under another name.** A photo that was shrunk or converted by another program has different contents and may not be recognized. Photos that iTunes synced don't count, so you can send your originals of those.
- The iPhone gives photos new names such as `IMG_1148`. The program remembers the old name and uses it when you copy the photo back to this PC.
- JPEG and PNG photos, and videos, that have no date inside get the date of the file. Other kinds, such as HEIC, are sent as they are. Without a date inside, they appear under today.
- A Live Photo arrives as a photo and a separate video.
- The files on your PC are never changed.

## Troubleshooting

| Message or problem | What to do |
|---|---|
| Apple's driver is missing | Click **Download from Apple**, or see "What you need" |
| No iPhone or iPad connected | Unlock the iPhone and reconnect the cable. Try another cable or USB port, then click **Try again** |
| Plugged in, but not answering | Windows sees the cable, but the iPhone doesn't reply. Unlock the screen. If that doesn't help within a few seconds, unplug the cable and plug it in again |
| **Save** or **Send** is gray | The iPhone isn't connected. Reconnect it. Changes you haven't saved come back with it, and the button works again |
| The iPhone doesn't trust this PC yet | Click **Try again**, then tap **Trust** on the iPhone |
| Close iTunes or Apple Devices | Close them, then try again |
| The iPhone doesn't accept songs from a PC | Turn off **Sync Library** in the iPhone's Music settings |
| This iPhone needs a one-time setup | Click **Set up iPhone**. See "If the iPhone or iPad has never received songs from a computer" |
| This iPhone isn't ready yet | Open the Music app on the iPhone once, then click **Try again** |
| Another program or computer synced this iPhone before and left it in a state this version can't use | This version can't use it. Nothing on it was changed. It can happen after restoring the iPhone from a backup on a computer |
| Some songs on the iPhone have no audio file | Delete the songs it names under **Songs on iPhone**, then send them again. This usually happens when the cable came loose while sending |
| Spell as … | The iPhone already has this artist, album or genre with another spelling, such as different capitals or accents. Use the spelling shown |
| This edition of Windows has no media player | Windows "N" editions come without one. In Windows Settings, open **System > Optional features** and add **Media Feature Pack**, which is free. Sending songs works without it |
| Windows can't play this song | The file is damaged or copy-protected, or Windows doesn't know its format |
| The page for photos doesn't open on the iPhone | Put both on the same Wi-Fi, not a guest network. If the program offers several networks, choose another one. Allow the program in Windows Firewall |
| Not a usable MP3 | The file is damaged, or it is another format renamed to `.mp3`. Convert it to MP3 first |
| Already on iPhone | The iPhone has a song with the same title and artist, and a length within 2 seconds, so this one was skipped. A title like "Artist - Title" counts as the same song |

For more detail, open `%LOCALAPPDATA%\MeloPix\log.txt`.

## Good to know

- **Cover art isn't sent yet.**
- Only MP3 files can be sent. Other music and video files, such as `.m4a`, are left out, and the program tells you how many.
- **Don't sync music to this iPhone with iTunes afterwards.** iTunes may replace all the music on it.
- The program uses a sync method that Apple doesn't document. An iOS update can break it, so send one song first after updating.
- Always keep your original MP3 files on the PC.

## For developers

MeloPix is written in C# with WPF. Bug reports and pull requests are welcome.

You need the .NET 10 SDK.

```powershell
dotnet test tests/MeloPix.Tests
```

```powershell
dotnet publish src/MeloPix -p:PublishProfile=SingleFile
```

The result is in `dist\`. Every version tag is tested and built by GitHub Actions, see `.github/workflows/release.yml`.

## License

Copyright (c) 2026 PRYNIX. MeloPix is licensed under the [GNU General Public License 3.0](LICENSE): you may use, study, change and share it, and versions you pass on must stay under the same license with their source code. It comes without any warranty. The work of others in it is listed in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).

MeloPix is not affiliated with or endorsed by Apple Inc. iPhone, iPad and iTunes are trademarks of Apple Inc.

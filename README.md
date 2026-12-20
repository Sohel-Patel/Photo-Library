# PhotoLibrary

Your own private place for the family photos and videos. The Android phones back up to a computer at home, and you look at everything in a web browser or in the phone app. Nothing goes to the internet.

This page is for the person who sets it up at home. You do not need to know programming. If you are a developer, see the last part of this page.

## What it is, and what you need

PhotoLibrary has two parts:

- **The server** runs on one Windows PC at home. It keeps the photos and videos.
- **The app** runs on each Android phone. It sends new photos and videos to the server.

You need:

- A **Windows 10 or 11 PC** (64-bit) that stays at home.
- A **folder on a disk with plenty of free space** for the photos. A second drive such as `D:` is best. Do not use your user folder.
- An **Android phone** (Android 10 or newer) on the **same Wi-Fi** as the PC.
- The installer file `PhotoLibrary-Setup-<version>.exe` and the phone app file `com.suhel.photos-Signed.apk`. (`<version>` is the version number, for example `0.1.0`.) Your helper gives them to you, for example on a USB stick.

**The PC must be on for the backup to work.** The phone only backs up while the PC is on and on the same Wi-Fi. The server starts by itself when the PC starts. Nobody has to log in to Windows.

## 1. Install on the PC

1. Copy `PhotoLibrary-Setup-<version>.exe` to the PC and double-click it.
2. **Windows may say "Windows protected your PC".** This is normal. The installer is not signed with a paid certificate, so Windows does not know it. To go on: click **More info**, then click **Run anyway**. Only do this for the file you got from your own helper.
3. Windows asks if the program may change your PC. Click **Yes**. The installer needs this to start the server as a Windows service.
4. Click **Next** on each page. One page asks for a **port**. Keep **5080** unless another program already uses it. (If you already installed before, this page is skipped.)
5. At the end, keep **Open the setup page in the browser** ticked and click **Finish**.

The installer puts the program in `C:\Program Files\PhotoLibrary` and starts a Windows service called **PhotoLibrary**. It opens the Windows Firewall for the port, **for private networks only**.

**Set your Wi-Fi to "Private".** In Windows: Settings, Network & internet, Wi-Fi, click your home network, and choose **Private network**. If it stays "Public", the phones cannot reach the server.

### If Windows blocks the installer and there is no "Run anyway" (Smart App Control)

Some Windows 11 PCs have **Smart App Control**. It is stricter than the warning in step 2: it blocks the installer, and the window has **no "More info" and no "Run anyway"**. You cannot go on until you turn it off.

1. **Check if it is on.** Open **Windows Security**, then **App & browser control**, then **Smart App Control settings**. It says **On**, **Evaluation** or **Off**.
2. If it is **On** or **Evaluation**, choose **Off**.
3. Run the installer again.

**Warning:** on most Windows 11 versions you **cannot turn Smart App Control on again** without resetting Windows. **Windows Defender** (the virus protection) and the firewall stay on. Only do this on your own PC, and only to install the file you got from your own helper.

## 2. The setup page (wizard)

Your browser opens `http://localhost:5080`. The page has five steps:

1. **Where should your photos be kept?** Click a drive, or type a folder, for example `D:\PhotoLibrary`. Click **Check this folder**, then **Use this folder**. Pick a folder on a data drive with plenty of free space, not in your user folder.
2. **Create the admin account.** Choose a user name and a password (at least 8 characters). This is the account you log in with.
3. **How much space may it use?** You can set a limit in GB, or leave it empty.
4. **Name your server.** Any name you like.
5. **Ready.** The page shows the address of the server for your phone and a link **Connect a phone**.

After step 1 the server restarts by itself for a few seconds. Wait: the page goes on by itself.

## 3. Give the PC a fixed address on your router

Your phone finds the PC by its address on the home network (for example `192.168.1.20`). Routers can give a different address after a restart, and then the phone cannot find the PC. Ask the router to **always give this PC the same address**. This is called a *DHCP reservation* (some routers say *address reservation*, *static lease* or *bind IP and MAC*).

**A. Find the PC's address and MAC address**

1. Press the Windows key, type `cmd`, press Enter.
2. Type `ipconfig /all` and press Enter.
3. Under your Wi-Fi (or Ethernet) adapter, write down: **IPv4 Address** (for example `192.168.1.20`), **Physical Address** (the MAC address, like `AA-BB-CC-DD-EE-FF`) and **Default Gateway** (the router's address).

**B. If the PC uses Wi-Fi: switch off "Random hardware addresses"**

In Windows: Settings, Network & internet, Wi-Fi, click your home network, and set **Random hardware addresses** to **Off**. If you skip this, Windows can change its MAC address and the reservation does nothing. A PC with a network cable does not need this.

**C. Reserve the address in the router**

1. Open a browser and type the **Default Gateway** address from step A (for example `192.168.1.1`).
2. Log in. The router's user name and password are often printed on a sticker on the router.
3. Look for a page called **DHCP reservation**, **Address reservation**, **Static lease**, **Static DHCP** or **Bind IP and MAC**. It is usually under LAN, Network or DHCP settings.
4. Add a new entry with the **MAC address** and the **IPv4 address** from step A. Save.
5. Restart the PC and run `ipconfig` again. The address must be the same.

**Jio Fiber router.** The router page is usually at `192.168.29.1`, but use the **Default Gateway** from step A. The login is on the sticker on the router. Look for the LAN or DHCP settings and an address reservation list, and add the MAC address and the address there. Menu names can differ between Jio router models, so follow the general steps above.

**If the address changed anyway:** the phone cannot find the server. Open the web app on the PC, choose **Connect a phone** and connect the phone again with the QR code (part 4).

## 4. Install the app on the phone and connect it

**Install the app**

1. Copy `com.suhel.photos-Signed.apk` to the phone (USB cable, USB stick with an adapter, or a Google Drive link).
2. Open the file on the phone (in Files or Downloads).
3. The first time, Android says it is not allowed to install unknown apps. Tap **Settings**, switch on **Allow from this source**, go back and tap **Install**. The wording is a little different on each phone.
4. Open the app. It shows **Connect to your server**.

**Connect with the QR code**

1. On the PC, open `http://localhost:5080` and log in. In the top bar click **Connect a phone**, then **Show QR code**.
2. On the phone, tap **Scan QR code** and point the camera at the code on the PC screen.
3. The phone logs in by itself. You do not type an address or a password.

The code works **once** and only for a few minutes. If it ran out, click **Make a new code**. If you cannot scan, you can type one of the addresses shown under the code into the app instead. The page also shows **That was not me**: click it if a code was used by a phone that is not yours.

## 5. Daily use

**Backup.** Open the app and tap the **Backup** tab.

1. The first time, tap **Set up backup** and allow access to your photos and videos. Choose **Allow all** (the backup copies all photos and videos, so it needs all of them). It also needs the photo location permission, so the place stays inside your photos.
2. Tap **Backup now**. The photos and videos are sent to your PC. You can tap **Stop** at any time: next time it goes on where it stopped.
3. When it is done the tab says **Backup complete**. If some items could not be backed up, it says **Backup finished** and shows how many. The lists on the tab say why.

By default the app backs up over **Wi-Fi only**. You can change this on the Backup tab (**Back up over**). Mobile data can cost money, because photos and videos are big.

**"Server is off".** At the top of Photos, Trash and Settings the app shows **Server is on** or **Server is off · last seen …**. "Off" means the phone cannot reach the PC. That is normal when the PC is off, or when you are away from home Wi-Fi. Nothing is lost. Turn on the PC, connect the phone to the home Wi-Fi, and the message goes away by itself (it can take up to half a minute).

**The PC must be on** for a backup. Photos you take while the PC is off are backed up the next time you tap **Backup now** with the PC on.

**On the PC** open `http://localhost:5080` in a browser to look at the photos. Deleted photos stay in the Trash for 30 days.

**Videos over 4 GB are not backed up.** The limit is 4,096 MB per file. Such a video shows under **Too big** on the Backup tab. It stays on the phone.

## 6. "Your photo library was not found"

If the web page (and so the phone) shows **Your photo library was not found**, the server is running, but it cannot find the folder with your photos. Most often the disk is not connected (for example a USB disk that was unplugged, or a drive that did not start). Your photos are safe: the server does not open that folder, and does not change or make anything in it.

What to do:

1. Connect the disk and switch it on.
2. Wait. The server looks again every 30 seconds and goes on by itself. You do not need to restart it. The web page opens the photos by itself.
3. If it does not come back: open File Explorer and check that the folder is there. If the drive letter changed (for example `D:` is now `E:`), see "Moving the library" below and put the new letter in `StorageRoot`.

The phone shows **Server is off** meanwhile. This is normal.

If the page says **This folder holds a different library**, `StorageRoot` points at a different photo library than the one this server was set up for. Put the right disk back, or correct `StorageRoot` in the settings file (part 7, step 4) and restart the **PhotoLibrary** service.

## 7. Moving the library to another disk (by hand)

Do this when the old disk is full, or you got a new one. Take your time and keep the old folder until the end.

1. **Stop the server.** Press the Windows key, type `Services`, open it, find **PhotoLibrary**, right-click it and choose **Stop**.
2. **Copy the whole library folder** (the folder you chose in the setup page, for example `D:\PhotoLibrary`) to the new disk with File Explorer, for example to `E:\PhotoLibrary`. Copy everything inside, including the file `photolibrary-library.json`. This can take a long time for a big library.
3. **Compare.** Right-click the old and the new folder, choose **Properties**, and check that the number of files and the size are the same.
4. **Change the setting.** Open Notepad **as administrator** (right-click Notepad, **Run as administrator**), then open `C:\ProgramData\PhotoLibrary\config.json`. Change the `StorageRoot` line to the new folder. **Write every backslash twice**, for example `"StorageRoot": "E:\\PhotoLibrary"`. Leave the other lines (`LibraryId`) as they are. Save.
5. **Start the server.** In Services, right-click **PhotoLibrary** and choose **Start**.
6. **Check.** Open `http://localhost:5080`: the photos must be there. Open the app on the phone and tap **Backup now**: it should find nothing new to send.
7. Keep the old folder for some days. When all is fine, delete it yourself.

If the drive letter of your disk changed, do only steps 1, 4 and 5 (with the new letter).

## 8. Changing the port later

The port is `5080`. To change it:

1. Open Notepad **as administrator** and open `C:\ProgramData\PhotoLibrary\config.json`.
2. Add or change the line `"Port": 5090` (use your number, 1 to 65535). Keep a comma between lines. Save.
3. Run the **installer again** (`PhotoLibrary-Setup-<version>.exe`). It reads the port from the file, opens the firewall for the new port and restarts the server. Your photos and settings stay.
4. Open `http://localhost:5090` (your number). Connect the phones again with a QR code if they cannot find the server.

## 9. Updating

Run a newer `PhotoLibrary-Setup-<version>.exe`. It replaces the program and keeps your settings and photos. For the phone, open the newer APK file: the app is updated and keeps its login.

## 10. Uninstalling

On the PC: Settings, Apps, **PhotoLibrary server**, **Uninstall**. This removes the program, the Windows service and the firewall rule. **Your photos and your settings are kept**: the library folder and `C:\ProgramData\PhotoLibrary` are not deleted. If you install PhotoLibrary again later, it finds your library. To remove them too, delete those folders yourself.

## Where things are

| What | Where |
| --- | --- |
| The program | `C:\Program Files\PhotoLibrary` |
| The settings file | `C:\ProgramData\PhotoLibrary\config.json` |
| Why the server did not start | `C:\ProgramData\PhotoLibrary\logs` |
| Your photos, thumbnails, database and the server's normal log | the library folder you chose (for example `D:\PhotoLibrary`) |
| The Windows service | **PhotoLibrary**, in the Services app |

## For developers

How to build, test and release is in [docs/developer-guide.md](docs/developer-guide.md). The plan is in [docs/plan.md](docs/plan.md).

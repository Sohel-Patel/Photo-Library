# PhotoLibrary

Your own private place for the family photos and videos. The Android phones back up to a computer at home, and you look at everything in a web browser or in the phone app. Nothing goes to the internet. Every person has their own account and their own private library.

This page is for the person who sets it up at home. You do not need to know programming. If you are a developer, see the last part of this page.

## What it is, and what you need

PhotoLibrary has two parts:

- **The server** runs on one Windows PC at home. It keeps the photos and videos.
- **The app** runs on each Android phone. It sends new photos and videos to the server.

You need:

- A **Windows 10 or 11 PC** (64-bit) that stays at home.
- A **folder on a disk with plenty of free space** for the photos. A second drive such as `D:` is best. Do not use your user folder.
- An **Android phone** (Android 10 or newer) on the **same Wi-Fi** as the PC.
- The installer file `PhotoLibrary-Setup-<version>.exe` and the phone app file `com.suhel.photos-Signed.apk`. (`<version>` is the version number, for example `0.2.0`.) Your helper gives them to you, for example on a USB stick.

There are two kinds of account:

- **The admin account** is only for running the server. It has no photos and no backup. It makes the invites for the family and manages the accounts. **It can never look at anybody's photos or videos.**
- **A family account** (one for each person, you too) has its own private photos. Nobody else can see them, not even the admin.

**The PC must be on for the backup to work.** The phone only backs up while the PC is on and on the same Wi-Fi. The server starts by itself when the PC starts. Nobody has to log in to Windows.

## 1. Install on the PC

1. Copy `PhotoLibrary-Setup-<version>.exe` to the PC and double-click it.
2. **Windows may say "Windows protected your PC".** This is normal. The installer is not signed with a paid certificate, so Windows does not know it. To go on: click **More info**, then click **Run anyway**. Only do this for the file you got from your own helper.
3. Windows asks if the program may change your PC. Click **Yes**. The installer needs this to start the server as a Windows service.
4. Click **Next** on each page. One page asks for a **port**. Keep **5080** unless another program already uses it. (If you already installed before, this page is skipped.)
5. At the end, keep **Open the setup page in the browser** ticked and click **Finish**.

The installer also brings **FFmpeg**, which makes the small pictures of your videos; you install nothing else. FFmpeg is free software of the FFmpeg developers ([ffmpeg.org](https://ffmpeg.org)), under the GNU LGPL, version 2.1 or later. PhotoLibrary brings its own small build of FFmpeg 9.1. Its source, licence texts and notice are in `C:\Program Files\PhotoLibrary\ffmpeg`.

The installer puts the program in `C:\Program Files\PhotoLibrary` and starts a Windows service called **PhotoLibrary**. It opens the Windows Firewall for the server's two ports (`5080`, and `5443` for the encrypted connections of the phones), **for private networks only**.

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
2. **Create the admin account.** Choose a user name and a password (at least 8 characters). **This account is only for running the server.** It has no photos, and it can never look at anyone's photos. Choose a name like `admin`, not your own name: you will make your own family account later. **Write the admin password down and keep it safe.** There is only one admin account. If you forget the password, see "Forgot the admin password" in part 7.
3. **How much space may it use?** You can set a limit in GB, or leave it empty.
4. **Name your server.** Any name you like.
5. **Ready.** The page shows your **recovery code**. Write it on paper and keep it safe, away from the PC. With it you can set a new admin password if you forget the old one. It is shown only once. Tick **I have written the code down**. Then the page shows the address of the server for your phone and a link **Invite a family member**. Click **Open the admin pages** to go on.

After step 1 the server restarts by itself for a few seconds. Wait: the page goes on by itself.

## 3. Give the PC a fixed address on your router

Your phone finds the PC by its address on the home network (for example `192.168.1.20`). Routers can give a different address after a restart. From version 0.3.0 the phone then **finds the PC again by itself** (see "If the address changes" below). A fixed address is still good to have: the phone then connects at once, also on a network where the search does not work. Ask the router to **always give this PC the same address**. This is called a *DHCP reservation* (some routers say *address reservation*, *static lease* or *bind IP and MAC*).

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

### If the address changes

You do not have to type or scan anything. Open the app: it first says **Server is off**, searches the home Wi-Fi for your own server, and then says **Server is on** again. This takes up to a minute. You stay logged in, and the backup goes on where it was.

For this to work:

- The phone is logged in, and you **opened the app once after the update to 0.3.0 or newer** while the PC was still at its old address.
- The PC and the phone are on the same home network, and Windows calls that network **Private** (part 1).

The app only goes to a server that can prove it is yours. It never changes to another server by itself.

**If the phone still says "Server is off":** in the app, tap **Settings**, then **Change server**, and type the new address of the PC (**IPv4 Address** from `ipconfig`, with the port, for example `192.168.1.30:5080`). For the same server you stay logged in.

### "Your server's security key has changed."

The server has its own secret key. The phone uses it to know your server again. If the app shows **Your server's security key has changed.**, it did not connect by itself. This can happen when the server was set up again, or the library was moved without its key file (part 9). If you do not know why, ask the person who runs the server first. If you know why:

1. On the PC, log in to the web app with your own family account, click **Connect a phone**, then **Show QR code**.
2. On the phone, tap **Type the address**. The page that opens also has the button **Scan QR code**: tap it and scan the code.
3. The app asks **Use the new security key?** Tap **Use the new key**. You are logged in again. Your photos and the backup list stay.

### Encrypted connections

Everything between your devices and the PC is encrypted (HTTPS). There is no switch and nothing to set up.

- **Phones.** The app (version 0.6 or newer) makes the encrypted connection by itself. In the app, **Settings** shows **Connection: encrypted**. An older app cannot connect any more: it says **Update the app**. Its login and its photos stay.
- **Update the PC and every phone on the same day.** Until a phone has the new app, it cannot back up.
- **The PC itself.** Open `http://localhost:5080` (with your port), as before.
- **Other computers, tablets and phone browsers at home.** Open the secure address that starts with `https://`. The admin sees it, also as a QR code, on the **Users** page under **Phones that still need the update**. If you type the plain `http://` address instead, the page tells you the secure one. The browser shows a warning that the connection is not private. This is because your server makes its own security certificate, and no company has checked it. The connection is still encrypted. Go on only at home, on your own Wi-Fi: choose **Advanced**, then **Continue** or **Proceed**.
- **If no phone can connect**, open the web page on the PC and log in as the admin: the **Users** page says why and how to put it right.

## 4. Add your family (and yourself)

Nobody can make an account without an invite. The admin makes one invite for each person, on the PC. Do this for every family member, and for yourself.

1. On the PC, open `http://localhost:5080` and log in with the **admin** account. (On another computer at home, use the secure `https://` address: part 3, "Encrypted connections".) The top bar shows **Users**, **Invites**, **Report** and **Password**.
2. Click **Invites**. You can type a note in the box **Who is it for?**, for example the person's name, so you remember whose invite it is. Click **Make an invite**.
3. The page shows a **QR code**, the addresses and the minutes left. The person goes on with part 5 on their own phone.
4. For the next person, click **Make another invite**. A new invite hides the code of the one before (a code cannot be shown again), so let each person scan before you make the next one.

An invite **works once** and ends after **60 minutes**. If it ran out, just make a new one. The list on the **Invites** page shows each invite as **Waiting**, **Used by** a name, **Expired** or **Cancelled**. Click **Cancel invite** to stop an invite that is still waiting. Leaving the page does not cancel an invite.

## 5. Install the app on the phone and create your account

**Install the app**

1. Copy `com.suhel.photos-Signed.apk` to the phone (USB cable, USB stick with an adapter, or a Google Drive link).
2. Open the file on the phone (in Files or Downloads).
3. The first time, Android says it is not allowed to install unknown apps. Tap **Settings**, switch on **Allow from this source**, go back and tap **Install**. The wording is a little different on each phone.
4. Open the app. It shows **Connect to your server**. The screen says: "New here? A new family member needs an invite QR code from the person who runs the server. Tap **Scan QR code** and scan it." and "Adding another phone to your own account? Log in to the web app on the computer, choose **Connect a phone**, then scan the QR code it shows."

**Create your account with the invite**

1. The phone must be on the same Wi-Fi as the PC. The admin shows the invite QR code on the PC screen (part 4).
2. On the phone, tap **Scan QR code** and point the camera at the code.
3. The app shows **Create your account**. Type **Your name**, a **Password** (at least 8 characters) and the password again, then tap **Create account**.
4. The phone is logged in. Your library is empty and only yours. Go on with part 6 to start the backup.

Your name has 3 to 32 characters: letters, digits, spaces, `.`, `-` and `_`. It cannot be changed later, because your photos are kept in a folder with your name. It cannot be the name of the admin, and it cannot be too close to the name of another account (for example "Anna B" and "anna_b" are too close). The app tells you if the name is not allowed.

If the app says the invite was **already used**, **has expired** or **was cancelled**, ask the admin for a new invite.

**The admin account does not work in the app. That is on purpose.** If you log in with it, the app says it is only for running the server, and asks for your own family account.

If the phone is already logged in to an account, scanning an invite asks **Make a new account on this phone?** Choose **Log out and continue** only if you want to leave the old account.

## 6. Daily use

**Backup.** Open the app and tap the **Backup** tab.

1. The first time, tap **Set up backup** and allow access to your photos and videos. Choose **Allow all** (the app needs to see all photos and videos, also when you back up only the camera photos). It also needs the photo location permission, so the place stays inside your photos.
2. Tap **Backup now**. The photos and videos are sent to your PC. You can tap **Stop** at any time: next time it goes on where it stopped.
3. When it is done the tab says **Backup complete**. If some items could not be backed up, it says **Backup finished** and shows how many. The lists on the tab say why.

**What to back up.** You can choose this on the Backup tab, and on the **Set up backup** screen the first time:

- **Camera only**: photos and videos from your phone's camera folder. No WhatsApp, screenshots or downloads. A newly installed app starts with this.
- **Everything**: all photos and videos on this phone.

A phone that **updates** from an older version keeps **Everything**, so nothing changes by itself. The tab shows the note **New: choose what to back up** once. Changing the choice deletes nothing, on your PC or on your phone: what is already backed up stays. With **Camera only**, the line **Not backed up** names folders that have photos your PC does not have. This needs app version 0.5 or newer (PC version 0.4.1 works too).

By default the app backs up over **Wi-Fi only**. You can change this on the Backup tab (**Back up over**). Mobile data can cost money, because photos and videos are big.

**Automatic backup.** The phone can also back up new photos by itself. A newly installed app has it on; it starts after you tap **Backup now** once. On a phone that **updates**, it is off: the Backup tab shows **New: automatic backup** with **Turn on**. The switch **Back up new photos by itself** on the Backup tab turns it on or off at any time, and **Backup now** always stays.

- It works **about once a day, not at once**. Android decides when. The PC must be on, and the phone at home on Wi-Fi.
- The Backup tab always shows **Last full backup**. **Look there once a week**, and before you delete photos from the phone.
- Some phones stop apps in the background. Then tap **If it does not back up by itself** on the Backup tab and follow the steps.
- If nothing worked for 5 days while photos wait, the app tells you once. Allow notifications for that.

**"Server is off".** At the top of Photos, Trash and Settings the app shows **Server is on** or **Server is off · last seen …**. "Off" means the phone cannot reach the PC. That is normal when the PC is off, or when you are away from home Wi-Fi. Nothing is lost. Turn on the PC, connect the phone to the home Wi-Fi, and the message goes away by itself (it can take up to half a minute).

**Delete many photos at once.** In the app: press long on a photo, then tap more photos, or keep your finger down and drag over them. While you select, a tap on the name of a month takes the whole month. In the web app: click the small checkbox on a photo (or **Select**), and use Shift+click to select everything in between. Then choose **Delete**. The photos go to the Trash, and a message with **Undo** shows for about 10 seconds. After that you can still restore them from the Trash for 30 days. Update the PC **and** the phones: this needs version 0.4.0 or newer on both.

**The PC must be on** for a backup. Photos you take while the PC is off are backed up later, by the automatic backup or when you tap **Backup now**, with the PC on.

**On the PC** open `http://localhost:5080` in a browser and log in with your own family account to look at your photos. Deleted photos stay in the Trash for 30 days. The admin account does not show photos.

**Videos over 4 GB are not backed up.** The limit is 4,096 MB per file. Such a video shows under **Too big** on the Backup tab. It stays on the phone.

## 7. Accounts and passwords

**Change your own password.** On the web: click **Password** in the top bar. In the app: **Settings**, then **Change password**. Type the password you have now and the new one twice. The device you use stays logged in. Your other phones and browsers are signed out, and you log in there again with the new password. This works for the admin account too.

**Another phone for the same person.** Log in to the web app with your own family account, click **Connect a phone**, then **Show QR code**. On the other phone, install the app and tap **Scan QR code**. The phone logs in by itself. The code works **once** and only for a few minutes. If it ran out, click **Make a new code**. If you cannot scan, you can type one of the addresses shown under the code into the app instead. The page also shows **That was not me**: click it if a code was used by a phone that is not yours. (The admin has no **Connect a phone** page.)

**What the admin can do.** Log in with the admin account and click **Users**. The page lists every account with its number of photos and videos, the space used, the storage limit, when it was last seen and how many phones are logged in. For each family account, click **Actions**:

- **Set storage limit**. Sets how many GB the person may use, or **No limit**. A limit lower than what the person uses already deletes nothing: the person just cannot add new photos, and the app says so.
- **Turn off** and **Turn on**. A turned-off account cannot log in, and its phones are signed out at once. Its photos are kept (see "This account is turned off" below).
- **Reset password**. Type a new password for the person and tell it to them. Their phones are signed out, and they log in again with the new password. Use it when somebody forgot their password.
- **Sign out of all phones**. Use it when a phone was lost or stolen. Every phone and browser of that person is logged out now. The person logs in again with their password and can then change it.
- **Delete account**. Only an account with **no photos, no videos and nothing in the Trash** can be deleted. If it still has some, the button is off and the page says how many. Then you can only turn the account off. The admin can never delete somebody's photos: the person must delete them, and empty their own Trash, first.

The **Report** page shows the numbers of the whole library, and for each person the number of photos, videos, items in the Trash and the space used. It shows **only numbers and sizes**.

**The admin can never see anybody's photos.** The admin account has no photos of its own, and it cannot open, list or download the photos, videos, small pictures or Trash of any family member, on the web or in the app. The admin pages show only names, numbers and sizes, never a file name.

**Forgot the admin password.** You have two ways back in. Your photos, the family accounts and the settings are never changed by them.

1. **You have your recovery code.** Open the web page and click **Forgot password?** under **Log in**. Type the admin user name, the code and a new password twice, then click **Set new password**. The page shows a **new** recovery code: write it down, because the old one does not work any more. Tick **I have written the new code down** and click **Go to login**. Every browser where the admin was logged in is signed out. Log in with the new password.
2. **You do not have the code, or you forgot the user name too.** Go to the PC where PhotoLibrary runs. Open the Start menu, find **PhotoLibrary**, click **Reset the admin password**, and click **Yes** when Windows asks for permission. The window shows the admin user name. Type a new password twice (you only see `*`), and press Enter. It works while the server is running. When it says **Done**, press Enter to close the window. Then log in, click **Password**, then **Make a new recovery code**, and write the code down.

Only somebody who can sign in to that PC as an Administrator can use the second way. If the window says that the library was not found or that the database looks damaged, nothing was changed: see part 8.

**A family member forgot their password.** The admin uses **Reset password** on the **Users** page (above). On the phone, **Forgot password?** says the same: ask the person who runs the server.

**"This account is turned off."** The app or the web page shows **This account is turned off. Ask the person who runs the server.** It means the admin turned your account off. Nothing is lost. Ask the admin to click **Turn on** on the **Users** page, then log in again with your password.

## 8. "Your photo library was not found"

If the web page (and so the phone) shows **Your photo library was not found**, the server is running, but it cannot find the folder with your photos. Most often the disk is not connected (for example a USB disk that was unplugged, or a drive that did not start). Your photos are safe: the server does not open that folder, and does not change or make anything in it.

What to do:

1. Connect the disk and switch it on.
2. Wait. The server looks again every 30 seconds and goes on by itself. You do not need to restart it. The web page opens the photos by itself.
3. If it does not come back: open File Explorer and check that the folder is there. If the drive letter changed (for example `D:` is now `E:`), see part 9, "Moving the library to another disk", and put the new letter in `StorageRoot`.

The phone shows **Server is off** meanwhile. This is normal.

If the page says **This folder holds a different library**, `StorageRoot` points at a different photo library than the one this server was set up for. Put the right disk back, or correct `StorageRoot` in the settings file (part 9, step 4) and restart the **PhotoLibrary** service.

## 9. Moving the library to another disk (by hand)

Do this when the old disk is full, or you got a new one. Take your time and keep the old folder until the end.

1. **Stop the server.** Press the Windows key, type `Services`, open it, find **PhotoLibrary**, right-click it and choose **Stop**.
2. **Copy the whole library folder** (the folder you chose in the setup page, for example `D:\PhotoLibrary`) to the new disk with File Explorer, for example to `E:\PhotoLibrary`. Copy everything inside, including the file `photolibrary-library.json`. This can take a long time for a big library.
   - Windows says you need permission for one file, `server-identity.key` in the `data` folder. Click **Skip**. Then copy that one file like this: press the Windows key, type `cmd`, right-click **Command Prompt** and choose **Run as administrator**. Type this line with your own two folders and press Enter:
     `robocopy "D:\PhotoLibrary\data" "E:\PhotoLibrary\data" server-identity.key /B /COPY:DATSO`
   - If you leave the file out, the server makes a new key, and every phone must be connected once more (part 3).
3. **Compare.** Right-click the old and the new folder, choose **Properties**, and check that the number of files and the size are the same.
4. **Change the setting.** Open Notepad **as administrator** (right-click Notepad, **Run as administrator**), then open `C:\ProgramData\PhotoLibrary\config.json`. Change the `StorageRoot` line to the new folder. **Write every backslash twice**, for example `"StorageRoot": "E:\\PhotoLibrary"`. Leave the other lines (`LibraryId`) as they are. Save.
5. **Start the server.** In Services, right-click **PhotoLibrary** and choose **Start**.
6. **Check.** Open `http://localhost:5080`: the photos must be there. Open the app on the phone and tap **Backup now**: it should find nothing new to send.
7. Keep the old folder for some days. When all is fine, delete it yourself. Windows asks for administrator permission for `server-identity.key`: click **Continue**.

If the drive letter of your disk changed, do only steps 1, 4 and 5 (with the new letter).

## 10. Changing the port later

The port is `5080`. To change it:

1. Open Notepad **as administrator** and open `C:\ProgramData\PhotoLibrary\config.json`.
2. Add or change the line `"Port": 5090` (use your number, 1 to 65535). Keep a comma between lines. Save.
3. Run the **installer again** (`PhotoLibrary-Setup-<version>.exe`). It reads the port from the file, opens the firewall for the new port and restarts the server. Your photos and settings stay. (Is `5443` used by another program? Change the second port in the same way, with the line `"HttpsPort": 5444`.)
4. Open `http://localhost:5090` (your number). The phones find the new port by themselves (part 3, "If the address changes").

## 11. Updating

**From version 0.2.0 or newer:** run a newer `PhotoLibrary-Setup-<version>.exe`. It replaces the program and keeps your settings and photos. If some videos showed a grey box instead of a picture, the pictures appear by themselves some minutes after the update (reload the page). For the phone, open the newer APK file: the app is updated and keeps its login.

**Updating to 0.6.0 or newer: update the PC and every phone on the same day.** The server now accepts only encrypted connections from the network. A phone with an older app says **Update the app** and backs up nothing until you open the new APK on it. It keeps its login and its photos, and changes to the encrypted connection by itself (part 3, "Encrypted connections").

**After updating to 0.3.0 or newer (from an older version):** update the PC **and** every phone, then **open the app once on each phone** at home, with the PC on. The phone gets the server's key then. Only after that can it find the PC at a new address by itself.

**After updating to 0.4.1 or newer (from an older version):** make a recovery code. Log in as the admin, click **Password**, then **Make a new recovery code**, and write it down. Until you do, the **Users** page reminds you.

### Updating from 0.1.0 (start fresh)

Version 0.2.0 works in a different way: the admin has no photos, and every person has their own account. In 0.1.0 the first account was the admin and it owned the photos. In 0.2.0 that admin cannot see them. So **do not just install 0.2.0 over 0.1.0**. Start fresh instead. Only do this if the photos are still on the phones: the library on the PC is deleted, and the phones send everything again.

1. On the PC: Settings, Apps, **PhotoLibrary server**, **Uninstall** (part 12). This keeps the library and the settings.
2. **Delete the old library folder** (for example `D:\PhotoLibrary`) yourself in File Explorer. If Windows asks for administrator permission, click **Continue**.
3. **Also delete the settings file `C:\ProgramData\PhotoLibrary\config.json`.** If you keep it, 0.2.0 reads the old folder from it and starts in "library not found" mode (part 8).
4. Run the new `PhotoLibrary-Setup-<version>.exe` (0.2.0 or newer) and do the setup page (part 2). Make a new admin account and choose a new library folder.
5. Make an invite for every person, yourself too (part 4).
6. On each phone, open the new APK file (0.2 or newer) over the old app. Then tap **Scan QR code**. The app asks **Make a new account on this phone?**: choose **Log out and continue**, then create your account (part 5).
7. Tap **Backup now** on each phone. The phone checks every photo once more with the new server and sends them all again. It does not read the files again, so this is quicker than the first time.

## 12. Uninstalling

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

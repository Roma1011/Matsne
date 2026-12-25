# Matsne

![The logo of Matsne: a swallow that beats its wings, with small swallows flying past](docs/images/matsne.gif)

A control panel for presenting, teaching and streaming live: on **Twitch** and **YouTube**, and in **Google Meet**, **Zoom**,
**Microsoft Teams**, **Discord** or any other call that can share a window. Viewers see one 1920×1080 picture, the
**audience view**, and nothing else: never your desktop, notifications, other browser tabs or private windows. You choose
what is in it with one click or a hotkey: any program, slides, two windows side by side, a clean browser, your camera, a
picture, a whiteboard or a break with a countdown.

![The panel of Matsne, switching from slides to a racing game, to two windows side by side, to an editor with the pen, and to a starting picture](docs/images/panel.gif)

The large picture on the left is what viewers see. The tiles on the right are your scenes: click one, and viewers see it.

- **A panel you fill yourself**: it starts empty, and holds only what you add to it.
- **Sessions with a plan**: parts with their minutes, the picture that belongs to each, and notes only you see.
- **Cards over the picture**: a timer, a message, a link with its QR code, a name picked at random.
- **A pen for every window**, zoom, spotlight, pressed keys, and a whiteboard with pages.
- **A layout of your own**: move and size everything with the mouse, and put a logo, a text or the chat over a scene.
- **Live on Twitch and YouTube** with one button: paste the stream key once, and nothing else has to be set up.
- **AI assistants** such as Claude can fill the panel for you: connect one, and say what you need.
- **Recording** of exactly what viewers see, with chapters, snapshots, and a summary page to send afterwards.

What viewers see, in a few examples:

| A message over a game, with you in the corner | The pen, to show what you mean |
|:---|:---|
| ![A racing game with the camera in the corner and a message at the bottom](docs/images/card-message.webp) | ![A game with a red circle and an arrow drawn on it](docs/images/game-pen.webp) |
| **Two windows side by side** | **A link with its QR code** |
| ![A slide on the left and an editor on the right](docs/images/side-by-side.webp) | ![A slide with a card that holds a QR code](docs/images/card-link.webp) |
| **Zoom, for text that is too small** | **A spotlight on what you talk about** |
| ![Enlarged code in an editor](docs/images/tool-zoom.webp) | ![An editor, dark except for a bright circle](docs/images/tool-spotlight.webp) |
| **A picture and a timer before you start** | **A break that says when you are back** |
| ![A picture that says "We start in a few minutes", with a timer](docs/images/card-timer.webp) | ![A countdown and the time when the break ends](docs/images/break.webp) |

Matsne builds the picture itself, with its **built-in engine**; nothing else has to be installed. It can also
drive OBS Studio (Settings, *Engine*; see [Built-in engine and OBS](#built-in-engine-and-obs)).

Matsne is free software under the [GNU GPL](#license).

Until version 2.11 the program was called ShowBright, and until version 2.0 Teaching Studio.

![How it works: Matsne captures each window by itself (PowerPoint, an editor, any program, a browser) and the camera, adds the pen, cards, whiteboard and camera corner, and gives Google Meet one window of exactly 1920×1080](docs/images/how-it-works.webp)

Zoom, Teams, Discord and other calls share the same window. To Twitch and YouTube, Matsne sends the picture itself.

With the OBS engine, OBS builds the same scenes, Matsne switches them over obs-websocket 5
(authenticated, 127.0.0.1), and Meet shares OBS's *Windowed Projector* instead of the audience view.

## Contents

1. [One-time setup](#one-time-setup)
2. [Before you go live](#before-you-go-live)
3. [Twitch and YouTube](#twitch-and-youtube)
4. [Scenes](#scenes)
5. [Hotkeys](#hotkeys)
6. [Sharp, readable text](#sharp-readable-text)
7. [Sessions](#sessions)
8. [On screen](#on-screen)
9. [The panel](#the-panel)
10. [AI assistants](#ai-assistants)
11. [Tools](#tools)
12. [Drawing](#drawing)
13. [Privacy guarantees](#privacy-guarantees)
14. [Why a shared window, not a virtual camera](#why-a-shared-window-not-a-virtual-camera)
15. [Camera and other notes](#camera-and-other-notes)
16. [Backups and rollback](#backups-and-rollback)
17. [Command line](#command-line)
18. [Files and folders](#files-and-folders)
19. [Troubleshooting](#troubleshooting)
20. [Building from source](#building-from-source)
21. [Built-in engine and OBS](#built-in-engine-and-obs)
22. [License](#license)

---

## One-time setup

### Install

Run **MatsneSetup.exe** and follow the wizard: **Welcome → Location → Install → Finish**.

- It installs for your Windows account only, by default into `%LOCALAPPDATA%\Programs\Matsne`.
  It needs no administrator rights.
- **If OBS Studio's virtual camera is on this computer**, Setup has a box: *Show Matsne's bird while the virtual camera is
  off*. Others see that picture in a meeting when the camera is chosen there but not running. Nothing changes unless you
  tick it. The picture is a file of OBS Studio (`placeholder.png`), so Windows asks for your permission; say no, and only
  the picture stays as it was. The usual one is kept beside it as `placeholder-obs.png`: run Setup again and untick the
  box, and it comes back. A browser that has used the camera keeps the old picture until you restart it (in Chrome:
  `chrome://restart`). An update of OBS Studio can bring the usual picture back: tick the box again.
- It adds **Matsne** to the Start menu and, if you want, the desktop, and lists it in
  **Settings → Apps → Installed apps**.
- **Updating:** run the newer MatsneSetup.exe. It finds the installed version, copies it to
  `Matsne.backup-<version>-<date>` next to the install folder, then replaces the program files.
  Your settings, hotkeys, windows and OBS scenes stay as they are. Of the backups from 2.8 on, which are large, only the
  newest is kept.
- **Coming from ShowBright** (version 2.11 or older) or Teaching Studio (2.0 or older): Setup backs it up and replaces it with Matsne, and
  Matsne takes over its settings when it first starts. The old settings folder (`%APPDATA%\ShowBright`) stays
  as it is. New recordings go on being saved beside the old ones. AI programs that were connected to ShowBright
  are connected to Matsne; restart them once. If the old one was pinned to the taskbar, pin Matsne there again; if it was allowed through Controlled folder access, allow Matsne.exe too.
- **Matsne must be closed** while Setup replaces its files. Setup never closes it for you, so a
  session in progress is never cut off: close it (X), then click **Try again**.
- **Removing:** Settings → Apps → Installed apps → Matsne → **Uninstall**. This removes only the files
  Setup installed, its shortcuts and the Installed apps entry, and gives the virtual camera its usual picture back. It keeps your settings
  (`%APPDATA%\Matsne`), the backups and OBS's Matsne profile and scenes.
- **Nothing else has to be installed.** Matsne brings the .NET it runs on, in its own folder, and Setup uses what is
  part of Windows. It needs Windows 11, or Windows 10 version 2004 or newer (64-bit), and about 140 MB; updating needs
  room for the backup too.
- For IT departments: `MatsneSetup.exe /silent` installs without a window (`/dir=<folder>`,
  `/nostartmenu`, `/nodesktop`, `/norun`), and `/uninstall /silent` removes it. Without a window
  Setup never asks for permission: `MatsneSetup.exe /camerapicture=matsne` (or `=original`), started as administrator, changes
  the picture of the virtual camera. Exit code 0 means done,
  2 that Matsne is open, 1 that something failed.

### The setup guide

The first time Matsne starts, the **setup guide** opens by itself. It fits Matsne to this
computer's screens and camera in about five minutes. Reopen it any time with the **?** button at the top of
the panel. With the built-in engine it has four steps: **Welcome**, **Screens**, **Camera** and **Ready**
(the camera list then comes from Windows). With the OBS engine it has six:

1. **Welcome**: what viewers will and won't see.
2. **OBS**: checks that OBS Studio is installed and running, that its WebSocket server is on, and that
   Matsne can connect. Buttons download OBS, start it or connect; the steps for the WebSocket
   server are shown when it is off (the same as step 1 below).
3. **Screens**: shows your screens as a small map and picks the one for the audience view. That screen
   must fit a 1920×1080 window; with several screens, it suggests a screen other than the one you
   work on. **Identify screens** shows each screen's number on it for three seconds.
4. **Studio**: runs **Set up studio** (step 2 below), or **Repair studio** when the studio already exists.
5. **Camera**: lists the cameras OBS can see, with a live preview. Choose the one viewers should see,
   with mirroring and, where available, background blur, or choose **No camera**.
6. **Ready**: a summary, the hotkeys, and a button that opens the audience view on the chosen screen.

A green tick marks a finished step. You can jump to any step, go back, or close the guide and finish
later. The sections below describe the same steps by hand. **Steps 1 and 2 are for the OBS engine only**;
with the built-in engine, go straight to step 3.

### 1. Turn on the OBS WebSocket server (OBS engine only)

OBS 28+ includes obs-websocket 5. It ships turned off.

1. Start OBS.
2. Open **Tools → WebSocket Server Settings**.
3. Tick **Enable WebSocket server**.
4. Leave **Enable Authentication** ticked. OBS generates a strong password; you don't need to copy it.
5. Leave **Server Port** at **4455** and click **OK**.
6. Windows Firewall may ask whether OBS may accept connections. Choose **Cancel**, or private networks
   only. Matsne connects through `127.0.0.1` (this computer only) and needs no firewall rule.

Matsne reads the password from OBS's own settings for your Windows account when it connects.
It never stores a plain-text copy.

If you prefer, type the password into **Settings → New password** instead. It is then stored encrypted with
Windows DPAPI (`%APPDATA%\Matsne\obs-websocket.secret`); only your Windows account can decrypt it.

### 2. Start Matsne and click **Set up studio** (OBS engine only)

**Set up studio** does the following:

- **Backs up** OBS's configuration to `%APPDATA%\obs-studio-backups\<date>-before-teaching-studio-setup`.
- **Creates the "Matsne" profile.** It sets a 1920×1080 base (canvas) and output resolution,
  30 FPS, the Lanczos downscale filter, NV12, Rec.709 and partial range (standard-quality SDR).
- **Creates the "Matsne" scene collection** with your scenes, a background and the
  capture sources. It locks every item so it can't be dragged by accident.
- **Leaves your existing profiles and scene collections untouched.** Switch back any time from OBS's
  **Profile** and **Scene Collection** menus.

To apply the video settings, setup briefly switches to your previous profile and back; OBS then reloads
the profile safely. It doesn't use the WebSocket *SetVideoSettings* request, which crashes OBS 32.

The panel refuses to run setup while OBS is streaming, recording or running the virtual camera.
Running it again is safe: it repairs missing pieces and keeps what already exists.

### 3. PowerPoint: run the slide show in a window

1. In PowerPoint, open **Slide Show → Set Up Slide Show**.
2. Choose **Browsed by an individual (window)** and click **OK**. This is saved in the .pptx.

A windowed slide show can be sized so the slide is exactly 1920×1080. It is then captured 1:1, with no
scaling, and you keep your other monitor space free. Matsne crops away PowerPoint's status bar
and any black bars automatically, so viewers see only the slide.

A full-screen slide show (**Presented by a speaker**) also works. The panel follows either kind, and
never the editing window.

### 4. Fill the panel

Click **Add a scene** and choose what you want to show; [Scenes](#scenes) describes every kind. That is all for most people.

The **Sources** tab, **Manage**, is for details: rename a source, crop it, show or hide the mouse in it, move or resize it in
one scene, or let it follow another window. The windows there follow a program, not one moment of it, so restarting the
program does not break a scene:

| Source | Which window |
|---|---|
| A window you chose for a scene | Exactly that window while it is open. When it closes, no other open window takes its place; the next one you open in that program does. After a restart of Matsne it looks for the title the window had. |
| Slides | The PowerPoint **Slide Show** window, full-screen or windowed. Never the editor. |
| Clean browser | Only the browser that Matsne started. It uses its own empty profile, so your personal browser and the Meet tab can never appear. |
| Shared window | Exactly the window chosen with [Free share](#free-share-any-one-window), until it closes. |
| Camera | The camera chosen in **Sources → Camera → Device**. If it isn't connected when the camera is switched on, the first connected camera is used and the Camera row says so. |

The lists of windows never offer OBS, Matsne, the desktop, the taskbar or a video call. That rules
out recursive capture.

---

## Before you go live

1. **Start Matsne.** With the OBS engine, start OBS first; the panel connects by itself and
   reconnects if OBS restarts.
2. **Open what you want to show**: the slide show (windowed), your programs. The clean browser starts by itself when you
   click its tile.
3. **Click Fit** next to a window in the Sources tab if its text should be as sharp as possible. The window gets the size
   at which it is captured pixel for pixel.
4. **Click Open audience view.** Its window opens, exactly 1920×1080, in the top-right corner of the chosen screen
   (with the OBS engine: OBS's windowed projector). Other windows may cover it. Minimizing it puts it behind your
   other windows and it stays live in Meet (with the OBS engine, **do not minimize** the projector).
5. **Share it in Google Meet:** **Present now**, **A window**, *Matsne — audience view*
   (with the OBS engine: *Windowed Projector (Program)*). Never choose *Entire screen*.
6. **Click Check** at the top of the panel. It looks at the audience view, the windows of your scenes, the camera, the
   microphone, the recording folder and the free space, and says what to do about each problem.
7. **Go live.** Switch scenes with the tiles or hotkeys, or start a [session](#sessions) and go through its parts. The large
   picture in the panel always shows exactly what viewers see.

To end the session, stop presenting in Meet first, then close the output window.

---

## Twitch and YouTube

Matsne sends the stream itself. No other program is needed.

**The first time**

1. Click **Go live** (top right) and tick **Twitch**, **YouTube** or both.
2. Click **Get the key**. The page with your stream key opens in your browser. Copy the key and paste it into Matsne.
3. Click **Go live**.

**Every other time**: click **Go live**, then **Go live** in the window. The key is saved.

<img src="docs/images/go-live.webp" width="480" alt="The window while you are live on Twitch and YouTube, with what viewers hear and the state of the connection">

- Viewers there see the **audience view** and nothing else, 1920×1080 at 60 pictures a second, a few seconds later than you.
  If the audience view is closed, it opens. Scenes, pen, cards, whiteboard and break work as always.
- **More than Full HD:** YouTube also takes **1440p** and **4K**; choose it under *Picture* in the YouTube card. Windows and
  games that are larger than Full HD then keep their detail. It needs a video encoder on the graphics card, and 20 (1440p) or 45 (4K) Mbit/s
  of upload. Twitch gets Full HD at the same time.
- **Viewers hear** your microphone. Tick **What this computer plays** for music, videos and games too; calls and the sounds
  of notifications are then heard as well, so it is off at first. Turning Windows' volume down
  usually makes it quieter for viewers too. Both can be switched while you are live.
- **Only the programs I choose** lists what is running: tick the game and the music, and viewers don't hear the call beside
  them. A program that is closed stays in the list, and is heard again when it is back.
- The title, the category, the chat and who may watch are set on the service's own page: **Open Twitch**, **Open YouTube**.
  For a first try on YouTube, set the visibility to *Private* there.
- YouTube asks new channels to confirm a phone number, and may need up to 24 hours before the very first live stream.
- When the internet is slow, the picture gets less detail instead of stopping, and gets better again by itself. When the
  connection is lost, Matsne connects again on its own. The window always says how it goes.
- While you are live, the button in the panel is red and shows the time. Click it, then **End stream**. Matsne asks
  before closing the audience view or the panel would end the stream.
- You can record at the same time.
- The microphone is the one chosen in **Settings**, *Recording*.
- When the computer is too busy for 60 pictures a second, or the internet too slow, viewers get 30 even ones for a while
  instead of 60 with gaps. Matsne goes back to 60 by itself. Playing a game that uses the graphics card fully? Limit
  the game's own frame rate (in its settings, or in the NVIDIA or AMD program), so that something is left for the stream.
- Without a video encoder on the graphics card (rare), the stream is 1280×720 at 30 pictures a second, so that the
  processor is not overloaded.
- **Alerts** for Twitch and YouTube: new followers and subscribers, members, presents, bits, Super Chats, donations and
  raids appear in the viewers' picture while you are live, one after the other, in the viewers' language. **Place…** moves
  them, and **Test** shows one. What happens on your channels comes from your own Streamlabs account (free); Matsne draws it itself.

  1. Under *Alerts* click **Connect…**, then **Get the token**. Streamlabs opens in your browser; sign in there with Twitch or YouTube.
  2. Under *API Tokens* copy **Your Socket API Token** and paste it into Matsne. It is tried at once.

  For both services, add both to the same Streamlabs account. YouTube tells only of people whose subscriptions are
  public, and sometimes later. The **Test** buttons on Streamlabs' own pages work too, while you are live.
  A Matsne that is registered at Twitch also offers **Sign in to Twitch**, without Streamlabs (see
  [Building from source](#building-from-source)).

---

## Scenes

The right side of the panel holds what you can show. It is empty at first: you decide what is there.

1. Click **Add a scene**.
2. Choose a kind. PowerPoint slides, the clean browser, the camera, the whiteboard, the break and Free share are on the panel
   at once. For a program, click its window in the list, or [give its path](#a-program-that-is-not-open) when it is not open; for
   two side by side, choose one for each half; for a picture, choose the file.
3. Give it a name if you like, and click **Add to the panel**.

![The window for adding a scene, with the nine kinds of scenes](docs/images/add-scene.webp)

Adding something never changes what viewers see. They see it when you click its tile or press its hotkey.

| Kind | What viewers see | How many |
|---|---|---|
| A program | One window, alone, also while other windows cover it. The program doesn't have to be open yet. | As many as you like, also several windows of one program. |
| PowerPoint slides | Only the running slide show. Your notes stay with you. | One |
| Two side by side | Two halves of 960×1080: windows, slides, the clean browser or the camera. | As many as you like |
| Clean browser | A browser without your tabs, history and sign-ins. It starts when you show it. | One |
| Camera | You, over the whole picture. | One |
| Picture | A picture from a file, whole and centred: a title, a schedule, a logo. Matsne keeps a copy, so the file may move. | As many as you like |
| Whiteboard | An empty [board](#whiteboard) to write and draw on. | One |
| Break | A [countdown](#break) until you are back. | One |
| Free share | Another window each time: a click opens the [list](#free-share-any-one-window). | One |

**Change the panel** at any time. Point at a tile and click **…**, or right-click it:

- **Change…**: another window or picture, another name, another hotkey. The camera corner of the scene stays as it was.
- **Arrange the picture…**: [move and size](#arrange-the-picture) everything in it.
- **Move back** and **Move forward**, or drag the tile with the mouse to another place. The compact bar has the same order.
- **Remove from the panel**. **Undo** puts it back for twenty seconds, with its hotkey and everything else. The program or
  file itself is not touched.

New scenes get the free ones of Ctrl+Alt+F1 to F5 and F7 as their hotkeys.

If the window of a scene is closed when you click the tile, Matsne asks which window to show instead of giving viewers an
empty picture; a program that was given by its path is opened. When Matsne starts, the scene that was live last is live again; if it is gone, viewers see an empty picture
until you choose one.

**Updating from version 2.4 or earlier.** Presentation, Live Coding, Database, Browser Demo, Split Screen, Full Screen
Demo and Free share are no longer on the panel by themselves. **Bring back the scenes from before**, on the empty panel and in the
*Add a scene* window, puts them back as they were. Scenes you renamed, chose a window for, or use in a session stay where they
are. A copy of the old settings is kept (`studio.json.v15.bak`). With the OBS engine all scenes stay, because OBS has them.

Every scene has a dark background behind it, so an area a window doesn't fill is never transparent or
garbage. Sources keep their aspect ratio inside their box (OBS "scale to inner bounds") and are never
stretched. If an application is closed, its area simply shows the background. OBS never falls back to a
different application's window. The Sources tab says what is missing. Every tile shows a small picture of its scene.

### A program that is not open

In **Add a scene**, *A program* or *Two side by side*, there is a box under the list of windows. Paste the path of the program
there, such as `C:\Program Files\Player\player.exe`, or click **Browse…**, which begins with the programs of the Start menu. The
program gets a card in the list with its icon, and is chosen.

- **Finding the path:** in the Start menu, right-click the program, *Open file location*, then right-click the file and choose
  *Copy as path*. The quotes around it do no harm. The path of a shortcut works as well.
- **When you click its tile**, Matsne shows the program's window if one is open, and otherwise opens the program. The tile
  says *Opening…*. Viewers keep what they see until the window is there; a splash screen is not shown. If you choose something
  else meanwhile, that stays, and the program only opens.
- **When no window comes** that surely belongs to the program, Matsne asks you to choose one. It never shows a window it is
  not sure about.
- A shortcut that opens a browser on a page of its own, or anything else with settings of its own, is opened with them.
- **Apps from the Microsoft Store** often have no file you can give. Open the app and choose its window in the list. OBS,
  Matsne itself and programs for video calls are never shown.

### Camera in any scene

Every scene has its own camera switch at the top right of its tile. Turned on, the scene
shows your camera in a corner, above the window and the ink.
Each scene remembers its own switch, so you can, for example, keep the camera on over the slides and
off over your editor. A scene that already shows the camera, large or in one half, has no switch.

- Click the switch on a tile, or press **Ctrl+Alt+F8** to switch the camera of the scene that is live.
- The camera only runs while a live scene shows it, and is released otherwise (see [Camera conflicts](#camera-and-other-notes)).
- The camera is mirrored by default (turn **Mirror** off in **Sources**, **Manage**, *Camera* if you prefer). Mirror and
  background blur apply to the corner too.
- The arrow beside **Camera on/off** under the large picture opens the choice of corner (all four), size (three) and shape
  (rectangle, rounded or circle), for all scenes at once. For one scene alone, use **Sources**, **Manage**, *Camera*.
- **Drag the camera anywhere:** take it with the mouse in the large picture of the panel, or in the audience view itself,
  and put it down where you want it. Viewers see it move along (with the OBS engine it moves when you let go). The place is
  remembered and is the same in all scenes; a new size or shape keeps it.
- **Make it larger or smaller:** bring the mouse to an edge or a corner of the camera until the pointer turns into an arrow
  with two heads, and pull. The camera keeps its proportions, and the opposite side stays where it is. It can be as large as
  the whole picture. A click on one of the four corners keeps your size; *Small*, *Medium* and *Large* replace it.
- No new **Set up studio** is needed: the first time you switch a scene's camera on, Matsne adds the
  corner to that scene (with the OBS engine, in OBS, after backing up OBS's settings once).

### Arrange the picture

Point at a tile, click **…** and choose **Arrange the picture…**. The window shows the scene as viewers see it. If the scene is
live, they see every change at once; otherwise you arrange it in peace.

- **Move** something by taking it with the mouse, and pull an edge or a corner to **change its size**. It keeps its proportions and holds
  at the edges and the middle of the picture and of other things (not while you press **Alt**). The arrow keys move it a little,
  with **Shift** a little more.
- **Put over the scene:** a *Picture* (a logo or a frame; transparent parts stay transparent), a *Text* in a colour of your choice,
  with or without a dark card, or one more *Window*, such as the chat.
- **In every scene** keeps it over all of them, also over the whiteboard and over scenes you add later.
- **Forward**, **Back** and **Take off** (or **Delete**) are for what you put over the scene. Its own windows are chosen with *Change…*.
- **Undo** (Ctrl+Z) goes back step by step while the window is open. **Reset** puts the scene's windows where they were at first.
- The camera is there while it is on in the scene; its place is the same in all scenes.
- Everything is saved as you do it. Changing the scene's program keeps the places and what lies over it.
- Only with the built-in engine.

### Free share: any one window

The **Free share** tile shows viewers any single window, for example Calculator:

1. Click **Free share**. A list of all open windows appears, each with a small picture. Windows you open or close
   while it is open appear and disappear by themselves.
2. Click the window, then **Share this window** (or double-click it). The window comes to the front on your screen, and
   viewers see it and nothing else: centred, as large as fits, on the dark background.
3. **Stop** takes viewers back to the scene they saw before. A scene tile or hotkey works at any time too; the window
   then stays at hand, and **Show again** brings it back with one click.

Good to know:

- **Only that window is shown.** Another window of the same program, opened before or after, is never shown instead.
  A dialog or menu that the program opens as a window of its own is not shown either.
- **When it closes,** viewers see the empty background, the button says so in amber, and the window is forgotten.
  Nothing about it is saved: after a restart Matsne begins with the scene before it.
- **Minimized windows** are in the list too and are restored when you share them. If you minimize the window while it
  is live, viewers keep seeing its last picture.
- **In a browser window** viewers see every tab you open in it, and the address bar. A window that shows the video
  call is never in the list, and a shared browser window is no longer shown as soon as it shows the call.
- **Windows that hide themselves** from screen capture (some password managers) are listed but can't be shared.
- A small window is enlarged for viewers; it keeps its size on your screen. Zoom, spotlight, the pen and the camera
  switch work as in every scene.
- It has no hotkey by default. Give it one in **Settings**, *Hotkeys* (*Free share*); it opens the list.
- With the OBS engine, click **Set up studio** once after updating: it adds the *FREE SHARE* scene to OBS.

### Split Screen of earlier versions

A new scene of the kind *Two side by side* keeps its two halves. The **Split Screen** scene of version 2.4 and earlier, if you
brought it back, asks for them each time: a click on its tile a choice with two lists, **Left half** and **Right half**:

- **Studio sources** follow their program as everywhere else: the slide show, the code editor, the clean browser…
- **Open windows** are every window you could share with Free share, with a small picture, such as a second
  VSCodium window. Viewers see exactly that window, never another one of the same program, and nothing in that half
  once it closes.

Pick one in each list and click **Show Split Screen** (or double-click a row once both are chosen). **Swap** exchanges
the halves. The same window can't be on both halves. Viewers keep the scene before until both pictures are there.

- The hotkey (Ctrl+Alt+F5) shows Split Screen as it is, without the list.
- The choice of studio sources is kept; chosen windows are forgotten when Matsne closes, and their half shows
  the slides or the code again.
- Only whole windows: never a whole monitor, so the desktop and notifications stay out of the picture.
- The pen draws over each half, as before. A chosen window keeps its size on your screen.
- With the OBS engine, Split Screen always shows the slides and the code editor; the tile switches to it directly.

---

## Hotkeys

| | |
|---|---|
| Ctrl+Alt+F1 to F5, and F7 | Your scenes, in the order you added them |
| Ctrl+Alt+F6 | Break |
| Ctrl+Alt+F8 | Camera of the live scene |
| Ctrl+Alt+F9 | Pen |
| Ctrl+Alt+F10 | Clear all ink |
| Ctrl+Alt+F11 | Zoom |
| Ctrl+Alt+F12 | Spotlight |
| Ctrl+Alt+Shift+F8 | Compact bar |
| Ctrl+Alt+Shift+F9 | Whiteboard |
| Ctrl+Alt+Shift+F10 | Snapshot |
| Ctrl+Alt+Shift+F11 | Start the session, then its next part |
| Ctrl+Alt+Shift+F12 | Timer |
| Ctrl+Alt+Shift+R | Record |
| Ctrl+K, in the panel | Search |

None of them is a plain F-key, on purpose. Windows delivers a
global hotkey only to the application that registered it. If Matsne took plain **F5**,
PowerPoint would no longer start the slide show with F5, and Rider/Visual Studio would stop debugging
with F5. **F2** (rename) and **F1** (help) would also break everywhere.

Hotkeys work from any application, including during a full-screen slide show. Change them in
**Settings**, *Hotkeys*, or for one scene with **…**, **Change…** on its tile: click a box and press the combination. Settings warns you when a
choice would steal a key from other apps, and the tiles show a warning if another program already owns
a combination.

Stream Deck or AutoHotkey users can call the command line instead, for example
`Matsne.Cli scene "My slides"` (OBS engine only).

---

## Sharp, readable text

Text stays crisp when OBS doesn't have to scale it. Matsne sets this up in four ways:

- **Canvas = output = 1920×1080.** OBS applies no second scaling step, and the Lanczos filter is used
  wherever downscaling still happens.
- **Fit (1:1 capture).** **Fit** sets a window's client area to exactly the size of its box: 1920×1080
  for full-frame scenes. For the slide show, it sets the window size that makes the slide itself
  1920×1080. Each source row says *Sharp, 1:1*, or how much it is enlarged or shrunk.
- **Pixel-perfect scene switching** (Settings, off by default). It resizes windows to the box of the
  scene you switch to. Use it when you change often between one program (1920×1080) and Split
  Screen (code 960×1080).
- **The projector is exactly 1920×1080 client pixels**, so Meet receives the canvas 1:1. If the window
  was resized, click **Open audience view** again: it brings the open window back to that size.

Recommended editor setup for viewers on laptops:

- Font size **16–18 pt** in Rider or VS Code/VSCodium at 1920×1080. Use Rider's *Presentation Mode* or
  VS Code's/VSCodium's *Zen Mode* for even less chrome.
- A dark theme with good contrast.
- In SSMS: **Tools → Options → Environment → Fonts and Colors**, size 14+ for the text editor and the
  grid results.

The Samsung G9 is 5120×1440, so a 1920×1080 window fits with plenty of room left for your own notes.

---

## Sessions

A session is a list of parts. Each has a title, its minutes, what viewers see when it starts (a scene, the whiteboard, a
break with a countdown, or no change) and notes for yourself. Click **Prepare** in the *Session* tab to write one;
**Edit as text** takes a whole plan at once, one part on each line with its minutes at the end:

```
Welcome 5
What is new 25
Break 10
Questions 15
```

**Start session** starts the clock and shows the first part. The tab then has the time left in the part, its notes, what comes
next, and whether you are ahead or behind, with the time the session will end. **Next part** (or Ctrl+Alt+Shift+F11) goes on and
switches the picture; a click on a part goes straight to it. Nothing moves on by itself: when the time of a part is over, it
only says so. A session can also be started without a plan, for the clock alone.

**Mark** notes a moment; it becomes a chapter of the recording. Marks and notes are never shown to viewers and are not in the
summary.

After **End session**, **Save summary for viewers** writes one HTML page with the topics and their minutes, the snapshots, and the
links and messages you showed. Look through it, then send it or put it online; it needs no other files.

## On screen

The *On screen* tab puts cards over the viewers' picture. Your own screen stays as it is.

| Card | What viewers see |
|---|---|
| **Timer** | The time left, small in a corner or large in the middle. Pause it, or add a minute. When it is over, they see that the time is up until you stop it. |
| **Message** | One or two sentences at the bottom. |
| **Link** | The address with a QR code to scan. |
| **Pick a name** | A name from your list. Everyone gets a turn before anyone gets a second one. |

The words around them (*Time left*, *Your turn*) and those of the break and the summary are in the language chosen under
**Settings**, *Viewers' picture*. The names stay on this computer, and are never written to the log.

## The panel

- **Search** (Ctrl+K): type what you want to do, for example *break* or *zoom 3*, and press Enter.
- **Compact bar** (Ctrl+Alt+Shift+F8): a narrow bar that stays in front of your slides, with the picture, your scenes in the order of the panel, and the
  most used tools. For presenting on one screen. It never takes the keyboard from PowerPoint, and viewers cannot see it.
- **Snapshot** (Ctrl+Alt+Shift+F10): saves the viewers' picture as a PNG file and copies it.
- **Colours**: dark, light, or the same as Windows (**Settings**, *General*).
- While a session, a recording or the audience view is on, Windows does not switch the screen off.

---

## AI assistants

An AI program on this computer can work in Matsne for you. You tell it in your own words what you need, in any language it
understands:

> Add these scenes: my slides, Visual Studio Code, both side by side, my camera and a break.
>
> Prepare a session of an hour from this agenda, with the slides for the first half and the editor for the second.

The first time, Matsne asks you in a small window whether the assistant may work here. Click **Allow**, and it goes on by itself.

<img src="docs/images/assistant.webp" width="520" alt="Matsne asks whether Claude may work in it, with the buttons Not now and Allow">

**Connecting:** **Settings**, *AI assistants*, **Connect** beside the program. Matsne knows Claude, Claude Code, Cursor, Visual
Studio Code and Codex, and shows those it finds. Claude and Cursor have to be closed completely and opened again afterwards.
Any other program that takes *MCP servers* works too: **Copy** the text at the bottom of the page into its settings. AI services
that run only in a web browser can't reach your computer, so they can't be connected.

**What an assistant can do** is up to you:

| | What it allows | When Matsne asks |
|---|---|---|
| **Work in Matsne** | Add, change, arrange and remove scenes, and prepare sessions. What viewers see stays as it is. | Once. Connecting a program on the page counts as a yes. |
| **Change what viewers see** | Show a scene, start a break, put a timer, a message or a link over the picture. | Each time, with what viewers would see, until you tick *Do not ask me again*. |

The small window never takes the keyboard from your slides, and viewers can't see it. After **Not now** nothing happens. Both answers
can be changed on the page in Settings, where they are two check boxes.

- **Never possible for an assistant:** going live or ending a stream, recording, stream keys, passwords, the settings, the list of names,
  and pictures of your screen.
- **What it gets to know** when it asks: the scenes on your panel, your sessions with their notes, the titles of your open windows and
  the names of your programs. The AI program sends that to its maker, like everything you write to it.
- **A program outside the usual folders** that an assistant put on the panel by its path is opened the first time only when you
  click it yourself. Files on the network are refused.
- What it did stands in the *Activity* tab, with its name. **Undo** brings back scenes it removed, for twenty seconds.
- When Matsne is closed, it opens as soon as the assistant needs it.

After an update of Matsne, start the AI program again too: Setup ends its connection to the old version.

---

## Tools

The tools are under the large picture. They change **only the viewers' picture**; your own
screen stays as it is, and the panel's large picture shows what viewers see. They need the built-in engine: with OBS they
are not there and their hotkeys stay free.

| Tool | Hotkey | What viewers see |
|---|---|---|
| **Zoom** 1.5×, 2×, 3× | Ctrl+Alt+F11 | The picture enlarged around your mouse. |
| **Mouse** | | A yellow circle around your mouse, and a ring for every click (orange: left, blue: right). |
| **Spotlight** | Ctrl+Alt+F12 | Everything dark except the place around your mouse. |
| **Keys** | | The key combinations you press, such as `Ctrl + S` or `F5`, at the bottom. |
| **Whiteboard** | Ctrl+Alt+Shift+F9 | An empty board you draw on, instead of the scene. |
| **Break** | Ctrl+Alt+F6 | A countdown instead of the scene, with the camera off. |

Zoom, spotlight, whiteboard and break always start off. **Mouse** and **Keys** stay as you left them. Choosing another
scene switches zoom and spotlight off.

### Zoom, mouse and spotlight

- **Zoom follows the mouse**, not the typing caret: while you type at the edge of the enlarged part, move the mouse
  along. It stands still while the mouse stays near the middle.
- The camera corner and the pressed keys keep their size while the picture is enlarged.
- The tools follow the mouse only over a window viewers see. On the control panel, in Meet or in any other program,
  the circle disappears, and the zoom and the light stay where they were.
- A window captured at 1920×1080 is enlarged from its own pixels, so text gets larger but not sharper. A larger font in the
  editor is still the sharpest choice.

### Keys

**Plain typing is never shown**: only combinations with Ctrl, Alt or Win, and the F-keys. Letters, digits and characters typed
with Shift or AltGr are dropped, so a password cannot appear. Keys are shown only while you work in a window
viewers see, and Matsne's own hotkeys are left out. Nothing is stored.

### Whiteboard

The board opens over the window viewers were looking at, and the pen turns on. Draw, write and use shapes as on any window.

- Viewers see only the board, never the buttons above it.
- The board has ink of its own: what you drew on the slides is not on it and is still there afterwards. The board's ink is kept for
  the next time, until you click **Clear** or close Matsne.
- **Pages**: the arrows turn to the page before and to the next one; after the last comes a new page. Every page keeps its ink.
- **White** or **Dark** paper, plain, with a grid, dots or lines. Drag or resize the window as you like; the ink goes along.
- **Close whiteboard**, the window's X, minimizing it, the hotkey, or any scene brings the scene back.
- During a break it does not open: it would end the break and switch the camera on.

### Break

Viewers see a title, the time that is left and when you will be back. The camera is really switched off, not only covered.
**Your microphone belongs to Meet: mute it there yourself.** At 00:00 the screen stays, with another text, until you end
the break with the button, the hotkey or a scene. Choosing another length during a break starts the countdown again.
Change the three texts in **Settings**, *Viewers' picture*.

### Recording

**Record** (top right, next to *Open audience view*) saves the session as an MP4 file: exactly what viewers see,
1920×1080 at 60 pictures a second (30 without a video encoder on the graphics card), with your microphone. **Settings**, *Recording*,
*Picture* makes it 1440p or 4K. Click it again (or press **Ctrl+Alt+Shift+R**) to stop; the
file is then saved in **Videos\Matsne** as *Session 2026-12-20 18-05.mp4*, or with the name of the session. An existing file is never
overwritten.

- It records the **audience view** and nothing else: never your desktop, other windows or notifications. If the
  audience view is closed, Record opens it first. Closing it during a recording stops and saves the recording.
- While recording, the button shows the time and a small bar that moves when the microphone hears you. A warning
  sign means there is no sound (the reason is in the activity log); the picture is recorded anyway.
- Beside it lies a small text file with the **chapters**: the parts of the session, or the scenes, and your marks. Paste it into the
  description of the video on YouTube and the video gets chapters.
- Meet can use the same microphone at the same time.
- Closing Matsne saves the recording first, and so does shutting Windows down. If the computer loses power or Matsne
  is ended by force, only the last seconds are missing: at the next start Matsne finishes the file and says where it is.
- **Settings**, *Recording*: the folder (snapshots and summaries go there too), the microphone (Windows' default, or a chosen one) and whether to record it.
  A missing folder is created. **Controlled folder access** (Windows Security → Ransomware protection) protects Videos,
  Documents, Pictures and the Desktop from apps it doesn't know: then the recording goes to
  **%USERPROFILE%\Matsne recordings** and the activity log says so. To record into Videos, add
  Matsne.exe under *Allow an app through Controlled folder access*.
- With the OBS engine, record in OBS itself (*Start Recording*); the button is hidden.

---

## Drawing

Matsne has its own pen; no separate drawing app is needed. Its buttons are under the
large picture. Draw on top of the slide show, the editor, another program or the browser, and viewers see the ink
on the same spot of the slide or code.

| Control | What it does |
|---|---|
| **Draw** (**Ctrl+Alt+F9**) | Turns the pen on and off. It always starts with the pen (or the highlighter, if you used that last), never with a shape. With the pen off, every click goes to your apps and the ink stays on screen. |
| Pen, highlighter, eraser | The eraser removes each stroke it touches (shapes and text too). Choosing a tool, colour or size turns the pen on. |
| Text | Click where the text should stand and type. See [Text](#text). |
| Rectangle, ellipse, line, arrow | Switched on only by their own buttons; **Draw** goes back to the pen. Drag to draw, as in Snipping Tool. Hold **Shift** for a square or circle, or to keep a line or arrow at 45° steps. See [Shapes](#shapes). |
| 10 colours, 3 sizes | Remembered between runs. The highlighter is four times as wide as the pen and see-through. |
| Disappearing ink (clock) | What you draw goes away by itself 3 seconds after the last stroke, all of it together. Ctrl+Z does not bring it back. Text, and everything on the whiteboard, stays. |
| Undo, redo | Also **Ctrl+Z** and **Ctrl+Y** while the pen is on. |
| Clear (**Ctrl+Alt+F10**) | Removes all ink. Undo brings it back. |
| Hide ink | Hides the ink from you and the viewers without deleting it. |

While the pen is on:

- **The mouse wheel keeps scrolling.** With the pen on, the wheel goes to the window under the mouse: it turns
  slides and scrolls a web page, code or a list. The ink stays where you drew it on the screen; it does not scroll along.
- **The keyboard and the clicker keep going to PowerPoint.** The pen never takes the focus (only text does, while
  you type it), so the next slide is one key away. A mouse click on the slide draws; it does not advance the slide.
- **Esc turns the pen off.** It does not end the slide show; a second Esc does. While a shape is
  selected, the first Esc lets go of it.
- **Matsne and the taskbar stay clickable.** You can change the colour in the panel at any
  time, even with the pen on.
- **Ctrl+Z and Ctrl+Y undo and redo ink**, not the editor. They go back to the editor when the pen is off.

### Text

- **Write:** choose **Text** (the letters), click and type. Viewers see every letter as you type. **Enter** starts a new line;
  **Esc** or a click elsewhere finishes the text, and the keyboard goes back to the window you came from.
- **One text at a time:** after a text over a window, the tool you had before comes back, so a later click (into a
  password box, for example) can't start a new text that viewers would read. On the whiteboard, Text stays on.
- **Change it:** choose Text and click it. **Move it:** drag it. Both can be undone with **Ctrl+Z**.
- The three pen sizes are also the three text sizes.
- While you type, Ctrl+Z, Ctrl+Y and the arrow keys belong to the text.

### Shapes

A new shape stays selected, with a dashed frame and handles, just like in Snipping Tool:

- **Move it:** drag it (anywhere inside a rectangle's or ellipse's frame, or along a line or arrow).
- **Resize it:** drag a handle. A corner keeps the opposite corner in place (**Shift**: square or circle),
  a side handle moves only that side, and a line or arrow has a handle on each end.
- **Change it:** pick a colour or size while it is selected.
- **Delete it:** press **Delete**. Delete is taken only while a shape is selected; otherwise it goes to your app.
- **Select it again:** with a shape tool on, click its line. Pressing on a shape's line and dragging moves it
  straight away.
- **Let go of it:** click elsewhere, press **Esc**, choose another tool or turn the pen off.

Every move, resize, recolour and delete can be undone with **Ctrl+Z**. A resized ellipse stays a true
ellipse, and an arrowhead keeps its size.

**Viewers see the frame and handles** while a shape is selected, because they are drawn on the ink
layer. Let go of the shape (Esc or a click elsewhere) for a clean picture.

### How it works

The pen draws on a transparent window that covers the whole monitor, called
*Matsne Ink*. Matsne captures it as the **Annotations** source in OBS, keeping its
transparency, and layers it directly above every large window in every scene:

- One window: over that window.
- Two side by side: separately over each half.

In each scene the layer is cropped to exactly the on-screen rectangle that the window below shows. It is
then scaled and positioned like that window, so a circle drawn around a line of code circles the same line
for viewers, even when the editor is shown at half size beside another window.

The panel re-measures the windows every two seconds. Moving or resizing the slide show or editor is
fine, and the ink layer follows.

What to keep in mind:

- **Only ink over a captured window appears.** Ink on the desktop, on OBS or on other windows is never
  shown. Neither is anything else of the desktop: the layer contains only the ink.
- **The drawing tools are never shown.** They are part of the control panel, which is hidden from every
  capture.
- **Overlapping windows share ink.** Ink drawn where two captured windows overlap on screen (for
  example the editor partly covering the slide show) appears on both. When you show two
  windows side by side, keep them apart on your screen too.
- **The ink stays where you drew it on screen.** If you scroll the editor or move a window, clear the
  ink (Clear, or Ctrl+Alt+F10).
- **PowerPoint's own pen** (**Ctrl+P**, and **E** to erase) also works. Its ink is part of the
  slide-show window.
- **LiveDraw is no longer needed.** Studios set up before this version switch the *Annotations* source
  over to the built-in pen by themselves; the OBS source keeps its old name *Annotations (LiveDraw)*.
  Close LiveDraw, because its window would lie on top of the pen.

---

## Privacy guarantees

| Risk | How it is prevented |
|---|---|
| Desktop, taskbar or other apps visible | Meet receives only the audience view (or OBS's output window). Windows are captured one by one, never a display; there is no desktop or display capture anywhere. |
| Notifications and toasts | They are drawn on the desktop, not inside the captured windows or the output window. |
| Personal browser tabs | The clean browser has a profile folder of its own, and its scene follows only that one. It never falls back to another window and ignores Meet tabs. |
| OBS panels or the control panel | OBS and Matsne are excluded from window pickers. The control panel also hides itself from all screen capture, unless you switch that off to film it (Settings, *General*, *Screenshots and screen recordings*); the audience view is the only Matsne window Meet can share. |
| Drawing layer | Only the ink lying over a window that is on air is shown, never the rest of the screen. The built-in engine draws exactly that part into the audience view; with OBS, the layer is parked off-canvas where no window is captured. The drawing tools belong to the control panel and are never captured. |
| Pressed keys | Off until you switch **Keys** on. Plain typing is dropped before anything sees it; only combinations and F-keys pressed in a window viewers see are shown. Nothing is stored or sent. |
| Your plan, notes, marks and the list of names | They are only in the panel, which is hidden from every capture. A picked name is shown because you click for it. |
| Going live | Only the audience view is sent, never a display or another window, and only to the services you ticked, encrypted on the way. Nothing is sent before you press **Go live** or after **End stream**. The computer's sound is off until you tick it. |
| Your Streamlabs account | Only if you connect it for alerts, and only while you are live. Matsne listens to what happens on your channels, and changes nothing. The token is encrypted for your Windows account and sent only to Streamlabs; **Disconnect** deletes it. |
| Your Twitch channel | Only if you sign in for alerts. Matsne can read followers, subscriptions and bits, and change nothing. It never sees your password. The permission is encrypted for your Windows account, and **Disconnect** gives it back. |
| Files you send afterwards | The summary holds only what viewers saw. A problem report leaves out sessions, names, messages and passwords. |
| Mouse, zoom, whiteboard, break | Drawn only into the audience view. The whiteboard's window is hidden from every capture like the control panel; viewers get only the board. |
| Another window instead of the shared one | Free share shows one window, held by its own identity, not by its name. Nothing takes its place when it closes. |
| Recursive "hall of mirrors" | OBS, its projector, the audience view and video-call windows (Meet, Zoom, Teams) can't be chosen as sources. A browser window that was chosen for another page is dropped as soon as it shows the call. |
| Wrong window after an app restart | Rules match the executable, the window class and optionally the title. "Exact title only" never switches to an unrelated window. |
| AI assistants | None can do anything until you allow it. Before one changes what viewers see, you are asked each time, unless you choose otherwise. The connection stays on this computer and is open only to your Windows account; nothing listens on the network. |
| Passwords | The built-in engine needs none. The OBS engine's password is not hard-coded and not in `studio.json`: it is read from OBS's own settings or stored DPAPI-encrypted, and authentication stays on. |
| Stream keys | Encrypted for your Windows account (DPAPI). They are never shown, and are not in `studio.json`, the log or a problem report. They are sent only to Twitch or YouTube, over an encrypted connection. |

---

## Why a shared window, not a virtual camera

OBS's Virtual Camera also works with Meet, but Meet treats a camera as a face. It sends it at a lower
resolution with stronger compression, and in some views crops or mirrors it. A presented window is sent
as *content*: higher resolution and tuned for sharp text, so code and SQL stay readable. That's why
Matsne shows the audience view in a window (with OBS, the windowed projector) and Meet shares it with
**Present now → A window**.

Two things are needed for that:

- **The window must be exactly 1920×1080.** That is what **Open audience view** does, also for a
  window that is already open.
- **The window must not be minimized.** Windows does not draw a minimized window, so Meet keeps its last picture.
  The audience view therefore never stays minimized: the minimize button puts it behind your other windows, where
  it stays live, and its taskbar button brings it back. OBS's projector has no such protection: cover it with
  another window instead.

You can still use your normal webcam as your Meet camera.

---

## Camera and other notes

- **Camera conflicts.** On Windows, a camera usually serves one application at a time. If Meet uses
  your FaceCam as its camera, Matsne (or OBS) can't open it for a scene
  whose camera switch is on, and the reverse. The camera is released whenever no live scene shows it.
  Choose one:
  - Give Meet a different camera (or none) while you use the camera in a scene.
  - Or keep the camera switches off, and let Meet show your face tile.
- **New or different camera.** Plug it in, then **Sources**, **Manage**, *Camera*, **Refresh** and pick it under
  **Device** (with the OBS engine also `Matsne.Cli camera` to list cameras and `camera "<name>"` to
  switch). The picture switches at once, and Matsne remembers the choice. If the chosen camera is unplugged, the Camera row says so.
  With the built-in engine, switching the camera on then uses the first connected camera instead. A camera that is
  pulled out *while it shows* is never replaced by another one; switch the camera off and on to use another.
- **A camera that is in use elsewhere.** If another app holds the camera (for example the Windows Camera app
  you opened to test it), viewers see no camera picture. The Camera row then turns amber, and Matsne re-opens the
  camera every 10 seconds, so it appears as soon as you close the other app.
- **Background blur.** Click **Blur: off/on** on the Camera row of the Sources tab (or Manage, *Camera*,
  *Blur the background behind me*; with the OBS engine also `Matsne.Cli blur on|off`). It runs on the
  NVIDIA RTX graphics card rather than the CPU, with NVIDIA's own component: directly in the built-in engine, or
  through OBS's NVIDIA Background Blur filter. Matsne remembers your choice.
  With the built-in engine, no picture is ever shown without the blur while it is on: not while it starts (a second
  or two) and not if it fails. The Camera row then says why; switch Blur off to show the camera without it.
  One-time requirement: NVIDIA's free **Video Effects** runtime. Without it, the panel explains what to install (and
  OBS logs *"[NVIDIA VIDEO FX]: FX disabled, redistributable not found"*).
  1. Open <https://www.nvidia.com/en-us/geforce/broadcasting/broadcast-sdk/resources/>.
  2. Under **Video Effects** (the block marked *Used in: OBS Studio*), download the installer for your card.
     For an RTX 3060: *For NVIDIA GeForce RTX 30 Series or NVIDIA RTX Ampere Generation GPUs*.
  3. Run it, then restart Matsne (or OBS). Your NVIDIA driver must be 572.61 or newer.
- **Mirror the camera.** In **Sources**, **Manage**, *Camera*, **Mirror**, or `Matsne.Cli mirror on`
  (`off` to undo). It takes effect immediately in every scene that shows the camera, and the camera stays
  in its box. Mirrored, your movements match what you see in a mirror. Anything you hold up to the camera
  with writing on it then reads backwards for viewers.
- **Minimized windows** can't be captured. The Sources list shows *Minimized* in amber. Covered windows
  are fine.
- **PowerPoint presenter view** isn't needed for the windowed slide show. If you use a full-screen
  slide show, Matsne still captures only the slide-show window, never presenter view.

---

## Backups and rollback

Every **Set up studio** run first copies OBS's settings to
`%APPDATA%\obs-studio-backups\<yyyyMMdd-HHmmss>-before-teaching-studio-setup\`. It copies `basic`
(profiles and scene collections), `plugin_config`, `global.ini` and `user.ini`.

**To return to your old setup without restoring anything**, pick your previous profile and scene
collection in OBS's **Profile** and **Scene Collection** menus. Setup never changed them.

**To restore a backup completely:**

1. Close OBS.
2. Copy the backed-up `basic` folder (and the other files) back into `%APPDATA%\obs-studio\`.
3. Start OBS.

**Settings**, *Engine*, has a button that opens the backup folder.

Matsne's own settings are in `%APPDATA%\Matsne\studio.json`. A file that can't be
read is kept as `studio.json.broken-<date>`, and defaults are used. Before an update changes its format, the old file is
kept next to it (`studio.json.v13.bak` for version 2.0, which adds sessions with a plan, cards, the look of the panel and five hotkeys, and
leaves everything you had as it was; `studio.json.v14.bak` for version 2.1, which has the new name).

---

## Command line

`Matsne.Cli.exe` drives OBS the way the panel does with the OBS engine. Except for `windows`,
`password` and `mcp`, its commands work only with the OBS engine; with the built-in engine use the panel and its hotkeys.

```
status                 Connection, video settings, scenes and source status
setup                  Create/repair the Matsne profile and scene collection (backs up first)
sync [--watch]         Bind window sources to their current windows and apply crops
scene <key|name>       Show a scene of the panel, by its name
layout coding "<name>" Live Coding layout: "Code only", or "Code + slides" (adds a small slide, top right)
fit <source> [scene]   Resize a source window for 1:1 capture (slides, code, database, browser, app)
projector [snap]       Open the 1920x1080 audience view (or re-size the open one)
browser                Start the clean browser (its own empty profile)
camera ["<name>"]      List cameras (* = in use), or switch to the one whose name contains <name>
scene-camera [<scene|live> on|off|toggle]
                       Camera corner per scene: list the switches, or turn one on or off
blur on|off            Blur the background behind you on the camera (NVIDIA RTX)
mirror on|off [camera] Flip the camera left-right like a mirror (or back), in every scene
snapshot [scene] [file] Save a 1920x1080 PNG of a scene (default: the live one)
windows                List capturable windows
password [--from-obs]  Save the OBS WebSocket password (DPAPI-encrypted)
mcp [--data]           Lets an AI program work with Matsne (see AI assistants); --data: with a panel started with --data
mcp-disconnect         Takes this Matsne out of the settings of all AI programs (Setup does this when it is removed)
mcp-take-over <program> AI programs that start the given program start this Matsne instead (Setup does this when it replaces ShowBright)
```

The panel accepts `--allow-capture` (for that run, its windows appear in screenshots; to keep it so, use Settings, *General*,
*Show Matsne's own windows in them*) and `--data <folder>` (it keeps its settings there and leaves your own alone, for trying something out).

---

## Files and folders

| What | Where |
|---|---|
| Installed app | `%LOCALAPPDATA%\Programs\Matsne\Matsne.exe` (Start menu: *Matsne*) |
| Uninstaller and install log | `MatsneSetup.exe`, `install-log.txt` and `setup-files.txt` in the install folder |
| Earlier versions | `%LOCALAPPDATA%\Programs\Matsne.backup-<version>-<date>` (made by Setup before each update) |
| Settings, sources, layouts | `%APPDATA%\Matsne\studio.json` |
| Log of the last two weeks | `%APPDATA%\Matsne\logs` |
| Pictures you added as scenes | `%APPDATA%\Matsne\pictures` |
| Recordings, snapshots, summaries | `Videos\Matsne`, or the folder chosen in Settings |
| Encrypted password (optional) | `%APPDATA%\Matsne\obs-websocket.secret` |
| Encrypted stream keys | `%APPDATA%\Matsne\stream-twitch.secret`, `stream-youtube.secret` |
| Encrypted Streamlabs token for alerts | `%APPDATA%\Matsne\streamlabs-alerts.secret` |
| Encrypted permission for Twitch alerts | `%APPDATA%\Matsne\twitch-alerts.secret` |
| Settings of an AI program before it was connected | beside its settings file, ending in `.before-matsne` |
| Profile of the clean browser | `%LOCALAPPDATA%\Matsne\DemoBrowserProfile` |
| OBS backups | `%APPDATA%\obs-studio-backups\` |
| Build output | `%LOCALAPPDATA%\Matsne\build` (kept out of OneDrive) |

---

## Troubleshooting

| Symptom | Fix |
|---|---|
| Banner *Turn on the OBS WebSocket server* | Follow [One-time setup, step 1](#1-turn-on-the-obs-websocket-server-obs-engine-only). |
| *Authentication failed* | The password changed in OBS. Settings → **Use password from OBS settings**, or type the new one. |
| *Port mismatch* | Settings → Port must match OBS (Tools → WebSocket Server Settings). |
| Scene tiles are greyed out | OBS engine: OBS isn't connected, or it's on another scene collection. Click **Set up studio**. |
| Meet shows a frozen picture | With the OBS engine: the projector is minimized. Restore it; covering it with other windows is fine. With the built-in engine: the slides' or editor's own window is minimized (the audience view itself stays live since 1.2.5). |
| *… did not accept the stream key* | Click **Get the key**, copy the key with the button beside it on the page, and paste it again. A key that was reset on the page no longer works. |
| Live in Matsne, but nothing on YouTube | Click **Open YouTube** and look at the stream there: its visibility may be *Private*, or YouTube has not yet allowed live streams for the channel. |
| *The internet is slow just now* | Uploading matters, not downloading: Full HD needs about 8 Mbit/s for each service. A cable is steadier than Wi-Fi. |
| Free share: the window isn't in the list | It must be open; a program only in the notification area has no window. OBS, Matsne and video calls are left out on purpose. |
| Something else is wrong | **Settings**, *About*, **Save problem report** makes one ZIP file with the log and your settings, without sessions, names or passwords. The log can hold titles of windows: look through it before you send it. |
| A source says *Minimized* | A window updates only while it is on a screen. Restore it; it may stay behind other windows. |
| Slides show the PowerPoint editor | That can't happen with the default rule. If the source says the slide show is not running, start the slide show. |
| Slide has black bars | Click **Fit** next to *Slides*, or check the slide size (Design → Slide Size, 16:9). For 4:3 decks, set `SlideAspect` to `1.3333` in `studio.json`. |
| Blurry text | Click **Fit**. The source row should then say *Sharp, 1:1*. |
| Meet shows a black window | The output window is minimized. Restore it. |
| The camera does not show | The Camera row says why. *“…” is not connected*: choose the camera you plugged in under **Sources**, **Manage**, *Camera*. *Gives no picture*: another app (Windows Camera, Meet, WhatsApp…) has the camera; close it there and the camera appears within 10 seconds. See [Camera conflicts](#camera-and-other-notes). |
| Ink doesn't appear for viewers | The *Annotations* row in Sources should be Live (*Matsne pen*). Draw over a captured window (not the projector). Run **Set up studio** once if the source is listed as *Not in OBS*. Close LiveDraw if it still runs. |
| The pen draws but you can't click your app | The pen is on. Press **Esc** or **Ctrl+Alt+F9**. |
| Zoom or the circle doesn't follow the mouse | They follow it only over a window viewers see in the live scene. Another program's window under the mouse (Meet, the control panel) doesn't count. |
| A key combination isn't shown | **Keys** must be on and the window you type in must be in the live scene. Programs started *as administrator* hide their keys from others. Plain letters are never shown. |
| After a crash, OBS offers **Safe Mode** | Choose **Run in Normal Mode**. Safe Mode turns the WebSocket server off, so Matsne can't connect. |
| The AI program does not know Matsne | Close it completely, also beside the clock, and open it again. In **Settings**, *AI assistants*, it has to say *Connected*. |
| The AI program says Matsne is disconnected | Matsne was updated meanwhile. Start the AI program again. |
| An assistant says that Matsne is asking you | Look for the small window over the panel and click **Allow**, then tell the assistant to go on. The boxes in **Settings**, *AI assistants* do the same. |
| A hotkey tile shows "hotkey unavailable" | Another program owns that combination. Pick another one in Settings. |

---

## Building from source

The project needs the .NET 10 SDK on Windows 10 2004 or later. [CONTRIBUTING.md](CONTRIBUTING.md) tells how to send a change,
[CHANGELOG.md](CHANGELOG.md) what each version brought, and [SECURITY.md](SECURITY.md) how to report a security problem.

```
dotnet build Matsne.slnx
dotnet run --project tests\Matsne.Tests
.\build-setup.ps1 -OutDir C:\Matsne-setup
```

The tests need no other package. `dotnet run --project tests\Matsne.Tests -- --pictures <folder> dark` (or `light`) draws every
window of the panel into PNG files, without showing it, for looking at a change in all sizes.

`build-setup.ps1` publishes the app and the command line together with .NET, zips them with this README and embeds the
zip in **MatsneSetup.exe**, a single file of about 60 MB. Give that file to anyone who should install Matsne. The
version comes from the file `MATSNE_VERSION`. At the end the script installs, starts and removes the new version in a
temporary folder, without the .NET of your computer; a Setup that fails this is not handed out.

To have it signed, add how signtool finds the certificate: `-SignWith /sha1, <thumbprint>`. Windows then names the owner of
the certificate as the publisher; without a signature it says *Unknown*.

Security fixes for .NET reach your users only with a new version of Matsne: update the .NET SDK, then build Setup again.

The solution has six projects:

- **Matsne.Core**: the OBS WebSocket 5 client (authentication, requests, events), window
  discovery and matching (Win32), slide-show geometry, studio configuration, provisioning, the built-in
  engine's live captures and the controller. It has no UI and no NuGet dependencies.
- **Matsne.App**: the WPF control panel (.NET 10, dark and light, MVVM). It contains the
  view models, the hotkey service (RegisterHotKey on a message-only window) and the capture guard
  (SetWindowDisplayAffinity).
- **Matsne.Cli**: the command line for setup, diagnostics and automation.
- **Matsne.Setup**: the installer wizard (WPF on .NET Framework 4.8, which every supported Windows has). It installs per user, backs up before updating, never
  closes a running Matsne, registers in Installed apps and uninstalls only what it installed.
- **Matsne.Engine**: the built-in engine's capture: windows (Windows Graphics Capture) and cameras
  (Media Foundation), recording, and the live stream (H.264 and AAC over RTMPS), through COM directly, with no NuGet packages.
- **Matsne.Tests**: the tests, and the pictures of the windows.

**Alerts from Twitch.** Every program that lets people sign in to Twitch has to be registered there once: at
<https://dev.twitch.tv/console>, *Register Your Application*, with the client type **Public**. Put the *Client ID* it shows into
`Matsne` in `src/Matsne.Core/Alerts/TwitchAccount.cs`, or, to try it, into `studio.json` as `"TwitchClientId"` under `"Alerts"`.
The Client ID is no secret. Without one, *Go live* does not offer the sign-in.

---

## Built-in engine and OBS

**Settings**, *Engine*, chooses it. Scenes, layouts, hotkeys, sources, crops,
the camera corner and the pen are the same with both, and switching takes effect when you click Save.

| | Built-in engine (default) | OBS engine |
|---|---|---|
| What Meet shares | *Matsne — audience view* | OBS's *Windowed Projector (Program)* |
| Needs | Matsne only | OBS Studio 28+ with its WebSocket server on |
| Pen, shapes and text | drawn into the picture | captured from the ink layer by OBS |
| Tools, cards, snapshots, live pictures on the tiles | yes | no |
| Background blur | NVIDIA RTX, with NVIDIA's Video Effects runtime | the same, as an OBS filter |
| Recording | yes, with chapters | in OBS itself |
| Arrange the picture; a logo, a text or a window over a scene | yes | in OBS itself |
| Twitch and YouTube | yes, **Go live** in the panel | in OBS itself |
| Command line | `windows` and `password` only | every command |

Upgrading from 1.1 switches to the built-in engine (the old `studio.json` is kept as `studio.json.v7.bak`). OBS's
profile and scene collection stay as they are, so switching back to OBS works at once.

How the built-in engine works:

- **Windows**: Windows Graphics Capture, the API OBS's window capture uses. It captures each window on its own
  (never the desktop or notifications), cropped to its content like OBS's *client area* option, also while other
  windows cover it. A window that is on air is read when it changes, up to some 65 times a second; the others at most once a second.
- **Camera**: Media Foundation's source reader, which decodes the camera's own format (MJPG, NV12, YUY2). It picks
  the largest format up to 1080 lines at 25 fps or more, runs only while a live scene shows the camera, and is
  released three seconds after. Virtual cameras (OBS's) are never chosen. Background blur takes about 10 ms per
  1080p picture on an RTX 3060.
- **Picture**: a 1920×1080 WPF stage, drawn on the GPU with high-quality scaling. Items are placed as OBS places
  them ("scale to inner bounds", centred), so a window of exactly the item's size is drawn 1:1.
- **Pen**: the ink over a window that is on air is drawn into the picture, scaled and cropped with that window.
- **Tools**: layers of the same picture. From back to front: the scene or the whiteboard (enlarged by zoom),
  the spotlight and the circle, the camera corner, what you put over the scene, the keys, the cards, the break screen, the alerts. The keys come from Windows' Raw Input, which
  hands over a copy; unlike a keyboard hook it cannot slow typing down.
- The live scene is remembered: the next start shows it again.

Measured on an RTX 3060 / 8 threads, 5120×1440 screen:

| | |
|---|---|
| A 1920×1080 window shared in Meet | the same pixels as the stage (1:1) |
| A slide that doesn't move | no measurable cost beyond the open windows |
| A window animating on air | every change captured and drawn, up to some 60 a second |
| A window that changes all the time, streamed in Full HD and recorded at once | 59 new pictures a second arrive; one of the 8 threads busy |
| The same in 1440p, with a Full HD stream beside it | 59–60 new pictures a second; 1.6 of the 8 threads busy |
| The same in 4K, with a Full HD stream beside it | 58 new pictures a second; 1.6 of the 8 threads busy; 16 GB an hour on the disk |
| Zoom, spotlight and circle on | no clear difference: 17–43 % of one core with them, 21–29 % without (a window animating at 30 fps) |
| Scene switch | the new scene is drawn in the same frame, never an empty one |

Limits:

- A window must be **on a screen** to update. It may be covered by other windows, but a window that is minimized
  or moved off every monitor stops updating, as in OBS.
- Most cameras serve one app at a time: close OBS (or Meet's own camera) while a scene shows the camera.
- Frames of the windows pass through the CPU once (GPU → memory → GPU). What is sent and recorded stays on the graphics card.
- A picture larger than the screen is drawn in parts beside each other. When everything in it moves, about one picture in a hundred can be
  a frame apart at the seam. On a screen as large as the picture there is no seam.

## License

Copyright © 2026 Roma1011

Matsne is free software: you may use it, share it and change it under the terms of the GNU General Public License,
version 3 or (at your option) any later version. Whoever passes on a changed Matsne passes on its source code under the same
license. It comes without any warranty. The full text is in [LICENSE](LICENSE).

The installer also contains Microsoft's .NET, which has its own license; Setup puts it beside the program
(`DOTNET-LICENSE.txt`, `DOTNET-NOTICES.txt`).

OBS Studio, Google Meet, Twitch, YouTube, Streamlabs and the other programs and services named here belong to their owners. Matsne
is not connected with them.

The games in the pictures belong to their makers; the racing game is from Microsoft's Forza series. They are shown as examples and
are not under the license of Matsne.

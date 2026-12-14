# Force Focus

Locks you into a single window for a set amount of time. There is no exit until the time is up.

## Use
1. Run `ForceFocus.exe` and choose hours and minutes, then click **Start** and confirm.
2. You get 5 seconds to click the window you want to lock.
3. That window is captured, logged and locked:
   - **Chrome / Edge / Brave / Vivaldi / Firefox:** reopened full-screen in kiosk mode on the current page.
   - **Any other app:** made borderless, full-screen and always on top.
   - Every monitor is blacked out, the taskbar is hidden, and a small countdown sits in the bottom-right corner.
4. When the time is up, everything is restored and a "session complete" message appears.

The timer counts only time the PC is awake. Sleep, shutdown and reboots don't use up your session.

## Restart protection (the one-time setup)
Put a shortcut in your Startup folder that passes `--resume`:

1. Press `Win+R`, type `shell:startup` and press Enter.
2. Right-click, choose **New → Shortcut**, and enter:
   `"<full path to>\ForceFocus.exe" --resume`
3. Keep `ForceFocus.exe` where it is, because the shortcut points to it.

On boot, `--resume` restores an unfinished session with the remaining time. When there's no session, it exits quietly. (Copying the exe itself into the Startup folder also works.)

## Staying on the site (URL guard)
In a Chrome / Edge / Brave / Vivaldi kiosk, Force Focus checks the open tabs every 5 seconds:
- **Allowed:** the site you locked onto and its subdomains. For example, locking onto `www.khanacademy.org` allows anything on `khanacademy.org`.
- **Videos inside the page:** embedded content, like YouTube videos inside a Khan Academy lesson, keeps working.
- **Leaving the site:** if a tab goes anywhere else (youtube.com, chrome:// pages and so on), it is sent back to the **last allowed page** you were on and the event is logged.
- **Restarts:** after a restart or crash, the kiosk reopens on the last allowed page.
- **Sign-in:** sign-in pages on other domains (for example "Log in with Google") count as leaving the site, so sign in to the site in the kiosk browser before a session. The kiosk profile remembers it.
- **Firefox:** not covered; it is locked without URL checking.

To do this, the kiosk browser is started with Chrome's local-only debugging port on its separate kiosk profile. Your normal browser is never touched.

The kiosk browser uses its own browser profile, stored in the ForceFocus data folder (see Files below). The first time, you may need to sign in to sites inside it. After that, logins are kept for future sessions.

## What's blocked
- **Keys:** Windows key (and all Win+ shortcuts), Alt+Tab, Alt+Esc, Alt+F4, Alt+Space, Ctrl+Esc and Ctrl+Shift+Esc.
- **In browsers also:** new, close and switch tab or window (Ctrl+T/N/W/Tab/PgUp/PgDn/1–9), Ctrl+Shift+T/N/W, the address bar (Ctrl+L, Alt+D, F6), history and downloads (Ctrl+H/J), Ctrl+O, F10, F11, F12 and the browser menus.
- **Ctrl+Alt+Del screen:** Task Manager, Lock, Sign out and Change password are disabled for the session. The changes are in your own user registry and are restored when the session ends.
- **Clicking elsewhere** (other monitors, notifications and so on) snaps focus straight back. If the app is closed or crashes, it is relaunched.

## Known limits
- On some PCs Windows refuses the Ctrl+Alt+Del policy changes, and `focus.log` then shows "could not set policy … Access … denied". On those PCs, Task Manager, Lock and Sign out stay available on the Ctrl+Alt+Del screen.
- Restarting still works, but the lock comes back with the remaining time once you sign in.
- "Switch user" on the Ctrl+Alt+Del screen can't be hidden without administrator rights. Signing back in returns you to the lock.
- Apps running as administrator can't be fully controlled, because Force Focus runs as a normal user (Windows won't auto-start elevated programs).
- If the browser's address bar can't be read (for example on a blank new tab), the existing browser window is locked without kiosk mode. Mouse clicks on its tabs then still work.

## Files
`%LOCALAPPDATA%\ForceFocus\`
- `focus.log`: the captured window details, a heartbeat every minute, blocked switch attempts, blocked URLs, restarts and the end of the session.
- `session.state`: saved every 5 seconds while a session is running. It is removed when the session ends.

## Rebuild
`powershell -ExecutionPolicy Bypass -File build.ps1` uses the C# compiler that ships with Windows.

namespace ZapretControl.Services;

/// <summary>English offline knowledge base. Mirrors WikiContent.Articles order.</summary>
public static class WikiContentEn
{
    public static IReadOnlyList<WikiArticle> Articles { get; } = new List<WikiArticle>
    {
        new()
        {
            Title = "Getting started",
            Body = """
Zapret Control Panel is a clear control panel for **zapret-discord-youtube**. The application runs the selected strategy as a Windows service, helps you select a profile for your network, and manages lists of sites without manually editing the `.bat`.

## What you need
- **Windows 10 or Windows 11 x64.** For DNS-over-HTTPS through system settings, you need Windows 11 or Server 2022 and later.
- **Administrator rights.** The application requests them at startup because it manages the `zapret` service, the WinDivert driver and the adapter's network parameters.
- **Internet.** It is needed for crawling and accessibility checks. Help and management work locally.

## First launch
1. Open Zapret Control Panel. The **Overview** screen will display the status of the service, autostart, DNS and kernel.
2. If the bypass has not yet started, press the large power button labeled **“Enable”** or the **“Start Bypass”** button.
3. The application will install the Windows service to start automatically and check the availability of targets. Green dots mean the service has responded.
4. To add your bypass site, go to **Site Lists → Custom Domains** and add the address. The service will restart automatically.

## How everything works
The shell does not replace the zapret kernel or rewrite its algorithms. It reads official `.bat` strategies, substitutes paths and passes parameters to `winws.exe` (Classic) or `winws2.exe` (Zapret 2.0.0). The service is managed through the standard Windows Service Manager.

> Start with a ready-made strategy or run auto-selection. If the Internet works, but a particular site does not, first check whether it is needed in the list and whether DNS is available.

! If you are already using another DPI bypass (GoodbyeDPI, another Zapret, etc.), the two engines will conflict at the same time. Leave only one.
"""
        },
        new()
        {
            Title = "Overview and Power Button",
            Body = """
The **Review** screen answers three questions: does the bypass work, does it start on its own, and is everything okay with DNS.

## Large status card
- **Bypass works** - the Windows service is running, the `winws.exe` or `winws2.exe` engine is in memory. The line below the title shows the active strategy and core.
- **Bypass stopped**—the service is not running. Press **Start Traversal** or the round power button in the center of the orbit.
- **Bypass outside the service** - the engine is launched by a separate process. This only happens during selection or after a failure. Click "Stop" then "Run" to return to managed mode.

## Three cards under orbit
- **System autostart** - shows that the `zapret` service is installed with the “Automatic” type and starts when Windows boots. If the crawl was stopped manually, the card will honestly warn you about it.
- **DNS on PC** - a short snapshot of the current state: from the router, manually configured or DoH protected enabled on the computer. Click to open the DNS section.
- **Bypass kernel** - what kernel is used and how many strategies it has.

## Availability of services
The block at the bottom left shows the last check of the selected targets. Green dot - the server responded via HTTPS. HTTP 403 or 404 is considered available: it means the connection reached the server. A red dot means a timeout, reset, TLS or DNS error. The **“Repeat test”** button starts the diagnostics again.

## Quick Actions
On the right are transitions to auto-selection, DNS and log. The **Stop Bypass** button simply stops the service; the autorun setting does not change, and after the next login to Windows, the bypass starts again automatically.

## Pause by timer
When bypass is running, the tray menu offers a pause of **15 minutes**, **1 hour**, or **until Windows restarts**. The timer is stored in `settings.json` as an absolute UTC time and survives application restarts: while the pause is active, the shell does not bring up the service. Additionally, the application creates a one-time Windows scheduler task **"Zapret Control Panel - Resume Pause"** with elevated rights. At the appointed time, it silently launches the installed EXE with `--resume-pause <UTC ticks>`; the process checks the saved deadline, resumes the selected strategy and deletes the task. Therefore, **the timer will work even after completely exiting Zapret Control Panel**, if the computer is turned on and the user is logged into Windows. If the application is still open, the normal status check also resumes the bypass and cancels the job. If a registration error occurs, a warning will appear, and auto-renewal will remain available only when the application is running or in the tray.Manually “Continue”, starting or stopping before the deadline cancels the task. A new pause replaces it; a task with an old deadline checks the deadline ticks and does nothing. Uninstalling the application also removes this task.

When paused, Review shows the **Paused Tour**, the return time, and the **Continue Tour** button. Manually starting, continuing, or choosing a different strategy removes the pause. A normal stop without a timer remains indefinite until the next manual start. The "until reboot" pause ends automatically in a new Windows session; The autostart of the service is preserved. Settings backups do not transfer the active pause timer to another computer.
"""
        },
        new()
        {
            Title = "Strategies and cores",
            Body = """
The **Strategies** section is a library of ready-made profiles from both cores. Each `general*.bat` file is a set of traffic processing rules for different protocols and services.

## Two cores
- **Zapret 2 · 2.0.0** - current kernel on `winws2.exe` with Lua profiles and 24 strategies. Built from the stable release of Flowseal.
- **Classic · 1.9.9d** - tested kernel on `winws.exe`. Supports old strategies and personal profiles created by previous versions.

Switch chips from above to filter the list by core. The search searches by title, file name, category and core.

## Strategy card
On the right are the friendly name, full file, category, number of profiles inside, protocol tags, and description. The tags only indicate the purpose: `TCP`, `UDP`, `QUIC`, `YouTube`, `Discord`, `Lua`.

## Startup and switching
1. Select a profile from the list on the left.
2. Click **"Make active and run"**. The application will stop the current service, write a new startup command and start it.
3. If the selected strategy is already active, the button changes to **Restart crawl** - useful after changing network settings or DNS.
4. The **“Stop”** button nearby is available while the bypass is running.

## Personal strategies
Files marked **"Own"** are `AUTO-BEST` from the previous version and `MY-BEST` collected by auto-selection. They are located in the Classic kernel folder and are launched as regular strategies. With a new auto-selection, the built-in candidates are selected again, and the saved `MY-BEST` is updated only if the new personal option turns out to be better.

! Changing the strategy restarts the network engine: active connections may be interrupted for a short time. This is normal for DPI bypass.
"""
        },
        new()
        {
            Title = "Lists of sites",
            Body = """
The **Site Lists** section edits the actual kernel text files in the `engines\<kernel>\lists\` folder. You can select the kernel from above: **Zapret 2.0.0** or **Classic 1.9.9d**. The core lists are independent.

## What files are available
- **Custom domains → `list-general-user.txt`** - recommended for your websites. Participates in the main profiles and is saved when the kernel is updated.
- **Personal exceptions → `list-exclude-user.txt`** - domains that should not be touched by crawling.
- **General list of domains → `list-general.txt`** - large built-in list (Classic has about 125 thousand domains).
- **Google and YouTube → `list-google.txt`**, **General exclusions → `list-exclude.txt`**.
- **IP lists:** `ipset-exclude-user.txt`, `ipset-all.txt`, `ipset-exclude.txt`. They accept IP addresses and CIDR subnets.

## How to add a site
1. Select the desired file on the left. By default, “Custom Domains” opens.
2. Enter the address in the **"Add domain or website"** field. Regular domains (`example.com`), full links (`https://example.com/page?x=1`) and multiple values ​​separated by comma, space or semicolon are supported.
3. Press **Add** or Enter. The link is normalized to the domain, the case is reduced to lower case, the Cyrillic alphabet is converted to punycode. Duplicates are skipped.
4. For the IP file, enter `1.2.3.4`, `1.2.3.0/24` or `2001:db8::/32`. The domain will not be included in the IP list - the application will prompt you to select another file.
5. If there is an error among the values, the correct ones will still be added, and the reason for each rejected value will appear under the field.

## Search and delete
The **"Find in list..." field filters records by substring. The button with a cross to the right of an entry removes it from the file. Large built-in lists use virtualization so the interface remains responsive.

## What happens after the change
- The file is overwritten immediately. Before each edit, a backup copy is created in `%APPDATA%\Zapret\control\backups\lists\<kernel>\` - the last 12 copies of the file are stored.
- If the list of **active** kernels changes and the service is running, it is automatically restarted so that the changes take effect immediately.
- If bypass is stopped or an inactive kernel is being edited, the changes will take effect the next time the corresponding strategy is run.

## Service stubs
The files `list-general-user.txt`, `list-exclude-user.txt` and `ipset-exclude-user.txt` contain stubs (`domain.example.abc`, `203.0.113.113/32`) hidden from the user. They are needed so that the list is not empty. When the first real value is added, the stub is removed, and after the last one is removed, it is returned.> Want to add a site for just one strategy? This is only possible by editing the corresponding `.bat`. Lists apply to all profiles that link to this file.
"""
        },
        new()
        {
            Title = "Automatic strategy selection",
            Body = """
Auto-selection checks the actual access to the selected services and selects the profile that works best on your current network. The section is in the menu on the left.

## When to use
- After changing your provider, router or connection location.
- If the active strategy no longer opens YouTube or Discord.
- If you want to get a personal strategy optimized for your goals.

## Pre-launch setup
- **Test purposes.** You can enable or disable YouTube, short links, previews, video servers, Discord, gateway and media. The weight is shown to the right of the name: YouTube and Discord have ×2, the rest have ×1. The “+” button adds its target to the URL.
- **Depth.** “Express” - quick elimination and few finalists. “Standard” - 4 finalists, 3 passes and up to two rounds of assembly. “Thorough” - more finalists and passes, will take longer.
- **Collect your own options.** Allows, after selecting the best profiles, to create modified versions and check them.
- **Check both kernels.** If disabled, only the active strategy kernel is checked.

## Stages
1. **Weeding** Each built-in profile of the selected cores is launched directly, making an HTTPS request for each target. An HTTP response from any code means that the server is available; timeout, reset, TLS or DNS error - failure. Weighted assessment.
2. **Finalists.** The best profiles are re-run several times. The result is the median of weighted estimates; if equal, the average response is taken into account.
3. **Assembling options.** Temporary `.bat` files with other parameters are created from the best profile. In Classic, the number of retries, TCP scheme `dpi-desync`, split position, `fooling`, `fakedsplit` pattern are changed. In Zapret 2.0.0 - Lua repeats, fake blob (TLS/QUIC/STUN), `multisplit` position.
4. **Winner.** If the personal version is more accurate or equal in evaluation and no worse in response within the error, it is saved as **`general (MY-BEST).bat`** in the Classic-kernel folder. Otherwise, the built-in profile wins. The winner is installed immediately by an automatic Windows service.

## Cancellation and risks
During the selection process, the traversal is temporarily stopped. Do not turn off the power. The **“Stop selection”** button interrupts the work and returns to the previous strategy. If all profiles failed to start or no target responded, the application will also try to restore the previous service.

> On an unstable connection, use “Standard” or “Thorough”: multiple passes reduce the impact of random failures. After changing the network, it makes sense to start the selection again.
"""
        },
        new()
        {
            Title = "DNS and network",
            Body = """
The **DNS and Network** section configures DNS directly on the computer, not just in the browser. This helps to correctly find the addresses of YouTube servers and Telegram proxy nodes.

## Profiles
- **Google + Cloudflare** - `8.8.8.8` primary, `1.1.1.1` backup. Recommended option.
- **Google DNS** - `8.8.8.8` and `8.8.4.4`.
- **Cloudflare DNS** - `1.1.1.1` and `1.0.0.1`.

## What does the “Enable DNS on PC” button do?
1. Finds active physical adapters with an IPv4 gateway. Virtual VPN/tunnel interfaces (Radmin VPN, Tailscale, WAN Miniport and the like) are not affected.
2. Registers the selected DNS statically on the adapter.
3. Allows global **DNS-over-HTTPS** Windows and sets DoH templates for profile servers.
4. Clears the local DNS cache.
5. The status changes to **“Protected DNS enabled · active on PC”**, and the button changes to “Reapply”.

## Refund automatically
Before turning on for the first time, the application remembers the initial settings: DHCP or previous static servers, as well as DoH mode. The **“Restore Automatically”** button restores them and re-enables receiving DNS from the router. If there was originally a different static DNS, that is what will be returned.

## DNS check
The **“DNS Check”** card only performs diagnostics and does not change anything. The "Test" button sends an `example.com` Type A test request via DoH to `dns.google` and `cloudflare-dns.com`, and also tests regular UDP/53 requests to `8.8.8.8` and `1.1.1.1`. For each direction, the delay and result are shown, followed by a short summary of DoH availability and the consistency of the adapter settings with the selected profile.

If only DoH works and UDP/53 does not respond, this is normal for a network with unencrypted DNS restrictions. If the adapter receives addresses automatically from the router, the application cannot see the upstream resolver of the router and honestly writes about it. The test is not a traffic analysis and does not prove the absence of leaks outside the adapter settings.

## Important to understand
- DNS is responsible for finding server addresses. It **does not replace DPI bypass** and does not run a Telegram proxy.
- The Telegram proxy itself is configured separately in Telegram. The app helps the system DNS work for it and for YouTube.
- If after changing the network or VPN the DNS is different again, open the section, update the status and reapply the profile.
- On Windows 10, global DoH via `netsh dns` may not be available: DNS will be applied, but DNS encryption depends on the system version.

! If the Internet disappeared immediately after changing the DNS, click “Return automatically.” This will return the adapter to its original working configuration.
"""
        },
        new()
        {
            Title = "Log and diagnostics",
            Body = """
**The log** stores the history of application actions: starting and stopping crawling, installing a service, switching strategies, DNS, auto-selection, changing the design and errors.

## Magazine features
- Lines are highlighted by level: normal information, success, warning, error.
- **"Copy"** places visible entries on the clipboard.
- **"Save to File"** exports logs for the last two weeks to a text file.
- **“Clear screen”** removes entries only from the window; the files remain on the disk.
- **"Logs folder"** opens `%APPDATA%\Zapret\control\logs`.

## Log files
For each day, `control-YYYYMMDD.log` is created in UTF-8 encoding. The log does not poll the service every second, so it does not grow with empty entries.

## Availability diagnostics
On the Review screen, the **Check Access** button triggers HTTPS requests to enabled targets in parallel. For each target, the status, response time and stage of possible failure are recorded: DNS, TCP, TLS or network. The check does not change the bypass settings.

## What to look for if there is a problem
1. Is there a line in the log “Service started” and what strategy is active.
2. Did a message appear indicating that `winws.exe` was out of memory.
3. Are the goals on the “Overview” tab responsive and which ones are falling.
4. Is there another DPI bypass or antivirus on the system that removed WinDivert.
"""
        },
        new()
        {
            Title = "Settings and design",
            Body = """
The **Settings** section controls autostart, window behavior, service, kernel updates and interface color.

## Launch and window
- **Run shell on Windows login** - creates a `Zapret Control Panel` scheduler task with the current user's login trigger, `RunLevel HighestAvailable`, interactive token and `--minimized` argument. This way, an application with an administrator manifest starts reliably without UAC and opens quietly in the tray. The obsolete `ZapretControl` entry in `HKCU\...\Run` is automatically removed the first time the fixed version is run. This option does not affect the bypass itself: the service is responsible for it.
- **Launch window minimized to tray** - when autorunning, the window is not shown in the foreground.
- **Closing the window - work in the tray** - the cross hides the window, the bypass continues to work. Full exit: right click on the tray icon → “Exit”.
- **Minimize to tray along with window** - the “Minimize” button hides the window to tray.

## Bypass service
The **"Automatically start bypass when Windows starts"** switch changes the startup type of the `zapret` service between automatic and manual. When enabled, if the service is not running, the application immediately installs/starts it. The **Restart** button applies the current strategy again.

## Kernel updates
The **Check for Updates** button accesses the GitHub API and compares the built-in Zapret 2.0.0 with the latest stable release of Flowseal. When a new version is released, the application will notify you about it and open the release page. It is unsafe to automatically replace the kernel without updating the shell.

## Interface color
Seven ready-made accents are available: **Lime, Cyan, Purple, Light Blue, Amber, Coral, Pink**. Coral is a warm red-orange accent added in 3.7.0. You can enter your HEX (`#38BDF8`) and click “Apply”. Colors that are too dark are rejected so that the emphasis is read on the graphite.

The button with the palette icon in the top panel switches ready-made colors in a circle from any section. The selection is saved in the `AccentColor` field and applied the next time you run it. Buttons, navigation, logo, orbit, hero block background, core icons and other accents change. Semantic green/yellow/red remain for statuses.

## Availability guard - optional
The **Availability Guard** switch is disabled by default. When it is enabled and the application is open (including in the tray), the first check is performed approximately once a minute, then the enabled targets are checked on the “Auto-Fit” page every 5 minutes with a weighted availability threshold of 60%.

- One failed check is considered only a suspicion and does not change the service.- Two failed checks in a row: if another working strategy was previously confirmed, the application itself returns it, restarts the service and displays a notification in the tray. If the current strategy was already the last working one or there is no backup one yet, the application does not arrange a restart cycle, but offers to start auto-selection.
- Each successful check records the current strategy as the last confirmed working one. Therefore, after manually switching to a new strategy, the guard will be able to return the old one if the new one degrades.
- The watchman works only while the graphical shell is running. This is not a service or a Windows background task. Turning off the switch immediately stops the checks and automatic return; bypass and its autostart continue to work as usual.

## Backup and transfer
In the “Application Data” card there are **“Export”** and **“Restore”** buttons. The ZIP archive contains `settings.json`, text lists of kernels, `.bat` strategies and `.enabled` utility marks, as well as a manifest with the sizes and SHA-256 of each file. GitHub tokens, Telegram proxy secret and configuration, binaries, logs and diagnostic reports are not archived.

Before recovery, the archive is fully checked: invalid paths, sizes and checksums. The current state is automatically saved in `control\backups\pre-restore-….zip`. If the crawl is running, the service is restarted after the lists are applied. The GitHub token saved on this computer is not replaced. The backup copy can be stored on a removable disk or transferred to another PC.


## Thematic tray and quick actions
As of 3.9.0, the notification area icon is drawn in real time by the application in the colors of the selected accent - including its own HEX. The same vector tile with the letter Z is used as in the header. The icon is created in sizes 16, 20, 24, 32, 48 and 64 px, so it remains readable when scaling Windows. The color changes immediately along with the interface.

Icon states: filled accent tile with dark Z - bypass is running under the control of the service; muted dark tile with an outline and a bright Z - traversal is stopped; a small amber dot in the corner - the service is operating outside of managed mode or the enabled availability guard has detected an alarm.

Right-clicking the icon opens a compact app-style menu. Double clicking, as before, opens the main window. On the menu:
- the header shows the bypass status, active strategy, kernel and version;
- a large button starts or stops the bypass; “Auto-selection” opens next to it;- the **"Protected DNS"** switch applies the selected profile (Google + Cloudflare by default) or returns the saved automatic settings. The real state is read from the adapter, not just from the settings; if a different profile is set on the PC, the signature indicates this;
- the **“Telegram-proxy”** switch starts or stops the built-in tg-ws-proxy. When Tailscale is enabled, the signature shows the working address `100.x:1443`; the external proxy instance is not managed;
- the **“Availability Guard”** switch duplicates the setting from the “Settings” section and is synchronized with it;
- at the bottom - “Open Zapret Control Panel” and “Exit”. Exit closes the shell, but the bypass service and the already running Telegram proxy continue to work.
During the operation, the switches are locked, and the result is shown under the selected line. The menu closes by clicking outside the window or Esc. The theme is applied to the open menu immediately, without restarting.
"""
        },
        new()
        {
            Title = "Service, autostart and recovery",
            Body = """
The application creates a Windows service with the name **`zapret`**, display name "Zapret Control Panel - Network Bypass" and startup type **Automatic** (`Start = 2`).

## Why does the crawl now start on its own?
The service is automatically started by the Service Manager when Windows boots, even before the user logs on. Failure recovery actions are configured for it: restart after 5, 15 and 60 seconds with a counter reset after a day. A graphical shell is not required for the bypass to work.

## What happens when you open an application
1. It is checked whether the service is installed and whether its launch command points to our kernels.
2. The startup type, state and presence of the engine process are checked.
3. If the service was simply stopped but configured correctly, it starts.
4. If the service is missing, outdated, or indicates a different strategy, the application reinstalls it on the selected profile with autostart.

## Manual check
At the administrator command line:

`sc qc zapret` - the `START_TYPE` line must contain `2 AUTO_START`.
`sc query locked` - state `4 RUNNING`.
`Get-Process winws, winws2` - one of the engine processes is present in memory.

## If the bypass does not rise
- Make sure the application is running as administrator.
- Check if the `zapret` service is disabled in `services.msc` or by policies.
- Add the folder `%APPDATA%\Zapret` and `WinDivert64.sys` to antivirus exceptions if the driver has been removed.
- Conflicting GoodbyeDPI/other DPI bypasses should be stopped.
- Open the “Log”: there will be Windows error codes and engine messages.

> The “Stop bypass” button does not disable autorun. To prevent bypass from starting on its own, turn off the switch in “Settings → Bypass service.”
"""
        },
        new()
        {
            Title = "Problem Solving",
            Body = """
## YouTube or Discord won't open
1. Verify that the bypass is working and the appropriate strategy is active.
2. Click **Check Access**. See which goals are unavailable and at what stage of failure.
3. Enable secure DNS on your PC in the “DNS and Network” section. YouTube often requires DoH.
4. Launch **Auto-fit**. On a different network or after a change in provider, the previous profile may no longer be the best.
5. Check that the required domain is not in the exclusion list.

## Added a site to the list, but it does not open
- Make sure to edit the **active core** list. The current kernel is visible on the Overview screen and at the bottom of the list.
- If you changed an inactive core, switch to its strategy or run auto-selection.
- For an active kernel, the service is restarted automatically. Wait for the “changes are already in effect” message.
- Check that the domain is written without `https://` and path - the editor does this itself.
- Some sites use their own IP or non-standard ports; one domain in the hostlist may not be enough.

## DNS is not used
- An active physical adapter with an IPv4 gateway is required.
- Virtual VPN adapters are not intentionally modified.
- On Windows 10 there may not be DoH support via `netsh dns`; DNS is still set statically.
- A permissions error means that the application is running without an administrator.

## Automatic selection takes a long time or is interrupted
This is normal: many profiles are checked, finalists pass several times. For a quick check, select Express. If the network is unstable, use "Standard". The “Stop selection” button will return the previous strategy. If nothing is found, check the Internet and DNS without bypassing.

## Telegram proxy
The application does not create or configure a proxy. It can enable DNS on the PC, which helps the proxy find hosts. If the proxy does not connect, check its relevance in Telegram and Internet availability.
"""
        },
        new()
        {
            Title = "Telegram proxy (tg-ws-proxy)",
            Body = """
The **Telegram proxy** section manages the official local MTProto proxy Flowseal, which is already built into Zapret Control Panel. There is no need to download and install tg-ws-proxy separately.

## What is this
This is a local bridge for **Telegram Desktop**: Telegram connects to `127.0.0.1:1443`, the proxy extracts the data center ID from the MTProto package and forwards traffic via WebSocket connections to Telegram data centers. MTProto encryption is preserved. For the basic mode, your own VPS or external proxy server is not needed. Some networks may require Cloudflare Proxy/Worker settings - this is a separate topic from the Flowseal documentation.

A proxy **does not replace zapret** and is not a VPN for the entire computer. It helps Telegram specifically, especially media downloading. Built-in proxies already saved in your Telegram are not deleted when connecting a local one.

## What's built in
- Original `TgWsProxy_windows.exe` version **1.12.0** from Flowseal, Windows 10+ x64, distributed under **MIT** license. The binary has not been changed.
- Pinned SHA-256: `859575ced24c65fadfa189bef8c75611f3f0a149633e553320434625fa84d67a`. When unpacking, the embedded resource is checked against this hash.
- When installed, the application unpacks the module into `%APPDATA%\Zapret\tgws` along with the license text. You don't need Python or .NET to run the proxy - the EXE is standalone.
- An isolated portable folder `TgWsProxy_data` with `config.json` and `proxy.log` is created nearby. The global setting `%APPDATA%\TgWsProxy` is not used.

## Start and stop
1. Open **Telegram proxy** in the left menu.
2. Click **Launch proxy**. Zapret Control Panel will launch the official EXE with `--portable`, wait for the process to appear and open a local port. The first launch may take a few seconds.
3. The status will change to **“Proxy is running”**, the process PID and address `127.0.0.1:1443` will appear.
4. **"Stop"** completely terminates the auxiliary process. **Restart** restarts it without exiting Zapret Control Panel.

> While the proxy is running, the official Flowseal EXE adds its own icon to the system tray - this is a feature of the finished build. You can also manage proxies through its menu, but all basic actions are available on our page. The built-in component is a separate process and not a Windows service.

## Connecting Telegram Desktop
1. When the proxy is running, click **"Open in Telegram"** - the application will transmit the system link `tg://proxy?server=127.0.0.1&port=1443&secret=dd...`. Telegram should show an offer to connect a proxy; confirm.2. If Telegram has not responded, click **"Copy link"**, send it to "Favorites" in Telegram and click on the message with the link. Or manually: Settings → Advanced settings → Connection type → Proxy → MTProto, server `127.0.0.1`, port `1443`, secret from the configuration.
3. If photos or videos do not load, the official documentation advises changing DC → IP (leave `4:149.154.167.220` or clear the field) or setting up your Cloudflare Proxy/Worker domain. For a regular proxy without media, the basic mode may be enough.

## QR code for connection
The **"QR code"** button next to "Copy link" opens a separate window with a black and white QR code of the current `tg://proxy` link. The code is built offline, without accessing Internet services. On your phone, open Telegram → Settings → Proxy → scan QR. For a Tailscale address, the phone must be in the same tailnet and Tailscale must be turned on on the phone; for the local address `127.0.0.1` QR is only suitable for the PC itself. The QR code contains a proxy secret - do not publish it. You can close the window with a regular cross.

## Port and autoload
- **Local port** defaults to `1443`. If it is busy, specify another free port from 1 to 65535 and click “Save”. If the proxy is already running, it will automatically restart on the new port. After changing the port, update the connection in Telegram: the old saved connection points to the previous port.
- **Run with Windows** - a separate startup entry `ZapretControl.TgWsProxy` in `HKCU\...\Run` that runs the built-in EXE with `--portable`. It does not depend on autostart bypass and shell. When you uninstall the application, this entry is deleted. The enabled switch is saved in the registry and is valid the next time you log into Windows; The application also shows the confirmation of inclusion and auto-start status.
- **Backup launch after login.** Usually the official tg-ws-proxy starts directly from the `Run` entry, even if the Zapret Control Panel window is not open. If Windows or upstream does not start it for some reason, the autostarted shell instance (`--minimized`) checks for the presence of a proxy and, if necessary, picks it up itself, waiting for Tailscale to be ready. This only happens if the proxy autoload switch was previously enabled; manually launching a window without `--minimized` does not run the backup.
- Closing Zapret Control Panel or exiting the shell does not stop an already running tg-ws-proxy. To turn off a bridge, click Stop or select Quit from its tray icon.

## Telegram proxy guardIn the module settings there is a separate optional switch **“Telegram proxy guard”**, which is disabled by default. It is not associated with the bypass availability guard and does not change startup. While Zapret Control Panel is open or minimized to tray, the guard monitors the managed process `TgWsProxy_windows` and its local TCP port. If a process terminates unexpectedly or exists but the port remains closed for more than a few seconds, the application restarts the proxy, writes an event to the log, and displays a notification in the tray. If the proxy was disabled when the guard was enabled, it will be started automatically.

No more than three automatic restarts are allowed in 10 minutes. If they did not help, the watchman turns off and offers to check the log - there is no endless cycle of restarts. The manual **“Stop”** button (on the page or in the tray) intentionally turns off the guard and saves this in the settings: after it the proxy will not rise on its own. Manual "Restart", changing port and Tailscale are not considered a failure. An external tg-ws-proxy that the application did not launch does not terminate or restart the guard; The switch does not turn on for him. The watchman is part of the graphical shell: after completely exiting Zapret Control Panel, it does not work. To autorun without a shell, use the separate “Run with Windows” setting.

## Access from Tailscale: Telegram on your phone via PC
If Tailscale is running on your computer, the proxy can be opened for other devices on your tailnet. Turn on the **"Access from Tailscale"** switch in the module settings. The application itself finds the IPv4 address of the Tailscale interface of the form `100.x.y.z`, changes the binding address to `0.0.0.0` so that the local connection `127.0.0.1` on the PC continues to work, and creates a rule for incoming Windows Firewall traffic.

The firewall rule `Zapret Control Panel - TG WS Proxy (Tailscale)` allows only the TCP proxy port, only the local Tailscale address of this PC, only the Tailscale interface and only remote addresses from the Tailscale `100.64.0.0/10` range. A regular local network/Internet does not open like that. Do not publish proxies through Tailscale Funnel and do not replace this rule with a generic port resolution.After enabling, the server address in the connection card and in the `tg://proxy` link changes to `100.x.y.z`. Click “Open in Telegram” on your PC or copy the link and transfer it to your phone. In mobile Telegram, a proxy will appear/synchronize with the Tailscale address of the PC - select it. The old entry `127.0.0.1:1443` on the phone points to the phone itself and is therefore not available; On PC it continues to work. The server, port and secret can also be entered manually in mobile Telegram.

What's important:
- Tailscale must be enabled on the phone and access to this PC must be in the ACL of your tailnet. Usually tailnet by default allows connections to its nodes, but if the ACL is restrictive, allow the phone to proxy the TCP port to the PC.
- On PC, Tailscale must be running. If it is disabled, the status warns that the address `100.x` is unavailable, but the local one `127.0.0.1` continues to work.
- When changing the port, the firewall rule is automatically recreated for the new port. The next time the application is launched, the rule is updated to match the current Tailscale address of the PC.
- Disabling the switch returns the `127.0.0.1` binding and removes the firewall rule; the proxy is restarted. The green status should again show only the local address.
- If the PC is used as an exit node, the scheme remains the same: the entire Internet of the phone exits through the PC; tg-ws-proxy on PC is an additional local bridge only for Telegram. Mobile Telegram must explicitly use a proxy with the PC address, otherwise the exit node itself will not forward to the loopback port.
- Mobile Telegram compatibility with tg-ws-proxy is not officially guaranteed (Flowseal describes Telegram Desktop); check on your connection. If the proxy does not work when zapret is enabled, check without bypass/with a different strategy.

## Privacy and diagnostics
The secret is generated randomly when the configuration is first created and is stored only locally in `TgWsProxy_data\config.json`. It is not recorded in the Zapret Control Panel log. It is shown masked in the interface; the full secret is only contained in the `tg://proxy` link that you copy or open. Do not post this link. The diagnostic report contains only the module version, installation/startup fact, port, PID and autostart - without a secret or link.

## Possible problems
- **Port busy** — when starting or saving the port, the application will report this. Specify a free port or close the application that is occupying it.- **Another tg-ws-proxy detected** - The official binary allows only one instance per user. Close the other copy via its tray. Our shell never terminates someone else's process, only its own from `%APPDATA%\Zapret\tgws`.
- **Telegram does not connect when zapret is enabled** - compatibility depends on the strategy and network. Stop the proxy and check Telegram without bypassing, then try another strategy. This is a local bridge bridge and not a guarantee for all providers.
- **Module Log** - the button on the page opens `proxy.log`, created by the official EXE. There may be diagnostic information about connections, do not send the log to others.
- **Update** of the built-in tg-ws-proxy is released only with the new version of Zapret Control Panel: the shell compares SHA-256 at startup and replaces the old module with a new one from its installer.

© Development of tg-ws-proxy - Flowseal and project contributors, MIT license. Zapret Control Panel does not change or repackage this binary, but provides a convenient control panel.
"""
        },
        new()
        {
            Title = "Updates and signed releases",
            Body = """
**Updates** come from public GitHub Releases. The application requests a list of releases, downloads the signed manifest, verifies it with the built-in public key, and only then offers to install the new version. You don't need a GitHub account or token for this.

## Public channel
The default repository is `TaenoInoe/zapret-control-panel`. Open **Updates** and click **Check for Updates**, or wait for the daily background check at startup. There are no built-in tokens or other GitHub credentials in a public build: requests to the public API are anonymous.

If you need a private repository or your own fork, the channel owner can issue you a fine-grained read-only token (`Contents: Read`). Enter it in the **Update Channel** card - the optional personal token will be stored via DPAPI and will be used for requests. For regular public releases, leave this field blank. The “Forget Token” button only deletes your personal token. If the repository field is cleared, automatic checks will not occur.

1. Click **Check for Updates**. The application will request releases, select the most suitable one for SemVer, download the `zapret-update.json` manifest and check the RSA signature.
2. If a new version is available, a "What's New" card will appear with a description from the author and installer size. Headings, lists, bold text, inline code, and Markdown links appear as a formatted document; HTML tags remain plain text. Click **Download and Install**.
3. The installer is downloaded to `%APPDATA%\Zapret\control\updates\<version>`. The size and SHA-256 are checked against the signed manifest. If there is a mismatch, the file is deleted and will not run.
4. After a successful check, the application closes, the installer quietly updates the program, and then Zapret Control Panel opens in the new version. The crawl service continues to operate.

## Automation and channels
- **Check at startup** - no more than once every 24 hours. If there is a signed release, a notification will appear in the tray. A public channel works without a token.
- **Pre-releases** - enable to receive GitHub pre-release before others. Preview versions undergo the same signature verification.
- **Anonymous GitHub limit** - public API limits the number of requests from one IP. The signature protects against tampering, but does not guarantee the availability of GitHub at any time. A personal read-only token can increase the limit.
- **Forget Token** removes only your optional token from your computer. The token itself can be revoked on GitHub at any time.

## Where the optional token is storedThe personal token is encrypted by Windows DPAPI in the file `%APPDATA%\Zapret\control\secrets\github-token.dat` and is associated with a Windows account. It is not written to `settings.json`, logs or diagnostic report and is displayed as dots in the interface. In a public build, the token is not embedded in the EXE.

## What is being checked
- Manifest signature: RSA-3072, PSS scheme, SHA-256. The public key is embedded in the application; the private key is stored only by the author of the release and is not included in the source code or installer.
- The version in the signed manifest must match the tag of the selected release.
- The installer must exist in the release, its size must match the manifest, and its SHA-256 must be after download.
- The text describing the changes is taken only from the signed manifest, and not from the unsigned body of the GitHub release.

! If GitHub returned 401, the token you saved is invalid - clear it, public releases work without a token. A 404 response for a public repository means the address is invalid; for private - the token has no access. A 403 response most often means the request limit has been reached. The private signing key cannot be placed in the repository, sent to users, or embedded in the installer.

## For the author of the release
1. Build the installer with the command `ZapretControl\build-release.ps1`.
2. Prepare a signed manifest: `publish-release.ps1 -Version X.Y.Z -Repo "TaenoInoe/zapret-control-panel" -NotesFile release-notes\notes.md -PrivateKeyPath <path-outside-repository>`. Without `-Publish` nothing is sent to the network.
3. To publish, set the `GITHUB_TOKEN` owner with `Contents: Read and write` permission in the environment variable and add `-Publish`. This token is needed only for issuance, it is not built into the application. The script creates a draft release, downloads the installer signed by `zapret-update.json` and license notices, then publishes the release.
4. If the signing key is lost, already installed copies will not be able to verify future releases signed with the new key. Keep a backup copy of your private key in a secure place. If compromised, the key is changed along with the release of a new installer.

> Program updates do not affect user data. Additionally, we have strengthened the rule for kernels: **all existing files in the `lists` folder are preserved when the kernel is updated**, including changed built-in names like `list-general.txt`. Auto-updating of lists by subscription is deliberately not done: each person has his own websites and his own network.
"""
        },
        new()
        {
            Title = "Kernel diagnostics and tuning",
            Body = """
The **Diagnostics** section combines subtle switches for the selected kernel and a report build for support. These are the same modes as in `service.bat` from the Flowseal kit, but with clear labels and without launching the console menu.

## Kernel selection
**Zapret 2.0.0** and **Classic 1.9.9d** are switched from above. Each kernel has its own settings. Changes are saved to its service files in `utils` and `lists`, the original `.bat` profiles are not overwritten. If the selected kernel is currently active and the service is running, it will automatically restart after application. For an inactive kernel, the settings will take effect when its strategy is launched.

## Game Filter
Extends traffic processing to game ports and UDP. Available modes:
- **Disabled** — upstream mode `disabled`, game filter ports are replaced with standard `12`; This does not affect normal TCP/UDP bypass.
- **TCP + UDP** - both ranges are processed.
- **TCP only** - UDP remains with the default value `12`.
- **UDP only** - TCP remains with the default value `12`.

Ranges are specified separated by commas: one port, the interval `1024-65535` or several: `1024-1934,1936-65535`. Each number from 1 to 65535, the beginning is no greater than the end, leading zeros are not allowed. The setting is valid in profiles that use the `%GameFilterTCP%` and `%GameFilterUDP%` variables; These are all the built-in profiles of both cores.

## YouTube WS
Only available in **Zapret 2.0.0**. This is a WebSocket profile for `googlevideo.com`, which connects when the usual methods no longer work.
- **ws-disorder** - soft default option: multidisorder at position `1,midsld-1`.
- **ws-disorder2** - different marking of division positions for non-standard filtering.
- **ws-fake** - enhanced version: fake package with an additional blob parameter.
- **Disabled** - the profile and its Lua options are completely removed from the command line.

In Classic, YouTube WS variables are not used, so the block is hidden. When changing mode, the active kernel service is restarted so that the new arguments to `winws2.exe` take effect.

## IPSet Filter
Three modes of working with the list `lists\ipset-all.txt`:
- **Loaded list** — IPSet rules apply only to addresses from the file.
- **Any IP** — the file is empty; the rule applies to all addresses that match other profile filters.
- **Disabled** — in the active file there is a technical stub `203.0.113.113/32`, which does not match any real address.If you switch the populated list to "Any IP" or "Disabled", the real addresses are saved in `lists\ipset-all.txt.backup` and returned when the loaded mode is selected. If there is no backup copy with addresses, the “Loaded list” mode cannot be selected - first add IP addresses through “Site Lists”. The kernel service files and this `.backup` survive the firmware update.

## Report for support
Click **Gather Diagnostic Report**. The application will locally save the zip to `%APPDATA%\Zapret\control\reports\ZapretControl-diagnostics-YYYYMMDD-HHMMSS.zip`. Send the archive to a trusted host.

What's inside:
- `report.txt`: program version, OS and .NET, service status and active strategy, list of kernels and switch modes, DNS adapter statistics, checking target availability, searching for conflicts. For lists, only the number of lines, size, modification date, and SHA-256 are specified, but not the content.
- `latest-log.txt`: last 3000 lines of today's log; the user profile name is replaced with `%USERPROFILE%`.
- `service-state.txt`: output of `sc qc zapret` and `sc query zapret`.

Conflict detection checks for running processes of known DPI crawlers (GoodbyeDPI, CIADPI, ByeDPI, etc.), VPN/proxy clients, similar services, presence of WinDivert near the kernel and active YouTube entries in `hosts`. The VPN client is not necessarily a bug, it can affect the route and DNS. The report does not contain the GitHub token, `settings.json`, list contents or passwords. It is created locally and does not send anything.
"""
        },
        new()
        {
            Title = "About the application and authorship",
            Body = """
**Zapret Control Panel** is a native WPF application for Windows. The author and maintainer of the project is **Taeno**. The code, tests and documentation were developed with significant assistance from the AI ​​assistant **DeepSeek** under the direction of the author.

## Author and AI assistant
- **Taeno** is the author, owner, maintainer and copyright holder of the project. Setting objectives, selecting features and design, reviewing results, publishing decisions, and responsibility for releases.
- **DeepSeek** - AI development assistant (DeepSeek Harness). Generating code and tests, assistance with diagnostics, documentation and assembly. Is not a co-author in the legal sense, a maintainer, a copyright holder or a licensor.
- AI outputs may contain errors; Responsibility for further fixes, security checks and releases rests with the human maintainer. The AI ​​usage disclosure is in the `AI_DISCLOSURE.md` public repository.
- The interface is written in C# / WPF under .NET 10. Icons are original vector paths in the spirit of Lucide (ISC) and Feather (MIT), without connecting third-party libraries.

## Kernels and foreign components
- **Flowseal / zapret-discord-youtube** - sets of strategies, lists and official scripts. Built-in versions **2.0.0** and **1.9.9d**.
- **bol-van** - original projects zapret and zapret2, engines `winws.exe` / `winws2.exe` and Lua scripts.
- **basil00** - WinDivert driver, necessary for intercepting and filtering traffic in Windows.
- Copyrights for kernels, lists, Lua libraries and WinDivert belong to their authors. Zapret Control Panel is an independent shell and is not affiliated with them.

## Data and privacy
- Settings, logs and list backups: `%APPDATA%\Zapret\control`.
- Cores, lists, personal strategy `MY-BEST`: `%APPDATA%\Zapret\engines`.
- The application does not collect telemetry. Only requests for accessibility diagnostics, auto-selection checks, and a request for the latest release on GitHub using a button are sent to the network.

## Version
**Zapret Control Panel 3.24.3** installed. Help is built into the application and works without the Internet.

© 2026 Taeno · Zapret Control Panel. DeepSeek is listed separately as an AI development assistant and is not the copyright holder.
"""
        },
        new()
        {
            Title = "Network Profiles",
            Body = """
The **“Network Profiles”** section saves a set of settings for a specific physical connection.

## How a network is defined
The application reads the Windows network profile name, the active physical adapter, the IPv4 gateway and the gateway MAC address (if the MAC is not available, the gateway IP). The internal key is SHA-256 from this data, stored only in `settings.json` locally. VPN, Tailscale, Radmin, Hyper-V and other virtual adapters are ignored. Wi-Fi and Ethernet differ in the type of interface.

## What the profile stores
- clear name and network connection;
- bypass strategy (kernel + `general*.bat` file);
- DNS policy: **do not change**, enable the selected Google/Cloudflare profile on your PC or return automatic DNS;
- action for the built-in Telegram proxy: **do not change**, start or stop.

One profile per network. For the currently active network, the **“Apply”** button is available. Applying a strategy only restarts the service if a different strategy is selected. The "revert to automatic" DNS policy now works with current network adapters. The Telegram profile does not manage the external proxy instance.

## Auto switch
The switch is disabled by default. When enabled, when you log into a saved network, the application applies its profile once. An unfamiliar network doesn't change anything. Automation waits during the pause of bypass, auto-selection and busy operations. After manually “Continue”, the bypass starts, and the profile can be applied using the button. Auto-switching works while Zapret Control Panel is open or minimized to tray.

## Management
The profile can be disabled (it will not be applied), enabled, overwritten with the currently selected settings, or deleted. Uninstalling does not change the current settings. The backup includes profile definitions and the autoswitch flag, but not past application results.
"""
        },
        new()
        {
            Title = "History of connection quality",
            Body = """
The **"Connection History"** section shows the local dynamics of availability and latency.

## What is being recorded
Periodically, the application checks for enabled diagnostic targets and stores the UTC time, whether the bypass is running, the kernel and strategy file, the name of the active network, the number of available targets, the weighted score, and the average latency of successful HTTPS responses. URLs, list contents, tokens, and network traffic are not recorded.

The default interval is **5 minutes**, 1, 5, 15 and 30 minutes are available. Recording is enabled by default, but can be disabled; what you have accumulated will remain. Background measurements occur only while the GUI is open or in the tray, and are not performed during auto-selection and busy operations.

## Graph and comparison
Select a period of **24 hours**, **7 days** or **30 days**. The bars show the weighted availability of targets by time interval, the amber line shows the average latency of successful responses. When you hover over the bar, the time, number of samples, availability and delay are shown. Below the graph is a table comparing strategies: number of measurements, average availability, average delay when a bypass is running, and time of last use. A stopped bypass maintains availability but is not included in the average latency.

## Automation events
A separate list includes auto-restart of the Telegram proxy by the guard and its disabling, automatic resumption after a pause timer, and application of a network profile. This helps to associate a schedule change with an application action.

## Storage and cleaning
The files are located in `%APPDATA%\Zapret\control\history`: `quality.jsonl` and `events.jsonl`. Without cloud and telemetry. Limits: 90 days, 5000 measurements, 1000 events. The **“Clear history”** button after confirmation deletes both files permanently; bypass, lists and settings do not change. The charts themselves are not included in the backup; only the recording preferences are transferred.
"""
        },
        new()
        {
            Title = "Command line (CLI)",
            Body = """
In the installation folder next to the GUI there is **`ZapretControl.Cli.exe`** - a self-contained console program. It uses the same `%APPDATA%\Zapret\control`, `zapret` service, strategies, log and history. A second copy of the settings is not created.

## Teams
`status` - bypass, service, autostart, strategy, pause and task Windows, Telegram proxy, DNS, history.

`start` — start the active strategy as a service; `stop` — manual stop without a timer; `resume` - unpause and start crawling.

`pause [minutes]` - pause for 1–10080 minutes, default 15. `pause until-reboot` - until Windows restarts. From the CLI, the scheduler job is registered to the GUI `ZapretControl.exe --resume-pause`, so auto-resume works even after both processes are closed while the user is logged into Windows.

`probe` - check enabled targets and display delays/errors. `history [days]` - a summary of strategies and recent events for 1–90 days. No arguments or `--help` - help.

## Rights and restrictions
`start`, `stop`, `pause`, `resume` require a terminal as administrator. `status`, `probe`, `history` work without it. Without elevation, Windows may not allow the Telegram proxy process path to be read, and the CLI will show it as external/undefined - not necessarily a separate copy. The CLI does not edit lists, DNS, network profiles and policies: the graphical application remains for this.
"""
        },
        new()
        {
            Title = "Sharing Community Strategies",
            Body = """
On the **Strategies** page, the **Share** and **Import** buttons allow you to transfer a single profile as `.zapret-profile.json`.

## Export
Select a strategy and click Share. The file will contain the name, description, tags, kernel and exact version, number of profiles and extracted arguments `winws`/`winws2`, as well as SHA-256 arguments. The original `.bat`, comments, echo, local paths, private lists, settings, tokens and Telegram proxy secrets are not included. This is a single profile exchange, not a full backup and not a signed Zapret Control Panel release.

## Import
Select the strategy of the desired kernel and click “Import”. The format, schema version, exact match between the kernel and version, metadata sizes, SHA-256 arguments, and the absence of dangerous shell metacharacters are checked. It then shows a warning and a preview of the arguments. Only after confirmation is a separate file created with a name like `general (SHARED - name - hash).bat`.

The application does not launch `cmd.exe` and does not copy the sent batch file: a clean launcher is created with a verified kernel command. Import does not overwrite existing policies, change personal lists, or automatically activate a profile. Inappropriate kernel generation and suspicious commands are rejected.

! SHA-256 verifies the integrity of the file, but not the identity of the author. Only import profiles from a source you trust and review the arguments before confirming.
"""
        },
        new()
        {
            Title = "Keyboard and accessibility",
            Body = """
The main areas of Zapret Control Panel can be used without a mouse. Shortcuts work while the main window is active and do nothing in the hidden background update/pause mode.

## Keyboard shortcuts
- **F1** opens this offline help. Escape or the close button closes it.
- **Ctrl+Tab** goes to the next area and **Ctrl+Shift+Tab** to the previous one. **Alt+Left / Alt+Right** do the same.
- **Ctrl+1** Overview, **Ctrl+2** Strategies, **Ctrl+3** Site lists, **Ctrl+4** Autotune, **Ctrl+5** Telegram proxy.
- **Ctrl+6** Network profiles, **Ctrl+7** Connection history, **Ctrl+8** DNS & network, **Ctrl+9** Diagnostics, **Ctrl+0** Settings. NumPad digits work too.
- Log, Updates and About are reachable with Ctrl+Tab / Alt+arrows or the mouse.

## Focus and screen readers
- **Tab / Shift+Tab** move focus across buttons, toggles, fields and lists; **Space** or **Enter** activate the focused control. Normal editing shortcuts remain available in text fields.
- The top bypass status, sidebar status, quick-mode feedback and DNS diagnostic summary are marked as polite live regions, so a screen reader can announce updates without moving focus.
- The app declares Per-Monitor V2 DPI awareness: Windows scales the window independently on each display. Scaling at125–200% and Windows high-contrast themes have not been certified as a separate mode; please report unreadable screens.

## Scope
Navigation shortcuts belong to the main window. When the separate Wiki window has focus, use its normal Tab/arrows/Escape keys. This is an accessibility improvement, not full WCAG or NVDA certification.
"""
        },
    };
}

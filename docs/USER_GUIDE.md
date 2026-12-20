# Print Service — User Guide (Windows 10/11)

Print Service is a small tray application that receives print jobs from your backend over WebSocket and prints **labels**, **receipts**, and **A4 invoices** on printers installed for your Windows user.

It does not open a main window at startup. Look for the colored circle icon in the **notification area** (system tray). If you do not see it, click the caret (^) to show hidden icons.

## Requirements

| Item | Details |
|------|---------|
| OS | Windows 10 or Windows 11 (64-bit) |
| .NET | Not required when using the official installer (self-contained build) |
| Printers | At least one Windows printer installed for the signed-in user |
| Network | Outbound access to your print gateway WebSocket URL |
| First print | Internet access once so Chromium can download for HTML rendering |

This is a **user-session tray app**, not a Windows service. It runs while you are logged in.

## Install

1. Run `PrintService-Setup-x.y.z.exe` (from your IT team or the `dist` folder after a build).
2. Choose the install folder (default: `%LocalAppData%\Programs\PrintService`).
3. Keep **Create a desktop shortcut** checked (the default) to get a **Print Service** icon on your desktop.
4. Leave **Launch Print Service** checked if you want it to start immediately.
5. Finish the wizard.

The installer:

- Copies the app files, including this guide as a PDF (`docs\UserGuide.pdf` in the install folder)
- Creates Start Menu shortcuts for **Print Service** and the **User Guide**
- Creates a desktop shortcut (unless you unchecked it)
- Optionally starts Print Service

If an older version is already installed, setup shows the installed and new version numbers and keeps your settings.
- Registers an uninstaller in **Apps & features**

**Start with Windows** is enabled by default the first time the app saves settings (current user only).

### After install — first connection

1. Right-click the tray icon → **Settings…**
2. Enter the values from your administrator:

   | Field | What to enter |
   |-------|----------------|
   | Server URL | WebSocket URL, e.g. `ws://print.example.com/print-gateway/ws` or `wss://…` |
   | Token | Shared secret for this station |
   | Station ID | Unique id for this PC (auto-generated if empty) |
   | Station name | Friendly name shown to admins (defaults to computer name) |
   | Location ID | Optional routing key used by the server |

3. Under **Printers**, click **Add** for each logical printer your backend will use (see [Named printers](#named-printers)).
4. Click **OK**. The agent reconnects with the new settings.

## Daily use

### Tray icon colors

| Color | Meaning |
|-------|---------|
| Green | Connected to the server |
| Gray | Offline / reconnecting |
| Gold | Used during busy/processing states in some builds |

Hover the icon for the version and a short status text (`Print Service 1.1.0 — Connected`, etc.).

### Tray menu

| Item | Action |
|------|--------|
| Status line | Connection state (not clickable) |
| Pause printing / Resume | Queued jobs wait while paused; connection stays up |
| Reconnect | Force a new WebSocket connection |
| Printers | Lists configured logical printers and their Windows devices |
| Settings… | Server, token, station, printers, options |
| Open log folder | Opens `%AppData%\PrintService\logs` |
| User guide | Opens this guide (PDF) |
| Version | Installed version and build (not clickable); tell support this number when reporting a problem |
| Exit | Quits the app (stops printing until started again) |

**Double-click** the tray icon to open the **status window** (connection, last job, printers, live log). Closing that window does **not** exit the app.

## Named printers

Jobs from the server name a **logical** printer (for example `Warehouse labels`). That name must match an entry you create in Settings.

| Field | Meaning |
|-------|---------|
| Name | Exact name the backend sends in `printerName` |
| Type | `Label` (58×40 mm), `Receipt` (80 mm), or `Invoice` (A4) |
| Windows printer | Device from **Settings → Bluetooth & devices → Printers & scanners** |
| DPI | `Auto` (reads resolution from the Windows driver; falls back to 203 for labels/receipts or 300 for invoices), or a manual `203` / `300` / `600` override |
| Enabled | Disabled printers are reported to the server but cannot print |

Tips:

- One station can have several printers of the same type.
- The Windows device name stays on the PC; only name, type, and enabled flag are sent to the server.
- The job’s `kind` must match the printer’s type.
- Labels and receipts are rendered at native printer DPI and converted to crisp 1-bit black/white (no grey dithering). Template authors should use solid `#000` black, avoid grey text, and style barcode/QR images with `image-rendering: pixelated`.

## Settings options

| Option | Effect |
|--------|--------|
| **Preview only** | Renders to PNG under `%AppData%\PrintService\preview` (or your preview folder) instead of sending to a physical printer |
| **Use BarTender for labels** | Prints `label` jobs using local `.btw` documents via the BarTender .NET SDK instead of HTML, and notifies the backend automatically |
| **Ignore Windows printer paper settings…** | Uses size/orientation from the server template instead of the printer’s default paper catalog |
| **Start with Windows** | Registers/unregisters the app in the current user’s Startup apps |

Settings are stored in `%AppData%\PrintService\settings.json`.

### BarTender label mode

To print product labels through Seagull BarTender while still pulling live product data from the backend:

1. Ensure **BarTender (Automation edition or higher)** is installed and licensed on this Windows PC.
2. In BarTender Designer, assign **Named Data Sources** (`SubStrings`) on your `.btw` template to match backend field names (case-insensitive): `name`, `price`, `current_price`, `old_price`, `currency`, `barcode`, `code`, `articul`, `sku`, `category`, `unit_name`, `date`, `time`. BarTender renders barcodes and QR codes natively.
3. Open **Settings…**, check **Use BarTender for labels**, browse to your `.btw` **Documents folder**, optionally choose a **Default document**, and click **Check BarTender** to confirm the SDK version and discovered data sources.
4. Click **Save**. The backend automatically switches its label print engine to BarTender and lets administrators choose among the station’s `.btw` documents. Receipts and invoices continue to use HTML templates.

## Printing behavior

1. The server sends HTML templates and print jobs over WebSocket.
2. On the **first** print, Chromium is downloaded automatically (Playwright). This can take a minute; watch the status window or log.
3. The agent fills the template with job `data`, renders HTML, and prints to the mapped Windows printer.
4. A success/failure result is sent back to the server.

If printing is **paused**, jobs stay in the local queue until you resume.

Offline: the **server** holds pending jobs and replays them when this station reconnects. Cached templates are also kept on disk under `%AppData%\PrintService\`.

## Data and logs

| Path | Contents |
|------|----------|
| `%AppData%\PrintService\settings.json` | Connection and printer settings |
| `%AppData%\PrintService\templates.json` | Last received templates |
| `%AppData%\PrintService\logs\` | Application logs |
| `%AppData%\PrintService\preview\` | Preview PNGs (when preview-only is on) |

Use **Open log folder** from the tray menu, or paste `%AppData%\PrintService` into File Explorer.

## Uninstall

1. Exit Print Service from the tray menu (optional but recommended).
2. **Settings → Apps → Installed apps** → **Print Service** → Uninstall  
   or use the Start Menu uninstall shortcut if present.
3. User data under `%AppData%\PrintService` is left in place so settings survive a reinstall. Delete that folder manually if you want a clean slate.

## Troubleshooting

| Problem | What to try |
|---------|-------------|
| No tray icon | Check the overflow (^) area; start **Print Service** from the desktop shortcut or the Start Menu |
| “Already running” | The app is single-instance; look for the existing tray icon |
| Offline / auth failed | Verify Server URL and Token; confirm firewall allows WebSocket; click **Reconnect** |
| Job fails: printer not configured | Add a named printer whose **Name** matches the job’s `printerName` |
| Job fails: wrong type | Printer type must match job kind (`label` / `receipt` / `invoice`) |
| Job fails: no Windows printer | Assign an installed Windows printer; confirm it prints a Windows test page |
| First job hangs or Chromium error | Ensure outbound HTTPS works; retry after Chromium finishes installing |
| Wrong paper size/orientation | Enable **Ignore Windows printer paper settings…** or fix the printer’s defaults in Windows |
| Want to test without paper | Enable **Preview only** and inspect PNGs in the preview folder |

## For administrators

- Protocol details for backends: [PROTOCOL.md](../PROTOCOL.md)
- Developer / build notes: [README.md](../README.md)
- Building the installer from source: [INSTALLER.md](INSTALLER.md)

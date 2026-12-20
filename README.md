# Print Service (Windows tray)

Independent print agent for Windows. It sits in the notification area, connects to any backend over WebSocket, caches HTML templates, and prints **labels**, **receipts**, and **A4 invoices** as soon as a job arrives.

It does not know about your ERP, tasks, or serials. The server sends templates + a free-form `data` object. See [PROTOCOL.md](PROTOCOL.md).

**End users:** [User Guide](docs/USER_GUIDE.md) · **Installer build:** [docs/INSTALLER.md](docs/INSTALLER.md)

## Requirements

- Windows 10/11
- .NET 8 runtime (SDK if you build from source; **not** required for the official self-contained installer)
- Named printers installed for the current Windows user
- Chromium (downloaded automatically on first print via Playwright)
- **Optional — BarTender label mode:** BarTender installed on the station (Automation edition or higher with an active license) and `.NET Framework 4.8` (included with Windows 10/11)

## Install (Windows 10/11)

1. Build the setup EXE (or get it from your release folder):

   ```powershell
   powershell -ExecutionPolicy Bypass -File .\scripts\build-installer.ps1
   ```

2. Run `dist\PrintService-Setup-<version>.exe` (for example `PrintService-Setup-1.1.0.exe`).
3. Open **Settings** from the tray icon and enter server URL, token, and named printers.

Setup creates Start Menu shortcuts and a desktop shortcut (checked by default). The user guide ships as `docs\UserGuide.pdf` in the install folder and opens from **User guide** in the tray menu.

Details: [docs/USER_GUIDE.md](docs/USER_GUIDE.md).

## Run (development)

```bat
dotnet run --project src/PrintService
```

The app starts in the notification area with no window. Double-click the tray icon to open status. Closing the status window does not exit; use **Exit** on the tray menu.

**Tray menu**

- Status (Connected / Reconnecting / Offline)
- Pause printing / Resume
- Reconnect
- Printers (named printers created in Settings)
- Settings (server URL, token, station id, location id, named printers, Start with Windows, preview-only)
- Open log folder
- User guide (opens the bundled PDF)
- Version (installed version and build)
- Exit

Settings and logs: `%AppData%\PrintService\`

## Sample server (no other backend needed)

```bat
dotnet run --project src/PrintService.SampleServer
```

Default: `ws://127.0.0.1:5088/print-gateway/ws`, token `dev-token`.

Create a job:

```bat
curl -X POST http://127.0.0.1:5088/jobs -H "Content-Type: application/json" -d "{\"kind\":\"label\",\"printerName\":\"Label\",\"data\":{\"serial\":\"SR00001234\",\"device_name\":\"Demo\"}}"
```

Use **Preview only** in Settings if you want a PNG in `%AppData%\PrintService\preview` instead of a physical printer.

## Named printers

Open **Settings** and add printers. Each one has:

| Field | Meaning |
|------|---------|
| Name | Logical name used by the backend / admin UI |
| Type | `label` (58×40 mm), `receipt` (80 mm), or `invoice` (A4) |
| Windows printer | Installed printer for the current Windows user |
| DPI | `Auto` (queries the Windows driver; defaults to 203 for labels/receipts, 300 for invoices) or a fixed `203` / `300` / `600` override |
| Enabled | Disabled printers are reported but cannot be used |

Admin clients print by this name. A station can have several printers of the same type.

### Sharp thermal output (labels & receipts)

Labels and receipts are rendered at the target printer's exact DPI, thresholded to pure 1-bit black/white, and drawn 1:1 with no interpolation. For best results in HTML templates:

- Use solid `#000` black text and borders (avoid grey shades).
- Keep QR/barcode images sharp with `image-rendering: pixelated` and integer module sizes where possible.

## BarTender label integration (optional)

For stations that design labels in Seagull BarTender (`.btw` files):

1. Install and activate **BarTender (Automation edition or higher)** on the station. `Seagull.BarTender.Print.dll` is loaded from the local BarTender installation and is never redistributed.
2. Place your `.btw` files in a local folder and give each dynamic text/barcode/QR object a **Named Data Source** matching the backend field names (case-insensitive), such as `name`, `price`, `current_price`, `old_price`, `currency`, `barcode`, `code`, `articul`, `sku`, `category`, `unit_name`, `date`, or `time`.
   A named data source can also hold a template expression as its embedded value, using the same helpers as HTML templates. For example, `price_main` = `{{numberPart price 0 -3}}`, `price_tail` = `{{numberPart price -3}}`, `price_fmt` = `{{formatNumber price "# ##0.00"}}` (patterns such as `"#,##0.00"`, `"#.##0,00"`, `"# ##0"`). The agent evaluates them with the job data before printing. A data source named exactly like a backend field still receives that field's value.
3. Open **Settings** from the tray icon, check **Use BarTender for labels**, select the **Documents folder** (and optional **Default document**), and click **Check BarTender** to verify the SDK version and discovered named data sources.
4. Click **Save**. The agent automatically reports `engine: "bartender"` and its `.btw` documents to the backend, switching label printing to BarTender mode while keeping receipts and invoices on HTML.

## Start with Windows

Enabled by default. On first launch the app writes itself to the current user's startup apps (`HKCU\Software\Microsoft\Windows\CurrentVersion\Run`). Uncheck **Start with Windows** in Settings to opt out. This is a user-session tray app, not a Windows service.

## Build

```bat
dotnet build PrintService.sln
```

Windows installer (self-contained x64 + Inno Setup; the user guide PDF is generated from `docs/USER_GUIDE.md` with headless Microsoft Edge):

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\build-installer.ps1
```

See [docs/INSTALLER.md](docs/INSTALLER.md).

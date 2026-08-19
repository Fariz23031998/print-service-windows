# Print Service (Windows tray)

Independent print agent for Windows. It sits in the notification area, connects to any backend over WebSocket, caches HTML templates, and prints **labels**, **receipts**, and **A4 invoices** as soon as a job arrives.

It does not know about your ERP, tasks, or serials. The server sends templates + a free-form `data` object. See [PROTOCOL.md](PROTOCOL.md).

## Requirements

- Windows 10/11
- .NET 8 runtime (SDK if you build from source)
- Named printers installed for the current Windows user
- Chromium (downloaded automatically on first print via Playwright)

## Run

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
| Enabled | Disabled printers are reported but cannot be used |

Admin clients print by this name. A station can have several printers of the same type.

## Start with Windows

Enabled by default. On first launch the app writes itself to the current user's startup apps (`HKCU\Software\Microsoft\Windows\CurrentVersion\Run`). Uncheck **Start with Windows** in Settings to opt out. This is a user-session tray app, not a Windows service.

## Build

```bat
dotnet build PrintService.sln
```

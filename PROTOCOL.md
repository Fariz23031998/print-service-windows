# Print Service protocol

Independent Windows print agent. Any backend that speaks this WebSocket protocol can drive it. The agent does not know about your business objects — only templates and print jobs.

Default path: `/print-gateway/ws`  
JSON text frames, camelCase field names.

## Station → server

### `auth` (required first message)

```json
{
  "type": "auth",
  "token": "shared-secret",
  "stationId": "unique-station-id",
  "stationName": "Warehouse PC",
  "locationId": "optional-routing-key",
  "printers": [
    { "name": "Warehouse labels", "kind": "label", "enabled": true }
  ]
}
```

`locationId` is a hint for the **server**. The agent does not filter jobs itself.

`printers` are logical printers created in the agent (name, type, enabled). The Windows device name stays local and is never sent.

### `printers`

Sent when the printer list changes while already connected.

```json
{
  "type": "printers",
  "printers": [
    { "name": "Warehouse labels", "kind": "label", "enabled": true }
  ]
}
```

### `result`

Sent after each job finishes.

```json
{ "type": "result", "jobId": "abc", "ok": true, "error": null }
```

`ok: true` means the job was printed (or saved as a preview) and the server can drop it. `ok: false` carries the failure text in `error`; the server should keep the job and offer it again later (for example in the next `hello`) instead of deleting it.

### `pong`

Reply to server `ping`.

```json
{ "type": "pong" }
```

The station may also send `{ "type": "ping" }`.

## Server → station

### `hello`

After successful auth. Full template set plus pending jobs for this station/location.

```json
{
  "type": "hello",
  "templates": [ { "id": "label", "kind": "label", "version": 1, "paper": { "widthMm": 58, "heightMm": 40 }, "html": "<div>...</div>" } ],
  "jobs": []
}
```

### `templates`

Push when templates change. Replace the whole cache.

```json
{ "type": "templates", "templates": [ /* same shape as hello */ ] }
```

### `print`

Print immediately.

```json
{
  "type": "print",
  "job": {
    "id": "job-uuid",
    "kind": "label",
    "printerName": "Warehouse labels",
    "templateId": "label",
    "copies": 1,
    "data": { "serial": "SR00001234", "device_name": "Касса" }
  }
}
```

`kind` is `label`, `receipt`, or `invoice`. `printerName` is the logical printer created in the agent. The station prints only if that printer exists, is enabled, matches `kind`, and has a Windows printer assigned.

### `ping` / `auth_failed` / `error`

```json
{ "type": "ping" }
{ "type": "auth_failed", "message": "invalid_token" }
{ "type": "error", "message": "..." }
```

## Templates

HTML with `{{ placeholder }}` tokens and `{{ for item in list }} ... {{ end }}` loops. `data` is a free-form object merged into the template.

The agent injects `qr_src` (PNG data URI) when `data` contains `qr`, `serial`, or `code`.

```html
<img src="{{ qr_src }}" />
<div>{{ serial }}</div>
{{ for line in lines }}
  <div>{{ line.name }} × {{ line.quantity }}</div>
{{ end }}
```

`paper.widthMm` / `paper.heightMm` set the page size (label 58×40, receipt 80×200, invoice 210×297 by default if omitted).

`paper.orientation` is `"portrait"` (default) or `"landscape"`. The agent applies template size and orientation to the Windows print job only when **Ignore Windows printer paper settings; use label size and orientation from the template** is enabled in Print Service settings; otherwise it keeps matching the Windows printer’s default paper catalog and orientation.

## Offline jobs

The **server** keeps pending jobs. On the next `hello` they are replayed. The agent also caches the last templates on disk.

## Duplicate jobs

The agent de-duplicates by `job.id`:

- A job id that is already queued or printing is ignored.
- A job id printed successfully in the last hour (up to 500 ids) is not printed again; the agent re-sends `result` with `ok: true` so the server can drop it. This covers results lost during a disconnect.
- A job id that failed is forgotten, so a replay prints it again.

The server should send each job to a single station.

## Sample server

`PrintService.SampleServer` implements this protocol:

```
dotnet run --project src/PrintService.SampleServer
POST http://127.0.0.1:5088/jobs
GET  http://127.0.0.1:5088/templates
PUT  http://127.0.0.1:5088/templates
WS   ws://127.0.0.1:5088/print-gateway/ws
```

Example job:

```json
{
  "kind": "label",
  "printerName": "Warehouse labels",
  "data": { "serial": "SR00001234", "device_name": "Demo device" }
}
```

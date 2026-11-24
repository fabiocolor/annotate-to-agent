# T3 Bot annotation webhook contract

Annotate-to-Agent posts to the same endpoint as `grokbot-ping`. It uses `POST` with `Content-Type: application/json` and passes the complete `GROKBOT_WEBHOOK_AUTH` value verbatim as the `Authorization` header, including any scheme. The Windows tool invokes `secret get GROKBOT_WEBHOOK_URL` and `secret get GROKBOT_WEBHOOK_AUTH` at send time. Use the existing SOPS/age entries for the webhook credentials. HTTPS is required and redirects are disabled.

The `source`, `host`, `environmentId`, `request` and `sentAt` fields use the existing sender's names. All properties below are required for `kind: "annotation"`. The app emits this shape:

```json
{
  "source": "t3code",
  "kind": "annotation",
  "host": "JIMINC",
  "environmentId": "83d4cae6-e36c-4f47-86ec-3734c3602931",
  "request": "Check the highlighted frame.",
  "annotationId": "60a261ff-2598-4e3e-bc0b-5bdd8d8c3b32",
  "sentAt": "2026-11-24T18:30:00Z",
  "image": {
    "kind": "linked-path",
    "path": "C:\\Users\\Example\\AppData\\Local\\AnnotateToAgent\\annotations\\60a261ff25984e3ebc0b5bdd8d8c3b32.png",
    "mimeType": "image/png",
    "sizeBytes": 18343,
    "expiresAt": "2026-11-25T18:30:00Z"
  }
}
```

| Field | Type and meaning |
| --- | --- |
| `source` | String literal `t3code`. |
| `kind` | String literal `annotation`. |
| `host` | Non-empty string. Windows name of the source machine. |
| `environmentId` | Non-empty string. The source T3 environment from its local `/.well-known/t3/environment` descriptor. Use it to route file access. |
| `request` | Non-blank UTF-8 string. The editor message, including any newlines. |
| `annotationId` | UUID string. Dedupe redelivery using `(environmentId, annotationId)`. A retry of an unchanged annotation reuses the ID. Editing the text or ink creates a new ID on send. |
| `sentAt` | RFC 3339 UTC timestamp. Set for each attempt. |
| `image.kind` | String literal `linked-path`. |
| `image.path` | Absolute Windows path on the source environment. The last component is the annotation UUID in compact form plus `.png`. |
| `image.mimeType` | String literal `image/png`. |
| `image.sizeBytes` | Positive integer. Exact PNG length in bytes. |
| `image.expiresAt` | RFC 3339 UTC timestamp. Twenty-four hours from the initial PNG save. A retry keeps the original expiry. |

The JSON omits `threadId`, `threadTitle`, `projectId`, `projectTitle`, `due`, and `note`. The app sends the path only. It does not embed the PNG, create a URL, or expose a file server.

## Intake handoff

The intake implementation belongs to T3 Bot. Resolve the already-linked `environmentId` and read the PNG as that Windows account, with access to its `%LOCALAPPDATA%\AnnotateToAgent\annotations` directory. Canonicalize the path, constrain it to that directory, verify the expected file name, MIME type and byte count, and enforce `expiresAt` before opening the file. Upload the image to the T3 server where the bot will launch the thread. Pass the upload ID as an attachment with `request` to `t3_thread_launch`. Deduplicate before launch. A successful webhook HTTP response means the handoff was accepted. Pickup and launch happen asynchronously.

Local cleanup runs at startup and once a minute while the app is resident. The bot must reject an expired locator even if the app was closed and has yet to sweep the file. Retention of the uploaded copy follows T3's attachment policy.

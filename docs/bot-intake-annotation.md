# Bot intake: annotation hand-offs

Annotate-to-Agent's **New thread** posts a `kind: "annotation"` hand-off from the pen device straight to @bot's intake webhook. This page describes the additions an intake routine needs to handle that hand-off and start a new thread from it.

## 1. Fields line

Add `"annotation"` to the list of kinds. Add: *for annotations, `exportId` and `image`.*

## 2. Validation

Add after the existing requirements:

> An `annotation` needs no thread or origin IDs; require nonempty `request` and `exportId` instead.

## 3. Dedupe

Recognise repeats by `exportId` as well as `messageId`. The pen device resends the byte-identical payload until it gets a 2xx response.

## 4. New step, before the receipt step

```
annotation: the owner marked up a screen or image with the pen on a
  tablet and asked for a new thread from it. The tablet sends this
  directly; it is not a T3 host. `image` is `host:path` of the marked PNG
  on the storage host. The tablet waits until the image is parked before
  it sends, so `image` is always set.
  - Place the thread with the usual New thread placement: a machine,
    project or thread the notes name or clearly imply, otherwise the
    configured default. The payload carries no origin `environmentId` or
    `projectId`. Confirm the destination exists; if it is ambiguous or
    unavailable, mark `needs-owner` and report it.
  - Claim the entry as `acting`, then create exactly one new thread there,
    titled `threadTitle`, with a model the destination accepts. Its first
    message is `request`, verbatim. Do not summarise or rewrite it; it
    tells the thread where the image is and how to copy it from another
    machine.
  - If creation is rejected, record the reason and retry with the usual
    retry rules. If acceptance is uncertain, look for a thread with that
    title in that project before retrying, so one `exportId` never makes
    two threads.
  - Mark `done` with the destination and thread ID, and report its title,
    machine, project and link.
```

## What the hand-off looks like

```json
{
  "source": "owner", "kind": "annotation", "host": "TABLET-PC",
  "environmentId": null, "projectId": null, "projectTitle": null,
  "threadId": null, "threadTitle": "Annotation: <first note>",
  "request": "<first message for the new thread: image location, numbered notes>",
  "due": null, "note": "Marked image: storage-host:/home/user/.local/share/annotate-to-agent/inbox/<id>.png",
  "exportId": "<32 hex>", "image": "storage-host:/home/user/.local/share/annotate-to-agent/inbox/<id>.png",
  "sentAt": "<UTC, fixed at first attempt>"
}
```

The image is always on the storage host before the tablet sends the hand-off. The bot passes the image location in the first message, so the thread opens or copies the file itself.

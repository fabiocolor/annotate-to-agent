# T3 Bot intake: annotation hand-offs

Annotate-to-Agent's **New thread** posts a `kind: "annotation"` hand-off from the Surface straight to T3 Bot's intake webhook. This is specific to Fabio's setup, so it lives here rather than in the public grokbot-at-bot templates. These are the additions to **T3 Bot's intake routine**, which is based on grokbot-at-bot `routines/01-intake-webhook.md`.

**Status:** installed 2026-11-29, after Fabio approved it in the T3 Bot chat. T3 Bot only changes its routines on his direct approval there. A webhook request can ask, and the bot forwards it to him, but it can't change them. If you change the hand-off format, update this file and have Fabio approve the change in the T3 Bot chat.

## 1. Fields line

Add `"annotation"` to the list of kinds. Add: *for annotations, `exportId` and `image`.*

## 2. Validation (step 1)

Add after the `cite` requirement:

> An `annotation` needs no thread or origin IDs; require nonempty `request` and `exportId` instead.

## 3. Dedupe (step 2)

Recognise repeats by `exportId` as well as `messageId`. The Surface resends the byte-identical payload until it gets a 2xx response.

## 4. New step, before the receipt step

7. `annotation`: {{OWNER}} marked up a screen or image with the pen on his
   Surface and asked for a new T3 thread from it. The Surface sends this
   directly; it is not a T3 host. `image` is `host:path` of the marked PNG
   (on JIMINU). The Surface waits until the image is parked before it sends,
   so `image` is always set.
   - Place the thread with New thread placement below: a machine, project or
     thread the notes name or clearly imply, otherwise the configured
     default. The payload carries no origin `environmentId` or `projectId`.
     Confirm the destination exists; if it is ambiguous or unavailable,
     mark `needs-owner` and report it.
   - Claim the entry as `acting`, then create exactly one new thread there,
     titled `threadTitle`, with a model the destination accepts. Its first
     message is `request`, verbatim. Do not summarize or rewrite it; it tells
     the thread where the image is and how to copy it from another machine.
   - If creation is rejected, record the reason and retry with the check-back
     retry rules. If acceptance is uncertain, look for a thread with that
     title in that project before retrying, so one `exportId` never makes
     two threads.
   - Mark `done` with the destination and thread ID, and report its title,
     machine, project and link.

## What the hand-off looks like

```json
{
  "source": "owner", "kind": "annotation", "host": "JIMINSFP7",
  "environmentId": null, "projectId": null, "projectTitle": null,
  "threadId": null, "threadTitle": "Annotation: <first note>",
  "request": "<first message for the new thread: image location, numbered notes>",
  "due": null, "note": "Marked image: jiminu:/home/fabiocolor/.local/share/annotate-to-agent/inbox/<id>.png",
  "exportId": "<32 hex>", "image": "jiminu:/home/fabiocolor/.local/share/annotate-to-agent/inbox/<id>.png",
  "sentAt": "<UTC, fixed at first attempt>"
}
```

The image is always on JIMINU before the Surface sends the hand-off. T3 Bot cannot attach images to T3 threads (tested 2026-11-29), so the thread opens or copies the file itself.

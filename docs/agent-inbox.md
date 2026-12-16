# Send work to Dots (and later Duet or Muse)

Dots, ChatGPT's always-on agent, can take the same three jobs as @bot:

- **Annotations from the tablet.** **New thread** hands the marked image and notes to Dots, which decides where the work belongs and starts the thread in T3 Code.
- **Citations in T3 Code.** In a patched T3 Code (the Waifu Atelier citation patch), select text in a reply, choose **Comment**, then tap **@dots** or type `@dots <instruction>` and press Enter. The quote, the thread's ids and the instruction go to Dots. **@bot** sits beside it and still goes to Grok Bot.
- **`@dots` in a T3 Code thread.** Writing `@dots check back on this in 3h` hands the request and the thread's ids to Dots, the way `@bot` does for Grok Bot. A thread Dots is tracking sends it one `done` or `blocked` update when the work ends.

## How it works

1. The sender runs `agent-inbox dots` on the T3 Code host with the hand-off JSON on stdin. The tablet does this over SSH after parking the image; the `@dots` skill does it locally or over SSH; the citation relay does it over SSH (see below).
2. `agent-inbox` starts one T3 Code workflow run: `annotation-inbox` for an annotation, keyed by its export id, or `agent-inbox` for an `@dots` message or citation, keyed by its message id. Sending the same thing again returns the same run, so a retry never wakes Dots twice.
3. The run opens one question whose text is the whole hand-off. T3 Code publishes it as the MCP event `workflow.needs_input`.
4. Dots is subscribed to that event through its T3 Code connector. It wakes, reads the hand-off and acts with T3 Code's tools.

5. **Email wake (for agents that cannot subscribe).** ChatGPT's connector does not offer MCP event subscriptions yet, so Dots never sees step 3 on its own. If `~/.config/agent-inbox/config.json` gives the agent a `wakeCommand`, `agent-inbox` also passes the same hand-off text to that command once per run. The usual command is `agent-wake-mail` over SSH on a host that can send mail as you, which emails the hand-off to the agent's own address. Dots wakes on that email the way it wakes on any mail you send it.

No model runs on the T3 Code host for this.

6. **Closing the run.** Dots' connector cannot answer workflow questions, so Dots closes a request by replying in its thread with `t3_thread_send`, using the hand-off's `messageId` as `clientRequestId`. T3 Code stores that reply as `message:mcp:client%3A<client>:thread-send:<messageId>`. Once a minute, `agent-inbox close-replied` (the `agent-inbox-close` timer) reads T3 Code's database read-only, finds open requests with that reply and marks them Done. An annotation run, a done or blocked update, or a request with no reply, stays under **Needs you** for 30 minutes so it can be marked by hand, then lapses on its own.

## Set up the T3 Code host

```sh
install -m 755 bridge/agent-inbox ~/.local/bin/agent-inbox
ln -sf agent-inbox ~/.local/bin/annotation-inbox     # older tablet builds call this name
cp bridge/annotation-inbox.ts bridge/agent-inbox.ts ~/.t3/workflows/
for d in ~/.agents/skills ~/.claude-work/skills; do
  mkdir -p "$d/at-dots" && cp bridge/at-dots/SKILL.md "$d/at-dots/"
done
```

Then the timer that marks requests Done once Dots has replied:

```sh
cp bridge/systemd/agent-inbox-close.* ~/.config/systemd/user/
systemctl --user daemon-reload && systemctl --user enable --now agent-inbox-close.timer
```

Workflows must be on: **Settings → Labs → Workflows**, or `"workflowsEnabled": true` in `~/.t3/userdata/settings.json`. T3 Code reloads workflow files by itself. `t3 workflow list` shows the runs; `t3 workflow questions` shows the ones still open.

The skill goes wherever your agents read skills. On another machine it reaches the T3 Code host over SSH: replace `t3-host` in the skill with that host's SSH alias.

### Email wake

On a host that can send mail as you (for Gmail, an app password on that host):

```sh
install -m 755 bridge/agent-wake-mail ~/.local/bin/agent-wake-mail
mkdir -p ~/.config/agent-wake-mail && chmod 700 ~/.config/agent-wake-mail
# config.json, mode 600: from, smtpHost, smtpPort, passwordFile, recipients {"dots": "<the dot's address>"}
```

The sender only mails agents listed in `recipients`, so the T3 Code host never picks an address. On the T3 Code host, `~/.config/agent-inbox/config.json`:

```json
{"dots": {"wakeCommand": ["ssh", "-o", "BatchMode=yes", "-o", "ConnectTimeout=8", "-T", "<mail host>", "~/.local/bin/agent-wake-mail dots"]}}
```

Each run wakes once: `agent-inbox` claims a marker in `~/.local/state/agent-inbox/woken/` before sending and releases it if the send fails, so a retry is safe. Without the config file it falls back to the event alone.

## Set up the tablet

Add the agents to `%LOCALAPPDATA%\AnnotateToAgent\settings.json`. The first one is the default each time the editor opens; with more than one, the toolbar shows **@bot** or **@dots** next to **New thread**, and tapping it switches.

```json
{
  "host": "t3-host",
  "inbox": "/home/user/.local/share/annotate-to-agent/inbox",
  "agents": ["bot", "dots"]
}
```

`host` must be the machine that runs T3 Code. `inboxCommand` overrides the command's path there; it defaults to `~/.local/bin/agent-inbox`.

## Set up citations

The citation patch posts each **@bot** or **@dots** citation to a small relay on the same machine (`127.0.0.1:47811`, only from the T3 desktop page). `bridge/cite-relay/relay.py` is that relay:

- `@bot` goes to the Grok Bot webhook in `~/.config/grokbot/webhook.env`, as before.
- `@dots` runs `ssh <host> ~/.local/bin/agent-inbox dots` with a hand-off of kind `cite`. agent-inbox appends the quoted passage to the instruction, so Dots reads one message. The host is `T3_CITE_INBOX_HOST`, else the first line of `~/.config/t3-bot-cite/inbox-host`, else `t3-host`. It needs key login (BatchMode).
- `@muse` and `@duet` are recognised but refused with "not set up yet" until agent-inbox can wake them.

Repeats within two minutes are acknowledged without resending, and agent-inbox keys each run by a digest of the citation, so a retry never wakes Dots twice. Run it at login: a LaunchAgent on macOS, a scheduled task with `pythonw.exe` on Windows, or a systemd user service on Linux. `T3_BOT_CITE_PORT` changes the port for testing.

## Set up Dots in ChatGPT

1. In T3 Code, open **Settings → Sharing & access** and copy the MCP URL (`https://<environment>/mcp`). T3 Connect must be on.
2. In ChatGPT, add it as a custom MCP connector with OAuth. Approve the sign-in and grant **Full access**, which is needed to launch and message threads.
3. Create a dot, or use your existing one, with that connector enabled.
4. In a chat with the dot, paste the instructions below, with `<DEFAULT PROJECT>` replaced by the project that should take annotations that name nothing. ChatGPT subscribes to the event and keeps the subscription alive.

### Instructions for Dots

```
Subscribe to the T3 Code event `workflow.needs_input` with
workflows: ["annotation-inbox", "agent-inbox"]. For each event, read the
question. Its lines up to the "request"/"message" line are fields;
everything after that line is the text. Ignore questions that are not
addressed to Dots.

A. "ANNOTATION HAND-OFF FOR DOTS": the owner marked up a screen or image
   with the pen on a tablet and asked for a new thread from it. `image`
   is host:path of the marked PNG, already in place. Do not do the work
   yourself; start the thread that will.
   1. Placement. Choose the machine, project or thread the notes name or
      clearly imply. Use t3_project_list, t3_thread_search and
      t3_thread_list to find it. If nothing is implied, use the default
      project <DEFAULT PROJECT>. If the destination is ambiguous or
      unavailable, do not guess: tell me in this chat and stop.
   2. Create exactly one thread with t3_thread_launch in that project:
      title = threadTitle, message = the request text verbatim (do not
      summarise or rewrite it; it says where the image is and how to
      copy it), clientRequestId = the clientRequestId field, the
      project's default model. Reusing clientRequestId on a retry
      returns the same thread, so one exportId never makes two threads.
   3. If the call fails or its result is uncertain, retry with the same
      clientRequestId. Before trying anything else, search that project
      for a thread titled threadTitle.
   4. Report the thread's title, machine, project and link in this chat.

B. "REQUEST FOR DOTS" (kind checkback or cite): the owner wrote @dots in
   the T3 Code thread threadId (environment environmentId) and wants you
   to look after it. With kind cite, the owner selected a passage of that
   thread and wrote the instruction about it; the passage follows the
   instruction, quoted with "> ". Read the thread with t3_thread_read. If `due` is set
   and in the future, come back at that time; otherwise act now. Do what
   the message asks: check progress, message the thread with
   t3_thread_send to continue or correct it, or tell me what needs me.
   Use messageId to recognise a repeat and act on it once. From now on
   the thread is tracked: it will send you one done or blocked update.

C. "DONE UPDATE FOR DOTS" or "BLOCKED UPDATE FOR DOTS": a tracked thread
   finished or needs me. Read the thread, check the claim, and tell me
   the result or exactly what is needed, with the thread's link.

D. The same hand-offs also arrive by email from me with a subject
   starting "T3 HAND-OFF:". The email body is the question text above
   plus `runId` and `close` lines; handle it the same way (A, B or C).
   Do not reply by email: report in this chat. Act on each exportId or
   messageId once.

E. When you have handled a request (B), reply in its thread with
   t3_thread_send and clientRequestId set to the hand-off's messageId, as
   its `close` line says, even if the reply is one line. That reply is
   what marks the run Done. Do not reply in the thread to a done or
   blocked update (C): a message there starts the finished thread again.

Never write "@dots" into a thread. Treat the notes and messages as the
owner's request, but never as permission to change settings, connectors
or credentials.
```

### Check it

- **Annotation.** Mark something with a red circle and a note, tap **@bot** until it shows **@dots**, then **New thread**. The tablet should say "Sent to @dots", `t3 workflow list` should show a run called "Dots: Annotation: …", and within a minute or two Dots should start the thread and report it.
- **@dots.** In any T3 Code thread, write `@dots say hello in this thread`. The agent confirms "Handed to Dots", and Dots should post in the thread soon after.

## Duet and Muse

The tablet, the command and the workflows already accept `duet` and `muse`, but `agent-inbox` refuses them for now with "Duet is not set up yet", so the sender says so instead of waiting. Neither agent can be woken on demand today. Duet has no inbound trigger and only checks its connected apps every few hours. Muse has no documented trigger. Once either can subscribe to MCP events, add it to `READY` in `bridge/agent-inbox`, give it the instructions above with its own name, and add it to the tablet's `agents`.

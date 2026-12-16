// T3 Code workflow: requests and updates sent to Dots from a T3 Code thread with @dots.
// Install as ~/.t3/workflows/agent-inbox.ts on the T3 Code host (see docs/agent-inbox.md).
//
// The @dots skill starts one run per message through `agent-inbox` (bridge/agent-inbox), keyed by
// messageId. The run asks one question whose text is the whole message. T3 Code publishes that as a
// `workflow.needs_input` MCP event, which wakes a dot subscribed to it. Nothing here runs a model.

const { workflow, ask, title, tags } = T3;

const names: Record<string, string> = { dots: "Dots", duet: "Duet", muse: "Muse" };
const headings: Record<string, string> = {
  checkback: "REQUEST",
  done: "DONE UPDATE",
  blocked: "BLOCKED UPDATE",
};

export default workflow(
  "agent-inbox",
  {
    version: 1,
    payload: Schema.Struct({
      agent: Schema.String,
      kind: Schema.String,
      messageId: Schema.String,
      host: Schema.String,
      environmentId: Schema.String,
      projectId: Schema.String,
      projectTitle: Schema.String,
      threadId: Schema.String,
      threadTitle: Schema.String,
      request: Schema.String,
      due: Schema.String,
      note: Schema.String,
      sentAt: Schema.String,
    }),
    asks: { request: "Request for an agent" },
  },
  Effect.fn(function* (payload) {
    const name = names[payload.agent] ?? payload.agent;
    const heading = headings[payload.kind] ?? "REQUEST";
    const first = payload.request.replace(/\s+/g, " ").trim();
    yield* title(`${name} ${payload.kind}: ${first.length > 80 ? first.slice(0, 79) + "…" : first}`);
    yield* tags([payload.agent, payload.kind]);
    const handled = yield* ask("message", {
      kind: "request",
      title: [
        `${heading} FOR ${name.toUpperCase()}`,
        `agent: ${payload.agent}`,
        `kind: ${payload.kind}`,
        `messageId: ${payload.messageId}`,
        `environmentId: ${payload.environmentId}`,
        `projectId: ${payload.projectId || "none"}`,
        `projectTitle: ${payload.projectTitle || "none"}`,
        `threadId: ${payload.threadId}`,
        `threadTitle: ${payload.threadTitle || "none"}`,
        `host: ${payload.host}`,
        `due: ${payload.due || "none"}`,
        `note: ${payload.note || "none"}`,
        `sentAt: ${payload.sentAt || "unknown"}`,
        "",
        "message (verbatim):",
        payload.request,
      ].join("\n"),
      choices: ["Done", "Dismiss"],
      // The event goes out when the question opens; this only keeps it visible in Needs you.
      timeout: "30 minutes",
    });
    return {
      agent: payload.agent,
      kind: payload.kind,
      messageId: payload.messageId,
      marked: Option.isNone(handled) ? "not marked" : handled.value.choice,
    };
  }),
);

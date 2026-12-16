// T3 Code workflow: the inbox for annotations sent from the pen tablet to Dots.
// Install as ~/.t3/workflows/annotation-inbox.ts on the T3 Code host (see docs/agent-inbox.md).
//
// The tablet starts one run per annotation through `agent-inbox` (bridge/agent-inbox),
// keyed by the export id, so a resend never makes a second run. The run asks one question whose
// text is the whole hand-off. T3 Code publishes that as a `workflow.needs_input` MCP event, and a
// dot subscribed to it wakes, reads the notes and starts the real thread with its T3 connector.
// Nothing here runs a model: the intelligence is Dots.

const { workflow, ask, title, tags } = T3;

const names: Record<string, string> = { dots: "Dots", duet: "Duet", muse: "Muse" };

export default workflow(
  "annotation-inbox",
  {
    version: 1,
    payload: Schema.Struct({
      agent: Schema.String,
      exportId: Schema.String,
      host: Schema.String,
      image: Schema.String,
      threadTitle: Schema.String,
      request: Schema.String,
    }),
    asks: { annotation: "Annotation hand-off" },
  },
  Effect.fn(function* (payload) {
    const name = names[payload.agent] ?? payload.agent;
    yield* title(`${name}: ${payload.threadTitle}`);
    yield* tags(["annotation", payload.agent]);
    const handled = yield* ask("handoff", {
      kind: "annotation",
      title: [
        `ANNOTATION HAND-OFF FOR ${name.toUpperCase()}`,
        `agent: ${payload.agent}`,
        `exportId: ${payload.exportId}`,
        `clientRequestId: annotation-${payload.exportId}`,
        `threadTitle: ${payload.threadTitle}`,
        `image: ${payload.image}`,
        `tablet: ${payload.host}`,
        "",
        "request (first message for the new thread, verbatim):",
        payload.request,
      ].join("\n"),
      choices: ["Done", "Dismiss"],
      // The event goes out when the question opens; this only keeps it visible in Needs you
      // for a while in case the owner wants to mark it by hand.
      timeout: "30 minutes",
    });
    return {
      agent: payload.agent,
      exportId: payload.exportId,
      marked: Option.isNone(handled) ? "not marked" : handled.value.choice,
    };
  }),
);

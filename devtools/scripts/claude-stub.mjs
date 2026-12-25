#!/usr/bin/env node
// Deterministic stand-in for one turn of the `claude` CLI AS AN AGENT (`-p --output-format stream-json`), at zero tokens:
// a turn that runs for a while, does something in the world, and belongs to a conversation another process can go on with.
// A SEPARATE script from provider-stub.mjs on purpose: that one answers in one breath and keeps nothing between two runs.
//
// The `tool_progress` frame is a host's record (claude 2.1.355, 40 of them in one run); the other shapes are the ones the
// door's own recorded tests carry. That a conversation can be resumed once its first line is out is ASSUMED, not recorded.
//
// Environment:
//   LYNTAI_CLAUDE_STUB_HOME   the folder conversations are kept in; `--resume` of one that is not there is refused, as the CLI does
//   LYNTAI_CLAUDE_STUB_ACTS   a file a line is appended to each time the tool ACTS, so what ran twice can be counted from outside
//   LYNTAI_CLAUDE_STUB_LOG    a file each run's arguments and prompt are appended to: what the host SENT
//   LYNTAI_CLAUDE_STUB_PIDS   a file this process's id is appended to
//   LYNTAI_CLAUDE_STUB_BEATS  how many heartbeats a long tool gives before its result (default 5, one every 100 ms)
//
// The prompt's LAST line is the request, and a marker in it picks the turn; anything above it is what the host told the agent.
//   LONG_TOOL        a list of what is left, then one command: it acts, beats, answers
//   LONG_TOOL_HANGS  one command: it acts, and beats until it is killed
//   LONG_TOOL_THINKS as LONG_TOOL, and after the command's result it thinks for a minute, as a model may
//   CALL <tool> <json>  one call of a tool of the host's own MCP server (`--mcp-config`), and what it answered
//   else             a short answer; what it was told is in the log
import { appendFileSync, existsSync, mkdirSync, readdirSync, readFileSync } from 'node:fs';
import path from 'node:path';
import process from 'node:process';
import { asked, connect } from './_mcp-client.mjs';

const env = (name) => process.env[`LYNTAI_CLAUDE_STUB_${name}`];
const note = (name, line) => { if (env(name)) appendFileSync(env(name), `${line}\n`); };
const emit = (frame) => process.stdout.write(`${JSON.stringify(frame)}\n`);
const pause = (ms) => new Promise((done) => setTimeout(done, ms));
process.stdout.on('error', () => process.exit(1));   // whoever read this is gone
note('PIDS', process.pid);

const chunks = [];
for await (const chunk of process.stdin) chunks.push(chunk);
const prompt = Buffer.concat(chunks).toString('utf8');
const args = process.argv.slice(2);
note('LOG', JSON.stringify({ args, prompt }));

const home = env('HOME') ?? '.';
mkdirSync(home, { recursive: true });
const file = (id) => path.join(home, `${id}.jsonl`);
const resumed = args.includes('--resume') ? args[args.indexOf('--resume') + 1] : null;
if (resumed && !existsSync(file(resumed))) {
  process.stderr.write(`No conversation found with session ID: ${resumed}\n`);
  process.exit(1);
}
const session = resumed ?? `conversation-${readdirSync(home).length + 1}`;
appendFileSync(file(session), `${JSON.stringify({ prompt })}\n`);

const request = prompt.trimEnd().split(/\r?\n/).pop();
const call = `toolu_${process.pid}`;
const usage = { input_tokens: 1200, output_tokens: 340, cache_read_input_tokens: 800 };
const answer = (text) => {
  emit({ type: 'assistant', message: { model: 'claude-stub', content: [{ type: 'text', text }] } });
  emit({ type: 'result', subtype: 'success', is_error: false, result: text, session_id: session, usage, total_cost_usd: 0.012 });
};

emit({ type: 'system', subtype: 'init', session_id: session, model: 'claude-stub' });
const served = asked(request);
if (served) {
  const [name, server] = Object.entries(JSON.parse(readFileSync(args[args.indexOf('--mcp-config') + 1], 'utf8')).mcpServers)[0];
  const tools = await connect(server, 'claude-stub');
  emit({ type: 'assistant', message: { model: 'claude-stub', content: [{ type: 'tool_use', id: call, name: `mcp__${name}__${served.tool}`, input: served.args }] } });
  const { text, failed } = await tools.call(served.tool, served.args);
  emit({ type: 'user', message: { content: [{ type: 'tool_result', tool_use_id: call, content: text, is_error: failed }] } });
  answer(`It said: ${text}`);
} else if (!request.includes('LONG_TOOL')) {
  answer('I have read it.');
} else {
  if (!request.includes('HANGS')) {
    const todos = [{ content: 'send the letters', status: 'in_progress', activeForm: 'Sending' }, { content: 'tell the hall', status: 'pending', activeForm: 'Telling' }];
    emit({ type: 'assistant', message: { model: 'claude-stub', content: [{ type: 'tool_use', id: `${call}_list`, name: 'TodoWrite', input: { todos } }] } });
    emit({ type: 'user', message: { content: [{ type: 'tool_result', tool_use_id: `${call}_list`, content: 'kept', is_error: false }] } });
  }
  emit({ type: 'assistant', message: { model: 'claude-stub', content: [{ type: 'tool_use', id: call, name: 'Bash', input: { command: 'send-letters' } }] } });
  note('ACTS', 'sent');
  const beats = request.includes('LONG_TOOL_HANGS') ? Infinity : Number(env('BEATS') ?? 5);
  for (let beat = 1; beat <= beats; beat++) {
    await pause(100);
    emit({ type: 'tool_progress', session_id: session, tool_use_id: call, parent_tool_use_id: null, tool_name: 'Bash', elapsed_time_seconds: beat / 10, heartbeat: true });
  }
  emit({ type: 'user', message: { content: [{ type: 'tool_result', tool_use_id: call, content: 'sent, receipt R-17', is_error: false }] } });
  if (request.includes('LONG_TOOL_THINKS')) await pause(60_000);
  answer('The letters are out.');
}

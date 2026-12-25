// The client half of MCP over streamable HTTP, just enough for a stand-in agent to call a tool its host serves it. Shared by
// `acp-stub.mjs` and `claude-stub.mjs`; an agent's own client does the same and more.

/** One request, as an agent's own client makes it: the answer comes back as an event stream. */
const request = async ({ url, headers }, body, session) => {
  const answer = await fetch(url, {
    method: 'POST', body: JSON.stringify({ jsonrpc: '2.0', ...body }),
    headers: { 'content-type': 'application/json', accept: 'application/json, text/event-stream', ...headers, ...(session ? { 'mcp-session-id': session } : {}) },
  });
  const data = (await answer.text()).split('\n').find((l) => l.startsWith('data:'));
  return { session: answer.headers.get('mcp-session-id'), result: data ? JSON.parse(data.slice(5)).result : undefined };
};

/** Open a session with a server and answer its tools' names and how to call one. A call answers the text the tool gave, and whether it failed. */
export const connect = async (server, clientName) => {
  const { session } = await request(server, { id: 1, method: 'initialize', params: { protocolVersion: '2025-06-18', capabilities: {}, clientInfo: { name: clientName, version: '0' } } });
  await request(server, { method: 'notifications/initialized' }, session);
  const { tools } = (await request(server, { id: 2, method: 'tools/list' }, session)).result;
  let next = 3;
  return {
    names: tools.map((t) => t.name),
    call: async (name, args) => {
      const { content, isError } = (await request(server, { id: next++, method: 'tools/call', params: { name, arguments: args } }, session)).result;
      return { text: content[0].text, failed: isError === true };
    },
  };
};

/** The tool and the arguments of a request `… CALL <tool> <json>`; null when it holds none. */
export const asked = (line) => {
  const [, tool, args] = /CALL (\S+) (\{.*\})/.exec(line) ?? [];
  return tool ? { tool, args: JSON.parse(args) } : null;
};

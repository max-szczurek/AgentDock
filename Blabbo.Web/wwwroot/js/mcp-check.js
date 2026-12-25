// First-party console check. The personal key is sent only to the local MCP endpoint.
window.blabboCheckMcp = async function (key, report) {
  'use strict';
  const name = 'MCP check ' + crypto.randomUUID().slice(0, 8);
  const version = '2025-11-25';
  let sequence = 0, step, agentId, outcome;
  function stage(value) { step = value; report(name + ' · ' + value); }
  function verify(ok) { if (!ok) throw Error('Unexpected result'); }

  async function rpc(method, params, notification = false) {
    const id = notification ? undefined : ++sequence;
    const headers = { Authorization: 'Bearer ' + key, 'Content-Type': 'application/json',
      Accept: 'application/json, text/event-stream' };
    if (method !== 'initialize') headers['MCP-Protocol-Version'] = version;
    const response = await fetch('/mcp', { method: 'POST', headers, credentials: 'omit', redirect: 'error',
      cache: 'no-store', signal: AbortSignal.timeout(60000), body: JSON.stringify({ jsonrpc: '2.0', id, method, params }) });
    if (!response.ok) throw Error('HTTP ' + response.status);
    if (notification) return;
    const raw = await response.text();
    const message = response.headers.get('content-type')?.includes('text/event-stream')
      ? raw.split(/\r?\n/).filter(line => line.startsWith('data:') && line.slice(5).trim())
        .map(line => JSON.parse(line.slice(5))).find(frame => frame.id === id)
      : JSON.parse(raw);
    verify(message?.id === id && !message.error);
    return message.result;
  }
  async function call(tool, args, status = 200) {
    const result = await rpc('tools/call', { name: tool, arguments: args });
    const value = result.structuredContent;
    if (value?.status !== status) throw Error('HTTP ' + value?.status);
    verify(Boolean(result.isError) === (status >= 400));
    return value;
  }
  async function cleanup() {
    if (!agentId) return true;
    try {
      const current = await call('get_agent', { agentId });
      await call('delete_agent', { agentId, ifMatch: current.etag, requestId: crypto.randomUUID() }, 204);
      await call('get_agent', { agentId }, 404);
      return true;
    } catch { return false; }
  }
  try {
    stage('Connecting and discovering MCP tools');
    const init = await rpc('initialize', { protocolVersion: version, capabilities: {},
      clientInfo: { name: 'blabbo-console', version: '1.0' } });
    verify(init.protocolVersion === version && init.capabilities.tools);
    await rpc('notifications/initialized', {}, true);
    const { tools } = await rpc('tools/list', {});
    verify(['list_agents', 'create_agent', 'get_agent', 'update_draft', 'publish_agent', 'delete_agent']
      .every(n => tools.some(tool => tool.name === n)));

    stage('Creating and listing a disabled agent');
    const args = { body: { name, appearance: { title: 'Original' } }, requestId: crypto.randomUUID() };
    const create = () => call('create_agent', args, 201);
    const created = await create().catch(create);
    agentId = created.data.id;
    let found = false;
    for (let page = 1; !found; page++) {
      const list = await call('list_agents', { page, size: 100 });
      found = list.data.items.some(a => a.id === agentId && a.name === name && !a.enabled);
      if (page * 100 >= list.data.total) break;
    }
    verify(found);
    stage('Publishing the initial settings');
    const initial = await call('publish_agent', { agentId, ifMatch: created.etag, requestId: crypto.randomUUID() });
    stage('Saving a draft and checking the published title stays unchanged');
    const edit = { agentId, ifMatch: initial.etag, requestId: crypto.randomUUID(), body: { appearance: { title: 'Revised' } } };
    const draft = await call('update_draft', edit);
    const replay = await call('update_draft', edit);
    verify(replay.replayed && replay.etag === draft.etag);
    const read = await call('get_agent', { agentId });
    verify(!read.data.enabled && read.data.published.appearance.title === 'Original' && read.data.draft.appearance.title === 'Revised');
    stage('Rejecting a stale publish and publishing the current draft');
    await call('publish_agent', { agentId, ifMatch: initial.etag, requestId: crypto.randomUUID() }, 412);
    await call('publish_agent', { agentId, ifMatch: read.etag, requestId: crypto.randomUUID() });
    const final = await call('get_agent', { agentId });
    verify(!final.data.enabled && !final.data.draft && final.data.published.appearance.title === 'Revised');
    outcome = 'MCP listed the agent. Draft stayed private. Retry and stale revision checks passed. Published title verified.';
  } catch (error) {
    outcome = 'Check stopped at “' + step + '”' + (/^HTTP \d+$/.test(error.message) ? ' (' + error.message + ')' : '') + '.';
  } finally {
    report(outcome + ' Cleaning up ' + name + '…');
    report(outcome + (await cleanup() ? ' Cleanup complete.' : ' Check Agents for ' + name + '.'));
  }
};

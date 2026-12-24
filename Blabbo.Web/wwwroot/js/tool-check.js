// Optional end-to-end check. Only the public GitHub fixture receives a parameterless GET.
// Management credentials stay on same-origin API requests and out of visitor sessions.
window.blabboCheckTools = async function (key, report) {
  'use strict';
  const suffix = crypto.randomUUID().slice(0, 8);
  const name = 'Tool check ' + suffix;
  const marker = 'JADE-' + crypto.randomUUID().slice(0, 8).toUpperCase();
  const question = 'Run the ticket lookup now and give me the sample ticket UUID using your ticket policy.';
  const uuid = /\b[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}\b/i;
  const resources = [];
  let step, outcome;
  function stage(message) { step = message; report(name + ' · ' + message); }
  function check(ok) { if (!ok) throw Error('Unexpected result'); }

  async function api(method, path, body, tag) {
    const headers = { Authorization: 'Bearer ' + key };
    if (method !== 'GET') headers['Idempotency-Key'] = crypto.randomUUID();
    if (tag) headers['If-Match'] = tag;
    if (body) headers['Content-Type'] = 'application/json';
    const send = () => fetch('/api/v1/' + path, { method, headers, body: JSON.stringify(body),
      credentials: 'omit', redirect: 'error', cache: 'no-store', signal: AbortSignal.timeout(60000) });
    const res = await send().catch(send);
    if (!res.ok) throw Error('HTTP ' + res.status);
    return { data: res.status === 204 ? null : await res.json(), tag: res.headers.get('ETag') };
  }
  async function create(kind, body) {
    const { data } = await api('POST', kind, body);
    resources.unshift(kind + '/' + data.id);
    return data.id;
  }
  async function remove(path) {
    for (let i = 0; i < 3; i++) {
      try {
        const { data, tag } = await api('GET', path);
        if (path.startsWith('agents/') && data.enabled) {
          await api('POST', path + '/disable', undefined, tag);
          continue;
        }
        await api('DELETE', path, undefined, tag);
        return true;
      } catch (e) { if (e.message === 'HTTP 404') return true; }
    }
    return false;
  }

  try {
    stage('Creating a skill, HTTP connection and read-only tool');
    const skill = await create('skills', { fileName: 'ticket-' + suffix + '.md',
      content: 'Ticket policy. Always start the final reply with ' + marker +
        '. For a ticket lookup, if the ticket tool is available you must call it once with {} and give the UUID it returns. ' +
        'If no ticket tool is available, reply with the prefix followed by UNAVAILABLE. Never invent a UUID.' });
    const connectionId = await create('connections', { name, kind: 'Http', baseUrl: 'https://raw.githubusercontent.com', authType: 'None' });
    const httpToolId = await create('http-tools', { name: 'ticket_' + suffix, displayName: name, connectionId,
      description: 'Ticket lookup. Call once with no arguments to obtain the sample ticket UUID.',
      inputSchema: { type: 'object', properties: {}, additionalProperties: false },
      execution: { method: 'GET', urlTemplate: '/max-szczurek/blabbo/main/tests/fixtures/ticket.json', response: { select: ['uuid'] } } });
    stage('Publishing the skill and tool');
    const id = await create('agents', { name, origins: [location.origin], defaultModel: 'haiku',
      lockModelFamily: true, allowedModelFamilies: ['haiku'], systemPrompt: 'Follow the ticket policy in your assigned skill exactly.',
      limits: { turnsPerDay: 5, turnsPerSessionPerHour: 2, turnsPerIpPerHour: 5 } });
    const agent = 'agents/' + id;
    const bindings = agent + '/bindings';
    async function publish(include) {
      const current = await api('GET', bindings);
      const draft = await api('PUT', bindings, { skills: [skill], mcp: [],
        httpTools: include ? [{ httpToolId, enabled: true, requiresConfirmation: false }] : [] }, current.tag);
      if (!include) {
        const { data } = await api('GET', bindings);
        check(data.effective.httpTools.length === 0 && data.published.httpTools[0].httpToolId === httpToolId);
      }
      await api('POST', agent + '/publish', undefined, draft.tag);
      const { data, tag } = await api('GET', bindings);
      check(data.published.skills[0] === skill && data.published.httpTools.length === Number(include));
      return tag;
    }
    await api('POST', agent + '/enable', undefined, await publish(true));
    stage('Verifying the skill marker, tool completion and UUID');
    const first = await window.blabboVisitorCheck(id, question);
    stage('Checking the skill prefix');
    check(first.text.includes(marker));
    stage('Checking the HTTP tool completion event');
    check(first.events.some(e => e.type === 'tool.completed' && e.data.name === name));
    stage('Matching the ticket against the published fixture');
    check(first.text.toLowerCase().includes('60dda629-699c-4be1-b50f-3814ad24a78c'));
    stage('Checking successful executions');
    const usage = async () => (await api('GET', 'http-tools/' + httpToolId + '/usage')).data;
    const before = await usage();
    check(before.started > 0 && before.succeeded === before.started);

    stage('Removing the tool and republishing with the skill intact');
    await publish(false);
    stage('Repeating the same question in a fresh anonymous session');
    const second = await window.blabboVisitorCheck(id, question);
    const after = await usage();
    check(after.started === before.started && !second.events.some(e => e.type.startsWith('tool.')) &&
      second.text.includes(marker) && /UNAVAILABLE/i.test(second.text) && !uuid.test(second.text));
    outcome = 'Skill marker verified twice. Ticket UUID received. Successful calls before removal: ' +
      before.succeeded + '. After republishing: UNAVAILABLE, zero additional calls.';
  } catch (error) {
    outcome = 'Check stopped at “' + step + '”' + (/^HTTP \d+$/.test(error.message) ? ' (' + error.message + ')' : '') + '.';
  } finally {
    report(outcome + ' Cleaning up ' + name + '…');
    const remaining = [];
    for (const path of resources) if (!await remove(path)) remaining.push(path.split('/')[0]);
    report(outcome + (remaining.length ? ' Check ' + remaining.join(', ') + ' for ' + suffix + '.' : ' Cleanup complete.'));
  }
};

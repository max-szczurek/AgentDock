// Explicit, same-origin console check. Neither credential is logged, displayed or persisted by this test.
window.blabboCheckHosted = async function (key, report) {
  'use strict';
  const name = 'Hosted check ' + crypto.randomUUID().slice(0, 8);
  const marker = 'TULIP-' + crypto.randomUUID().slice(0, 8).toUpperCase();
  const user = crypto.randomUUID(), workspace = crypto.randomUUID();
  let step, result, agent, integration, definition;
  function stage(message) { step = message; report(name + ' · ' + message); }
  function check(value) { if (!value) throw Error('Verification failed'); }

  async function api(method, path, body, tag, nonce = crypto.randomUUID()) {
    const headers = { Authorization: 'Bearer ' + key };
    if (method !== 'GET') headers['Idempotency-Key'] = nonce;
    if (tag) headers['If-Match'] = tag;
    if (body) headers['Content-Type'] = 'application/json';
    const send = () => fetch('/api/v1/' + path, { method, headers, body: JSON.stringify(body),
      credentials: 'omit', redirect: 'error', cache: 'no-store', signal: AbortSignal.timeout(60000) });
    const response = await send().catch(send);
    if (!response.ok) throw Error('HTTP ' + response.status);
    return { data: response.status === 204 ? null : await response.json(), tag: response.headers.get('ETag') };
  }

  async function write(method, path, suffix = '', body) {
    return api(method, path + suffix, body, (await api('GET', path)).tag);
  }
  async function remove(path) {
    if (!path) return true;
    for (let i = 0; i < 4; i++) {
      try {
        const { data, tag } = await api('GET', path);
        if (data.enabled) {
          if (path === agent) await api('POST', path + '/disable', undefined, tag);
          else await api('PUT', path, { ...definition, enabled: false }, tag);
          continue;
        }
        if (path === integration) {
          for (const item of data.keys.filter(k => !k.revokedUtc))
            await write('DELETE', path, '/keys/' + item.id);
        }
        await write('DELETE', path);
      } catch (err) { if (err.message === 'HTTP 404') return true; }
    }
    return false;
  }

  try {
    stage('Publishing a temporary Haiku agent');
    const created = await api('POST', 'agents', { name, origins: [location.origin], defaultModel: 'haiku',
      lockModelFamily: true, allowedModelFamilies: ['haiku'], systemPrompt: 'Reply with exactly ' + marker,
      limits: { turnsPerDay: 5, turnsPerSessionPerHour: 2, turnsPerIpPerHour: 5 } });
    agent = 'agents/' + created.data.id;
    await write('POST', agent, '/publish');
    await write('POST', agent, '/enable');

    stage('Creating the hosted integration');
    definition = { name, agentId: created.data.id, historyMode: 'Host', enabled: true };
    const hosted = await api('POST', 'hosted-integrations', definition);
    integration = 'hosted-integrations/' + hosted.data.id;
    const runtime = '/api/hosted-integrations/v1/' + hosted.data.id;
    function call(secret, turn = false) {
      const headers = { Authorization: 'Bearer ' + secret, 'X-Blabbo-User': user, 'X-Blabbo-Workspace': workspace };
      if (turn) headers['Content-Type'] = 'application/json';
      return fetch(runtime + (turn ? '/turns' : '/attachment-policy'), { method: turn ? 'POST' : 'GET',
        headers, credentials: 'omit', redirect: 'error', cache: 'no-store', signal: AbortSignal.timeout(90000),
        body: turn ? JSON.stringify({ messages: [{ role: 'user', text: 'Return the verification marker.' }], readOnly: true }) : undefined });
    }

    stage('Issuing a key and checking one-time disclosure');
    const nonce = crypto.randomUUID();
    const current = await api('GET', integration);
    const issue = () => api('POST', integration + '/keys', { name: 'Primary' }, current.tag, nonce);
    const first = (await issue()).data;
    check(first.secret && first.id);
    const replay = (await issue()).data;
    check(replay.id === first.id && replay.secretUnavailable && !('secret' in replay));
    const listed = (await api('GET', integration + '/keys')).data;
    check(listed.length === 1 && !JSON.stringify(listed).includes(first.secret));

    stage('Checking a live hosted reply');
    const response = await call(first.secret, true);
    if (!response.ok) throw Error('HTTP ' + response.status);
    const events = (await response.text()).split(/\r?\n/).filter(line => line.startsWith('data: '))
      .map(line => JSON.parse(line.slice(6)));
    check(events.some(e => e.type === 'done') && !events.some(e => e.type === 'error') &&
      events.filter(e => e.type === 'delta').map(e => e.text).join('').includes(marker));

    stage('Rotating the key and checking rejection while the integration stays enabled');
    const replacement = (await write('POST', integration, '/keys', { name: 'Replacement' })).data;
    check((await call(first.secret)).status === 200);
    await write('DELETE', integration, '/keys/' + first.id);
    check((await call(first.secret, true)).status === 401 && (await call(first.secret)).status === 401);
    check((await call(replacement.secret)).status === 200);
    await write('DELETE', integration, '/keys/' + replacement.id);
    check((await call(replacement.secret)).status === 401);
    result = 'Hosted reply verified. Secret shown once. Revoked key returned 401. Replacement returned 200, then 401 after revocation.';
  } catch (err) {
    result = 'Check stopped at “' + step + '”' + (/^HTTP \d+$/.test(err.message) ? ' (' + err.message + ')' : '') + '.';
  } finally {
    report(result + ' Cleaning up ' + name + '…');
    const removed = await remove(integration);
    const deleted = await remove(agent);
    report(result + (removed && deleted ? ' Cleanup complete.' : ' Check Hosted integrations and Agents for ' + name + '.'));
  }
};

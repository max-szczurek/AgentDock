(() => {
  'use strict';
  const byId = id => document.getElementById(id);
  const confirmRevoke = () => confirm('Revoke this key immediately? Applications using it will lose access.');
  document.querySelectorAll('.revoke-key').forEach(form => form.addEventListener('submit', e => {
    if (!confirmRevoke()) e.preventDefault();
  }));
  const form = byId('issue-key');
  if (!form) return;
  const dialog = byId('issued-key');
  const field = byId('issued-value');
  const status = byId('key-result');
  const create = form.querySelector('button');
  const error = byId('issue-error');
  let id;
  function erase() {
    field.value = '';
    field.type = 'password';
    id = null;
  }
  window.addEventListener('pagehide', erase);
  window.addEventListener('pageshow', event => { if (event.persisted) location.reload(); });
  dialog.addEventListener('close', () => { erase(); location.replace(location.pathname); });
  byId('done-key').onclick = () => dialog.close();
  create.disabled = false;
  form.addEventListener('submit', async event => {
    event.preventDefault();
    if (create.disabled) return;
    create.disabled = true;
    error.textContent = '';
    try {
      const response = await fetch(form.action, {
        method: 'POST', body: new FormData(form), headers: { 'X-Blabbo-Key': 'create' },
        cache: 'no-store', redirect: 'error'
      });
      if (!response.ok) {
        error.textContent = response.status === 403 ? 'Sign in again to create a key.'
          : response.status === 429 ? 'Too many keys created. Try again in 10 minutes.'
          : 'Check the name and expiration and try again.';
        create.disabled = false;
        return;
      }
      const result = await response.json();
      id = result.id;
      field.value = result.secret;
      dialog.showModal();
    } catch {
      erase();
      error.textContent = 'Reload and check your keys before trying again. Revoke any key you could not save.';
    }
  });
  byId('copy-key').onclick = async () => {
    try {
      await navigator.clipboard.writeText(field.value);
      status.textContent = 'Copied. Save it in a secret manager.';
    } catch { status.textContent = 'Show the key and copy it manually.'; }
  };
  async function check() {
    const response = await fetch('/api/v1/auth/check', {
      cache: 'no-store', redirect: 'error', credentials: 'omit',
      headers: { Authorization: 'Bearer ' + field.value }
    });
    return response.status;
  }
  const test = byId('check-key');
  const revoke = byId('undo-key');
  const publish = byId('run-publish');
  const done = byId('done-key');
  dialog.addEventListener('cancel', e => { if (done.disabled) e.preventDefault(); });
  const mcp = byId('run-mcp');
  const hosted = byId('run-hosted');
  const tools = byId('run-tools');
  const knowledge = byId('run-knowledge');
  function busy(value, keepOpen = false) {
    test.disabled = revoke.disabled = publish.disabled = tools.disabled = hosted.disabled = mcp.disabled = value;
    if (knowledge) knowledge.disabled = value;
    done.disabled = keepOpen;
  }
  function wireCheck(button, run) {
    if (!button) return;
    button.onclick = async () => {
      busy(true, true);
      try {
        await run(field.value, message => { status.textContent = message; });
      } finally { busy(false); }
    };
  }
  wireCheck(mcp, window.blabboCheckMcp);
  wireCheck(hosted, window.blabboCheckHosted);
  wireCheck(tools, window.blabboCheckTools);
  wireCheck(knowledge, window.blabboCheckKnowledge);
  publish.onclick = async () => {
    busy(true, true);
    const name = 'API verification ' + crypto.randomUUID().slice(0, 8);
    let path, tag, step = 'create agent';
    async function call(method, url, data, revision, expected) {
      const headers = { Authorization: 'Bearer ' + field.value };
      if (method !== 'GET') headers['Idempotency-Key'] = crypto.randomUUID();
      if (revision) headers['If-Match'] = revision;
      if (data) headers['Content-Type'] = 'application/json';
      const opts = { method, headers, body: JSON.stringify(data), cache: 'no-store', credentials: 'omit', redirect: 'error' };
      // The same request ID makes one transport retry safe even if the first response was lost.
      const send = () => fetch(url, opts);
      const response = await send().catch(send);
      if (response.status !== expected) throw Error();
      if (expected === 412 || expected === 204) return;
      tag = response.headers.get('ETag');
      return response.json();
    }
    try {
      status.textContent = 'Creating a disabled test agent…';
      const created = await call('POST', '/api/v1/agents', { name, appearance: { title: 'Original' } }, null, 201);
      path = '/api/v1/agents/' + encodeURIComponent(created.id);
      step = 'publish original';
      await call('POST', path + '/publish', undefined, tag, 200);
      const original = tag;
      status.textContent = 'Checking that the draft stays private…';
      step = 'save draft';
      await call('PATCH', path + '/draft', { appearance: { title: 'Revised' } }, tag, 200);
      step = 'verify draft isolation';
      const draft = await call('GET', path, undefined, null, 200);
      if (draft.enabled || draft.published.appearance.title !== 'Original' || draft.draft.appearance.title !== 'Revised') throw Error();
      step = 'reject stale revision';
      await call('POST', path + '/publish', undefined, original, 412);
      status.textContent = 'Publishing and checking the saved title…';
      step = 'publish draft';
      await call('POST', path + '/publish', undefined, tag, 200);
      step = 'verify publication';
      const saved = await call('GET', path, undefined, null, 200);
      if (saved.enabled || saved.draft || saved.published.appearance.title !== 'Revised') throw Error();
      status.textContent = 'Draft stayed private. Stale publish rejected. Published title verified.';
    } catch {
      status.textContent = 'Test failed at “' + step + '”.';
    } finally {
      try {
        if (path && tag) {
          await call('DELETE', path, undefined, tag, 204);
          const check = await fetch(path, { headers: { Authorization: 'Bearer ' + field.value },
            credentials: 'omit', cache: 'no-store', redirect: 'error' });
          if (check.status !== 404) throw Error();
          status.textContent += ' Test agent removed.';
        } else throw Error();
      } catch { status.textContent += ' Check Agents for “' + name + '” and remove it if present.'; }
      busy(false);
    }
  };
  test.onclick = async () => {
    busy(true);
    try { status.textContent = await check() === 204 ? 'Key accepted by the management API.' : 'Key check failed.'; }
    catch { status.textContent = 'Could not reach the management API.'; }
    finally { busy(false); }
  };
  revoke.onclick = async () => {
    if (!confirmRevoke()) return;
    busy(true);
    const body = new FormData(form);
    body.set('id', id);
    try {
      const response = await fetch('?handler=Revoke', {
        method: 'POST', body, headers: { 'X-Blabbo-Key': 'revoke' }, redirect: 'error'
      });
      if (response.status !== 204) throw Error();
      status.textContent = 'Key revoked.';
      if (await check() === 401) status.textContent = 'Key revoked. The management API rejected it.';
    } catch { status.textContent = 'Check the key list to confirm revocation.'; }
    finally {
      erase();
      field.hidden = byId('copy-key').hidden = test.hidden = revoke.hidden = true;
      byId('mcp-check').hidden = true;
      byId('hosted-check').hidden = true;
      byId('tool-check').hidden = true;
      byId('publish-check').hidden = true;
      if (knowledge) byId('knowledge-check').hidden = true;
      dialog.querySelector('.password-heading').hidden = true;
    }
  };
})();

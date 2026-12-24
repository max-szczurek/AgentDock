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
  test.onclick = async () => {
    test.disabled = revoke.disabled = true;
    try { status.textContent = await check() === 204 ? 'Key accepted by the management API.' : 'Key check failed.'; }
    catch { status.textContent = 'Could not reach the management API.'; }
    finally { test.disabled = revoke.disabled = false; }
  };
  revoke.onclick = async () => {
    if (!confirmRevoke()) return;
    test.disabled = revoke.disabled = true;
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
      dialog.querySelector('.password-heading').hidden = true;
    }
  };
})();

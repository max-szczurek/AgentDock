// A visitor uses only a fresh public widget session, without a console cookie or management header.
window.blabboVisitorCheck = async function (id, text, privateCode) {
  'use strict';
  function ensure(ok) { if (!ok) throw Error('Unexpected result'); }
  async function post(path, data, token) {
    const headers = { 'Content-Type': 'application/json' };
    if (token) headers.Authorization = 'Bearer ' + token;
    const response = await fetch('/api/widget/v1/' + path, { method: 'POST', headers,
      body: JSON.stringify(data), credentials: 'omit', redirect: 'error', signal: AbortSignal.timeout(90000) });
    if (!response.ok) throw Error('HTTP ' + response.status);
    return response;
  }
  const session = await (await post('agents/' + id + '/sessions', { hostOrigin: location.origin })).json();
  const conversation = await (await post('conversations', {}, session.token)).json();
  const response = await post('conversations/' + conversation.id + '/turns', { text }, session.token);
  const stream = await response.text();
  if (privateCode) ensure(!stream.toUpperCase().includes(privateCode));
  const events = [...stream.matchAll(/^event: ([^\r\n]+)\r?\ndata: (.+)$/gm)]
    .map(m => ({ type: m[1], data: JSON.parse(m[2]) }));
  ensure(events.some(e => e.type === 'message.completed' && !e.data.incomplete));
  return {
    events,
    text: events.filter(e => e.type === 'text.delta').map(e => e.data.text).join(''),
    citations: events.filter(e => e.type === 'citation').map(e => e.data)
  };
};

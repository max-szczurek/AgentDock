(function () {
  var host = document.getElementById('preview-host');
  var form = document.getElementById('preview-form');
  if (!host || !form) return;
  var toggle = document.getElementById('toggle-preview');
  var panel = document.getElementById('editor-preview');
  var restart = document.getElementById('restart-preview');
  var starting = false;
  var ready = false;

  async function start() {
    if (starting) return;
    starting = true;
    if (restart) restart.disabled = true;
    var status = document.createElement('p');
    status.className = 'muted';
    status.setAttribute('role', 'status');
    status.textContent = 'Starting preview…';
    host.replaceChildren(status);
    try {
      var response = await fetch(form.action, {
        method: 'POST', body: new FormData(form), credentials: 'same-origin'
      });
      if (!response.ok) throw new Error('Preview session failed');
      var data = await response.json();
      var frame = document.createElement('iframe');
      frame.title = 'Preview chat';
      frame.src = '/embed/' + encodeURIComponent(data.agentId || host.dataset.agentId) + '?preview=true#pt=' + encodeURIComponent(data.token);
      host.replaceChildren(frame);
      ready = true;
    } catch {
      ready = false;
      status.textContent = 'Could not start a preview session.';
      var retry = document.createElement('button');
      retry.type = 'button';
      retry.className = 'link';
      retry.textContent = 'Try again';
      retry.addEventListener('click', start);
      host.append(retry);
    } finally {
      starting = false;
      if (restart) restart.disabled = false;
    }
  }

  function show(open) {
    panel.hidden = !open;
    toggle.textContent = open ? 'Hide preview' : 'Show preview';
    toggle.setAttribute('aria-expanded', String(open));
    document.getElementById('editor-layout').classList.toggle('with-preview', open);
    document.getElementById('preview-on-save').value = open ? 'open' : '';
    if (open && !ready) start();
  }

  if (!toggle) {
    start();
    return;
  }
  toggle.addEventListener('click', function () { show(panel.hidden); });
  restart.addEventListener('click', start);
  if (new URLSearchParams(location.search).get('preview') === 'open') show(true);
})();

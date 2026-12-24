(function () {
  document.addEventListener('submit', function (event) {
    var prompt = event.target.dataset.confirm;
    if (prompt && !window.confirm(prompt)) event.preventDefault();
  });

  document.addEventListener('click', function (event) {
    document.querySelectorAll('.action-menu[open]').forEach(function (menu) {
      if (!menu.contains(event.target)) menu.open = false;
    });
  });

  document.addEventListener('keydown', function (event) {
    if (event.key !== 'Escape') return;
    var menu = event.target.closest('.action-menu[open]');
    if (!menu) return;
    menu.open = false;
    menu.querySelector('summary').focus();
  });

  document.querySelectorAll('[data-toggle-password]').forEach(function (button) {
    var input = document.getElementById(button.getAttribute('aria-controls'));
    function setVisible(visible) {
      input.type = visible ? 'text' : 'password';
      button.textContent = (visible ? 'Hide ' : 'Show ') + button.dataset.togglePassword;
    }
    button.addEventListener('click', function () {
      setVisible(input.type === 'password');
    });
    window.addEventListener('pagehide', function () { setVisible(false); });
    button.hidden = false;
  });

  document.querySelectorAll('[data-copy]').forEach(function (button) {
    button.addEventListener('click', async function () {
      var snippet = document.getElementById(button.dataset.copy);
      var label = button.textContent;
      try {
        await navigator.clipboard.writeText(snippet.textContent);
        button.textContent = 'Copied';
      } catch {
        var range = document.createRange();
        range.selectNodeContents(snippet);
        window.getSelection().removeAllRanges();
        window.getSelection().addRange(range);
        button.textContent = 'Text selected';
      }
      window.setTimeout(function () { button.textContent = label; }, 1800);
    });
  });

  var navToggle = document.querySelector('.sidebar-toggle');
  if (navToggle) {
    var sidebar = navToggle.closest('.sidebar');
    sidebar.classList.add('sidebar-responsive');
    navToggle.addEventListener('click', function () {
      var open = sidebar.classList.toggle('sidebar-open');
      navToggle.setAttribute('aria-expanded', String(open));
    });
  }

  var settings = document.getElementById('agent-settings');
  if (!settings) return;
  var dirty = false;
  var state = document.getElementById('draft-state');
  var source = document.getElementById('preview-source');
  function markDirty() {
    dirty = true;
    state.textContent = 'Unsaved changes';
    if (source) source.textContent = 'Save the draft to test your latest changes.';
    document.querySelectorAll('[data-saved-only] button').forEach(function (button) {
      button.disabled = true;
    });
  }
  function protectEdits(event) {
    if (!dirty) return;
    event.preventDefault();
  }
  settings.addEventListener('input', markDirty);
  settings.addEventListener('change', markDirty);
  window.addEventListener('beforeunload', protectEdits);
  settings.addEventListener('submit', function () { dirty = false; });

  document.querySelector('[data-review-knowledge]')?.addEventListener('click', function () {
    document.getElementById('publish-box').open = true;
  });

  var sections = document.querySelectorAll('.editor-nav a[href^="#"]');
  if (!sections.length) return;
  var advanced = document.querySelector('.quick-advanced');
  var supplemental = {
    skills: ['skills-form', 'assembled'],
    'web-search': ['search-test-form']
  };
  function selectSection(id) {
    sections.forEach(function (link) {
      var target = link.hash.slice(1);
      var selected = target === id;
      var field = document.getElementById(target);
      if (selected) link.setAttribute('aria-current', 'location');
      else link.removeAttribute('aria-current');
      (supplemental[target] || []).forEach(function (name) {
        var block = document.getElementById(name);
        if (block) block.hidden = !selected;
      });
      if (field) field.hidden = !selected;
    });
    var active = document.getElementById(id);
    var insideAdvanced = advanced.contains(active);
    advanced.hidden = !insideAdvanced;
    if (insideAdvanced) advanced.open = true;
    document.getElementById('section-on-save').value = id;
    var publishSection = document.getElementById('section-on-publish');
    if (publishSection) publishSection.value = id;
  }

  sections.forEach(function (link) {
    link.addEventListener('click', function (event) {
      event.preventDefault();
      var id = link.hash.slice(1);
      selectSection(id);
      window.history.replaceState(null, '', '#' + id);
    });
  });
  var anchor = document.getElementById(location.hash.slice(1));
  var initial = anchor?.closest('#knowledge') ? 'knowledge' : location.hash.slice(1);
  if (!Array.from(sections).some(function (link) { return link.hash === '#' + initial; }))
    initial = new URLSearchParams(location.search).get('section');
  var known = Array.from(sections).some(function (link) { return link.hash === '#' + initial; });
  if (!document.getElementById('errors')) selectSection(known ? initial : 'instructions');
})();

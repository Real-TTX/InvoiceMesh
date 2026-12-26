// Behaviour of the pages for exports, planned exports, intake and links.
//   form[data-live-preview="url"]  every change of the form is posted there; the answer is the same page, and its parts marked data-live-part replace those shown
//   [data-live-part="names"]       replaced only when one of these fields changed (without names: always)
//   [data-live-after]              on the button that downloads the file: the parts are asked for again afterwards (the choice "new" is a different one then)
//   [data-check-all|none="#list"]  ticks all or none of a list
//   [data-open-rows]               a click on a row of the table opens it, like its first link
//   form[data-in-place]            is sent without leaving the page: the answer brings the result of a check ([data-check-result]) and what is wrong with the fields, and everything that
//                                  was typed stays, the passwords too. Only when the form is stored the next page opens.
//   [data-mail-settings="url"]     on a form: the server of a mailbox is found by the address that is entered in the field Input.Address
(function () {
  'use strict';
  var $ = function (sel, scope) { return (scope || document).querySelector(sel); };
  var $$ = function (sel, scope) { return Array.prototype.slice.call((scope || document).querySelectorAll(sel)); };

  // ---- a form whose result is shown while it is filled in
  $$('form[data-live-preview]').forEach(function (form) {
    var timer = null, asked = 0, changed = {};

    function refresh() {
      var number = ++asked, names = Object.keys(changed);
      changed = {};
      var parts = $$('[data-live-part]').filter(function (p) {
        var only = (p.getAttribute('data-live-part') || '').split(' ').filter(Boolean);
        return !only.length || only.some(function (n) { return names.indexOf(n) >= 0; });
      });
      parts.forEach(function (p) { p.setAttribute('aria-busy', 'true'); });
      fetch(form.getAttribute('data-live-preview'), { method: 'POST', body: new FormData(form), credentials: 'same-origin', headers: { 'X-Requested-With': 'fetch' } }).then(function (r) {
        if (!r.ok || r.redirected) { throw new Error(String(r.status)); }
        return r.text();
      }).then(function (html) {
        if (number !== asked) { return; }
        var next = new DOMParser().parseFromString(html, 'text/html');
        parts.forEach(function (p) {
          var fresh = p.isConnected && next.getElementById(p.id);
          if (!fresh) { return; }
          var sheet = $('.im-sheet', p), left = sheet ? sheet.scrollLeft : 0, inside = p.contains(document.activeElement) ? document.activeElement.id : null;
          fresh = document.importNode(fresh, true);
          p.replaceWith(fresh);
          if (window.MatUi && MatUi.refresh) { MatUi.refresh(fresh); }
          if ($('.im-sheet', fresh)) { $('.im-sheet', fresh).scrollLeft = left; }
          if (inside && document.getElementById(inside)) { document.getElementById(inside).focus({ preventScroll: true }); }
        });
      }).catch(function () {
        parts.forEach(function (p) { p.removeAttribute('aria-busy'); });
        if (number === asked && window.MatUi) { MatUi.toast('Die Vorschau ließ sich nicht laden. Prüfe die Verbindung.', { tone: 'danger' }); }
      });
    }

    function later(name, wait) {
      if (name) { changed[name] = true; }
      clearTimeout(timer);
      timer = setTimeout(refresh, wait);
    }

    form.addEventListener('change', function (e) { if (e.target.name) { later(e.target.name, 120); } });
    form.addEventListener('input', function (e) { if (e.target.name && e.target.matches('input[type="text"], input:not([type]), textarea')) { later(e.target.name, 500); } });
    form.addEventListener('mat:reorder', function () { later('order', 120); });
    form.addEventListener('live:refresh', function () { later(null, 0); });
    form.addEventListener('submit', function (e) { if (e.submitter && e.submitter.hasAttribute('data-live-after')) { changed.profile = true; later('scope', 1500); } });
  });

  document.addEventListener('click', function (e) {
    var button = e.target.closest && e.target.closest('[data-check-all], [data-check-none]');
    if (!button) { return; }
    var on = button.hasAttribute('data-check-all'), list = $(button.getAttribute(on ? 'data-check-all' : 'data-check-none'));
    if (!list) { return; }
    $$('input[type="checkbox"]', list).forEach(function (c) { c.checked = on; });
    list.dispatchEvent(new CustomEvent('mat:reorder', { bubbles: true, detail: {} }));
  });

  // ---- a click on a row opens it
  document.addEventListener('click', function (e) {
    var row = e.target.closest && e.target.closest('[data-open-rows] tbody tr');
    if (!row || e.defaultPrevented || e.button !== 0 || e.target.closest('a, button, input, label, .mat-table__actions') || String(window.getSelection()).length) { return; }
    var link = $('a[href]', row);
    if (link) { if (e.ctrlKey || e.metaKey) { window.open(link.href, '_blank'); } else { link.click(); } }
  });

  // ---- a form that stays until it is stored
  $$('form[data-in-place]').forEach(function (form) {
    var running = false;

    function result() { return $('[data-check-result]', form); }

    // The parts the server has something to say about; the fields themselves are never drawn again.
    function take(answer) {
      ['[data-validation-summary]', '[data-check-result]'].forEach(function (part) {
        var old = $(part, form), fresh = $('form[data-in-place] ' + part, answer);
        if (old && fresh) { old.replaceWith(document.importNode(fresh, true)); }
      });
      $$('.mat-error[id]', form).forEach(function (line) {
        var fresh = answer.getElementById(line.id), field = line.closest('.mat-field'), input = document.getElementById(line.id.replace(/-error$/, ''));
        var text = fresh ? fresh.textContent.trim() : '';
        line.textContent = text;
        if (field) { field.classList.toggle('is-invalid', !!text); }
        if (input) { input.setAttribute('aria-invalid', text ? 'true' : 'false'); }
      });
      var folded = $$('form[data-in-place] details', answer);
      $$('details', form).forEach(function (d, i) { if (folded[i] && folded[i].open) { d.open = true; } });
      // Enter in a field saves with the check: the button that saves anyway only answers to a click.
      var anyway = $('[data-check-result] button[name="force"]', form), wrong = $$('.mat-field.is-invalid input:not([type="hidden"]), .mat-field.is-invalid select, .mat-field.is-invalid textarea', form)[0];
      if (anyway) { anyway.type = 'button'; }
      if (wrong) { wrong.focus(); } else if (result() && !result().hidden) { (result().nextElementSibling || result()).scrollIntoView({ block: 'nearest' }); }
    }

    function send(button) {
      if (running) { return; }
      running = true;
      var data = new FormData(form);
      if (button && button.name) { data.set(button.name, button.value); }
      if (button) { button.classList.add('is-loading'); }
      form.setAttribute('aria-busy', 'true');
      if (result()) { result().hidden = true; }
      var stay = function () { running = false; form.removeAttribute('aria-busy'); if (button) { button.classList.remove('is-loading'); } };
      fetch(button && button.hasAttribute('formaction') ? button.formAction : form.action, { method: 'POST', body: data, credentials: 'same-origin', headers: { 'X-Requested-With': 'fetch', 'X-In-Place': '1' } }).then(function (r) {
        var next = r.headers.get('X-Go-To');
        if (next) { location.assign(next); return null; }
        // Signed out, or gone: the page itself says it best.
        if (r.redirected || r.status === 404) { location.reload(); return null; }
        if (!r.ok) { throw new Error(String(r.status)); }
        return r.text();
      }).then(function (html) {
        if (html === null) { return; }
        stay();
        take(new DOMParser().parseFromString(html, 'text/html'));
      }).catch(function () { stay(); if (window.MatUi) { MatUi.toast('Das hat nicht geklappt. Versuche es noch einmal.', { tone: 'danger' }); } });
    }

    form.addEventListener('submit', function (e) {
      // Deleting asks first and leads away in any case.
      if (e.defaultPrevented || (e.submitter && e.submitter.hasAttribute('data-confirm'))) { return; }
      e.preventDefault();
      send(e.submitter);
    });
    form.addEventListener('click', function (e) { var b = e.target.closest && e.target.closest('button[name="force"][type="button"]'); if (b) { send(b); } });
    // What was found out holds for what was in the form then.
    form.addEventListener('input', function () { if (!running && result()) { result().hidden = true; } });
    window.addEventListener('pageshow', function (e) { if (e.persisted) { running = false; $$('.is-loading', form).forEach(function (b) { b.classList.remove('is-loading'); }); } });
  });

  // ---- the server of a mailbox, by its address
  $$('form[data-mail-settings]').forEach(function (form) {
    var address = $('[name="Input.Address"]', form), last = address ? address.value.trim() : '';
    if (!address) { return; }
    address.addEventListener('change', function () {
      var value = address.value.trim();
      if (value === last || value.indexOf('@') < 1) { return; }
      last = value;
      var note = $('[data-mail-note]', form), host = $('[name="Input.Host"]', form);
      if (note) { note.hidden = false; note.textContent = 'Der Server wird gesucht …'; }
      fetch(form.getAttribute('data-mail-settings') + '&address=' + encodeURIComponent(value), { credentials: 'same-origin' }).then(function (r) { return r.ok ? r.json() : null; }).then(function (found) {
        if (address.value.trim() !== value) { return; }
        if (!found) {
          if (note) { note.textContent = 'Der Server ließ sich nicht finden. Trage ihn unter „Server“ ein.'; }
          var more = host && host.closest('details');
          if (more) { more.open = true; }
          return;
        }
        ['Host', 'Port', 'Security'].forEach(function (name) {
          var field = $('[name="Input.' + name + '"]', form);
          if (field) { field.value = found[name.toLowerCase()]; field.dispatchEvent(new Event('change', { bubbles: true })); }
        });
        if (note) { note.textContent = found.note || ''; note.hidden = !found.note; }
      }).catch(function () { if (note) { note.hidden = true; } });
    });
  });
})();

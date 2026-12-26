// Behaviour of the pages for the fields and their sources.
//   form[data-live-rule]       is sent with every change and drawn again from the answer: only the parts marked data-live-area are taken, so what is typed keeps its place.
//                              A change inside [data-live-step] redraws the whole form (a source came, a change went); any other only the result ([data-live-area="result"]).
//   ul[data-order="group"]     the fields of a group: a new order is stored at once with form[data-order-form]
//   form[data-send-on-change]  the choice of the document the values come from
//   form[data-pick-form]       the ticks of the known fields: how many are chosen, and only what the document has
//   [data-progress]            asks how far the documents are until they are done
(function () {
  'use strict';
  var $ = function (s, r) { return (r || document).querySelector(s); };
  var $$ = function (s, r) { return Array.prototype.slice.call((r || document).querySelectorAll(s)); };

  // ---- the form that shows its result
  var form = $('form[data-live-rule]');
  var running = null, timer = null, isStep = false;

  function send(step) {
    clearTimeout(timer);
    if (running && isStep && step === 'wert') { return; } // the answer of the step brings the result with it
    if (running) { running.abort(); }
    isStep = step !== 'wert';
    var control = running = new AbortController();
    var data = new FormData(form);
    data.set('schritt', step);
    form.classList.add('is-busy');
    var at = document.activeElement && form.contains(document.activeElement) ? document.activeElement.id : '';
    hold(step);
    return fetch(location.href, { method: 'POST', body: data, credentials: 'same-origin', headers: { 'X-Requested-With': 'fetch' }, signal: control.signal }).then(function (r) {
      // Signed out, or gone: the page itself says it best.
      if (!r.ok || r.redirected) { location.reload(); return null; }
      return r.text();
    }).then(function (html) {
      if (html === null || control !== running) { return; }
      hold('wert');
      take(new DOMParser().parseFromString(html, 'text/html'), step, at);
    }).catch(function (e) {
      if (e.name !== 'AbortError') { window.MatUi.toast('Keine Verbindung zum Server.', { tone: 'danger' }); }
    }).finally(function () {
      if (control === running) { running = null; isStep = false; form.classList.remove('is-busy'); hold('wert'); }
    });
  }

  // What the answer of a step will draw anew can not be used until it is there: a click or a choice in between would be lost without a word. The buttons below stay, saving takes along what
  // was chosen last.
  function hold(step) {
    var off = step === 'wert' ? [] : step === 'bedingung' ? ['#live-when'] : ['.im-live__main', '.im-live__side'];
    ['#live-when', '.im-live__main', '.im-live__side'].forEach(function (s) { var part = $(s, form); if (part) { part.inert = off.indexOf(s) >= 0; } });
  }

  function take(answer, step, at) {
    var whole = step !== 'wert';
    var open = $$('details[id]', form).filter(function (d) { return d.open; }).map(function (d) { return d.id; });
    $$('[data-live-area]', form).forEach(function (part) {
      var next = answer.getElementById(part.id);
      var result = part.getAttribute('data-live-area') === 'result';
      // The condition of an exception changes nothing in its sources: that part stays as it is, whoever is choosing there already is not disturbed.
      if (!next || (!whole && !result) || (step === 'bedingung' && !result && part.id !== 'live-when')) { return; }
      part.innerHTML = next.innerHTML;
      open.forEach(function (id) { var d = document.getElementById(id); if (d) { d.open = true; } });
      window.MatUi.refresh(part);
    });
    if (whole) { focusAfter(step, at); }
  }

  // The person goes on where the last step ended: at the field of the change that came, or at the picker for the next source.
  function focusAfter(step, at) {
    var target = null;
    if (step === 'aenderung') {
      var steps = $$('.im-step-edit', form);
      target = steps.length && $('input:not([type=hidden]), textarea, button', steps[steps.length - 1]);
    }
    if (!target && /^(quelle|aenderung)/.test(step)) {
      var room = $('[data-live-step="' + step.replace(/-.*/, '') + '"]', form);
      target = room && $('button, input:not([type=hidden])', room);
    }
    target = target || (at && document.getElementById(at));
    // Whoever has gone on already (to the buttons below) stays there.
    if (target && (!document.activeElement || document.activeElement === document.body)) { target.focus({ preventScroll: true }); }
  }

  // The value of a MatUi picker stands in an input without a type, which calls itself "text" as well: what was chosen is not what was typed.
  function isTyped(input) { return /^(text|search|textarea)$/.test(input.type) && !input.closest('.mat-picker'); }

  if (form) {
    form.addEventListener('change', function (e) {
      if (!e.target.name) { return; }
      // Text that was typed changes the result and not the form; the field is left for the next one, which must still be there.
      var room = isTyped(e.target) ? null : e.target.closest('[data-live-step]');
      send(room ? room.getAttribute('data-live-step') : 'wert');
    });
    form.addEventListener('input', function (e) {
      if (!e.target.name || !isTyped(e.target)) { return; }
      clearTimeout(timer);
      timer = setTimeout(function () { send('wert'); }, 400);
    });
    form.addEventListener('click', function (e) {
      var b = e.target.closest('button[name="schritt"]');
      if (b) { e.preventDefault(); send(b.value); }
    });
    form.addEventListener('mat:reorder', function () { send('reihenfolge'); });
  }

  // ---- the order of the fields
  document.addEventListener('mat:reorder', function (e) {
    var list = e.detail.list, order = $('form[data-order-form]');
    if (!order || !list.hasAttribute('data-order')) { return; }
    var data = new FormData(order);
    data.set('group', list.getAttribute('data-order'));
    e.detail.order.forEach(function (key) { data.append('key', key); });
    fetch(order.action, { method: 'POST', body: data, credentials: 'same-origin', headers: { 'X-Requested-With': 'fetch' } }).then(function (r) {
      if (!r.ok) { throw new Error(); }
      return r.text();
    }).then(function (html) {
      var next = new DOMParser().parseFromString(html, 'text/html').getElementById('draft'), draft = document.getElementById('draft');
      if (next && draft) { draft.innerHTML = next.innerHTML; window.MatUi.refresh(draft); }
    }).catch(function () { window.MatUi.toast('Die Reihenfolge wurde nicht gespeichert.', { tone: 'danger' }); });
  });

  // ---- the document the values come from
  document.addEventListener('change', function (e) {
    var f = e.target.form;
    if (f && f.hasAttribute('data-send-on-change') && e.target.name) { f.requestSubmit(); }
  });

  // ---- known fields to tick
  var pick = $('form[data-pick-form]');
  if (pick) {
    var list = $('.im-known', pick), label = $('[data-pick-count]', pick), search = $('[data-item-filter]', pick), filled = $('input[type=checkbox][name=filled]', pick);
    var update = function () {
      var count = $$('input[name=pick]:checked', pick).length;
      label.textContent = count === 0 ? 'Hinzufügen' : count === 1 ? '1 Feld hinzufügen' : count + ' Felder hinzufügen';
      // Who searches looks for something the document may not have.
      list.classList.toggle('is-filled', !!filled && filled.checked && !(search && search.value.trim()));
    };
    pick.addEventListener('change', update);
    pick.addEventListener('input', update);
    pick.addEventListener('keydown', function (e) { if (e.key === 'Enter' && e.target === search) { e.preventDefault(); } });
    update();
  }

  // ---- the documents that are brought up to date
  var progress = $('[data-progress]');
  if (progress) {
    var ask = function () {
      fetch(progress.getAttribute('data-progress'), { credentials: 'same-origin', cache: 'no-store' }).then(function (r) { return r.json(); }).then(function (p) {
        if (p.running) {
          if (p.total) { $('[data-progress-text]', progress).textContent = p.done + ' von ' + p.total + ' Belegen angepasst.'; }
          setTimeout(ask, 1000);
          return;
        }
        progress.hidden = true;
        if (!p.total) { return; } // nothing had to change
        window.MatUi.toast(p.failed ? p.failed + ' von ' + p.total + ' Belegen ließen sich nicht anpassen.' : 'Alle Belege sind angepasst.', { tone: p.failed ? 'warning' : 'success' });
      }).catch(function () { setTimeout(ask, 5000); });
    };
    setTimeout(ask, 800);
  }
})();

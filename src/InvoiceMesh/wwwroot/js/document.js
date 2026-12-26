/* The pages of a document: nothing that was typed is thrown away without a question.
     data-guard            on a form: leaving it changed asks first. data-guard="changed" when the server sent it back with what was typed
     data-discards         on a button of such a form that does not save what was typed ("Stimmt so", "Zurücknehmen")
   A button with a question of its own (data-confirm-danger) is not asked about twice. */
(function () {
  'use strict';
  var forms = new Map(); // the guarded forms with what they held at first
  var isLeaving = false, isAsking = false;
  var here = location.href;

  function contentOf(form) {
    return Array.from(new FormData(form)).filter(function (p) { return p[0] !== '__RequestVerificationToken'; }).map(function (p) { return p[0] + '=' + String(p[1]).replace(/\r\n/g, '\n'); }).join('&');
  }

  function start() {
    forms.clear();
    document.querySelectorAll('form[data-guard]').forEach(function (f) { forms.set(f, f.getAttribute('data-guard') === 'changed' ? null : contentOf(f)); });
    here = location.href;
    isLeaving = false;
  }

  function changed() {
    var found = null;
    forms.forEach(function (first, form) { if (!found && document.contains(form) && first !== contentOf(form)) { found = form; } });
    return found;
  }

  function ask(go) {
    if (isAsking) { return; }
    isAsking = true;
    MatUi.confirm('Deine Eingabe ist noch nicht gespeichert.', { title: 'Eingabe verwerfen?', ok: 'Verwerfen', cancel: 'Weiter bearbeiten', danger: true }).then(function (ok) {
      isAsking = false;
      if (ok) { forms.clear(); isLeaving = true; go(); }
    });
  }

  function stop(e) { e.preventDefault(); e.stopImmediatePropagation(); }

  document.addEventListener('click', function (e) {
    var link = e.target.closest && e.target.closest('a[href]');
    if (!link || e.button !== 0 || e.metaKey || e.ctrlKey || e.shiftKey || link.target === '_blank' || link.hasAttribute('download') || /^#|^\/files\//.test(link.getAttribute('href')) || !changed()) { return; }
    stop(e);
    ask(function () { link.click(); });
  }, true);

  document.addEventListener('submit', function (e) {
    var form = e.target, button = e.submitter, open = changed();
    if (!open || form.getAttribute('method') === 'dialog') { return; } // the buttons of a question close it that way
    var saves = form === open && !(button && button.hasAttribute('data-discards'));
    if (saves || (button && button.hasAttribute('data-confirm-danger'))) { isLeaving = !form.hasAttribute('data-swap'); return; }
    stop(e);
    ask(function () { form.requestSubmit(button || undefined); });
  }, true);

  // The browser has gone back already when it says so: it goes forward again until the person has answered.
  window.addEventListener('popstate', function (e) {
    if (!changed()) { return; }
    e.stopImmediatePropagation();
    history.pushState({ swap: true }, '', here);
    ask(function () { history.back(); });
  }, true);

  window.addEventListener('beforeunload', function (e) { if (!isLeaving && changed()) { e.preventDefault(); } });
  window.addEventListener('pageshow', function (e) { if (e.persisted) { isLeaving = false; } });
  document.addEventListener('im:swapped', start);
  start();
})();

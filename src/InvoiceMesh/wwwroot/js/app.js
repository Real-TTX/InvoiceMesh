/* InvoiceMesh: the behaviour of the app itself. MatUi (lib/MatUi) does menus, dialogs, tabs, validation, pickers and the upload control; this file adds
   what is specific to InvoiceMesh: the bars of the charts, the reload of a page when its documents are processed, the source picker of a mapping rule, the
   installed app (service worker, colour of the status bar) and the behaviour without a connection. Everything is wired by data attributes; no inline styles
   anywhere (a value that is data is set here as a custom property, which the content security policy allows). */
(function () {
  'use strict';

  var doc = document;
  var root = doc.documentElement;
  var $ = function (sel, scope) { return (scope || doc).querySelector(sel); };
  var $$ = function (sel, scope) { return Array.prototype.slice.call((scope || doc).querySelectorAll(sel)); };
  var toast = function (message, tone) { if (window.MatUi && window.MatUi.toast) { window.MatUi.toast(message, { tone: tone || 'danger' }); } };


  // ================================================================================================ the installed app

  // The colour of the status bar follows the theme the person chose in the app (the meta tags follow the system by themselves).
  function syncThemeColor() {
    var theme = root.getAttribute('data-theme');
    $$('meta[data-theme-color]').forEach(function (m) {
      if (!m.hasAttribute('data-media')) { m.setAttribute('data-media', m.getAttribute('media') || ''); }
      if (theme === 'light' || theme === 'dark') {
        if (m.getAttribute('data-theme-color') === theme) { m.setAttribute('media', 'all'); } else { m.setAttribute('media', 'not all'); }
      } else {
        m.setAttribute('media', m.getAttribute('data-media'));
      }
    });
  }
  syncThemeColor();
  root.addEventListener('mat:theme', syncThemeColor);

  var sw = navigator.serviceWorker;
  if (sw && root.getAttribute('data-sw')) {
    window.addEventListener('load', function () {
      sw.register('/sw.js?v=' + encodeURIComponent(root.getAttribute('data-sw')), { scope: '/' }).catch(function () { /* the app works without it */ });
    });
  }

  // The kept pages hold the data of the person who was signed in: they go with signing out, and on the sign-in page.
  function clearKeptPages() {
    if (sw && sw.controller) { sw.controller.postMessage({ type: 'clear-pages' }); }
    if (window.caches) { caches.delete('im-pages').catch(function () { }); }
    try { Object.keys(localStorage).filter(function (k) { return k.indexOf('im-draft:') === 0; }).forEach(function (k) { localStorage.removeItem(k); }); } catch (e) { /* ignore */ }
  }
  if (root.hasAttribute('data-clear-kept')) { clearKeptPages(); }
  doc.addEventListener('submit', function (e) {
    if (e.target && e.target.getAttribute && /\/Account\/Logout$/i.test(e.target.getAttribute('action') || '')) { clearKeptPages(); }
  }, true);

  // ================================================================================================ without a connection

  var banner = $('[data-offline-banner]');
  var copyFrom = root.getAttribute('data-offline-copy');
  var retryTimer = null;
  var retryDelay = 3000;

  function setOffline(offline) {
    root.classList.toggle('is-offline', offline);
    if (banner) { banner.hidden = !offline && copyFrom === null; }
  }

  function ping() {
    return fetch('/health', { cache: 'no-store', credentials: 'same-origin' }).then(function (r) { return r.ok; }).catch(function () { return false; });
  }

  function back() {
    clearTimeout(retryTimer);
    retryDelay = 3000;
    setOffline(false);
    // A copy that was shown without a connection is replaced by the real page: nothing stale stays on the screen.
    if (copyFrom !== null || $('[data-offline-page]')) { location.reload(); return; }
    toast('Die Verbindung ist wieder da.', 'success');
  }

  function scheduleRetry() {
    clearTimeout(retryTimer);
    retryTimer = setTimeout(function () {
      ping().then(function (ok) {
        if (ok) { back(); } else { retryDelay = Math.min(retryDelay * 2, 60000); scheduleRetry(); }
      });
    }, retryDelay);
  }

  function reconnectNow(button) {
    var status = $('[data-offline-status]');
    if (button) { button.disabled = true; }
    if (status) { status.textContent = 'Verbinde ...'; }
    ping().then(function (ok) {
      if (button) { button.disabled = false; }
      if (ok) { back(); return; }
      if (status) { status.textContent = 'Noch keine Verbindung. Es wird automatisch weiter versucht.'; }
      toast('Noch keine Verbindung.', 'warning');
      scheduleRetry();
    });
  }

  window.addEventListener('offline', function () { setOffline(true); scheduleRetry(); });
  window.addEventListener('online', function () { ping().then(function (ok) { if (ok) { back(); } else { scheduleRetry(); } }); });
  doc.addEventListener('click', function (e) {
    var b = e.target.closest && e.target.closest('[data-reconnect]');
    if (b) { e.preventDefault(); reconnectNow(b); }
  });

  if (copyFrom !== null) {
    var text = $('[data-offline-text]');
    var when = copyFrom ? new Date(copyFrom) : null;
    if (text && when && !isNaN(when)) {
      text.textContent = 'Du siehst den Stand vom ' + when.toLocaleDateString('de-DE') + ', ' + when.toLocaleTimeString('de-DE', { hour: '2-digit', minute: '2-digit' }) + ' Uhr. Speichern ist möglich, sobald die Verbindung zurück ist.';
    }
    setOffline(true);
    scheduleRetry();
  } else if (!navigator.onLine) {
    setOffline(true);
    scheduleRetry();
  }
  if ($('[data-offline-page]')) { scheduleRetry(); }

  // A form that is sent without a connection would end in the browser's error page and lose what was typed: keep the page, say why.
  doc.addEventListener('submit', function (e) {
    var form = e.target;
    if (!form || (form.method || '').toLowerCase() !== 'post') { return; }
    if (!navigator.onLine || root.classList.contains('is-offline')) {
      e.preventDefault();
      e.stopImmediatePropagation();
      toast('Keine Verbindung: Es wurde nichts gespeichert. Deine Eingaben bleiben auf der Seite.', 'warning');
      scheduleRetry();
    }
  }, true);

  // ================================================================================================ small helpers of forms

  // <select data-submit-on-change> sends its form when it changes.
  doc.addEventListener('change', function (event) {
    var t = event.target;
    if (t && t.hasAttribute && t.hasAttribute('data-submit-on-change') && t.form) { t.form.requestSubmit ? t.form.requestSubmit() : t.form.submit(); }
  });

  // ================================================================================================ charts

  // A bar of a chart carries its share as data-bar="0..100"; it becomes a custom property (the content security policy allows no inline style).
  $$('[data-bar]').forEach(function (el) {
    var v = parseFloat(el.getAttribute('data-bar'));
    if (!isNaN(v)) { el.style.setProperty('--im-bar', Math.max(0, Math.min(100, v)) + '%'); }
  });

  // ================================================================================================ documents being processed

  // A page that shows documents in processing asks for their state every few seconds and reloads once one of them is done.
  var poll = $('[data-poll-ids]');
  if (poll) {
    var ids = poll.getAttribute('data-poll-ids');
    var tries = 0;
    var timer = setInterval(function () {
      if (doc.hidden || !navigator.onLine) { return; }
      tries++;
      fetch('/api/invoices/status?ids=' + encodeURIComponent(ids), { credentials: 'same-origin', cache: 'no-store' })
        .then(function (r) { return r.ok ? r.json() : null; })
        .then(function (data) {
          if (!data) { return; }
          if (data.pending === 0) { clearInterval(timer); location.reload(); }
        })
        .catch(function () { });
      if (tries > 200) { clearInterval(timer); }
    }, 2500);
  }

  // ================================================================================================ files put in, and the way back to the list

  // A form with data-autosubmit sends itself as soon as files are chosen. When one of them was refused (too large, not a file that can be read) it waits: the reason is shown and the
  // button sends the rest.
  // More files than one request takes (data-round-files, data-round-size in bytes) go up one request after the other; the server adds up what came of them and says where to go at the end.
  function sendInRounds(form) {
    var input = $('input[type=file]', form), most = parseInt(form.getAttribute('data-round-files'), 10), size = parseInt(form.getAttribute('data-round-size'), 10);
    var rounds = [[]], bytes = 0, files = Array.prototype.slice.call(input.files);
    files.forEach(function (f) {
      var round = rounds[rounds.length - 1];
      if (round.length > 0 && (round.length >= most || bytes + f.size > size)) { round = []; rounds.push(round); bytes = 0; }
      round.push(f);
      bytes += f.size;
    });
    if (rounds.length < 2) { return false; }
    var sent = 0, sum = { added: 0, doubles: 0, fault: '', missing: '' };
    var token = $('input[name=__RequestVerificationToken]', form).value;

    // Something did not come in: the page of the upload says what, as after a single request.
    function report() {
      var answer = doc.createElement('form');
      answer.method = 'post';
      answer.action = form.action + '?handler=Report';
      [['added', sum.added], ['fault', sum.fault], ['missing', sum.missing], ['__RequestVerificationToken', token]].forEach(function (v) {
        var field = doc.createElement('input');
        field.type = 'hidden';
        field.name = v[0];
        field.value = v[1];
        answer.appendChild(field);
      });
      doc.body.appendChild(answer);
      answer.submit();
    }

    rounds.reduce(function (before, round, i) {
      return before.then(function (done) {
        if (done) { return done; }
        var data = new FormData();
        round.forEach(function (f) { data.append(input.name, f); });
        ['added', 'doubles', 'fault', 'missing'].forEach(function (k) { data.append(k, sum[k]); });
        data.append('last', i === rounds.length - 1 ? 'true' : 'false');
        data.append('__RequestVerificationToken', token);
        return fetch(form.action + '?handler=Round', { method: 'POST', body: data, credentials: 'same-origin' })
          .then(function (answer) { if (!answer.ok) { throw new Error(answer.status); } return answer.json(); })
          .then(function (now) {
            sum = now;
            sent += round.length;
            if (now.url) { location.assign(now.url); return true; }
            if (now.fault) {
              // InvoiceMesh cannot store anything at the moment: the rest would only be sent in vain.
              rounds.slice(i + 1).forEach(function (r) { r.forEach(function (f) { sum.missing += '\n' + f.name; }); });
            }
            if (now.fault || i === rounds.length - 1) { report(); return true; }
            toast(sent + ' von ' + files.length + ' Dateien sind oben.', 'info');
            return false;
          });
      });
    }, Promise.resolve(false)).catch(function () {
      form.classList.remove('is-busy');
      toast(sent + ' von ' + files.length + ' Dateien sind oben. Lade die letzten ' + (files.length - sent) + ' noch einmal hoch.', 'danger');
    });
    return true;
  }

  // A phone has no key to paste with: the zone does not speak of it there.
  if (window.matchMedia('(pointer: coarse)').matches) { $$('[data-upload][data-paste]').forEach(function (zone) { zone.removeAttribute('data-paste'); }); }

  $$('form[data-autosubmit]').forEach(function (form) {
    var button = $('[data-autosubmit-button]', form), refused = false;
    if (button) { button.hidden = true; }
    form.addEventListener('mat:upload-refused', function () { refused = true; });
    form.addEventListener('mat:upload-change', function (e) {
      var files = e.detail.files;
      setTimeout(function () {
        if (files.length > 0 && !refused && !form.classList.contains('is-busy')) { form.requestSubmit(); return; }
        if (button) { button.hidden = files.length === 0; }
        refused = false;
      }, 0);
    });
    form.addEventListener('submit', function (e) { form.classList.add('is-busy'); if (sendInRounds(form)) { e.preventDefault(); } });
    window.addEventListener('pageshow', function (e) { if (e.persisted) { form.classList.remove('is-busy'); } });
  });

  // The list of the documents is left with its view, search and page; the way back from a document leads to exactly that list.
  try {
    if ($('[data-remember-list]')) { sessionStorage.setItem('im-documents', location.search); }
    else if (location.pathname.indexOf('/Invoices/') === 0) {
      var listed = sessionStorage.getItem('im-documents');
      if (listed) { $$('main a[href="/Invoices"], .mat-topbar a[href="/Invoices"]').forEach(function (a) { a.setAttribute('href', '/Invoices' + listed); }); }
    }
  } catch (err) { /* no storage: the plain list */ }

  // ================================================================================================ the source picker of a mapping rule

  // <button data-add-source="bt:BT-1" data-target="id-of-textarea"> adds the source as a new line of the list of sources (the order is the priority).
  doc.addEventListener('click', function (e) {
    var b = e.target.closest && e.target.closest('[data-add-source]');
    if (!b) { return; }
    e.preventDefault();
    var area = doc.getElementById(b.getAttribute('data-target'));
    if (!area) { return; }
    var value = b.getAttribute('data-add-source');
    var lines = area.value.split('\n').map(function (l) { return l.trim(); }).filter(function (l) { return l.length > 0; });
    if (lines.indexOf(value) < 0) { lines.push(value); }
    area.value = lines.join('\n');
    area.dispatchEvent(new Event('input', { bubbles: true }));
    toast('Quelle „' + value + '“ hinzugefügt.', 'success');
  });
})();

// Scrollbars are only visible while something scrolls: the class is set on the scrolled element and removed a moment later.
(function () {
  'use strict';
  var timers = new WeakMap();
  document.addEventListener('scroll', function (event) {
    var el = event.target === document ? document.documentElement : event.target;
    if (!el || !el.classList) { return; }
    el.classList.add('is-scrolling');
    clearTimeout(timers.get(el));
    timers.set(el, setTimeout(function () { el.classList.remove('is-scrolling'); }, 900));
  }, true);
})();

// Documents that are dropped (or chosen, or pasted) on a drop zone with data-upload-autosubmit go up at once.
document.addEventListener('mat:upload-change', function (event) {
  'use strict';
  var input = event.target && event.target.querySelector && event.target.querySelector('input[data-upload-autosubmit]');
  if (!input || !input.files || input.files.length === 0 || !input.form) { return; }
  input.form.classList.add('is-busy');
  if (window.MatUi && window.MatUi.toast) { window.MatUi.toast(input.files.length === 1 ? 'Der Beleg wird hochgeladen …' : input.files.length + ' Belege werden hochgeladen …', { tone: 'info' }); }
  input.form.requestSubmit ? input.form.requestSubmit() : input.form.submit();
});

// ================================================================================================ a document at work

// The original beside the values: the places of a value are marked on the pages, the zoom, and on a small screen the switch between the two.
//   data-paper                      the pane of the original; its pages are figures with data-page
//   data-marks="1:x,y,w,h;..."      on a row: the page and the box of every line the value was read from, as shares of the page
//   data-swap                       on a link or a form: only the parts marked data-swap-area are taken from the answer, so the original keeps its place
(function () {
  'use strict';
  var $ = function (sel, scope) { return (scope || document).querySelector(sel); };
  var $$ = function (sel, scope) { return Array.prototype.slice.call((scope || document).querySelectorAll(sel)); };
  var paper = $('[data-paper]');
  var shown = null;

  function clear() { $$('.im-mark', paper).forEach(function (m) { m.remove(); }); shown = null; }

  function mark(row, scroll) {
    var marks = row && row.getAttribute('data-marks');
    if (!paper || (shown === marks && !scroll)) { return; }
    clear();
    if (!marks) { return; }
    shown = marks;
    var first = null;
    marks.split(';').forEach(function (part) {
      var halves = part.split(':'), box = (halves[1] || '').split(',').map(parseFloat), page = $('[data-page="' + parseInt(halves[0], 10) + '"]', paper);
      if (!page || box.length !== 4 || box.some(isNaN)) { return; }
      var el = document.createElement('span');
      el.className = 'im-mark';
      ['x', 'y', 'w', 'h'].forEach(function (name, i) { el.style.setProperty('--im-' + name, box[i]); });
      page.appendChild(el);
      first = first || el;
    });
    var room = first && first.closest('.im-paper__scroll');
    if (room && room.clientHeight > 0) {
      var a = first.getBoundingClientRect(), b = room.getBoundingClientRect();
      if (a.top < b.top + 24 || a.bottom > b.bottom - 24) {
        room.scrollTo({ top: room.scrollTop + a.top - b.top - room.clientHeight / 3, behavior: window.matchMedia('(prefers-reduced-motion: reduce)').matches ? 'auto' : 'smooth' });
      }
    }
  }

  // The open value keeps its mark; another row shows its own while the mouse or the focus is on it.
  function openRow() { return $('.im-val[aria-current="true"][data-marks]') || $('[data-marks-open][data-marks]'); }
  function back() { var row = openRow(); if (row) { mark(row); } else { clear(); } }
  if (paper) {
    document.addEventListener('mouseover', function (e) { var row = e.target.closest && e.target.closest('[data-marks]'); if (row) { mark(row); } else if (!paper.contains(e.target)) { back(); } });
    document.addEventListener('focusin', function (e) { var row = e.target.closest && e.target.closest('[data-marks]'); if (row) { mark(row); } });
    if (openRow()) { mark(openRow(), true); }
  }

  document.addEventListener('click', function (e) {
    var zoom = e.target.closest && e.target.closest('[data-paper-zoom]');
    if (zoom && paper) {
      var now = parseFloat(getComputedStyle(paper).getPropertyValue('--im-zoom')) || 1;
      paper.style.setProperty('--im-zoom', Math.max(0.5, Math.min(3, now + 0.25 * parseInt(zoom.getAttribute('data-paper-zoom'), 10))));
      return;
    }
    var show = e.target.closest && e.target.closest('[data-work-show]');
    if (show) {
      var work = show.closest('[data-work]'), isPaper = show.getAttribute('data-work-show') === 'paper';
      work.classList.toggle('shows-paper', isPaper);
      $$('[data-work-show]', work).forEach(function (b) { b.setAttribute('aria-pressed', String(b === show)); });
      if (isPaper && openRow()) { mark(openRow(), true); }
    }
  });

  // The tab of the page is in view on a small screen, where the row of tabs scrolls.
  function showTab() { var t = $('.im-linktabs [aria-current="page"]'), row = t && t.parentElement; if (row && row.scrollWidth > row.clientWidth) { row.scrollLeft = t.offsetLeft - (row.clientWidth - t.offsetWidth) / 2; } }
  showTab();

  // ---- only the values change
  var before = null; // where the list stood and which value was opened, for the way back
  function swap(url, options, push) {
    var areas = $$('[data-swap-area]');
    areas.forEach(function (a) { a.classList.add('is-loading'); });
    return fetch(url, Object.assign({ credentials: 'same-origin', headers: { 'X-Requested-With': 'fetch' } }, options || {})).then(function (r) {
      if (!r.ok) { throw new Error(String(r.status)); }
      return r.text().then(function (html) { return { html: html, url: r.url, isPage: !options || r.redirected }; });
    }).then(function (answer) {
      var next = new DOMParser().parseFromString(answer.html, 'text/html');
      var target = new URL(answer.url), same = target.pathname === location.pathname && target.searchParams.get('id') === new URL(location.href).searchParams.get('id');
      if (!same || !areas.length || areas.some(function (a) { return !next.getElementById(a.id); })) { location.href = answer.url; return; }
      areas.forEach(function (a) {
        var room = $('.im-values__scroll', a), top = room ? room.scrollTop : 0, fresh = document.importNode(next.getElementById(a.id), true);
        a.replaceWith(fresh);
        var focus = $('[data-swap-focus]', fresh), newRoom = $('.im-values__scroll', fresh);
        if (window.MatUi && MatUi.refresh) { MatUi.refresh(fresh); }
        var opened = $('.im-val[aria-current="true"]', fresh);
        if (focus && !before) { before = { top: top }; }
        if (focus && opened) { before.id = opened.id; }
        if (newRoom) { newRoom.scrollTop = focus ? 0 : before ? before.top : top; }
        if (!focus && before) {
          var row = before.id && document.getElementById(before.id);
          if (row) { row.focus({ preventScroll: true }); }
          before = null;
        }
        if (focus) {
          var field = $('input:not([type="hidden"]), textarea, button', focus);
          if (field) { field.focus({ preventScroll: true }); }
          if (focus.getBoundingClientRect().top < 80) { focus.scrollIntoView({ block: 'start' }); }
        }
      });
      // the state in the head and the counts of the tabs belong to the values
      ['.mat-page__title', '.im-linktabs'].forEach(function (sel) { var a = $(sel), b = next.querySelector(sel); if (a && b) { a.replaceWith(document.importNode(b, true)); } });
      showTab();
      // A form that comes back with an error has no address of its own: that one could only be posted to.
      if (push !== false && answer.isPage) { history.pushState({ swap: true }, '', answer.url); }
      // The readable view of an XML invoice shows the data as they are now; the original of everything else stays as it is.
      var fresh = next.querySelector('[data-paper]');
      if (paper && fresh && fresh.getAttribute('data-paper') !== paper.getAttribute('data-paper')) {
        var pages = $('.im-paper__scroll', paper), at = pages.scrollTop;
        paper.setAttribute('data-paper', fresh.getAttribute('data-paper'));
        pages.replaceChildren.apply(pages, Array.prototype.slice.call(document.importNode(fresh.querySelector('.im-paper__scroll'), true).childNodes));
        shown = null;
        pages.scrollTop = at;
      }
      if (answer.isPage) { $$('.mat-toast--danger').forEach(function (t) { t.remove(); }); }
      $$('[data-toast]', next).forEach(function (t) { if (window.MatUi) { MatUi.toast(t.getAttribute('data-toast'), { tone: t.getAttribute('data-tone') }); } });
      if (openRow()) { mark(openRow(), true); } else { clear(); }
      document.dispatchEvent(new CustomEvent('im:swapped'));
    }).catch(function () { if (options) { areas.forEach(function (a) { a.classList.remove('is-loading'); }); if (window.MatUi) { MatUi.toast('Das hat nicht geklappt. Versuche es noch einmal.', { tone: 'danger' }); } } else { location.href = url; } });
  }

  document.addEventListener('click', function (e) {
    var link = e.target.closest && e.target.closest('a[data-swap]');
    if (!link || e.defaultPrevented || e.button !== 0 || e.metaKey || e.ctrlKey || e.shiftKey || e.altKey || !$('[data-swap-area]')) { return; }
    e.preventDefault();
    swap(link.href);
  });
  document.addEventListener('submit', function (e) {
    var form = e.target;
    if (e.defaultPrevented || !form.hasAttribute || !form.hasAttribute('data-swap') || !$('[data-swap-area]')) { return; }
    e.preventDefault();
    var data = new FormData(form), button = e.submitter;
    if (button && button.name) { data.append(button.name, button.value); }
    var action = (button && button.hasAttribute('formaction') ? button.formAction : form.action);
    if ((form.method || 'get').toLowerCase() === 'get') { swap(new URL(action).pathname + '?' + new URLSearchParams(data)); return; }
    swap(action, { method: 'POST', body: data });
  });
  window.addEventListener('popstate', function () { if ($('[data-swap-area]')) { swap(location.href, null, false); } });
})();

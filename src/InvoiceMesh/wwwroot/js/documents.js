// The list of the documents: what is ticked, and files that are put in.
//   data-pick                 the button of a phone that shows the tick boxes; a tap on a row then ticks it instead of opening it
//   data-bulk-bar             the bar with the actions. data-matching: how many documents fit the search on all pages, data-most: how many one action takes
//   data-pick-matching        "Alle 120 auswählen": offered as soon as every row of the page is ticked and there are more
//   data-pick-all             the hidden field that tells the server to take all that fit, not the ticked rows
//   data-confirm-count        the end of a question that says how many documents it is about
(function () {
  'use strict';
  var list = document.querySelector('.im-documents');
  if (!list) { return; }
  var bar = list.querySelector('[data-bulk-bar]'), pick = list.querySelector('[data-pick]');
  var everything = list.querySelector('[data-pick-all]'), more = list.querySelector('[data-pick-matching]');
  var number = function (n) { return n.toLocaleString('de-DE'); };

  function rows() { return Array.prototype.slice.call(list.querySelectorAll('input[data-select-row]')); }

  function tell() {
    if (!bar) { return; }
    var all = rows(), ticked = all.filter(function (r) { return r.checked; }).length;
    var matching = parseInt(bar.getAttribute('data-matching'), 10) || 0, most = Math.min(matching, parseInt(bar.getAttribute('data-most'), 10) || matching);
    var isPage = ticked > 0 && ticked === all.length && matching > all.length;
    if (!isPage) { everything.disabled = true; }
    var isEverything = !everything.disabled, count = isEverything ? most : ticked;
    bar.querySelector('[data-bulk-count]').textContent = number(count);
    bar.querySelector('[data-bulk-words]').textContent = isPage && !isEverything ? 'auf dieser Seite ausgewählt' : 'ausgewählt';
    more.hidden = !isPage || isEverything;
    more.querySelector('span').textContent = (most < matching ? 'Die ersten ' : 'Alle ') + number(most) + ' auswählen';
    bar.querySelectorAll('[data-confirm-count]').forEach(function (b) {
      var end = b.getAttribute('data-confirm-count');
      b.setAttribute('data-confirm', count === 1 ? '1 ' + end.replace('Belege', 'Beleg') : number(count) + ' ' + end);
    });
  }

  function picking(on) {
    list.classList.toggle('is-picking', on);
    pick.setAttribute('aria-pressed', on ? 'true' : 'false');
    pick.querySelector('span').textContent = on ? 'Auswahl beenden' : 'Auswählen';
  }

  // The toolkit counts the ticked rows first; its listener is older and runs before this one.
  document.addEventListener('change', function (e) { if (list.contains(e.target) && e.target.matches('[data-select-row], [data-select-all]')) { tell(); } });
  if (more) {
    more.addEventListener('click', function () { everything.disabled = false; tell(); });
  }

  if (pick) {
    pick.addEventListener('click', function () {
      var on = !list.classList.contains('is-picking');
      picking(on);
      if (!on) {
        rows().forEach(function (r) { r.checked = false; });
        var first = rows()[0];
        if (first) { first.dispatchEvent(new Event('change', { bubbles: true })); }
      }
    });
    list.addEventListener('click', function (e) {
      var row = list.classList.contains('is-picking') && e.target.closest('tbody tr');
      if (!row || e.target.closest('.mat-table__select')) { return; }
      e.preventDefault();
      var check = row.querySelector('input[data-select-row]');
      if (check) { check.click(); }
    });
  }

  // Back from a document the browser may show the boxes as they were.
  window.addEventListener('pageshow', function () {
    if (rows().some(function (r) { return r.checked; }) && window.matchMedia('(max-width: 720px)').matches && pick) { picking(true); }
    tell();
  });
})();

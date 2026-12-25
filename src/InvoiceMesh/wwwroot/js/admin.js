/* The behaviour of the pages for administration.
   data-ad-wait="/address": something is running in the background. The address answers { busy: true } until it is done, then the page loads again. */
(function () {
    "use strict";

    document.querySelectorAll("[data-ad-wait]").forEach(function (el) {
        var ask = function () {
            fetch(el.dataset.adWait, { headers: { Accept: "application/json" } })
                .then(function (r) { return r.json(); })
                .then(function (state) {
                    if (state.busy) { setTimeout(ask, 2000); } else { location.reload(); }
                })
                .catch(function () { setTimeout(ask, 10000); });
        };
        setTimeout(ask, 1500);
    });
})();

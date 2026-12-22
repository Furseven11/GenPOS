// Shows Cloudflare Turnstile where a form asks for it. Its script is loaded only on a page that has such a form.
// Rendered by hand because Blazor swaps pages without a full load ("enhancedload").
(function () {
    'use strict';
    let asked = false;

    function show() {
        const places = document.querySelectorAll('.human-check[data-sitekey]:not([data-shown])');
        if (places.length === 0) {
            return;
        }

        if (!window.turnstile) {
            if (!asked) {
                asked = true;
                const script = document.createElement('script');
                script.src = 'https://challenges.cloudflare.com/turnstile/v0/api.js?render=explicit';
                script.async = true;
                script.onload = show;
                script.onerror = function () { asked = false; };
                document.head.appendChild(script);
            }

            return;
        }

        places.forEach(function (place) {
            place.dataset.shown = '1';
            window.turnstile.render(place, { sitekey: place.dataset.sitekey, action: place.dataset.action, theme: 'light' });
        });
    }

    show();
    if (window.Blazor && window.Blazor.addEventListener) {
        window.Blazor.addEventListener('enhancedload', show);
    }
})();

// Small helpers for the portal's shell. Pages work without them: every filter and menu is a link, form or <details>.
// Listeners sit on the document because Blazor swaps pages without a full load ("enhancedload").
(function () {
    'use strict';
    const quick = () => document.querySelector('[data-quick]');

    // Narrow menu: the server reads the cookie, so the next page is drawn right at once.
    function toggleSlim(button) {
        const slim = document.querySelector('[data-shell]').classList.toggle('shell--slim');
        document.cookie = 'tm_menu=' + (slim ? 'slim' : 'wide') + ';path=/;max-age=31536000;samesite=strict';
        button.setAttribute('aria-pressed', String(slim));
        button.querySelector('.icon').textContent = slim ? 'left_panel_open' : 'left_panel_close';
    }

    // Quick search (Ctrl K)
    function openQuick() {
        const box = quick();
        if (!box || box.open) { return; }
        const input = box.querySelector('[data-quick-input]');
        input.value = '';
        filterQuick('');
        box.showModal();
        input.focus();
    }

    function visibleItems() {
        return Array.from(quick().querySelectorAll('.quick-item')).filter(function (a) { return a.offsetParent !== null; });
    }

    function choose(item) {
        quick().querySelectorAll('.quick-item--on').forEach(function (a) { a.classList.remove('quick-item--on'); });
        if (item) {
            item.classList.add('quick-item--on');
            item.scrollIntoView({ block: 'nearest' });
        }
    }

    function filterQuick(typed) {
        const box = quick(), words = typed.trim().toLowerCase().split(/\s+/).filter(Boolean);
        box.querySelectorAll('[data-quick-group]').forEach(function (group) {
            let any = false;
            group.querySelectorAll('.quick-item').forEach(function (a) {
                const hit = words.every(function (w) { return (' ' + a.dataset.words).includes(' ' + w); });
                a.hidden = !hit;
                any = any || hit;
            });
            group.hidden = !any;
        });
        const find = box.querySelector('[data-quick-find]');
        find.hidden = words.length === 0;
        find.querySelectorAll('[data-find]').forEach(function (a) {
            a.href = a.dataset.find + encodeURIComponent(typed.trim());
            a.querySelector('[data-typed]').textContent = typed.trim();
        });
        choose(visibleItems()[0]);
    }

    document.addEventListener('click', function (e) {
        const slim = e.target.closest('[data-slim]');
        if (slim) { toggleSlim(slim); }
        if (e.target.closest('[data-quick-open]')) { openQuick(); }
        if (e.target === quick() || e.target.closest('.quick-item')) { quick().close(); }
        if (e.target.closest('.sidebar a')) { closeDrawer(); }
        document.querySelectorAll('details[data-menu][open]').forEach(function (menu) {
            if (!menu.contains(e.target) || e.target.closest('.menu-item')) { menu.open = false; }
        });
    });

    document.addEventListener('keydown', function (e) {
        if ((e.ctrlKey || e.metaKey) && !e.shiftKey && !e.altKey && e.key.toLowerCase() === 'k' && quick()) {
            e.preventDefault();
            openQuick();
            return;
        }

        if (e.key === 'Escape') {
            document.querySelectorAll('details[data-menu][open]').forEach(function (menu) {
                menu.open = false;
                menu.querySelector('summary').focus();
            });
            closeDrawer();
        }

        if (e.target.matches && e.target.matches('[data-quick-input]')) {
            const items = visibleItems(), at = items.findIndex(function (a) { return a.classList.contains('quick-item--on'); });
            if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
                e.preventDefault();
                choose(items[(at + (e.key === 'ArrowDown' ? 1 : -1) + items.length) % items.length]);
            } else if (e.key === 'Enter' && at >= 0) {
                e.preventDefault();
                items[at].click();
            }
        }
    });

    document.addEventListener('input', function (e) {
        if (e.target.matches('[data-quick-input]')) { filterQuick(e.target.value); }
        if (e.target.matches('[data-filter-rows]')) { filterRows(e.target); }
    });

    // A barcode scanner ends with Enter: go to the next box instead of sending a half-filled form.
    document.addEventListener('keydown', function (e) {
        if (e.key !== 'Enter' || !e.target.matches || !e.target.matches('input[data-next]')) { return; }
        e.preventDefault();
        const boxes = Array.from(e.target.form.querySelectorAll('input:not([type=hidden]), select')).filter(function (b) { return b.offsetParent !== null; });
        const next = boxes[boxes.indexOf(e.target) + 1];
        if (next) { next.focus(); }
    });

    // A list that always has an empty line at the end: <tbody data-grow="most lines">, names end in ".number".
    document.addEventListener('input', function (e) {
        const body = e.target.closest && e.target.closest('tbody[data-grow]');
        if (!body || !body.lastElementChild.contains(e.target) || body.children.length >= Number(body.dataset.grow)) { return; }
        const row = body.lastElementChild.cloneNode(true);
        row.querySelectorAll('input').forEach(function (box) {
            box.value = '';
            box.name = box.name.replace(/\d+$/, String(body.children.length));
        });
        body.append(row);
    });

    // What a fee comes to for a few amounts, while it is typed (the rule of ServiceFeeRule.FeeFor; shown only, the server counts again).
    function feeExample(e) {
        const fee = e.target.closest && e.target.closest('[data-fee]');
        if (!fee) { return; }
        const how = fee.querySelector('[data-fee-how]').value;
        const part = function (name) { return Number(fee.querySelector('[data-fee-part="' + name + '"]').value.replace(/[,₱\s]/g, '')); };
        const feeFor = function (amount) {
            if (how === 'none') { return 0; }
            if (how === 'percent') { return Math.max(part('min'), Math.round(amount * part('percent') + Number.EPSILON) / 100); }
            if (amount <= part('upto') || part('step') <= 0 || part('per') <= 0) { return part('base'); }
            return part('base') + Math.ceil((amount - part('upto')) / part('per')) * part('step');
        };
        const show = function (n) { return '₱' + n.toLocaleString('en-US', { maximumFractionDigits: 2 }); };
        fee.querySelectorAll('[data-fee-on]').forEach(function (box) {
            const n = feeFor(Number(box.dataset.feeOn));
            box.textContent = Number.isNaN(n) ? '—' : show(n);
        });
    }
    document.addEventListener('input', feeExample);
    document.addEventListener('change', feeExample);

    // Pop-up form: it is part of the address (?edit=…), so it also works without this. Here: the list behind stays where it was, the first box is
    // ready to type in, Esc closes, and a tap outside closes only when nothing was changed.
    const pop = function () { return document.querySelector('[data-popup]'); };
    const popState = function (form) { return new URLSearchParams(new FormData(form)).toString(); };
    const keepPlace = function () { sessionStorage.setItem('tm_place', location.pathname + ' ' + window.scrollY); };
    function popReady() {
        const place = sessionStorage.getItem('tm_place');
        sessionStorage.removeItem('tm_place');
        if (place !== null && place.startsWith(location.pathname + ' ')) { window.scrollTo(0, Number(place.split(' ')[1])); }
        const form = pop();
        if (!form || form.dataset.was !== undefined) { return; }
        form.dataset.was = form.querySelector('[role="alert"]') ? 'refused' : popState(form);
        const first = form.querySelector('.popup-body :is(input, select):not([type="hidden"])') || form.querySelector('[type="submit"]');
        if (first) { first.focus({ preventScroll: true }); }
    }
    document.addEventListener('click', function (e) {
        const link = e.target.closest && e.target.closest('[data-keep-place]');
        if (!link) { return; }
        if (link.matches('[data-popup-shade]') && pop() && pop().dataset.was !== popState(pop())) {
            e.preventDefault();
            e.stopPropagation();
            return;
        }
        keepPlace();
    }, true);
    document.addEventListener('submit', function (e) { if (e.target === pop()) { keepPlace(); } });
    document.addEventListener('keydown', function (e) {
        const form = pop();
        if (!form) { return; }
        if (e.key === 'Escape') { form.querySelector('[data-popup-close]').click(); }
        if (e.key === 'Tab') {
            const all = Array.from(form.querySelectorAll('a[href], button, input:not([type="hidden"]), select')).filter(function (x) { return x.offsetParent !== null; });
            const at = all.indexOf(document.activeElement);
            if (at < 0 || (e.shiftKey ? at === 0 : at === all.length - 1)) { e.preventDefault(); all[e.shiftKey ? all.length - 1 : 0].focus(); }
        }
    });

    popReady();

    // A filter box that goes to its choice at once.
    document.addEventListener('change', function (e) {
        if (e.target.matches('select[data-submit]')) { e.target.form.requestSubmit(); }
        const filter = e.target.closest && e.target.closest('[data-narrow]');
        if (filter) { narrow(filter); }
    });

    // Shorten a list of suggestions to one service and category. A disabled suggestion isn't offered, but can still be typed.
    function narrow(filter) {
        const service = filter.querySelector('[data-narrow-service]');
        const category = filter.querySelector('[data-narrow-category]');
        const items = Array.from(document.getElementById(filter.dataset.narrow).options);
        const inService = items.filter(function (o) { return !service || !service.value || o.dataset.services.split(' ').includes(service.value); });
        if (category) {
            const used = new Set(inService.map(function (o) { return o.dataset.category; }));
            Array.from(category.options).forEach(function (o) { o.hidden = o.disabled = o.value !== '' && !used.has(o.value); });
            if (category.selectedOptions.length === 0 || category.selectedOptions[0].disabled) { category.value = ''; }
        }
        const shown = new Set(inService.filter(function (o) { return !category || !category.value || o.dataset.category === category.value; }));
        items.forEach(function (o) { o.disabled = !shown.has(o); });
        filter.querySelector('[data-narrow-count]').textContent = shown.size === 1 ? '1 choice' : shown.size + ' choices';
    }

    function showNarrow() {
        document.querySelectorAll('[data-narrow]').forEach(function (filter) { filter.hidden = false; narrow(filter); });
    }

    showNarrow();

    function closeDrawer() {
        const toggle = document.getElementById('nav-toggle');
        if (toggle) { toggle.checked = false; }
    }

    // Filter the rows already on the page
    function filterRows(input) {
        const words = input.value.trim().toLowerCase().split(/\s+/).filter(Boolean);
        const table = document.getElementById(input.dataset.filterRows);
        let shown = 0;
        table.querySelectorAll('tbody tr:not([data-none])').forEach(function (row) {
            const text = row.textContent.toLowerCase();
            row.hidden = !words.every(function (w) { return text.includes(w); });
            shown += row.hidden ? 0 : 1;
        });
        table.querySelectorAll('[data-none]').forEach(function (row) { row.hidden = shown > 0; });
    }

    // Chart tooltip
    let tip = null;
    function line(className, name, value) {
        const row = document.createElement('div');
        const key = document.createElement('i');
        key.className = 'swatch ' + className;
        const strong = document.createElement('strong');
        strong.textContent = value;
        row.append(key, strong, ' ' + name);
        return row;
    }

    document.addEventListener('pointerover', function (e) {
        const slot = e.target.closest && e.target.closest('.chart-slot');
        if (!slot) {
            if (tip) { tip.remove(); tip = null; }
            return;
        }

        if (!tip) {
            tip = document.createElement('div');
            tip.className = 'chart-tip';
            tip.setAttribute('role', 'status');
            document.body.append(tip);
        }

        const title = document.createElement('div');
        title.className = 'chart-tip-title';
        title.textContent = slot.dataset.tip;
        tip.replaceChildren(title);
        if (slot.dataset.now) { tip.append(line('swatch--now', slot.dataset.name, slot.dataset.now)); }
        if (slot.dataset.before) { tip.append(line('swatch--before', slot.dataset.beforeName, slot.dataset.before)); }
        const at = slot.querySelector('.chart-hit').getBoundingClientRect(), size = tip.getBoundingClientRect();
        const left = at.right + 8 + size.width > window.innerWidth ? at.left - size.width - 8 : at.right + 8;
        tip.style.left = Math.max(8, left) + 'px';
        tip.style.top = Math.max(8, at.top + 12) + 'px';
    });

    // The clock in the top bar: the server's time in the business's time zone, so a computer with a wrong clock still shows it right.
    let ahead = 0;
    function readClock() {
        const clock = document.querySelector('[data-clock]');
        if (clock) { ahead = Number(clock.dataset.clock) - Date.now(); }
    }
    function tick() {
        const clock = document.querySelector('[data-clock]');
        if (!clock) { return; }
        const now = new Date(Date.now() + ahead), zone = clock.dataset.zone;
        const show = function (selector, format) {
            const text = new Intl.DateTimeFormat('en-US', Object.assign({ timeZone: zone }, format)).format(now).replace(/\u202f/g, ' ');
            const place = clock.querySelector(selector);
            if (place.textContent !== text) { place.textContent = text; }
        };
        show('[data-clock-date]', { weekday: 'short', month: 'short', day: 'numeric', year: 'numeric' });
        show('[data-clock-time]', { hour: 'numeric', minute: '2-digit' });
    }
    readClock();
    setInterval(tick, 1000);

    // Refresh a page marked data-refresh (seconds) while someone is using it. It stops 30 minutes after the last click or key,
    // so a portal left open still signs itself out.
    let lastUse = Date.now(), lastLoad = Date.now();
    ['pointerdown', 'keydown', 'wheel'].forEach(function (name) {
        document.addEventListener(name, function () { lastUse = Date.now(); }, { passive: true });
    });
    setInterval(function () {
        const page = document.querySelector('[data-refresh]');
        if (!page || document.hidden || Date.now() - lastUse > 30 * 60000 || Date.now() - lastLoad < page.dataset.refresh * 1000) { return; }
        if (document.querySelector('dialog[open], details[open]') || /^(INPUT|SELECT|TEXTAREA)$/.test(document.activeElement.tagName)) { return; }
        lastLoad = Date.now();
        window.Blazor.navigateTo(location.href, { replaceHistoryEntry: true });
    }, 5000);

    // A form is sent once: a second press while the first is on its way does nothing. Buttons are switched off after the browser
    // has read the form, because the pressed button's own value belongs to it.
    let waiting = null;
    function busy() {
        document.documentElement.dataset.busy = '1';
        clearTimeout(waiting);
        waiting = setTimeout(ready, 30000); // no answer: let them try again
    }

    function ready() {
        clearTimeout(waiting);
        delete document.documentElement.dataset.busy;
        document.querySelectorAll('form[data-sent]').forEach(function (form) {
            delete form.dataset.sent;
            form.querySelectorAll('button[data-held]').forEach(function (b) { b.disabled = false; delete b.dataset.held; });
        });
    }

    document.addEventListener('submit', function (e) {
        const form = e.target;
        if (form.method !== 'post') { return; }
        if (form.dataset.sent) {
            e.preventDefault();
            e.stopImmediatePropagation();
            return;
        }
        if (e.defaultPrevented) { return; }
        form.dataset.sent = '1';
        busy();
        setTimeout(function () {
            form.querySelectorAll('button:not([type=button]):not(:disabled)').forEach(function (b) { b.dataset.held = '1'; b.disabled = true; });
        });
    }, true);

    // The eye in a password box. What was shown is hidden again when the form is sent, so the browser saves it as a password.
    function showPassword(eye, show) {
        const word = show ? 'Hide password' : 'Show password';
        eye.parentElement.querySelector('input').type = show ? 'text' : 'password';
        eye.querySelector('.icon').textContent = show ? 'visibility_off' : 'visibility';
        eye.setAttribute('aria-pressed', String(show));
        eye.title = word;
    }
    document.addEventListener('click', function (e) {
        const eye = e.target.closest && e.target.closest('[data-show-password]');
        if (eye) { showPassword(eye, eye.getAttribute('aria-pressed') !== 'true'); }
    });
    document.addEventListener('submit', function (e) {
        e.target.querySelectorAll('[data-show-password][aria-pressed="true"]').forEach(function (eye) { showPassword(eye, false); });
    }, true);

    // The thin bar on top while the next page is on its way (it shows after a moment, so quick pages don't blink).
    document.addEventListener('click', function (e) {
        const a = e.target.closest && e.target.closest('a[href]');
        if (!a || e.button !== 0 || e.ctrlKey || e.metaKey || e.shiftKey || e.altKey || a.target || a.hasAttribute('download')) { return; }
        if (a.origin !== location.origin || /\.(csv|apk|exe)$/.test(a.pathname) || (a.hash && a.pathname === location.pathname)) { return; }
        if (a.href !== location.href) { busy(); }
    });
    window.addEventListener('pageshow', ready); // also when the Back button brings the old page back

    if (window.Blazor && window.Blazor.addEventListener) {
        window.Blazor.addEventListener('enhancedload', function () {
            ready();
            showNarrow();
            readClock();
            popReady();
            lastLoad = Date.now();
            const first = document.querySelector('main [autofocus]'); // the browser only does this on a full load
            if (first) { first.focus(); }
            if (tip) { tip.remove(); tip = null; }
        });
    }
})();

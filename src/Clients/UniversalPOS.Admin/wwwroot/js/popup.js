// Pop-up forms (docs/SPRINT-33.md). Every form has its own page and works there without this script. A link marked data-popup-link
// opens that page's form over the list instead, and saving brings the owner back to the same place on the list.
//   <template data-popup-head data-title="Edit brand" data-size="mid|wide">one line under the title</template>
//   data-popup-part     what of the page goes in the pop-up; with data-tab="Name" the parts become tabs
//   data-popup-cancel   closes it
//   data-popup-done     the words of "Saved": they show at the bottom of the list
//   data-row="id"      on a row: a double click or double tap anywhere on it opens its .row-link; the row is green after it was saved
(function () {
    'use strict';
    let open = null; // { box, url, before: Map(form, what it held), typed }
    let shown = 0; // when it opened
    let starting = false;
    let after = null; // what to show once the list is fresh: { y, and after a save: id, words }

    const guid = /[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}/gi;
    const text = function (form) { return new URLSearchParams(new FormData(form)).toString(); };
    const button = function (className, words) {
        const b = document.createElement('button');
        b.type = 'button';
        b.className = className;
        b.textContent = words;
        return b;
    };

    function dirty() {
        return !!open && (open.typed || Array.from(open.before).some(function (f) { return f[0].isConnected && text(f[0]) !== f[1]; }));
    }

    function close() {
        if (!open) { return; }
        const box = open.box, from = open.from;
        open = null;
        box.close();
        box.remove();
        if (from && from.isConnected) { from.focus({ preventScroll: true }); }
    }

    // Asks first when something was typed.
    function leave(then) {
        if (!dirty()) { then(); return; }
        const ask = document.createElement('dialog');
        ask.className = 'popup popup--ask';
        ask.dataset.page = '';
        ask.setAttribute('aria-labelledby', 'popup-ask');
        const head = document.createElement('div'), title = document.createElement('h2'), note = document.createElement('p');
        head.className = 'popup-head';
        title.className = 'popup-title';
        title.id = 'popup-ask';
        title.textContent = 'Leave without saving?';
        note.textContent = 'What you typed here is not saved yet.';
        const words = document.createElement('div');
        words.append(title, note);
        head.append(words);
        const foot = document.createElement('div'), go = button('btn btn-secondary', 'Leave'), stay = button('btn btn-primary', 'Keep editing');
        foot.className = 'popup-foot';
        foot.append(go, stay);
        ask.append(head, foot);
        const end = function () { ask.close(); ask.remove(); };
        stay.addEventListener('click', end);
        go.addEventListener('click', function () { end(); then(); });
        ask.addEventListener('cancel', function (e) { e.preventDefault(); end(); });
        document.body.append(ask);
        ask.showModal();
        stay.focus();
    }

    // Out of a second step first (the list of products in the category form), then out of the pop-up.
    function back() {
        const step = open.box.querySelector('form[data-picking] [data-pick-back]');
        if (step) { step.click(); } else { leave(close); }
    }

    function busy(on) {
        if (on) { document.documentElement.dataset.busy = '1'; } else { window.dispatchEvent(new Event('tm:ready')); }
    }

    function say(words, wrong) {
        document.querySelectorAll('.toast').forEach(function (t) { t.remove(); });
        const toast = document.createElement('div'), mark = document.createElement('img'), line = document.createElement('span');
        toast.className = 'toast';
        toast.setAttribute('role', wrong ? 'alert' : 'status');
        mark.className = 'icon icon--pic';
        mark.src = wrong ? '/icons/ic_warning.svg' : '/icons/ic_success.svg';
        mark.alt = '';
        line.textContent = words;
        toast.append(mark, line);
        document.body.append(toast);
        setTimeout(function () { toast.remove(); }, 6500);
    }

    // The page as the server made it, or null after a message or a new sign-in.
    async function load(url, options) {
        let answer;
        busy(true);
        try {
            answer = await fetch(url, Object.assign({ credentials: 'same-origin', headers: { Accept: 'text/html' } }, options));
            if (new URL(answer.url).pathname.startsWith('/login')) { location.reload(); return null; }
            const page = new DOMParser().parseFromString(await answer.text(), 'text/html');
            return { url: answer.url, page: page };
        } catch {
            say('No answer from the server. Check your internet and try again.', true);
            return null;
        } finally {
            busy(false);
        }
    }

    function fill(url, page) {
        const head = page.querySelector('template[data-popup-head]'), parts = Array.from(page.querySelectorAll('[data-popup-part]'));
        if (!head || parts.length === 0) { return false; }
        const box = open.box, top = document.createElement('div'), words = document.createElement('div'), body = document.createElement('div');
        const title = document.createElement('h2'), note = document.createElement('p'), shut = button('popup-close', '');
        box.className = 'popup' + (head.dataset.size ? ' popup--' + head.dataset.size : '');
        top.className = 'popup-head';
        body.className = 'popup-body';
        title.className = 'popup-title';
        title.id = 'popup-title';
        title.textContent = head.dataset.title;
        note.append(document.importNode(head.content, true));
        words.append(title);
        if (note.textContent.trim()) { words.append(note); }
        const x = document.createElement('span');
        x.className = 'icon';
        x.textContent = 'close';
        x.setAttribute('aria-hidden', 'true');
        shut.append(x);
        shut.setAttribute('aria-label', 'Close');
        shut.dataset.popupCancel = '';
        top.append(words, shut);
        const own = parts.map(function (p) { return document.importNode(p, true); });
        const tabs = own.filter(function (p) { return p.dataset.tab; });
        body.append.apply(body, own);
        if (tabs.length > 1) {
            const bar = document.createElement('div');
            bar.className = 'segments';
            tabs.forEach(function (p) {
                const b = button('segment', p.dataset.tab);
                b.dataset.popupTab = p.dataset.tab;
                bar.append(b);
            });
            body.prepend(bar);
            const asked = new URL(url).searchParams.get('tab');
            show(body, (tabs.find(function (p) { return p.hasAttribute('data-tab-on') || p.dataset.tab === asked; }) || tabs[0]).dataset.tab);
        }
        const frame = document.createElement('div');
        frame.className = 'popup-frame';
        frame.append(top, body);
        box.replaceChildren(frame);
        open.url = url;
        open.before = new Map(Array.from(body.querySelectorAll('form')).map(function (f) { return [f, text(f)]; }));
        open.typed = false;
        document.dispatchEvent(new CustomEvent('tm:popup'));
        return true;
    }

    function show(body, name) {
        body.querySelectorAll('[data-tab]').forEach(function (p) { p.hidden = p.dataset.tab !== name; });
        body.querySelectorAll('[data-popup-tab]').forEach(function (b) {
            b.classList.toggle('segment--on', b.dataset.popupTab === name);
            b.setAttribute('aria-pressed', String(b.dataset.popupTab === name));
        });
    }

    async function start(link) {
        if (starting) { return; }
        starting = true;
        const got = await load(link.href);
        starting = false;
        if (!got) { return; }
        const fresh = !open;
        if (fresh) {
            const box = document.createElement('dialog');
            box.dataset.page = '';
            box.setAttribute('aria-labelledby', 'popup-title');
            box.addEventListener('cancel', function (e) { e.preventDefault(); back(); }); // Esc, and Back on Android
            document.body.append(box); // shut until it is filled
            open = { box: box, from: link, before: new Map(), typed: false };
        }
        if (!fill(got.url, got.page)) { location.assign(link.href); return; }
        if (fresh) { open.box.showModal(); shown = Date.now(); }
        const first = open.box.querySelector('[autofocus]');
        if (first) { first.focus(); } else { open.box.querySelector('.popup-close').focus(); }
        // On a phone the keyboard would cover half of the form before it was read.
        if (first && matchMedia('(pointer: coarse)').matches) { first.blur(); }
    }

    async function send(form, submitter) {
        const from = open, data = new URLSearchParams(new FormData(form, submitter));
        const got = await load(open.url, { method: 'POST', body: data });
        if (!got || open !== from) { return; }
        const done = got.page.querySelector('[data-popup-done]'), to = new URL(got.url);
        if (to.pathname === location.pathname && to.href !== from.url) { // the list itself says what happened
            close();
            after = { y: 0 };
            go(got.url);
        } else if (done) {
            const id = (to.pathname.match(guid) || []).pop();
            close();
            after = { id: id, y: window.scrollY, words: done.textContent.trim().replace(/\s+/g, ' ') };
            go(location.href);
        } else {
            const at = open.box.querySelector('[data-tab]:not([hidden])');
            if (!fill(from.url, got.page)) { say('It could not be saved. Close this and try again.', true); return; }
            if (at) { show(open.box, at.dataset.tab); }
            open.typed = true;
            open.box.querySelector('.popup-body').scrollTop = 0;
        }
    }

    function go(url) {
        if (window.Blazor && window.Blazor.navigateTo) { window.Blazor.navigateTo(url, { replaceHistoryEntry: true }); } else { location.assign(url); }
    }

    if (window.Blazor && window.Blazor.addEventListener) {
        window.Blazor.addEventListener('enhancedload', function () {
            if (!after) { return; }
            const was = after;
            after = null;
            window.scrollTo(0, was.y);
            if (was.words) { say(was.words); } // only now: a fresh page takes away what the server did not send
            document.querySelectorAll('[data-row]').forEach(function (row) {
                row.classList.toggle('row--fresh', !!was.id && (row.dataset.row === was.id || row.dataset.under === was.id));
            });
        });
    }

    // Rows open with a double click or double tap. One click on the name does nothing, but Enter, a screen reader and Ctrl+click still follow it.
    let last = { row: null, at: 0 }, virtual = false;
    window.addEventListener('pointerdown', function (e) { virtual = e.width === 0 && e.height === 0; }, true);
    window.addEventListener('keydown', function () { virtual = false; }, true);
    window.addEventListener('mousedown', function (e) { // no word marked blue by the second click
        if (e.detail > 1 && e.target.closest && e.target.closest('[data-row]')) { e.preventDefault(); }
    }, true);
    window.addEventListener('click', function (e) {
        const row = e.target.closest && e.target.closest('[data-row]');
        if (!row || e.button !== 0 || e.ctrlKey || e.metaKey || e.shiftKey || e.altKey) { return; }
        const name = row.querySelector('.row-link'), other = e.target.closest('a, button, input, select, label');
        if (!name || e.detail === 0 || virtual || (other && other !== name)) { return; }
        e.preventDefault();
        const twice = last.row === row && (e.detail > 1 || Date.now() - last.at < 500);
        last = twice ? { row: null, at: 0 } : { row: row, at: Date.now() };
        if (twice) { name.click(); }
    }, true);

    // Before Blazor's own listener, which follows links.
    document.addEventListener('click', function (e) {
        if (e.defaultPrevented || !e.target.closest || e.button !== 0 || e.ctrlKey || e.metaKey || e.shiftKey || e.altKey) { return; }
        if (e.target.closest('[data-popup-cancel]') && open) { e.preventDefault(); leave(close); return; }
        const tab = e.target.closest('[data-popup-tab]');
        if (tab && open) {
            leave(function () {
                open.before.forEach(function (_, form) { form.reset(); });
                open.typed = false;
                show(open.box, tab.dataset.popupTab);
            });
            return;
        }
        const link = e.target.closest('a[data-popup-link]');
        if (link) {
            e.preventDefault();
            e.stopPropagation();
            if (open) { leave(function () { start(link); }); } else { start(link); }
            return;
        }
        if (open && e.target.closest('.popup a[href]')) { // another page
            const href = e.target.closest('a').href;
            e.preventDefault();
            e.stopPropagation();
            leave(function () { close(); go(href); });
            return;
        }
        if (open && e.target === open.box) { // beside it; not the last click of a double click
            if (e.detail > 1 || Date.now() - shown < 300) { return; }
            const r = open.box.getBoundingClientRect();
            if (e.clientX < r.left || e.clientX > r.right || e.clientY < r.top || e.clientY > r.bottom) { back(); }
            return;
        }
    }, true);

    // portal.js has already marked the form as sent, so a second press does nothing.
    document.addEventListener('submit', function (e) {
        if (!open || !open.box.contains(e.target) || e.defaultPrevented) { return; }
        e.preventDefault();
        send(e.target, e.submitter);
    }, true);
})();

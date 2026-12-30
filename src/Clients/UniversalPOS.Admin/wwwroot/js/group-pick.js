// A new category or brand from inside a product form (docs/SPRINT-44.md): button[data-group-new="id of the list"]. A small pop-up asks the name, over the
// form, which stays as it is. The name becomes the chosen one of the list and goes along in the form's own box, so nothing is saved before the product is.
(function () {
    'use strict';
    const between = ' › ';
    const make = function (tag, className, words) {
        const e = document.createElement(tag);
        if (className) { e.className = className; }
        if (words) { e.textContent = words; }
        return e;
    };
    const typedBox = function (list) { return list.closest('.field').querySelector('.group-typed'); };

    function choose(list, name) {
        const typed = name.toLowerCase(), all = Array.from(list.options).filter(function (o) { return o.value && o.value !== 'new'; });
        const pathOf = function (o) { return o.textContent.trim().toLowerCase(); };
        const known = all.find(function (o) { return pathOf(o) === typed; }) || all.find(function (o) { return pathOf(o).split(between).pop() === typed; });
        let mine = Array.from(list.options).find(function (o) { return o.value === 'new'; });
        if (!known) {
            if (!mine) { mine = make('option'); mine.value = 'new'; list.append(mine); }
            mine.textContent = name;
        }
        list.value = known ? known.value : 'new';
        list.dispatchEvent(new Event('change', { bubbles: true }));
    }

    function ask(button) {
        const list = document.getElementById(button.dataset.groupNew), kind = button.dataset.kind;
        const box = make('dialog', 'popup popup--ask'), head = make('div', 'popup-head'), words = make('div'), title = make('h2', 'popup-title', 'New ' + kind);
        const body = make('div', 'popup-body'), field = make('label', 'field'), name = make('input', 'input');
        const foot = make('div', 'popup-foot'), no = make('button', 'btn btn-secondary', 'Cancel'), yes = make('button', 'btn btn-primary', 'Add ' + kind);
        title.id = 'group-new-title';
        box.setAttribute('aria-labelledby', title.id);
        box.dataset.page = '';
        words.append(title, make('p', '', button.dataset.note));
        head.append(words);
        name.maxLength = 100;
        name.autocomplete = 'off';
        field.append(make('span', 'field-label', 'Name'), name);
        body.append(field);
        no.type = yes.type = 'button';
        foot.append(no, yes);
        box.append(head, body, foot);
        const end = function () { box.close(); box.remove(); button.focus({ preventScroll: true }); };
        const add = function () {
            const typed = name.value.trim();
            if (!typed) { name.focus(); return; }
            choose(list, typed);
            end();
        };
        no.addEventListener('click', end);
        yes.addEventListener('click', add);
        name.addEventListener('keydown', function (e) { if (e.key === 'Enter') { e.preventDefault(); e.stopPropagation(); add(); } });
        box.addEventListener('cancel', function (e) { e.preventDefault(); end(); });
        document.body.append(box);
        box.showModal();
        name.focus();
    }

    // Choosing from a long list (docs/SPRINT-46.md): button[data-group-open="id of the list"]. The rules are those of ChoiceTree.cs in the app: what is
    // inside another shows once that one is opened; a search looks at whole paths and opens what it finds.
    const plain = function (words) { return words.normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase(); };

    function tree(list) {
        const all = Array.from(list.options).filter(function (o) { return o.value; })
            .map(function (o) { const path = o.textContent.trim(); return { id: o.value, path: path, name: path, plain: plain(path), inside: [], under: null }; });
        const byPath = new Map(all.map(function (n) { return [n.path.toLowerCase(), n]; }));
        all.forEach(function (n) {
            const cut = n.path.lastIndexOf(between), above = cut > 0 ? byPath.get(n.path.slice(0, cut).toLowerCase()) : null;
            if (above) { n.under = above; n.name = n.path.slice(cut + between.length); above.inside.push(n); }
        });
        return all;
    }

    function openList(button) {
        const list = document.getElementById(button.dataset.groupOpen), all = tree(list);
        const box = make('dialog', 'popup popup--ask popup--pick'), head = make('div', 'popup-head'), title = make('h2', 'popup-title', button.dataset.title);
        const shut = make('button', 'popup-close', '×'), search = make('input', 'input pick-search'), rows = make('div', 'pick-rows');
        let turned = new Set();
        title.id = 'group-open-title';
        title.tabIndex = -1;
        box.setAttribute('aria-labelledby', title.id);
        box.dataset.page = '';
        shut.type = 'button';
        shut.setAttribute('aria-label', 'Close without choosing');
        head.append(title, shut);
        search.type = 'search';
        search.placeholder = button.dataset.search;
        search.setAttribute('aria-label', button.dataset.search);
        search.autocomplete = 'off';
        box.append(head, search, rows);

        const end = function () { box.close(); box.remove(); button.focus({ preventScroll: true }); };
        const take = function (id) {
            if (list.value !== id) { list.value = id; list.dispatchEvent(new Event('change', { bubbles: true })); }
            end();
        };
        const words = function () { return plain(search.value).split(/\s+/).filter(Boolean); };
        const fits = function (n) { return words().every(function (w) { return n.plain.includes(w); }); };
        const shown = function (n) { return fits(n) || n.inside.some(shown); };
        const row = function (text, depth, on) {
            const r = make('button', 'pick-row' + (on ? ' pick-row--on' : ''), text);
            r.type = 'button';
            r.dataset.depth = depth;
            if (on) { r.setAttribute('aria-current', 'true'); }
            rows.append(r);
            return r;
        };
        const add = function (n, depth) {
            if (!shown(n)) { return; }
            const inside = n.inside.filter(shown);
            if (inside.length === 0) { row(n.name, depth, n.id === list.value).addEventListener('click', function () { take(n.id); }); return; }
            const open = turned.has(n.id) !== words().length > 0, group = row(n.name, depth, false);
            group.classList.add('pick-row--group');
            group.dataset.id = n.id;
            group.setAttribute('aria-expanded', open);
            group.addEventListener('click', function () {
                if (!turned.delete(n.id)) { turned.add(n.id); }
                const at = rows.scrollTop;
                show();
                rows.scrollTop = at;
                rows.querySelector('[data-id="' + n.id + '"]').focus({ preventScroll: true });
            });
            if (!open) { return; }
            if (fits(n)) { row('Just ' + n.name, depth + 1, n.id === list.value).addEventListener('click', function () { take(n.id); }); }
            inside.forEach(function (one) { add(one, depth + 1); });
        };
        const show = function () {
            rows.textContent = '';
            if (words().length === 0) { row(button.dataset.none, 0, !list.value).addEventListener('click', function () { take(''); }); }
            all.filter(function (n) { return !n.under; }).forEach(function (n) { add(n, 0); });
            if (rows.children.length === 0) {
                const maker = button.parentElement.querySelector('[data-group-new]');
                rows.append(make('p', 'pick-empty', maker ? 'No ' + maker.dataset.kind + ' like that. Close this and use + to add it.' : 'Nothing like that.'));
            }
        };
        const start = function () {
            turned = new Set();
            if (words().length > 0) { return; }
            const now = all.find(function (n) { return n.id === list.value; });
            for (let n = now && now.inside.length === 0 ? now.under : now; n; n = n.under) { turned.add(n.id); }
        };

        shut.addEventListener('click', end);
        search.addEventListener('input', function () { start(); show(); rows.scrollTop = 0; });
        box.addEventListener('keydown', function (e) {
            const lines = Array.from(rows.querySelectorAll('.pick-row')), at = lines.indexOf(document.activeElement);
            if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
                e.preventDefault();
                const to = at + (e.key === 'ArrowDown' ? 1 : -1);
                (to < 0 ? search : lines[Math.min(to, lines.length - 1)] || search).focus();
            } else if (e.key === 'Enter' && e.target === search) {
                e.preventDefault();
                const left = lines.filter(function (r) { return !r.matches('.pick-row--group'); });
                if (words().length > 0 && left.length === 1) { left[0].click(); }
            }
        });
        box.addEventListener('cancel', function (e) { e.preventDefault(); end(); });
        box.addEventListener('click', function (e) { if (e.target === box) { end(); } });
        start();
        show();
        document.body.append(box);
        box.showModal();
        // On a phone the keyboard would hide half of the list.
        (matchMedia('(pointer: fine)').matches ? search : title).focus();
        const chosen = rows.querySelector('.pick-row--on');
        if (chosen) { chosen.scrollIntoView({ block: 'center' }); }
    }

    function sayChosen(list) {
        const button = document.querySelector('[data-group-open="' + list.id + '"]'), now = list.selectedOptions[0];
        if (!button || !now) { return; }
        const words = button.querySelector('.pick-now');
        words.textContent = now.textContent.trim();
        words.classList.toggle('pick-none', !list.value);
    }
    const sayAll = function () { document.querySelectorAll('.pick-list').forEach(sayChosen); };
    document.addEventListener('reset', function () { setTimeout(sayAll); });
    window.addEventListener('pageshow', sayAll); // the browser may bring back an earlier choice

    document.addEventListener('click', function (e) {
        if (!e.target.closest) { return; }
        const maker = e.target.closest('[data-group-new]'), opener = e.target.closest('[data-group-open]');
        if (maker) { ask(maker); } else if (opener) { openList(opener); }
    });

    // Only the chosen new name is sent.
    document.addEventListener('change', function (e) {
        if (e.target.matches('.pick-list')) { sayChosen(e.target); }
        const box = e.target.matches('select') && e.target.closest('.field') && typedBox(e.target);
        if (box) { box.value = e.target.value === 'new' ? e.target.selectedOptions[0].textContent : ''; }
    });
})();

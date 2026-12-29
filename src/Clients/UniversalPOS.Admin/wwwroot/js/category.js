// The category form (docs/SPRINT-33.md): sub-categories are typed in a list, and products without a category are ticked in a second
// step of the same form. Nothing is saved before the form is sent. Names that go to the server: sub.{id} = name, put.{category id} = product id.
(function () {
    'use strict';
    const count = function (n) { return n === 1 ? '1 product' : n.toLocaleString('en-US') + ' products'; };
    const puts = function (form, id) { return Array.from(form.querySelectorAll('input[data-put]')).filter(function (p) { return !id || p.name === 'put.' + id; }); };

    function words(form) {
        const total = Number(form.dataset.without), left = total - puts(form).length;
        form.querySelectorAll('[data-sub]').forEach(function (line) {
            const had = Number(line.dataset.had || 0), chosen = puts(form, line.dataset.sub).length, own = line.dataset.sub === form.dataset.groupForm;
            line.querySelector('[data-sub-count]').textContent = chosen > 0 ? (had > 0 ? count(had) + ', and ' + chosen.toLocaleString('en-US') + ' more' : count(chosen) + ' chosen')
                : had > 0 ? count(had)
                : !own ? 'No products yet'
                : total === 0 ? 'None. Every product has a category.' : 'None. Choose from ' + left.toLocaleString('en-US') + ' without a category.';
            const pick = line.querySelector('[data-pick]');
            pick.hidden = left <= 0 && chosen === 0;
            pick.textContent = chosen > 0 ? 'Change' : had > 0 ? 'Add products' : 'Choose products';
        });
        const name = form.querySelector('[name=name]').value.trim();
        form.querySelectorAll('[data-own-name]').forEach(function (s) { s.textContent = name ? 'Products in ' + name + ' itself' : 'Products in it'; });
    }

    function addSub(form) {
        const box = form.querySelector('[data-sub-new]'), name = box.value.trim(), id = box.name.slice(4);
        if (!name) { box.focus(); return; }
        const line = form.querySelector('template[data-sub-line]').content.firstElementChild.cloneNode(true);
        line.dataset.sub = id;
        line.querySelector('strong').textContent = name;
        line.querySelector('[data-sub-remove]').setAttribute('aria-label', 'Take ' + name + ' off');
        const field = line.querySelector('input[type=hidden]');
        field.name = 'sub.' + id;
        field.value = name;
        const row = box.closest('.line');
        row.before(line);
        const ids = form.dataset.newIds.split(' ').filter(Boolean), next = ids.shift();
        form.dataset.newIds = ids.join(' ');
        box.value = '';
        if (next) { box.name = 'sub.' + next; box.focus(); } else { row.remove(); }
        words(form);
    }

    // Second step: the list of products
    function rows(form) { return Array.from(form.querySelectorAll('[data-pick-rows] [data-product]')); }

    function tally(form) {
        const picker = form.querySelector('[data-picker]'), n = picker.chosen.size;
        picker.querySelector('[data-pick-count]').textContent = n.toLocaleString('en-US');
        const use = picker.querySelector('[data-pick-use]');
        use.textContent = n === 0 ? 'Use none' : n === 1 ? 'Use 1 product' : 'Use ' + n.toLocaleString('en-US') + ' products';
    }

    function draw(form) {
        const picker = form.querySelector('[data-picker]'), typed = picker.querySelector('[data-pick-search]').value.trim().toLowerCase();
        const elsewhere = new Set(puts(form).filter(function (p) { return p.name !== 'put.' + picker.dataset.target; }).map(function (p) { return p.value; }));
        let shown = 0;
        rows(form).forEach(function (row) {
            const box = row.querySelector('input'), there = elsewhere.has(box.value);
            box.checked = picker.chosen.has(box.value);
            row.classList.toggle('line--on', box.checked);
            row.hidden = there || !row.textContent.toLowerCase().includes(typed);
            shown += row.hidden ? 0 : 1;
        });
        picker.querySelector('[data-pick-none]').hidden = shown > 0;
        tally(form);
    }

    function openPicker(form, id, name) {
        const picker = form.querySelector('[data-picker]');
        picker.dataset.target = id;
        picker.chosen = new Set(puts(form, id).map(function (p) { return p.value; }));
        picker.querySelector('[data-pick-title]').textContent = name ? 'Products for ' + name : 'Choose products';
        picker.querySelector('[data-pick-search]').value = '';
        form.dataset.picking = '1';
        picker.hidden = false;
        if (form.dataset.more) { search(form); }
        draw(form);
        const body = form.closest('.popup-body');
        if (body) { body.scrollTop = 0; } else { picker.scrollIntoView({ block: 'nearest' }); }
    }

    function closePicker(form) {
        const picker = form.querySelector('[data-picker]');
        delete form.dataset.picking;
        picker.hidden = true;
        words(form);
        const line = form.querySelector('[data-sub="' + picker.dataset.target + '"] [data-pick]');
        if (line) { line.focus(); }
    }

    // More products than fit on the page: the server searches.
    let asked = 0;
    async function search(form) {
        const mine = ++asked, typed = form.querySelector('[data-pick-search]').value.trim();
        try {
            const answer = await fetch(form.dataset.find.replace('find=', 'find=' + encodeURIComponent(typed)), { credentials: 'same-origin' });
            const page = new DOMParser().parseFromString(await answer.text(), 'text/html'), list = page.querySelector('[data-pick-rows]');
            if (mine !== asked || !list) { return; }
            form.querySelector('[data-pick-rows]').replaceChildren.apply(form.querySelector('[data-pick-rows]'), Array.from(list.children).map(function (c) { return document.importNode(c, true); }));
            draw(form);
        } catch { /* the list stays as it was; the next key tries again */ }
    }

    let wait = null;
    document.addEventListener('input', function (e) {
        const form = e.target.closest && e.target.closest('form[data-group-form]');
        if (!form) { return; }
        if (e.target.name === 'name') { words(form); }
        if (e.target.matches('[data-pick-search]')) {
            draw(form);
            if (form.dataset.more) { clearTimeout(wait); wait = setTimeout(function () { search(form); }, 300); }
        }
    });

    document.addEventListener('change', function (e) {
        const row = e.target.closest && e.target.closest('[data-product]');
        if (!row) { return; }
        const form = row.closest('form'), chosen = form.querySelector('[data-picker]').chosen;
        if (e.target.checked) { chosen.add(e.target.value); } else { chosen.delete(e.target.value); }
        draw(form);
    });

    document.addEventListener('click', function (e) {
        const form = e.target.closest && e.target.closest('form[data-group-form]');
        if (!form) { return; }
        const pick = e.target.closest('[data-pick]');
        if (e.target.closest('[data-sub-add]')) { addSub(form); }
        if (e.target.closest('[data-sub-remove]')) {
            const line = e.target.closest('[data-sub]');
            puts(form, line.dataset.sub).forEach(function (p) { p.remove(); });
            line.remove();
            words(form);
        }
        if (pick) {
            const line = pick.closest('[data-sub]'), own = line.dataset.sub === form.dataset.groupForm;
            openPicker(form, line.dataset.sub, own ? form.querySelector('[name=name]').value.trim() : line.querySelector('strong').textContent);
        }
        if (e.target.closest('[data-pick-back]')) { closePicker(form); }
        if (e.target.closest('[data-pick-all]')) {
            const picker = form.querySelector('[data-picker]');
            rows(form).filter(function (r) { return !r.hidden; }).forEach(function (r) { picker.chosen.add(r.querySelector('input').value); });
            draw(form);
        }
        if (e.target.closest('[data-pick-use]')) {
            const picker = form.querySelector('[data-picker]');
            puts(form, picker.dataset.target).forEach(function (p) { p.remove(); });
            picker.chosen.forEach(function (id) {
                const field = document.createElement('input');
                field.type = 'hidden';
                field.name = 'put.' + picker.dataset.target;
                field.value = id;
                field.dataset.put = '';
                form.append(field);
            });
            closePicker(form);
        }
    });

    // Enter adds the typed sub-category, and in the product search it does nothing: neither may send the form.
    document.addEventListener('keydown', function (e) {
        if (e.key !== 'Enter' || !e.target.matches) { return; }
        if (e.target.matches('[data-sub-new]') && e.target.value.trim()) { e.preventDefault(); addSub(e.target.form); }
        if (e.target.matches('[data-pick-search]')) { e.preventDefault(); }
    });

    function ready() { document.querySelectorAll('form[data-group-form]').forEach(function (form) { if (form.dataset.newIds !== undefined) { words(form); } }); }
    ready();
    document.addEventListener('tm:popup', ready);
    if (window.Blazor && window.Blazor.addEventListener) { window.Blazor.addEventListener('enhancedload', ready); }
})();

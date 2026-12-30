// A new category or brand from inside a product form (docs/SPRINT-44.md): button[data-group-new="id of the list"]. A small pop-up asks the name, over the
// form, which stays as it is. The name becomes the chosen one of the list and goes along in the form's own box, so nothing is saved before the product is.
(function () {
    'use strict';
    const make = function (tag, className, words) {
        const e = document.createElement(tag);
        if (className) { e.className = className; }
        if (words) { e.textContent = words; }
        return e;
    };
    const typedBox = function (list) { return list.closest('.field').querySelector('.group-typed'); };

    function choose(list, name) {
        const known = Array.from(list.options).find(function (o) { return o.value && o.value !== 'new' && o.textContent.trim().toLowerCase() === name.toLowerCase(); });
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

    document.addEventListener('click', function (e) {
        const button = e.target.closest && e.target.closest('[data-group-new]');
        if (button) { ask(button); }
    });

    // Only the chosen new name is sent.
    document.addEventListener('change', function (e) {
        const box = e.target.matches('select') && e.target.closest('.field') && typedBox(e.target);
        if (box) { box.value = e.target.value === 'new' ? e.target.selectedOptions[0].textContent : ''; }
    });
})();

// A long form asked in steps inside the pop-up (docs/SPRINT-44.md). Without this file, and on the form's own page, all steps show at once.
//   form[data-steps]          data-steps-title="Add product to": the title once a choice with data-step-name is made
//   [data-step="Question?"]   one step; data-step-on on the form = the one to start with
//   [data-step-back], [data-step-next], [data-step-send], and [data-popup-cancel] on the first step
(function () {
    'use strict';
    const form = function () { return document.querySelector('.popup[data-page] form[data-steps]'); };
    const steps = function (f) { return Array.from(f.querySelectorAll('[data-step]')); };
    const at = function (f) { return steps(f).findIndex(function (s) { return !s.hidden; }); };

    function show(f, n, focus) {
        const all = steps(f), last = n === all.length - 1, box = f.closest('.popup');
        all.forEach(function (s, i) { s.hidden = i !== n; });
        f.querySelector('[data-step-back]').hidden = n === 0;
        f.querySelector('[data-popup-cancel]').hidden = n > 0;
        f.querySelector('[data-step-next]').hidden = last;
        f.querySelector('[data-step-send]').hidden = !last;
        const name = f.querySelector('[data-step-name]:checked'), title = box.querySelector('.popup-title');
        if (name && n > 0) { title.textContent = f.dataset.stepsTitle + ' ' + name.dataset.stepName; } else if (f.dataset.plain) { title.textContent = f.dataset.plain; }
        f.dataset.plain = f.dataset.plain || title.textContent;
        if (all.length > 1) {
            box.querySelector('.popup-head p').textContent = 'Step ' + (n + 1) + ' of ' + all.length + ' · ' + all[n].dataset.step;
            box.querySelectorAll('.step-bar i').forEach(function (i, x) { i.classList.toggle('on', x <= n); });
        }
        box.querySelector('.popup-body').scrollTop = 0;
        if (!focus) { return; }
        const first = all[n].querySelector('input:checked, input:not([type=hidden]):not([type=checkbox]), select');
        if (first && matchMedia('(pointer: fine)').matches) { first.focus(); } else { title.tabIndex = -1; title.focus(); }
    }

    function next(f) {
        const n = at(f), boxes = Array.from(steps(f)[n].querySelectorAll('input, select, textarea'));
        const wrong = boxes.find(function (b) { return !b.checkValidity(); });
        if (wrong) { wrong.reportValidity(); return; }
        show(f, n + 1, true);
    }

    document.addEventListener('tm:popup', function () {
        const f = form();
        if (!f) { return; }
        const all = steps(f);
        if (all.length > 1) {
            const bar = document.createElement('div');
            bar.className = 'step-bar';
            bar.setAttribute('aria-hidden', 'true');
            all.forEach(function () { bar.append(document.createElement('i')); });
            f.closest('.popup-frame').querySelector('.popup-head').after(bar);
        }
        show(f, Math.max(0, all.findIndex(function (s) { return s.dataset.step === f.dataset.stepOn; })), false);
    });

    document.addEventListener('click', function (e) {
        const f = form();
        if (!f || !e.target.closest) { return; }
        if (e.target.closest('[data-step-next]')) { next(f); }
        if (e.target.closest('[data-step-back]')) { show(f, at(f) - 1, true); }
    });

    // Enter goes on instead of sending a form that is not finished. In a barcode box it goes to the next box (js/portal.js).
    document.addEventListener('keydown', function (e) {
        const f = form();
        if (e.key !== 'Enter' || !f || !f.contains(e.target) || !e.target.matches('input:not([data-next])') || at(f) === steps(f).length - 1) { return; }
        e.preventDefault();
        next(f);
    }, true);
})();

// The picture of a product (docs/SPRINT-41.md). A photo is made small here, in the browser, before it is sent. Only the card is
// loaded again afterwards, so what is typed in the product's own form stays.
(function () {
    'use strict';
    const SIDE = 480, GOOD = 60 * 1024;

    const load = async function (file) {
        const shot = await createImageBitmap(file); // turns a phone's photo the right way up
        const scale = Math.min(1, SIDE / Math.max(shot.width, shot.height));
        const canvas = document.createElement('canvas');
        canvas.width = Math.max(1, Math.round(shot.width * scale));
        canvas.height = Math.max(1, Math.round(shot.height * scale));
        const pen = canvas.getContext('2d');
        pen.fillStyle = '#fff'; // see-through places of a PNG
        pen.fillRect(0, 0, canvas.width, canvas.height);
        pen.imageSmoothingQuality = 'high';
        pen.drawImage(shot, 0, 0, canvas.width, canvas.height);
        shot.close();
        let small = null;
        for (const quality of [0.82, 0.7, 0.55, 0.4]) {
            small = await new Promise(function (done) { canvas.toBlob(done, 'image/jpeg', quality); });
            if (small && small.size <= GOOD) { break; }
        }
        return small;
    };

    function busy(card, words) {
        card.querySelector('[data-picture-said]').textContent = '';
        card.querySelector('[data-picture-choose]').textContent = words;
        card.querySelector('[data-picture-file]').disabled = true;
        const remove = card.querySelector('[data-picture-remove]');
        if (remove) { remove.disabled = true; }
    }

    async function send(card, address, picture, words) {
        const was = card.querySelector('[data-picture-choose]').textContent;
        busy(card, words);
        try {
            const form = new FormData(card);
            if (picture) { form.set('picture', await picture(), 'picture.jpg'); }
            const answer = await fetch(address, { method: 'POST', body: form, redirect: 'error' });
            if (!answer.ok) { throw { said: answer.status < 500 ? await answer.text() : '' }; }
            const page = await fetch(location.href, { headers: { accept: 'text/html' } });
            const fresh = new DOMParser().parseFromString(await page.text(), 'text/html').querySelector('form[data-picture]');
            if (!fresh) { location.reload(); return; }
            card.replaceWith(document.adoptNode(fresh));
            watch(fresh);
            fresh.querySelector('[data-picture-file]').focus({ preventScroll: true });
        } catch (e) {
            card.querySelector('[data-picture-choose]').textContent = was;
            card.querySelector('[data-picture-file]').disabled = false;
            const remove = card.querySelector('[data-picture-remove]');
            if (remove) { remove.disabled = false; }
            card.querySelector('[data-picture-said]').textContent = e.said || 'The picture was not saved. Check your internet and try again.';
        }
    }

    // While it comes from a counter there are words in its place, and other words when none could send it.
    function watch(root) {
        root.querySelectorAll('[data-picture-shown]').forEach(function (img) {
            const card = img.closest('[data-picture]');
            const here = function () { card.querySelector('[data-picture-wait]').hidden = true; };
            const away = function () {
                here();
                img.hidden = true;
                card.querySelector('[data-picture-away]').hidden = false;
            };
            if (img.complete) { if (img.naturalWidth) { here(); } else { away(); } return; }
            img.addEventListener('load', here);
            img.addEventListener('error', away);
        });
    }

    document.addEventListener('change', function (e) {
        if (!e.target.matches('[data-picture-file]') || !e.target.files.length) { return; }
        const file = e.target.files[0], card = e.target.closest('[data-picture]');
        e.target.value = '';
        send(card, card.getAttribute('action'), async function () {
            const small = await load(file).catch(function () { return null; });
            if (!small) { throw { said: 'This file can\'t be opened as a picture. Choose a JPG or PNG photo.' }; }
            return small;
        }, 'Sending…');
    });

    document.addEventListener('click', function (e) {
        const remove = e.target.closest('[data-picture-remove]');
        if (!remove) { return; }
        if (!remove.dataset.sure) {
            remove.dataset.sure = '1';
            remove.textContent = 'Yes, remove it from every counter';
            return;
        }
        const card = remove.closest('[data-picture]');
        send(card, card.getAttribute('action') + '/remove', null, 'Removing…');
    });

    document.addEventListener('submit', function (e) { if (e.target.matches('form[data-picture]')) { e.preventDefault(); } });
    watch(document);
    if (window.Blazor && Blazor.addEventListener) { Blazor.addEventListener('enhancedload', function () { watch(document); }); }
})();

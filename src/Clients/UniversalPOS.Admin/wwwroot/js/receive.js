// Receive delivery (docs/SPRINT-32.md) and New transfer (docs/SPRINT-37.md): scan one barcode after another, with a scanner or the camera; the list is kept on the server while typing.
// The form works without this file: a barcode can be typed in every item box, and "Finish later" keeps the list.
(function () {
    'use strict';
    const readerFile = document.currentScript.dataset.reader;
    const form = function () { return document.querySelector('form[data-receive]'); };
    const rows = function () { return Array.from(form().querySelectorAll('tbody[data-grow] > tr')); };
    const itemBox = function (row) { return row.querySelector('[data-item]'); };

    // The same product read as UPC-A (12 digits) or EAN-13 (a zero in front) is the same code.
    function plain(code) {
        const c = code.trim().toLowerCase();
        return /^\d{8,14}$/.test(c) ? c.replace(/^0+/, '') : c;
    }

    // Every barcode and label of the page, read once per page.
    let book = null, bookOf = null;
    function lookUp() {
        const list = document.getElementById('items');
        if (book && bookOf === list) { return book; }
        bookOf = list;
        book = { codes: new Map(), labels: new Set(), names: new Set(), counter: new Map() };
        Array.from(list.options).forEach(function (o) {
            book.labels.add(o.value.toLowerCase());
            book.names.add(o.value.split(' · ')[0].toLowerCase());
            o.dataset.codes.split('\n').filter(Boolean).forEach(function (c) { book.codes.set(plain(c), o.value); });
        });
        Array.from(document.getElementById('counter-items').options).forEach(function (o) {
            o.dataset.codes.split('\n').filter(Boolean).forEach(function (c) { book.counter.set(plain(c), o.value); });
        });
        return book;
    }

    function say(text, kind, undo) {
        document.querySelectorAll('[data-scan-said]').forEach(function (p) {
            p.className = 'scan-said' + (kind ? ' scan-said--' + kind : '');
            p.replaceChildren(text);
            if (undo && !p.closest('dialog')) { p.append(undo); }
        });
    }

    function count() {
        const n = rows().filter(function (r) { return itemBox(r).value.trim(); }).length;
        return n === 1 ? '1 item on the list.' : n + ' items on the list.';
    }

    function changed(box) { box.dispatchEvent(new Event('input', { bubbles: true })); } // grows the list and keeps it

    function mark(row) {
        rows().forEach(function (r) { r.classList.toggle('line--here', r === row); });
        row.scrollIntoView({ block: 'nearest' });
    }

    /** One scanned or typed code. Returns what happened: "added", "ask", "there" or "no". */
    function scan(code) {
        code = code.trim();
        if (!code) { return 'no'; }
        const known = lookUp(), label = known.codes.get(plain(code)) || (known.labels.has(code.toLowerCase()) ? code : null);
        if (!label && known.counter.has(plain(code))) {
            say(known.counter.get(plain(code)) + ' has serial numbers. ' + (form().dataset.serials || 'Receive it on a counter, where they are scanned.'), 'warn');
            return 'no';
        }

        const value = label || code;
        const there = rows().find(function (r) { return plain(itemBox(r).value) === plain(value) || known.codes.get(plain(itemBox(r).value)) === value; });
        if (there) {
            mark(there);
            say('Already on the list: ' + value + '. Type how many came in its Quantity.', 'warn');
            return 'there';
        }

        if (!label && form().dataset.unknown) { // a transfer: only what the branch has
            say(code + ' ' + form().dataset.unknown, 'warn');
            return 'no';
        }

        if (!label && document.getElementById('ask-new')) {
            ask(code);
            return 'ask';
        }

        const row = rows().find(function (r) { return Array.from(r.querySelectorAll('input')).every(function (b) { return !b.value.trim(); }); });
        if (!row) {
            say('The list is full (' + rows().length + ' lines). Save this one, then start another.', 'warn');
            return 'no';
        }

        itemBox(row).value = value;
        changed(itemBox(row));
        check(row);
        mark(row);
        if (label) { say('Added: ' + label + '. ' + count(), 'ok'); } else { say('Added ' + code + ', which is not in your products yet. ' + count(), 'warn'); }
        return label ? 'added' : 'new';
    }

    // Not a product yet: add it now, or skip it and scan on. A scanner may be faster than the answer, so they wait in line.
    let asking = [];
    const store = function (name, value) { if (value) { sessionStorage.setItem(name, value); } else { sessionStorage.removeItem(name); } };
    function ask(code) {
        if (!asking.some(function (c) { return plain(c) === plain(code); })) { asking.push(code); }
        showAsk();
    }

    function showAsk() {
        const dialog = document.getElementById('ask-new');
        dialog.querySelector('[data-ask-code]').textContent = asking[0];
        dialog.querySelector('[data-ask-add]').dataset.code = asking[0];
        dialog.querySelector('[data-ask-more]').textContent = asking.length > 1 ? 'Then ' + (asking.length - 1) + ' more that you scanned.' : '';
        if (dialog.open) { return; }
        dialog.querySelector('fieldset').disabled = false;
        dialog.dataset.start = '';
        dialog.showModal();
        dialog.querySelector('[data-popup-first]').focus();
    }

    // Scanning goes on while the question stands.
    let typed = '';
    document.addEventListener('keydown', function (e) {
        const dialog = document.getElementById('ask-new');
        if (!dialog || !dialog.open || !dialog.contains(e.target)) { typed = ''; return; }
        if (e.key.length === 1 && e.key !== ' ' && !e.ctrlKey && !e.metaKey) { typed += e.key; return; }
        if (e.key !== 'Enter') { return; }
        if (typed.length > 3) { e.preventDefault(); scan(typed); }
        typed = '';
    }, true);

    document.addEventListener('close', function (e) {
        if (e.target.id === 'ask-new') {
            const added = e.target.dataset.adding;
            delete e.target.dataset.adding;
            const code = asking.shift();
            if (added) { return; }
            say('Skipped ' + code + '. ' + count());
            if (asking.length) { showAsk(); }
        } else if (e.target.id === 'new-item' && !e.target.open) {
            goOn(); // cancelled: back to scanning
        }
    }, true);

    // After the new product is added the page comes back from the server, so what was going on is noted for it.
    function goOn() {
        const camera = sessionStorage.getItem('tm_scan_camera') === '1';
        const more = JSON.parse(sessionStorage.getItem('tm_scan_more') || '[]');
        store('tm_scan_camera');
        store('tm_scan_more');
        if (camera) { form().querySelector('[data-scan-camera]').click(); }
        if (more.length) { asking = more; showAsk(); }
    }

    // How much of the item the sending branch has.
    function showStock(row) {
        const place = row.querySelector('[data-stock-here]');
        if (!place) { return; }
        const known = lookUp(), typed = itemBox(row).value.trim(), label = known.codes.get(plain(typed)) || typed;
        const item = Array.from(document.getElementById('items').options).find(function (o) { return o.value.toLowerCase() === label.toLowerCase(); });
        place.textContent = item ? item.dataset.stock : typed ? 'Not on the list' : '';
    }

    // A line that is none of the products gets a button to add it.
    function check(row) {
        showStock(row);
        const known = lookUp(), typed = itemBox(row).value.trim().toLowerCase();
        const missing = typed !== '' && !known.labels.has(typed) && !known.names.has(typed) && !known.codes.has(plain(typed)) && !known.counter.has(plain(typed));
        const note = row.querySelector('[data-line-new]');
        if (!missing) {
            if (note) { note.remove(); }
            return;
        }
        if (note || !document.getElementById('new-item')) { return; }
        const p = document.createElement('p'), b = document.createElement('button');
        p.className = 'line-new';
        p.dataset.lineNew = '';
        b.type = 'button';
        b.className = 'btn btn-secondary btn-small';
        b.dataset.popup = 'new-item';
        b.textContent = 'Add product';
        p.append('Not in your products yet.', b);
        itemBox(row).closest('td').append(p);
    }

    function number() {
        rows().forEach(function (r, i) {
            r.querySelectorAll('input').forEach(function (b) { b.name = b.name.replace(/\d+$/, String(i)); });
        });
    }

    function remove(row) {
        const body = row.parentElement, after = row.nextElementSibling, name = itemBox(row).value.trim();
        if (!after) { // the empty line at the end stays
            row.querySelectorAll('input').forEach(function (b) { b.value = ''; });
            check(row);
            keepSoon();
            return;
        }
        row.remove();
        number();
        keepSoon();
        if (!name) { return; }
        const undo = document.createElement('button');
        undo.type = 'button';
        undo.className = 'btn btn-secondary btn-small';
        undo.textContent = 'Undo';
        undo.addEventListener('click', function () {
            body.insertBefore(row, after.parentElement === body ? after : body.lastElementChild);
            number();
            keepSoon();
            mark(row);
            say('Back on the list: ' + name + '.', 'ok');
        });
        say('Removed ' + name + '.', '', undo);
    }

    document.addEventListener('click', function (e) {
        if (!e.target.closest) { return; }
        const x = e.target.closest('[data-line-remove]');
        if (x) { remove(x.closest('tr')); }
        if (e.target.closest('[data-scan-camera]')) { openCamera(); }
        if (e.target.closest('[data-ask-add]')) { // js/portal.js has just opened the form on top
            const dialog = document.getElementById('ask-new'), view = document.getElementById('scan-camera');
            store('tm_scan_camera', view.open ? '1' : '');
            store('tm_scan_more', asking.length > 1 ? JSON.stringify(asking.slice(1)) : '');
            dialog.dataset.adding = '1';
            dialog.close();
            if (view.open) { view.close(); }
        }
        if (e.target.closest('[data-scan-light]')) { light(); }

        // "Throw away" asks on the button itself: the second press does it.
        const away = e.target.closest('form[data-ask] button');
        if (away && !away.dataset.sure) {
            e.preventDefault();
            const text = away.textContent;
            away.dataset.sure = '1';
            away.textContent = 'Yes, throw it away';
            setTimeout(function () { delete away.dataset.sure; away.textContent = text; }, 5000);
        }
    });

    // First on the way down, so a scan never moves on to the next box or sends the form.
    document.addEventListener('keydown', function (e) {
        if (e.key !== 'Enter' || !e.target.matches || !form() || !form().contains(e.target)) { return; }
        const box = e.target;
        if (box.matches('[data-scan-box]')) {
            e.preventDefault();
            scan(box.value);
            box.value = '';
        } else if (box.matches('[name^="quantity."], [name^="cost."]')) {
            const found = codeAtEnd(box.value.trim());
            if (found) { // scanned while the cursor stood in a number box: give back what was typed before it
                e.preventDefault();
                box.value = box.value.trim().slice(0, -found.length);
                changed(box);
                scan(found);
            }
        }
    }, true);

    /** The barcode at the end of a number that is too long to be a quantity or a cost, such as 5 followed by 4801234567897. */
    function codeAtEnd(text) {
        if (!/^[\d.]{8,}$/.test(text)) { return null; }
        const known = lookUp().codes;
        for (let i = 0; i <= text.length - 8; i++) {
            if (/^\d+$/.test(text.slice(i)) && known.has(plain(text.slice(i)))) { return text.slice(i); }
        }
        return [13, 12].map(function (n) { return text.slice(-n); }).find(function (c) {
            if (!/^\d{12,13}$/.test(c)) { return false; }
            const sum = Array.from(c).reverse().reduce(function (a, d, at) { return a + Number(d) * (at % 2 ? 3 : 1); }, 0);
            return sum % 10 === 0; // the check digit fits
        }) || null;
    }

    document.addEventListener('change', function (e) {
        const row = e.target.matches && e.target.matches('[data-item]') && e.target.closest('tr');
        if (row) { check(row); }
        if (e.target.form && e.target.form === form()) { keepSoon(); }
    });
    document.addEventListener('input', function (e) {
        if (e.target.form && e.target.form === form() && !e.target.matches('[data-scan-box]')) { keepSoon(); }
    });

    // Keep the list on the server: a moment after the last change, one at a time.
    let timer = null, sending = false, again = false, stopped = false;
    function keepSoon(wait) {
        clearTimeout(timer);
        timer = setTimeout(keep, wait || 1200);
    }

    function kept(text, warn) {
        const place = document.querySelector('[data-kept]');
        if (!place) { return; }
        place.textContent = text;
        place.classList.toggle('scan-said--warn', !!warn);
    }

    async function keep() {
        const f = form();
        if (!f || !f.dataset.keep || stopped || f.dataset.sent) { return; }
        if (sending) { again = true; return; }
        sending = true;
        const data = new FormData(f);
        let wait = 0;
        try {
            const answer = await fetch(f.dataset.keep, { method: 'POST', body: new URLSearchParams(data), credentials: 'same-origin' });
            const text = await answer.text();
            if (form() !== f) { return; }
            if (answer.redirected || answer.status === 401) {
                kept('Not kept: you are signed out. Sign in on another tab, then change something here.', true);
            } else if (answer.status === 409) {
                stopped = true; // typing on would write over what the other device added
                kept(text, true);
            } else if (answer.ok) {
                kept(text === 'kept' ? 'Kept ' + new Intl.DateTimeFormat('en-US', { hour: 'numeric', minute: '2-digit' }).format(new Date()) + '. Not in the stock yet.' : '');
            } else {
                throw new Error(String(answer.status));
            }
        } catch {
            kept('Not kept yet: no connection. Trying again.', true);
            wait = 10000;
        } finally {
            sending = false;
            if (again || wait) { again = false; keepSoon(wait); }
        }
    }

    // The camera
    let stream = null, looking = 0, sound = null;
    async function openCamera() {
        const dialog = document.getElementById('scan-camera'), video = dialog.querySelector('[data-scan-video]');
        dialog.querySelector('[data-scan-last]').replaceChildren();
        const turn = ++looking;
        say('Starting the camera…');
        try { sound = sound || new AudioContext(); } catch { sound = null; }
        try {
            const got = await navigator.mediaDevices.getUserMedia({ audio: false, video: { facingMode: { ideal: 'environment' }, width: { ideal: 1280 }, height: { ideal: 720 } } });
            if (turn !== looking || !dialog.open) { got.getTracks().forEach(function (t) { t.stop(); }); return; }
            stream = got;
            video.srcObject = got;
            await video.play();
            const can = got.getVideoTracks()[0].getCapabilities ? got.getVideoTracks()[0].getCapabilities() : {};
            dialog.querySelector('[data-scan-light]').hidden = !can.torch;
            const read = await reader();
            if (turn !== looking) { return; }
            say('Hold a barcode in the frame.');
            look(turn, video, read, dialog);
        } catch (problem) {
            if (turn !== looking) { return; }
            say(problem.name === 'NotAllowedError' ? 'The camera is blocked for this page. Allow it in your browser\'s site settings, then try again.'
                : problem.name === 'NotFoundError' ? 'No camera found on this device.'
                    : 'The camera did not start. Close other apps that use it, then try again.', 'warn');
        }
    }

    function closeCamera() {
        looking++;
        if (stream) { stream.getTracks().forEach(function (t) { t.stop(); }); }
        stream = null;
        const lamp = document.querySelector('[data-scan-light]');
        if (lamp) { lamp.hidden = true; lamp.setAttribute('aria-pressed', 'false'); }
    }

    async function light() {
        const lamp = document.querySelector('[data-scan-light]'), on = lamp.getAttribute('aria-pressed') !== 'true';
        try {
            await stream.getVideoTracks()[0].applyConstraints({ advanced: [{ torch: on }] });
            lamp.setAttribute('aria-pressed', String(on));
        } catch { lamp.hidden = true; }
    }

    // The browser's own reader where there is one (Android), otherwise ZXing, fetched only then.
    const kinds = ['ean_13', 'ean_8', 'upc_a', 'upc_e', 'code_128', 'code_39', 'itf'];
    async function reader() {
        if ('BarcodeDetector' in window) {
            const can = await window.BarcodeDetector.getSupportedFormats().catch(function () { return []; });
            if (can.includes('ean_13')) {
                const own = new window.BarcodeDetector({ formats: kinds.filter(function (k) { return can.includes(k); }) });
                return async function (canvas) { const found = await own.detect(canvas); return found.length ? found[0].rawValue : null; };
            }
        }
        if (!window.ZXing) {
            await new Promise(function (done, failed) {
                const s = document.createElement('script');
                s.src = readerFile;
                s.onload = done;
                s.onerror = failed;
                document.head.append(s);
            });
        }
        const Z = window.ZXing, engine = new Z.MultiFormatReader();
        engine.setHints(new Map([[Z.DecodeHintType.POSSIBLE_FORMATS, [Z.BarcodeFormat.EAN_13, Z.BarcodeFormat.EAN_8, Z.BarcodeFormat.UPC_A, Z.BarcodeFormat.UPC_E,
            Z.BarcodeFormat.CODE_128, Z.BarcodeFormat.CODE_39, Z.BarcodeFormat.ITF]], [Z.DecodeHintType.TRY_HARDER, true]]));
        return async function (canvas) {
            try {
                return engine.decodeWithState(new Z.BinaryBitmap(new Z.HybridBinarizer(new Z.HTMLCanvasElementLuminanceSource(canvas)))).getText();
            } catch { return null; } // nothing readable in this picture
        };
    }

    async function look(turn, video, read, dialog) {
        const canvas = document.createElement('canvas'), pen = canvas.getContext('2d', { willReadFrequently: true });
        let last = '', times = 0, done = '', gone = 0;
        while (turn === looking) {
            const question = document.getElementById('ask-new');
            if (video.videoWidth && !(question && question.open)) {
                // The part inside the frame, a little wider.
                const w = video.videoWidth, h = video.videoHeight, sh = Math.round(h * 0.6);
                canvas.width = Math.min(w, 1000);
                canvas.height = Math.round(sh * canvas.width / w);
                pen.drawImage(video, 0, (h - sh) / 2, w, sh, 0, 0, canvas.width, canvas.height);
                const code = await read(canvas).catch(function () { return null; });
                if (turn !== looking) { return; }
                times = code && code === last ? times + 1 : 1;
                last = code || last;
                // Twice the same before it counts; the one just read has to leave the picture first.
                if (!code) { if (++gone > 8) { done = last = ''; } } else { gone = 0; }
                if (code && times === 2 && code !== done) {
                    done = code;
                    seen(scan(code), dialog);
                }
            }
            await new Promise(function (r) { setTimeout(r, 90); });
        }
    }

    function seen(what, dialog) {
        beep(what === 'added');
        if (navigator.vibrate) { navigator.vibrate(what === 'added' ? 60 : [60, 60, 60]); }
        if (what !== 'added') { return; }
        const list = dialog.querySelector('[data-scan-last]'), line = document.createElement('li');
        const filled = rows().filter(function (r) { return itemBox(r).value.trim(); });
        line.textContent = itemBox(document.querySelector('tr.line--here') || filled[filled.length - 1]).value;
        list.prepend(line);
        while (list.children.length > 4) { list.lastElementChild.remove(); }
    }

    function beep(good) {
        if (!sound) { return; }
        const tone = sound.createOscillator(), volume = sound.createGain();
        tone.frequency.value = good ? 1500 : 420;
        volume.gain.value = 0.12;
        tone.connect(volume).connect(sound.destination);
        tone.start();
        tone.stop(sound.currentTime + (good ? 0.09 : 0.25));
    }

    document.addEventListener('close', function (e) {
        if (e.target.id !== 'scan-camera') { return; }
        closeCamera();
        // Ready for a scanner; on a phone this would only bring up the keyboard.
        if (matchMedia('(pointer: fine)').matches) { document.querySelector('[data-scan-box]').focus({ preventScroll: true }); }
    }, true);
    document.addEventListener('visibilitychange', function () {
        const dialog = document.getElementById('scan-camera');
        if (document.hidden && dialog && dialog.open) { dialog.close(); }
    });

    let shown = null;
    function start() {
        const f = form();
        if (!f || f === shown && !f.querySelector('[data-scan]').hidden) { return; }
        shown = f;
        stopped = false;
        book = null;
        closeCamera();
        f.querySelector('[data-scan]').hidden = false;
        f.querySelector('[data-scan-camera]').hidden = !(navigator.mediaDevices && navigator.mediaDevices.getUserMedia);
        f.querySelectorAll('[data-line-remove]').forEach(function (b) { b.hidden = false; });
        rows().forEach(check);
        asking = [];
        const adding = document.getElementById('new-item');
        if (!adding || !adding.open) { goOn(); }
    }

    start();
    if (window.Blazor && window.Blazor.addEventListener) { window.Blazor.addEventListener('enhancedload', start); }
})();

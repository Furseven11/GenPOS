// Receive delivery (docs/SPRINT-32.md) and New transfer (docs/SPRINT-37.md): scan one barcode after another, with a scanner or the camera; the list is kept on the server while typing.
// The form works without this file: a barcode can be typed in every item box, and "Finish later" keeps the list.
(function () {
    'use strict';
    const readerFile = document.currentScript.dataset.reader;
    const form = function () { return document.querySelector('form[data-receive]'); };
    const rows = function () { return Array.from(form().querySelectorAll('tbody[data-grow] > tr')); };
    const itemBox = function (row) { return row.querySelector('[data-item]'); };
    const boxes = function (row) { return Array.from(row.querySelectorAll('input:not([type=checkbox]), textarea')); };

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
        book = { codes: new Map(), labels: new Map(), names: new Set(), units: new Map(), elsewhere: new Map() };
        Array.from(list.options).forEach(function (o) {
            book.labels.set(o.value.toLowerCase(), o);
            book.names.add(o.value.split(' · ')[0].toLowerCase());
            o.dataset.codes.split('\n').filter(Boolean).forEach(function (c) { book.codes.set(plain(c), o.value); });
        });
        const others = document.getElementById('elsewhere'); // items of other services, by barcode and by name
        Array.from(others ? others.options : []).forEach(function (o) {
            const at = { name: o.value, in: o.dataset.in };
            o.dataset.codes.split('\n').filter(Boolean).concat(o.value).forEach(function (c) { book.elsewhere.set(plain(c), at); });
        });
        const units = document.getElementById('units'); // a transfer: what the branch has, so a unit's serial finds its item
        Array.from(units ? units.options : []).forEach(function (o) {
            o.value.split(' / ').forEach(function (c) { book.units.set(c, { text: o.value, product: o.dataset.product }); });
        });
        return book;
    }

    /** An item that another service uses, not this one. */
    function notHere(other) {
        const here = form().dataset.here;
        return other.name + ' is in ' + other.in + ', not in ' + here + '. Receive it there, or open the product and tick ' + here + ' under Used in.';
    }

    /** @param {Element} [undo] A button after the words; in the camera's pop-up its copy presses it. */
    function say(text, kind, undo) {
        document.querySelectorAll('[data-scan-said]').forEach(function (p) {
            p.className = 'scan-said' + (kind ? ' scan-said--' + kind : '');
            p.replaceChildren(text);
            if (!undo) { return; }
            if (!p.closest('dialog')) { p.append(undo); return; }
            const copy = undo.cloneNode(true);
            copy.addEventListener('click', function () { undo.click(); });
            p.append(copy);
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
        if (taking && !taking.isConnected) { taking = null; }
        const other = label ? null : known.elsewhere.get(plain(code));
        if (other) { say(notHere(other), 'warn'); return 'no'; }
        if (!label && taking) { return addSerial(taking, code); }
        const unit = label ? null : known.units.get(clean(code));
        if (unit) { return addUnit(unit, code); }

        const value = label || code;
        const there = rows().find(function (r) { return plain(itemBox(r).value) === plain(value) || known.codes.get(plain(itemBox(r).value)) === value; });
        if (there) {
            if (kindOf(there)) { take(there); return 'item'; }
            take(null);
            mark(there);
            const again = there.querySelector('[name^="expires."]') ? document.createElement('button') : undefined;
            if (again) { // the same item with a second expiration date has a line of its own
                again.type = 'button';
                again.className = 'btn btn-secondary btn-small';
                again.textContent = 'Another expiration date';
                again.addEventListener('click', function () { put(value, label); });
            }
            say('Already on the list: ' + value + '. Type how many came in its Quantity.', 'warn', again);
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

        return put(value, label);
    }

    /** On the first empty line. */
    function put(value, label) {
        const row = rows().find(function (r) { return boxes(r).every(function (b) { return !b.value.trim(); }); });
        if (!row) {
            say('The list is full (' + rows().length + ' lines). Save this one, then start another.', 'warn');
            return 'no';
        }

        itemBox(row).value = value;
        changed(itemBox(row));
        check(row);
        latest = value;
        if (kindOf(row)) { take(row); return 'added'; }
        take(null);
        mark(row);
        if (label) { say('Added: ' + label + '. ' + count(), 'ok'); } else { say('Added ' + value + ', which is not in your products yet. ' + count(), 'warn'); }
        return label ? 'added' : 'new';
    }

    // Serial numbers (docs/SPRINT-38.md). After an item that has them, every scan is the serial number of one unit, until Done or another product.
    let taking = null, latest = '';
    const clean = function (code) { return code.replace(/\s/g, '').toUpperCase(); };
    const serialBox = function (row) { return row.querySelector('[data-serials]'); };
    const item = function (row) {
        const known = lookUp(), typed = itemBox(row).value.trim();
        return known.labels.get((known.codes.get(plain(typed)) || typed).toLowerCase());
    };
    const kindOf = function (row) { const o = item(row); return o ? o.dataset.serials || '' : ''; };
    const serialsOf = function (row) {
        const both = kindOf(row) === 'DualImei';
        return serialBox(row).value.split(both ? /\n/ : /[\n,;]/).map(function (l) {
            return both ? l.trim().split(/[\s/,;|]+/).filter(Boolean).map(clean).join(' / ') : clean(l);
        }).filter(Boolean);
    };

    function wrongImei(code) {
        if (!/^\d{15}$/.test(code)) { return 'An IMEI has 15 digits.'; }
        const sum = Array.from(code).reduce(function (a, d, i) { const x = Number(d) * (i % 2 ? 2 : 1); return a + (x > 9 ? x - 9 : x); }, 0);
        return sum % 10 ? code + ' is not a valid IMEI. Scan it again.' : '';
    }

    function take(row) {
        taking = row;
        document.querySelectorAll('[data-scan-box]').forEach(function (b) { b.placeholder = row ? 'Scan a serial number' : 'Scan or type a barcode'; });
        if (!row) { return; }
        row.querySelector('[data-line-serials]').open = true;
        mark(row);
        askSerial('Scan the ' + (kindOf(row) === 'Serial' ? 'serial number' : 'IMEI') + ' of each unit: ' + itemBox(row).value.split(' · ')[0] + '.', '');
    }

    function askSerial(text, kind) {
        const done = document.createElement('button');
        done.type = 'button';
        done.className = 'btn btn-secondary btn-small';
        done.textContent = 'Done';
        done.addEventListener('click', function () { take(null); say(count(), 'ok'); toScan(); });
        say(text, kind, done);
    }

    function toScan() { if (matchMedia('(pointer: fine)').matches) { document.querySelector('[data-scan-box]').focus({ preventScroll: true }); } }

    /** One unit of the line's item. A phone with two IMEIs takes two scans, unless the branch's own list knows the pair. */
    function addSerial(row, scanned) {
        const kind = kindOf(row), code = clean(scanned), name = itemBox(row).value.split(' · ')[0], known = lookUp();
        const wrong = kind === 'Serial' ? '' : wrongImei(code);
        if (wrong) { askSerial(wrong + ' For another product, press Done first.', 'warn'); return 'no'; }
        const twice = rows().some(function (r) { return kindOf(r) && item(r).dataset.product === item(row).dataset.product && serialsOf(r).some(function (s) { return s.split(' / ').includes(code); }); });
        if (twice) { askSerial(code + ' is already on the list.', 'warn'); return 'there'; }
        const list = serialsOf(row), half = kind === 'DualImei' && list.length && !list[list.length - 1].includes(' / ');
        let text = code;
        if (document.getElementById('units')) {
            const unit = known.units.get(code);
            if (!unit || unit.product !== item(row).dataset.product) { askSerial(code + ' is not a unit of ' + name + ' in stock here.', 'warn'); return 'no'; }
            text = unit.text;
        }
        if (half) { list[list.length - 1] += ' / ' + code; } else { list.push(text); }
        serialBox(row).value = list.join('\n') + '\n';
        changed(serialBox(row));
        latest = text;
        const waits = kind === 'DualImei' && !list[list.length - 1].includes(' / ');
        askSerial(waits ? 'Now the second IMEI of this phone.' : list.length + (list.length === 1 ? ' unit' : ' units') + ' of ' + name + '. Scan the next one.', 'ok');
        return 'added';
    }

    /** A unit the branch has, scanned before its item: the item comes along. */
    function addUnit(unit, code) {
        const label = Array.from(lookUp().labels.values()).filter(function (o) { return o.dataset.product === unit.product; })
            .sort(function (a, b) { return Number(a.dataset.factor) - Number(b.dataset.factor); })[0];
        const there = rows().find(function (r) { const o = item(r); return o && o.dataset.product === unit.product; });
        if (there) { take(there); } else if (!label || scan(label.value) !== 'added') { return 'no'; }
        return addSerial(taking, code);
    }

    // The boxes under a line: there for an item with serial numbers only, and only then sent.
    function showSerials(row) {
        const place = row.querySelector('[data-line-serials]'), box = serialBox(row), kind = kindOf(row);
        if (!place) { return; }
        box.disabled = !kind;
        place.hidden = !kind;
        place.querySelector('[data-serial-scan]').hidden = !kind;
        if (!kind) { if (taking === row) { take(null); } return; }
        const pick = place.querySelector('[data-unit-pick]'), product = item(row).dataset.product;
        if (document.getElementById('units') && pick.dataset.product !== product) {
            pick.dataset.product = product;
            const units = Array.from(document.getElementById('units').options).filter(function (o) { return o.dataset.product === product; });
            pick.replaceChildren.apply(pick, units.slice(0, 100).map(function (o) {
                const line = document.createElement('label'), tick = document.createElement('input'), text = document.createElement('span');
                line.className = 'check';
                tick.type = 'checkbox';
                tick.value = o.value;
                tick.dataset.unit = '';
                tick.dataset.skip = '';
                text.className = 'serial';
                text.textContent = o.value;
                line.append(tick, text);
                return line;
            }));
            if (units.length > 100) { pick.append('and ' + (units.length - 100) + ' more: scan or type them.'); }
            pick.hidden = false;
            place.classList.add('line-serials--pick');
        }
        countSerials(row);
    }

    function countSerials(row) {
        const list = serialsOf(row), kind = kindOf(row), quantity = row.querySelector('[name^="quantity."]'), factor = Number(item(row).dataset.factor) || 1;
        const auto = list.length ? String(Math.round(list.length / factor * 10000) / 10000) : '';
        if (!quantity.value.trim() || quantity.value === row.dataset.auto) { quantity.value = auto; row.dataset.auto = auto; }
        const units = Math.round(Number(quantity.value.replace(/,/g, '')) * factor * 10000) / 10000, place = row.querySelector('[data-line-serials]');
        const seen = new Set(), twice = list.find(function (s) { return s.split(' / ').some(function (c) { return seen.size === seen.add(c).size; }); });
        const bad = kind === 'Serial' ? '' : list.map(function (s) {
            const two = s.split(' / ');
            return two.length > (kind === 'DualImei' ? 2 : 1) ? 'One phone per row.' : two.map(wrongImei).find(Boolean) || '';
        }).find(Boolean) || '';
        const said = place.querySelector('[data-serial-said]');
        place.querySelector('[data-serial-title]').textContent = 'Serial numbers: ' + list.length + (units > 0 ? ' of ' + units : '');
        said.textContent = bad || (twice ? twice + ' is on the list twice.' : units < list.length ? 'There are more serial numbers than units.'
            : units > list.length && document.getElementById('units') ? 'Choose the units that go, or scan them.' : units > list.length ? (units - list.length) + ' without a serial number. You can add them later.' : '');
        said.classList.toggle('scan-said--warn', !!bad || !!twice || units < list.length);
        place.querySelectorAll('[data-unit]').forEach(function (t) { t.checked = list.includes(t.value); });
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
        showAfter(row, item);
    }

    // To another service: what both have once the items are moved.
    function showAfter(row, item) {
        const place = row.querySelector('[data-stock-after]'), to = document.querySelector('[data-move-to]');
        if (!place) { return; }
        const moved = Number(row.querySelector('[name^="quantity."]').value.replace(/,/g, '')) * (item ? Number(item.dataset.factor) || 1 : 1);
        place.classList.remove('stock-here--low');
        place.textContent = '';
        if (!item || !to || !(moved > 0)) { return; }
        const has = new Map(item.dataset.has.split(' ').map(function (p) { const x = p.split(':'); return [x[0], Number(x[1])]; }));
        const from = document.querySelector('form[method="get"] [name="service"]');
        const left = Math.round((has.get(from.value) - moved) * 10000) / 10000, there = Math.round(((has.get(to.value) || 0) + moved) * 10000) / 10000;
        place.classList.toggle('stock-here--low', left < 0);
        place.textContent = left < 0 ? 'More than there is' : from.selectedOptions[0].textContent + ' ' + left + ', ' + to.selectedOptions[0].textContent + ' ' + there + ' ' + item.dataset.base;
    }

    ['input', 'change'].forEach(function (kind) {
        document.addEventListener(kind, function (e) {
            if (!(e.target instanceof Element) || !form() || !form().dataset.move) { return; }
            if (e.target.matches('[data-move-to]')) { rows().forEach(showStock); } else if (e.target.closest('tbody[data-grow] > tr')) { showStock(e.target.closest('tr')); }
        });
    });

    // A line that is none of the products gets a button to add it.
    function check(row) {
        showStock(row);
        showSerials(row);
        const known = lookUp(), typed = itemBox(row).value.trim().toLowerCase();
        const missing = typed !== '' && !known.labels.has(typed) && !known.names.has(typed) && !known.codes.has(plain(typed));
        const note = row.querySelector('[data-line-new]');
        if (!missing) {
            if (note) { note.remove(); }
            return;
        }
        const other = known.elsewhere.get(plain(typed));
        if (note && !!note.querySelector('button') === !other) { return; }
        if (note) { note.remove(); }
        if (!other && !document.getElementById('new-item')) { return; }
        const p = document.createElement('p'), b = document.createElement('button');
        p.className = 'line-new';
        p.dataset.lineNew = '';
        b.type = 'button';
        b.className = 'btn btn-secondary btn-small';
        b.dataset.popup = 'new-item';
        b.textContent = 'Add product';
        if (other) { p.append(notHere(other)); } else { p.append('Not in your products yet.', b); }
        itemBox(row).closest('td').append(p);
    }

    function number() {
        rows().forEach(function (r, i) {
            boxes(r).forEach(function (b) { b.name = b.name.replace(/\d+$/, String(i)); });
        });
    }

    function remove(row) {
        const body = row.parentElement, after = row.nextElementSibling, name = itemBox(row).value.trim();
        if (taking === row) { take(null); }
        if (!after) { // the empty line at the end stays
            boxes(row).forEach(function (b) { b.value = ''; });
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
        const more = e.target.closest('[data-serial-scan]');
        if (more) { take(more.closest('tr')); form().querySelector('[data-scan]').scrollIntoView({ block: 'nearest' }); toScan(); }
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
        } else if (box.matches('[data-item]')) {
            check(box.closest('tr'));
            if (kindOf(box.closest('tr'))) { // the next scan is a serial number, not the quantity
                e.preventDefault();
                changed(box);
                take(box.closest('tr'));
                toScan();
            }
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
        if (e.target.matches && e.target.matches('[data-unit]')) { // ticked on the branch's own list
            const line = e.target.closest('tr'), list = serialsOf(line).filter(function (s) { return s !== e.target.value; });
            if (e.target.checked) { list.push(e.target.value); }
            serialBox(line).value = list.length ? list.join('\n') + '\n' : '';
            changed(serialBox(line));
        }
        if (e.target.form && e.target.form === form()) { keepSoon(); }
    });
    document.addEventListener('input', function (e) {
        const line = e.target.matches && e.target.matches('[data-serials], [name^="quantity."]') && e.target.closest('form[data-receive] tr');
        if (line && kindOf(line)) { countSerials(line); }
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
    let stream = null, looking = 0, sound = null, into = null; // into: the one box of another form that the next barcode is for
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
                    latest = '';
                    if (into) {
                        into.value = code;
                        into.dispatchEvent(new Event('input', { bubbles: true }));
                        beep(true);
                        dialog.close();
                        return;
                    }
                    seen(scan(code), dialog);
                }
            }
            await new Promise(function (r) { setTimeout(r, 90); });
        }
    }

    function seen(what, dialog) {
        const good = what === 'added' || what === 'item';
        beep(good);
        if (navigator.vibrate) { navigator.vibrate(good ? 60 : [60, 60, 60]); }
        if (what !== 'added') { return; }
        const list = dialog.querySelector('[data-scan-last]'), line = document.createElement('li');
        line.textContent = latest;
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
        if (into) { into.focus({ preventScroll: true }); into = null; return; }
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
        taking = null;
        rows().forEach(check);
        asking = [];
        const adding = document.getElementById('new-item');
        if (!adding || !adding.open) { goOn(); }
    }

    // The camera for one barcode box of another form, such as Add product (data-scan-into="the box's id").
    function offer() {
        const can = !!(navigator.mediaDevices && navigator.mediaDevices.getUserMedia);
        document.querySelectorAll('[data-scan-into]').forEach(function (b) { b.hidden = !can; });
    }

    document.addEventListener('click', function (e) {
        const button = e.target.closest && e.target.closest('[data-scan-into]');
        if (!button) { return; }
        const box = (button.closest('dialog') || document).querySelector('#' + button.dataset.scanInto);
        document.getElementById('scan-camera').showModal();
        into = box;
        openCamera();
    });
    document.addEventListener('tm:popup', offer);
    offer();

    start();
    if (window.Blazor && window.Blazor.addEventListener) { window.Blazor.addEventListener('enhancedload', function () { start(); offer(); }); }
})();

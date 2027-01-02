// The page customers order on for a store (docs/SPRINT-48.md). /s/… is a store's poster, /o/… is one customer's order.
// Texts from the store are only ever put in as text, never as HTML.
(function () {
  'use strict';
  const [, kind, secret] = location.pathname.split('/');
  const base = '/' + kind + '/' + secret;
  const app = document.getElementById('app'), sheetBox = document.getElementById('sheet');
  const MAX_LINES = 30, MAX_EACH = 50, PAGE = 60;

  // ---- Small helpers ----
  const paths = {
    back: 'M19 12H5M11 6l-6 6 6 6', close: 'M6 6l12 12M18 6L6 18', right: 'M9 5l7 7-7 7', check: 'M5 12.5l4.500 4.500L19 7.500', plus: 'M12 5v14M5 12h14',
    pin: 'M12 21s7-6.500 7-11.500a7 7 0 0 0-14 0C5 14.500 12 21 12 21zM12 7.500a2.300 2.300 0 1 0 0 4.600a2.300 2.300 0 0 0 0-4.600',
    search: 'M11 4a7 7 0 1 0 0 14a7 7 0 0 0 0-14M16.200 16.200L21 21', box: 'M4 8l8-4 8 4v8l-8 4-8-4V8zM4 8l8 4 8-4M12 12v8', warning: 'M12 4L2.500 20h19L12 4zM12 10v4M12 17v.010',
  };
  function icon(name) {
    const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg'), path = document.createElementNS('http://www.w3.org/2000/svg', 'path');
    svg.setAttribute('viewBox', '0 0 24 24'); svg.setAttribute('class', 'ico'); svg.setAttribute('aria-hidden', 'true');
    path.setAttribute('d', paths[name]); svg.append(path);
    return svg;
  }
  function h(tag, props) {
    const el = document.createElement(tag);
    for (const [k, v] of Object.entries(props || {})) {
      if (v === null || v === undefined || v === false) continue;
      if (k.startsWith('on')) el.addEventListener(k.slice(2), v);
      else if (k === 'class') el.className = v;
      else el.setAttribute(k, v === true ? '' : v);
    }
    for (const c of Array.prototype.slice.call(arguments, 2).flat()) if (c !== null && c !== undefined && c !== false) el.append(c);
    return el;
  }
  const btn = (text, look, onclick, more) => h('button', Object.assign({ type: 'button', class: 'btn ' + (look || ''), onclick }, more), text);
  const peso = n => '₱' + Number(n).toLocaleString('en-US', { minimumFractionDigits: 2, maximumFractionDigits: 2 });
  const add = (lines, f) => lines.reduce((sum, l) => sum + Math.round(f(l) * 100), 0) / 100;
  const hour = m => (Math.floor(m / 60) % 12 || 12) + ':' + String(m % 60).padStart(2, '0') + (m % 1440 < 720 ? ' AM' : ' PM');
  const many = (n, word) => n + ' ' + word + (n === 1 ? '' : 's');

  function keep(box, key, value) {
    try { if (value === null) box.removeItem(key); else box.setItem(key, JSON.stringify(value)); } catch { /* private window: the page works without */ }
  }
  function kept(box, key) {
    try { return JSON.parse(box.getItem(key)); } catch { return null; }
  }
  async function ask(path, body) {
    try {
      const r = await fetch(path, body === undefined ? { cache: 'no-cache' }
        : { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
      let data = null;
      try { data = await r.json(); } catch { /* no words with it */ }
      return { ok: r.ok, status: r.status, data, code: r.ok ? '' : (data && data.code) || (r.status === 429 ? 'busy' : 'failed') };
    } catch {
      return { ok: false, status: 0, data: null, code: 'net' };
    }
  }

  function show() {
    const parts = Array.prototype.slice.call(arguments);
    app.replaceChildren(...parts.filter(Boolean));
    const title = app.querySelector('h1');
    if (title) { title.tabIndex = -1; title.focus({ preventScroll: true }); }
  }
  let before = null;
  function openSheet(title, sub) {
    before = document.activeElement;
    const close = h('button', { type: 'button', 'aria-label': 'Close', onclick: closeSheet }, icon('close'));
    const box = h('div', { class: 'sheet', role: 'dialog', 'aria-modal': 'true', 'aria-label': title },
      h('div', { class: 'head' }, h('div', null, h('h2', null, title), sub && h('p', { class: 'muted' }, sub)), close), Array.prototype.slice.call(arguments, 2));
    sheetBox.replaceChildren(box);
    sheetBox.hidden = false;
    close.focus();
  }
  function closeSheet() {
    sheetBox.hidden = true;
    sheetBox.replaceChildren();
    if (before && before.isConnected) before.focus();
  }
  sheetBox.addEventListener('click', e => { if (e.target === sheetBox) closeSheet(); });
  document.addEventListener('keydown', e => { if (e.key === 'Escape' && !sheetBox.hidden) closeSheet(); });

  const header = (name, back, details) => h('header', { class: 'top' },
    back ? h('button', { type: 'button', class: 'back', 'aria-label': 'Back', onclick: back }, icon('back')) : h('img', { src: '/a/logo.svg', alt: '', width: 28, height: 28 }),
    h('b', null, name), details && h('button', { type: 'button', onclick: details }, 'Store details'));
  const bar = function () { return h('div', { class: 'bar' }, Array.prototype.slice.call(arguments)); };
  const body = function () { return h('main', { class: 'body' }, Array.prototype.slice.call(arguments)); };
  const centre = function () { return h('main', { class: 'centre' }, Array.prototype.slice.call(arguments)); };
  const point = (title, text) => h('div', { class: 'point' }, h('b', null, title), h('div', { class: 'muted' }, text));
  const facts = list => h('dl', { class: 'facts card' }, list.filter(f => f[1]).map(([k, v, small]) => h('div', null, h('dt', null, k), h('dd', null, v, small && h('small', null, small)))));
  function picture(from, name, look) {
    const box = h('span', { class: 'pic ' + (look || '') }, icon('box'));
    if (name) {
      const img = h('img', { src: from + '/photo/' + encodeURIComponent(name), alt: '', loading: 'lazy', decoding: 'async' });
      img.addEventListener('error', () => box.replaceChildren(icon('box')));
      box.replaceChildren(img);
    }
    return box;
  }
  const message = (title, text, more) => show(header('TindahanMate orders'), h('main', { class: 'centre low' }, icon('warning'), h('h1', null, title), h('p', null, text), more && h('p', { class: 'muted' }, more)));

  // ---- A store ----
  let store, branch, catalog = null, tag = 0, group = '', words = '', shown = PAGE, requestId = null;
  let cart = {}; // key -> { key, name, price, quantity, photo, amount }; amount is the store's own sum of the line, missing until the store worked it out
  const cartKey = 'cart:' + secret;
  const lines = () => Object.values(cart);
  const count = () => lines().reduce((n, l) => n + l.quantity, 0);
  const amount = l => l.amount === undefined ? l.price * l.quantity : l.amount; // a store may ask less for many
  const total = () => add(lines(), amount);
  const at = b => base + '/' + b.key;

  function saveCart() {
    requestId = null; // another order than the one sent before
    keep(localStorage, cartKey, count() ? { branch: branch && branch.key, lines: lines() } : null);
  }

  const place = change => h('div', { class: 'place' }, icon('pin'),
    h('div', null, h('b', null, 'Pick up at ' + branch.name), branch.address && h('span', { class: 'muted small' }, branch.address)),
    change !== false && store.branches.length > 1 && btn('Change', 'slim', chooseBranch));
  const storeTop = back => header(store.store, back, aboutStore);

  async function readStore() {
    const r = await ask(base + '/info');
    if (r.ok) {
      store = r.data;
      document.title = store.store;
      if (branch) branch = store.branches.find(b => b.key === branch.key) || branch;
    }
    return r;
  }

  async function startStore() {
    const r = await readStore();
    if (!r.ok) {
      if (r.code === 'off') message('This QR code no longer works', 'The store has replaced it. Please scan the new QR code at the store, or order at the counter.', 'If you already sent an order, open your own order link to see it.');
      else {
        show(header('TindahanMate orders'), h('main', { class: 'centre low' }, icon('warning'), h('h1', null, 'The page could not open'), h('p', null, 'Check your internet and try again.'), btn('Try again', 'blue', startStore)));
      }
      return;
    }
    const saved = kept(localStorage, cartKey);
    if (saved && Array.isArray(saved.lines)) for (const l of saved.lines) cart[l.key] = l;
    branch = store.branches.find(b => saved && b.key === saved.branch && b.state === 'open') || store.branches.find(b => b.key === store.home);
    if (!branch || branch.state !== 'open') { notTaking(); return; }
    if (location.hash === '#details' && count()) { await order(); await toDetails(); } else if (location.hash === '#order' && count()) order(); else items();
  }

  function notTaking() {
    const closed = branch && branch.state === 'closed', others = store.branches.filter(b => b !== branch && b.state === 'open');
    show(storeTop(null), branch && place(false), centre(icon('warning'), h('h1', null, 'This branch is not taking orders now'),
      h('p', null, closed ? 'Orders are taken from ' + hour(branch.opens) + ' to ' + hour(branch.closes) + '.' : others.length ? 'You can still buy at the branch, or order from another one.' : 'You can still buy at the branch.'),
      others.map(b => branchButton(b)), btn('Try again', '', async () => { await readStore(); if (branch && branch.state === 'open') items(); else notTaking(); })));
  }

  function branchButton(b) {
    const open = b.state === 'open';
    return h('button', { type: 'button', class: 'branch', disabled: !open, 'aria-current': b === branch && open ? 'true' : null, onclick: () => moveTo(b) },
      h('span', null, h('b', null, b.name), b.address, b.address && h('br'), h('em', null, open ? 'Open until ' + hour(b.closes) : b.state === 'closed' ? 'Orders from ' + hour(b.opens) + ' to ' + hour(b.closes) : 'Not taking orders now')),
      open && icon(b === branch ? 'check' : 'right'));
  }

  async function chooseBranch() {
    await readStore();
    openSheet('Where will you pick up?', null, store.branches.map(branchButton), h('p', { class: 'muted' }, 'Each branch has its own items and prices. If you change branch, we check your order again.'));
  }

  async function moveTo(b) {
    closeSheet();
    if (b === branch && catalog) return;
    const from = branch;
    if (!count()) { branch = b; catalog = null; saveCart(); items(); return; }
    const r = await check(b);
    if (!r) { branch = b; await readStore(); notTaking(); return; }
    branch = b;
    catalog = null;
    if (r.changed) checked(r, from && from !== b && from.state === 'open' ? from : null, b.name + ' has different prices or items.');
    else { use(r); items(); }
  }

  /** The cart at a branch now: each line with its new price, or why it can't be had. Null when the branch doesn't answer. */
  async function check(b) {
    const r = await ask(at(b) + '/check', { lines: lines().map(l => ({ key: l.key, quantity: l.quantity })) });
    if (!r.ok) return null;
    const result = r.data.lines.map(n => Object.assign({ was: cart[n.key] }, n, { name: n.name || (cart[n.key] || {}).name }));
    return { lines: result, total: r.data.total, changed: result.some(l => l.state !== 'ok' || !l.was || l.was.price !== l.price) };
  }

  function use(r) {
    cart = {};
    for (const l of r.lines) if (l.state === 'ok') cart[l.key] = { key: l.key, name: l.name, price: l.price, quantity: l.quantity, photo: l.photo, amount: l.amount };
    saveCart();
  }

  function checked(r, from, why) {
    const old = Object.assign({}, cart);
    const any = r.lines.some(l => l.state === 'ok');
    show(storeTop(null), place(), body(h('h1', null, 'Please check your order'), h('p', { class: 'muted' }, why),
      h('div', { class: 'card' }, r.lines.map(l => h('div', { class: 'line' + (l.state === 'ok' ? '' : ' out') }, picture(at(branch), l.photo, 's'),
        h('div', { class: 'what' }, h('b', null, l.name), h('span', { class: 'muted' },
          l.state !== 'ok' ? h('span', { class: 'red' }, l.state === 'soldOut' ? 'Sold out here, taken off' : l.state === 'few' ? 'Not that many left, taken off. You can add fewer.' : 'Not sold here, taken off')
            : l.was && l.was.price !== l.price ? ['Was ' + peso(l.was.price) + ', now ', h('span', { class: 'warm' }, peso(l.price))] : l.quantity + ' × ' + peso(l.price))),
        l.state === 'ok' && h('b', null, peso(l.amount)))), h('div', { class: 'sum' }, h('span', null, 'New total'), h('span', null, peso(r.total))))),
    bar(from ? btn('Back to ' + from.name, '', () => { branch = from; catalog = null; cart = old; saveCart(); items(); }) : btn('Add more', '', () => { use(r); items(); }),
      btn('Continue', 'blue', () => { use(r); if (any) order(); else items(); })));
  }

  // ---- Items ----
  async function items() {
    const mine = ++tag;
    if (!catalog) {
      show(storeTop(null), place(), centre(h('p', { class: 'muted' }, 'Getting the items…')));
      const r = await ask(at(branch) + '/items');
      if (mine !== tag) return;
      if (!r.ok) { await readStore(); if (branch.state === 'open') branch.state = 'off'; notTaking(); return; }
      catalog = r.data;
      group = '';
      for (const i of catalog.items) if (cart[i.key]) Object.assign(cart[i.key], { name: i.name, price: i.price, photo: i.photo });
    }

    const box = h('div', { class: 'grid' }), none = h('p', { class: 'muted', hidden: true }, 'No item found.');
    const find = h('input', { type: 'search', 'aria-label': 'Search items', placeholder: 'Search items', value: words, autocomplete: 'off', maxlength: 60 });
    const chips = h('div', { class: 'chips' });
    const foot = h('div', { class: 'bar' });
    const last = kept(localStorage, 'last');
    const more = h('button', { type: 'button', class: 'btn', onclick: () => { shown += PAGE; draw(); } }, 'Show more items');
    const groups = [{ id: '', name: 'All' }].concat(catalog.categories);

    function drawChips() {
      chips.replaceChildren(...groups.map(g => h('button', { type: 'button', 'aria-pressed': String(group === g.id), onclick: () => { group = g.id; shown = PAGE; drawChips(); draw(); } }, g.name)));
    }
    function draw() {
      const wanted = words.trim().toLowerCase().split(/\s+/).filter(Boolean);
      const list = catalog.items.filter(i => (!group || i.category === group) && wanted.every(w => i.name.toLowerCase().includes(w)));
      box.replaceChildren(...list.slice(0, shown).map(tile));
      none.hidden = list.length > 0;
      more.hidden = list.length <= shown;
      drawFoot();
    }
    function tile(i) {
      const q = cart[i.key] ? cart[i.key].quantity : 0;
      const el = h('button', { type: 'button', class: 'tile' + (q ? ' on' : ''), disabled: i.soldOut, 'aria-label': i.name + ', ' + peso(i.price) + (i.soldOut ? ', sold out' : q ? ', ' + q + ' in your order. Add one more' : '. Add') },
        picture(at(branch), i.photo), h('span', { class: 'tag' + (i.soldOut ? ' out' : '') }, i.soldOut ? 'Sold out' : 'Available'),
        h('span', { class: 'in' }, h('span', { class: 'name' }, i.name), h('span', { class: 'foot' }, h('b', null, peso(i.price)),
          !i.soldOut && h('span', { class: 'box' + (q ? ' count' : '') }, q || icon('plus')))));
      el.addEventListener('click', () => {
        const have = cart[i.key];
        if (have ? have.quantity >= MAX_EACH : lines().length >= MAX_LINES) {
          openSheet('That is a big order', null, h('p', null, have ? 'You can order up to ' + MAX_EACH + ' of one item here. For more, ask the store.' : 'You can order up to ' + MAX_LINES + ' different items here. For more, ask the store.'), btn('Close', '', closeSheet));
          return;
        }
        cart[i.key] = { key: i.key, name: i.name, price: i.price, photo: i.photo, quantity: (have ? have.quantity : 0) + 1 }; // no amount: the store works it out again
        saveCart();
        const fresh = tile(i);
        el.replaceWith(fresh);
        fresh.focus({ preventScroll: true });
        drawFoot();
      });
      return el;
    }
    function drawFoot() {
      foot.hidden = !count();
      foot.replaceChildren(btn([h('span', null, 'See your order · ' + many(count(), 'item')), h('span', null, peso(total()))], 'blue total', order));
    }
    find.addEventListener('input', () => { words = find.value; shown = PAGE; draw(); });
    const sent = last && Date.now() - last.at < 864e5 && h('p', { class: 'note' }, 'You sent order ' + last.code + '. ', h('a', { href: '/o/' + last.link }, 'Open it'));
    drawChips();
    draw();
    show(storeTop(null), place(), body(sent, h('label', { class: 'search' }, icon('search'), find), groups.length > 2 && chips, box, none, more), foot);
  }

  // ---- The order ----
  async function order(changed) {
    if (!count()) { items(); return; }
    const mine = ++tag;
    if (changed !== true) {
      const r = await check(branch);
      if (mine !== tag) return;
      if (!r) { await readStore(); if (branch.state === 'open') branch.state = 'off'; notTaking(); return; }
      if (r.changed) { checked(r, null, 'Prices or stock have changed.'); return; }
      use(r);
    }
    show(storeTop(items), place(), body(h('h1', null, 'Your order'),
      h('div', { class: 'card' }, lines().map(l => h('div', { class: 'line top-line' }, picture(at(branch), l.photo, 's'),
        h('div', { class: 'what' }, h('b', null, l.name), h('span', { class: 'muted' }, peso(l.price) + ' each'),
          h('div', { class: 'steps' }, h('button', { type: 'button', 'aria-label': 'Less ' + l.name, onclick: () => set(l, l.quantity - 1) }, '−'), h('b', null, String(l.quantity)),
            h('button', { type: 'button', 'aria-label': 'More ' + l.name, disabled: l.quantity >= MAX_EACH, onclick: () => set(l, l.quantity + 1) }, '+'),
            h('button', { type: 'button', class: 'remove', 'aria-label': 'Remove ' + l.name, onclick: () => set(l, 0) }, 'Remove'))),
        h('b', null, peso(amount(l))))), h('div', { class: 'sum' }, h('span', null, 'Total'), h('span', null, peso(total())))),
      h('p', { class: 'note' }, 'Nothing to pay now. You pay at the branch when you pick up. Senior citizen or PWD? Bring your ID.')),
    bar(btn('Add more', '', items), btn('Continue', 'blue', toDetails)));
  }
  /** The total that is sent must be the store's own, so a changed quantity is worked out first. */
  async function toDetails() {
    if (lines().some(l => l.amount === undefined)) await order();
    if (app.querySelector('.steps') && lines().every(l => l.amount !== undefined)) details();
  }
  let recount = 0;
  function set(l, n) {
    if (n < 1) delete cart[l.key]; else { l.quantity = n; delete l.amount; }
    saveCart();
    clearTimeout(recount);
    const top = app.querySelector('.body').scrollTop;
    const redraw = () => order(true).then(() => { const b = app.querySelector('.body'); if (b) b.scrollTop = top; });
    redraw();
    const mine = tag;
    recount = setTimeout(async () => {
      if (!count() || mine !== tag) return;
      const r = await check(branch);
      if (mine !== tag || !r) return;
      if (r.changed) checked(r, null, 'Prices or stock have changed.'); else { use(r); redraw(); }
    }, 500);
  }

  // ---- Name, time and sending ----
  let captcha = null;
  async function details(error) {
    const mine = ++tag;
    await readStore();
    if (mine !== tag) return;
    if (branch.state !== 'open') { notTaking(); return; }
    const who = kept(sessionStorage, 'who') || {};
    const name = h('input', { value: who.name || '', maxlength: 40, autocomplete: 'given-name', required: true });
    const mobile = h('input', { value: who.mobile || '', maxlength: 20, type: 'tel', autocomplete: 'tel' });
    const time = h('select', null, branch.times.map(t => h('option', { value: t, selected: t === who.time }, hour(t))));
    const human = h('div', { class: 'human' }), wrong = h('p', { class: 'red', role: 'alert', hidden: !(typeof error === 'string') }, typeof error === 'string' ? error : '');
    const send = btn('Send order to ' + branch.name, 'green', go, { disabled: true });
    let token = '';
    const say = text => { wrong.textContent = text; wrong.hidden = false; wrong.scrollIntoView({ block: 'center' }); };

    async function go() {
      const you = { name: name.value.trim(), mobile: mobile.value.trim(), time: Number(time.value) };
      keep(sessionStorage, 'who', you);
      if (!you.name) { say('Type your name, so the store can call you.'); name.focus(); return; }
      if (you.mobile && you.mobile.replace(/\D/g, '').length < 7) { say('The mobile number is not complete. You can also leave it empty.'); mobile.focus(); return; }
      send.disabled = true;
      send.textContent = 'Sending…';
      requestId = requestId || crypto.randomUUID();
      const sent = lines();
      const r = await ask(at(branch) + '/orders', {
        order: { requestId, name: you.name, mobile: you.mobile || null, pickUpAt: you.time, total: total(), lines: sent.map(l => ({ key: l.key, quantity: l.quantity })) }, captcha: token,
      });
      if (r.ok) {
        keep(localStorage, 'order:' + r.data.link, { poster: secret, branch: branch.key, lines: sent, at: Date.now() });
        keep(localStorage, 'last', { code: r.data.code, link: r.data.link, at: Date.now() });
        cart = {};
        saveCart();
        location.assign('/o/' + r.data.link);
      } else if (r.code === 'changed') {
        const now = await check(branch);
        if (now) checked(now, null, 'Prices or stock have changed.'); else notSent('The store did not answer. Please try again.');
      } else if (r.code === 'captcha') notSent('We check that a person is ordering, not a computer program. The check did not finish.', 'Try again. If it still fails, refresh the page or order at the counter. Your items are still in your order.');
      else if (r.code === 'busy') notSent(branch.name + ' has many orders waiting. Please try again in a few minutes, or order at the counter.', 'Your items are still in your order. Prices and stock are checked again when you send it.');
      else if (r.code === 'mine') notSent('You already have orders waiting for the store. Wait until it answers, or cancel one of them.', 'Your items are still in your order.');
      else if (r.code === 'invalid' && r.data.message) details(r.data.message);
      else if (r.code === 'page') notSent('This page is too old. Refresh it and send again.', 'Your items are still in your order. Cookies must be allowed for this page.');
      else if (r.code === 'net') notSent('Check your internet and try again.', 'Your items are still in your order.');
      else notSent('The store did not answer. Please try again, or order at the counter.', 'Your items are still in your order.');
    }

    show(storeTop(() => order()), place(), body(h('h1', null, 'Pick-up details'), wrong,
      h('label', { class: 'field' }, h('span', null, 'Your name'), name, h('small', null, 'A nickname is fine.')),
      h('label', { class: 'field' }, h('span', null, 'Mobile number ', h('i', null, '(optional)')), mobile, h('small', null, 'Only so the store can contact you about this order.')),
      h('label', { class: 'field' }, h('span', null, 'Pick-up time today'), time, h('small', null, branch.name + ' is open until ' + hour(branch.closes) + '.')),
      h('p', { class: 'note small' }, store.store + ' uses your name and number for this order only, and deletes them within 24 hours after it ends. ', h('button', { type: 'button', class: 'link', onclick: privacy }, 'Privacy notice')),
      human, h('div', { class: 'sum plain' }, h('span', null, many(count(), 'item') + ', pay at pick-up'), h('span', null, peso(total())))), bar(send));
    showCaptcha(human, t => { token = t; send.disabled = !t; }, () => { human.replaceChildren(h('p', { class: 'red' }, 'We could not check this phone. Check your internet and refresh the page, or order at the counter.')); });
  }

  /** Cloudflare's script comes only here, where an order is sent. */
  function showCaptcha(place, got, failed) {
    const draw = () => {
      if (!place.isConnected) return;
      if (captcha !== null) { try { window.turnstile.remove(captcha); } catch { /* already gone */ } }
      captcha = window.turnstile.render(place, { sitekey: store.captcha, action: 'order', theme: 'light', size: 'flexible', callback: got, 'expired-callback': () => got(''), 'error-callback': () => { got(''); failed(); return true; } });
    };
    if (window.turnstile) { draw(); return; }
    const script = h('script', { src: 'https://challenges.cloudflare.com/turnstile/v0/api.js?render=explicit' });
    script.onload = draw;
    script.onerror = () => { script.remove(); failed(); };
    document.head.append(script);
  }

  function notSent(why, more) {
    show(storeTop(details), place(false), body(h('h1', null, 'Your order is not sent yet'), h('p', null, why), more && h('p', { class: 'muted' }, more),
      h('div', { class: 'card' }, lines().map(l => h('div', { class: 'line' }, picture(at(branch), l.photo, 's'), h('div', { class: 'what' }, h('b', null, l.name), h('span', { class: 'muted' }, l.quantity + ' × ' + peso(l.price))), h('b', null, peso(amount(l))))),
        h('div', { class: 'sum' }, h('span', null, 'Total'), h('span', null, peso(total()))))), bar(btn('Back', '', () => order()), btn('Try again', 'blue', () => details())));
  }

  const contact = () => [branch && branch.phone, branch && branch.email].filter(Boolean).join(' · ');
  function aboutStore() {
    const b = branch || {};
    openSheet(store.store, b.name, facts([['Address', b.address], ['Phone', b.phone], ['Email', b.email], ['Orders', b.opens !== undefined && hour(b.opens) + ' to ' + hour(b.closes)]]),
      point('Problem with an order?', 'Call or email the store, or tell the cashier. You can also complain to the DTI.'),
      point('Prices', 'Shown in pesos, VAT included if it applies. You get a receipt when you pay.'), btn('Close', '', closeSheet));
  }
  function privacy() {
    openSheet('Privacy notice', store.store, point('What we ask for', 'Your name, and your mobile number if you give it.'),
      point('Why', 'To prepare your order and contact you about it. No promos.'),
      point('Who can see it', 'Staff of the branch you chose. TindahanMate carries the order to the store and keeps no copy.'),
      point('CAPTCHA', 'Cloudflare checks that you are a person. It sees your internet address and browser, not your order.'),
      point('How long', 'Deleted within 24 hours after pick-up, or after the order is cancelled.'),
      point('Your rights', 'You can ask to see, correct or delete your details, and complain to the National Privacy Commission.'),
      point('Contact', contact()), btn('Close', '', closeSheet));
  }

  // ---- One order ----
  let timer = 0, lastView = '';
  async function startOrder() {
    clearTimeout(timer);
    const r = await ask(base + '/status');
    if (r.ok) {
      const text = JSON.stringify(r.data);
      if (text !== lastView) { lastView = text; drawOrder(r.data); }
      if (r.data.state === 'sent' || r.data.state === 'accepted') timer = setTimeout(startOrder, document.hidden ? 60000 : r.data.state === 'sent' ? 6000 : 25000);
      return;
    }
    if (r.code === 'done') { message('This order is finished', 'Thank you for buying. Your receipt is the one you got at the counter.'); return; }
    if (r.code === 'gone') { message('This order link no longer works', 'The order is finished, or the link is not complete.', 'To order again, scan the QR code at the store.'); return; }
    if (!lastView) message('The store can\'t be reached now', 'Your order is safe. This page tries again by itself.');
    timer = setTimeout(startOrder, 15000);
  }

  function drawOrder(o) {
    document.title = 'Order ' + o.code + ' · ' + o.store;
    const mine = kept(localStorage, 'order:' + secret), top = header(o.store);
    const row = (l, out) => h('div', { class: 'line' + (out ? ' out' : '') }, picture(base, l.photo, 's'), h('div', { class: 'what' }, h('b', null, l.name), h('span', { class: out ? 'red' : 'muted' }, out ? 'Not available' : l.quantity + ' × ' + peso(l.price))), !out && h('b', null, peso(l.amount)));
    const list = () => h('div', { class: 'card' }, o.items.map(l => row(l, false)), h('div', { class: 'sum' }, h('span', null, 'Total'), h('span', null, peso(o.total))));
    const seeItems = () => openSheet('Order ' + o.code, o.branch, list(), btn('Close', '', closeSheet));
    const cancel = btn('Cancel order', 'danger', () => openSheet('Cancel order ' + o.code + '?', null, h('p', null, 'The store will not prepare it.'),
      btn('Yes, cancel it', 'danger', async () => { closeSheet(); await ask(base + '/cancel', {}); lastView = ''; startOrder(); }), btn('Keep my order', '', closeSheet)));
    const again = hash => { keep(localStorage, 'cart:' + mine.poster, { branch: mine.branch, lines: mine.lines.filter(l => hash !== '#details' || !o.items.some(i => i.key === l.key && !i.available)) }); location.assign('/s/' + mine.poster + hash); };
    const where = ['Pick up at', o.branch, o.address];
    const startOver = mine && btn('Order again', 'blue', () => location.assign('/s/' + mine.poster));

    if (o.state === 'sent') {
      const copy = btn('Copy my order link', '', async () => {
        try { await navigator.clipboard.writeText(location.href); copy.textContent = 'Copied'; } catch { openSheet('Your order link', null, h('p', { class: 'note' }, location.href), btn('Close', '', closeSheet)); }
      });
      show(top, centre(h('p', { class: 'muted' }, 'Your order number'), h('div', { class: 'number' }, o.code), h('h1', null, 'Waiting for the store'),
        h('p', null, o.branch + ' is checking your order. ', h('b', null, 'Your items are not held yet.')), track(0), facts([where, ['Pick-up time', 'Today, ' + hour(o.pickUpAt)], ['To pay', peso(o.total)]]),
        h('p', { class: 'muted' }, 'This page has its own private link. Copy it so you can come back. It stops working after pick-up. If the store doesn\'t answer in ' + o.answerMinutes + ' minutes, the order is cancelled.')),
      h('div', { class: 'bar' }, copy, o.canCancel && cancel));
    } else if (o.state === 'accepted') {
      show(top, centre(h('p', { class: 'muted' }, 'Your order number'), h('div', { class: 'number ok' }, o.code), h('h1', null, 'Accepted. See you at ' + hour(o.pickUpAt)),
        h('p', null, 'Your items are held until ', h('b', null, hour(o.heldUntil)), ' today. After that they go back on sale.'), track(1), facts([where, ['Items', many(o.count, 'item')], ['Pay at the counter', peso(o.total)]]),
        h('p', { class: 'muted' }, 'Show this number to the cashier. This is not a receipt. You get one when you pay. Only the phone that sent this order can cancel it.')),
      h('div', { class: 'bar' }, btn('See items', '', seeItems), o.canCancel && cancel));
    } else if (o.state === 'notAvailable') {
      const out = o.items.filter(i => !i.available), rest = o.items.filter(i => i.available), one = out.length === 1;
      show(top, centre(h('p', { class: 'muted' }, 'Order ' + o.code), h('h1', null, !rest.length ? 'Sorry, the store can\'t prepare this order' : one ? 'Sorry, one item is not available' : 'Sorry, ' + out.length + ' items are not available'),
        rest.length ? h('p', null, o.branch + ' has no ', h('b', null, out.map(i => i.name).join(', ')), ' left. Nothing is held yet.') : h('p', null, 'Nothing is held. You can order something else, or ask the store.'),
        h('div', { class: 'card' }, rest.map(l => row(l, false)), out.map(l => row(l, true)), rest.length && h('div', { class: 'sum' }, h('span', null, 'New total'), h('span', null, peso(add(rest, l => l.amount)))))),
      mine && h('div', { class: 'bar' + (rest.length ? ' lead' : '') }, rest.length && btn(one ? 'Send again without ' + out[0].name : 'Send again without them', 'green', () => again('#details')), btn('Change order', '', () => again('#order')), o.canCancel && cancel));
    } else {
      const text = {
        cancelled: ['This order is cancelled', 'Nothing is held and there is nothing to pay.'],
        expired: ['The store did not answer', 'The order was cancelled by itself. Nothing is held and there is nothing to pay. You can order again or ask at the counter.'],
        notCollected: ['This order was not picked up', 'The items are back on sale. You can order again or ask at the counter.'],
        released: ['The store no longer holds this order', 'The items are back on sale. Call the store, or order again.'],
      }[o.state] || ['This order is finished', 'To order again, scan the QR code at the store.'];
      show(top, centre(h('p', { class: 'muted' }, 'Order ' + o.code), h('h1', null, text[0]), h('p', null, text[1]), list()), startOver && h('div', { class: 'bar' }, startOver));
    }
  }
  const track = done => h('ol', { class: 'track' }, ['Sent', 'Accepted', 'Picked up'].map((t, i) => h('li', { class: i <= done ? 'done' : '' }, h('span', null, i <= done && icon('check')), t)));

  if (kind === 's') startStore();
  else {
    startOrder();
    document.addEventListener('visibilitychange', () => { if (!document.hidden) startOrder(); });
  }
})();

'use strict';
/* The page customers order on (docs/SPRINT-19.md). It keeps the order on this screen only; the till decides prices and availability.
   Every text from the menu is put in with textContent, never as HTML. */
(() => {
  const IDLE_MS = 90000, ASK_SECONDS = 15, DONE_MS = 25000, REFRESH_MS = 15000, EXIT_HOLD_MS = 3000, MAX_QTY = 20, MAX_LINES = 30;
  const ICONS = {
    dineIn: 'M6 21V12.85Q4.65 12.5 3.83 11.43Q3 10.35 3 9V3Q3 2.57 3.29 2.29Q3.58 2 4 2Q4.42 2 4.71 2.29Q5 2.57 5 3V8H6V3Q6 2.57 6.29 2.29Q6.58 2 7 2Q7.43 2 7.71 2.29Q8 2.57 8 3V8H9V3Q9 2.57 9.29 2.29Q9.58 2 10 2Q10.43 2 10.71 2.29Q11 2.57 11 3V9Q11 10.35 10.18 11.43Q9.35 12.5 8 12.85V21Q8 21.43 7.71 21.71Q7.43 22 7 22Q6.58 22 6.29 21.71Q6 21.43 6 21ZM16 21V12.47Q14.65 12.02 13.82 10.59Q13 9.15 13 7.32Q13 5.1 14.18 3.55Q15.35 2 17 2Q18.65 2 19.83 3.56Q21 5.12 21 7.35Q21 9.17 20.18 10.6Q19.35 12.02 18 12.47V21Q18 21.43 17.71 21.71Q17.43 22 17 22Q16.57 22 16.29 21.71Q16 21.43 16 21Z',
    takeOut: 'M6 22Q5.18 22 4.59 21.41Q4 20.82 4 20V8Q4 7.18 4.59 6.59Q5.18 6 6 6H8Q8 4.35 9.18 3.17Q10.35 2 12 2Q13.65 2 14.82 3.17Q16 4.35 16 6H18Q18.82 6 19.41 6.59Q20 7.18 20 8V20Q20 20.82 19.41 21.41Q18.82 22 18 22ZM6 20H18Q18 20 18 20Q18 20 18 20V8Q18 8 18 8Q18 8 18 8H16V10Q16 10.42 15.71 10.71Q15.43 11 15 11Q14.58 11 14.29 10.71Q14 10.42 14 10V8H10V10Q10 10.42 9.71 10.71Q9.43 11 9 11Q8.58 11 8.29 10.71Q8 10.42 8 10V8H6Q6 8 6 8Q6 8 6 8V20Q6 20 6 20Q6 20 6 20ZM10 6H14Q14 5.18 13.41 4.59Q12.83 4 12 4Q11.18 4 10.59 4.59Q10 5.18 10 6ZM6 20Q6 20 6 20Q6 20 6 20V8Q6 8 6 8Q6 8 6 8Q6 8 6 8Q6 8 6 8V20Q6 20 6 20Q6 20 6 20Z',
  };
  /* The same page runs on the store's kiosk and on a customer's own phone, where the address has /m/ in it: from the
     till itself, or through the server under /api. */
  const phone = /^(\/api)?\/m\//.test(location.pathname), online = location.pathname.startsWith('/api/'), KEEP = 'order';
  const $ = id => document.getElementById(id);
  const app = $('app');
  const peso = n => (n < 0 ? '−' : '') + '₱' + Math.abs(n).toLocaleString('en-PH', { minimumFractionDigits: 2, maximumFractionDigits: 2 });
  const cents = n => Math.round(n * 100) / 100;

  let menu = null, tag = null, reachable = false;
  let screen = 'wait', category = null, type = null, order = [], name = '', requestId = null;
  let editing = null; // { item, picks: Map(section key -> [option key]), qty, at }
  let quote = null, sending = false, message = null, doneTimer = 0;

  // ---- Small helpers ----
  function el(tagName, props, ...children) {
    const e = document.createElement(tagName);
    for (const [k, v] of Object.entries(props || {})) {
      if (v === undefined || v === null || v === false) continue;
      if (k === 'click') e.addEventListener('click', v);
      else if (k === 'class') e.className = v;
      else if (k in e) e[k] = v;
      else e.setAttribute(k, v);
    }
    e.append(...children.flat().filter(c => c !== null && c !== undefined && c !== false));
    return e;
  }
  const button = (text, click, cls, more) => el('button', { type: 'button', class: cls, click, ...more }, text);
  function icon(path) {
    const ns = 'http://www.w3.org/2000/svg', svg = document.createElementNS(ns, 'svg'), p = document.createElementNS(ns, 'path');
    svg.setAttribute('viewBox', '0 0 24 24');
    svg.setAttribute('aria-hidden', 'true');
    p.setAttribute('d', path);
    svg.append(p);
    return svg;
  }
  // crypto.randomUUID needs a secure page; a page from the store's network (Step 2) is not one.
  function newId() {
    const b = crypto.getRandomValues(new Uint8Array(16));
    b[6] = (b[6] & 15) | 64;
    b[8] = (b[8] & 63) | 128;
    const h = [...b].map(x => x.toString(16).padStart(2, '0')).join('');
    return `${h.slice(0, 8)}-${h.slice(8, 12)}-${h.slice(12, 16)}-${h.slice(16, 20)}-${h.slice(20)}`;
  }

  // ---- The till ----
  async function call(path, body) {
    try {
      const r = await fetch(path, body ? { method: 'POST', body: JSON.stringify(body) } : { cache: 'no-store', headers: tag ? { 'If-None-Match': tag } : {} });
      if (r.status === 304) return { ok: true, same: true };
      const data = await r.json();
      return r.ok ? { ok: true, data, tag: r.headers.get('ETag') } : { ok: false, code: data.code || 'offline', message: data.message };
    } catch {
      return { ok: false, code: 'offline' };
    }
  }

  let loading = null;
  /* Gets the menu; an open screen is only drawn again when something changed. */
  function refresh() {
    return loading ??= (async () => {
      const r = await call('menu');
      const was = reachable;
      reachable = r.ok;
      let changed = false;
      if (r.ok && !r.same) {
        changed = true;
        menu = r.data;
        tag = r.tag;
        $('store').textContent = menu.storeName;
        document.title = menu.storeName;
        if (!menu.categories.some(c => c.id === category)) category = menu.categories.length ? menu.categories[0].id : null;
      }
      if (was !== reachable || changed) {
        if (screen === 'wait' || screen === 'welcome') show(reachable && menu.categories.length ? 'welcome' : 'wait');
        else if (screen === 'menu') draw();
      }
      return r.ok;
    })().finally(() => { loading = null; });
  }

  const items = () => menu.categories.flatMap(c => c.items);
  const find = id => items().find(i => i.id === id);

  // ---- Choices ----
  /* The rows of an item with what is picked: a meal's own rows (side, drink) follow it. */
  function rows(item, picks) {
    const out = [];
    for (const s of item.sections) {
      out.push(s);
      for (const o of s.options) if ((picks.get(s.key) || []).includes(o.key)) out.push(...o.sections);
    }
    return out;
  }
  function settle(item, picks) {
    // Rows that must have one choice get the first that is there, except sizes (a price the customer should choose) and extras.
    for (const s of rows(item, picks)) {
      if ((picks.get(s.key) || []).length) continue;
      const open = s.options.filter(o => !o.soldOut);
      if (s.kind === 'meal' || s.kind === 'part' || (s.kind === 'size' && open.length === 1)) if (open.length) picks.set(s.key, [open[0].key]);
    }
    const keep = new Set(rows(item, picks).map(s => s.key));
    for (const k of [...picks.keys()]) if (!keep.has(k)) picks.delete(k);
  }
  const chosen = (item, picks) => rows(item, picks).flatMap(s => s.options.filter(o => (picks.get(s.key) || []).includes(o.key)).map(o => ({ s, o })));
  function each(item, picks) {
    const list = chosen(item, picks), size = list.find(x => x.s.kind === 'size');
    return cents((size ? size.o.amount : item.price) + list.filter(x => x.s.kind !== 'size').reduce((a, x) => a + x.o.amount, 0));
  }
  const missing = (item, picks) => rows(item, picks).find(s => (picks.get(s.key) || []).length < s.min);
  const words = (item, picks) => chosen(item, picks).filter(x => x.o.key !== 'none').map(x => x.o.name).join(', ');
  const total = () => cents(order.reduce((a, l) => a + each(l.item, l.picks) * l.qty, 0));

  /* After the menu changed: every line gets the new item, and lines that no longer fit are taken out and named. */
  function recheck() {
    const gone = [];
    order = order.filter(l => {
      const item = find(l.item.id);
      const fits = item && !item.soldOut && [...l.picks].every(([k, keys]) => {
        const s = rows(item, l.picks).find(x => x.key === k);
        return s && keys.every(o => s.options.some(x => x.key === o && !x.soldOut));
      }) && !missing(item, l.picks);
      if (!fits) gone.push(l.item.name);
      else l.item = item;
      return fits;
    });
    return gone;
  }

  // ---- Screens ----
  function show(next) {
    screen = next;
    clearTimeout(doneTimer);
    if (next !== 'review') message = null;
    draw();
    app.querySelector('.scroll')?.scrollTo(0, 0);
  }

  function restart() {
    [order, name, requestId, editing, quote, type, message, sending] = [[], '', null, null, null, null, null, false];
    category = menu && menu.categories.length ? menu.categories[0].id : null;
    closeAsk();
    show(reachable && menu && menu.categories.length ? 'welcome' : 'wait');
    refresh();
  }

  function draw() {
    $('again').hidden = !['menu', 'item', 'review'].includes(screen);
    app.replaceChildren(...{ wait, welcome, menu: board, item: panel, review, done }[screen]());
  }

  function wait() {
    return [el('div', { class: 'centre' }, el('h1', {}, 'Please order at the counter'), el('p', { class: 'quiet' }, online ? 'The menu is not available on phones right now.' : phone ? 'The menu is not available on phones right now, or your phone left the store\'s Wi-Fi.' : 'This screen will be back soon.'))];
  }

  function welcome() {
    const pick = t => () => { type = t; show('menu'); };
    return [el('div', { class: 'centre' }, el('h1', {}, 'Welcome! Order here'), el('p', { class: 'quiet' }, 'Choose your food, then pay at the counter.'),
      el('div', { class: 'types' }, button([icon(ICONS.dineIn), 'Dine-in'], pick('DineIn')), button([icon(ICONS.takeOut), 'Take-out'], pick('TakeOut'))))];
  }

  function picture(item) {
    const initials = item.name.split(/\s+/).filter(Boolean).slice(0, 2).map(w => w[0].toUpperCase()).join('');
    const box = el('div', { class: 'pic', 'aria-hidden': 'true' }, el('span', {}, initials));
    if (item.photo) {
      const img = el('img', { alt: '', loading: 'lazy', src: 'photo/' + encodeURIComponent(item.photo) });
      img.addEventListener('error', () => img.remove());
      box.append(img);
    }
    return box;
  }

  function board() {
    const list = menu.categories.find(c => c.id === category)?.items || [];
    const choose = c => () => { category = c.id; draw(); app.querySelector('.scroll').scrollTo(0, 0); };
    const count = order.reduce((a, l) => a + l.qty, 0);
    const cats = el('div', { class: 'cats' }, menu.categories.map(c => button(c.name, choose(c), c.id === category ? 'on' : '', { 'aria-pressed': c.id === category ? 'true' : 'false' })));
    requestAnimationFrame(() => cats.querySelector('.on')?.scrollIntoView({ block: 'nearest', inline: 'nearest' }));
    return [cats,
      el('div', { class: 'scroll' }, el('div', { class: 'tiles' }, list.map(i => button([picture(i),
        el('div', { class: 'words' }, el('span', {}, i.name), el('span', { class: 'cost' }, (i.sections.some(s => s.kind === 'size' && s.options.length > 1) ? 'from ' : '') + peso(i.price))),
        i.soldOut && el('span', { class: 'gone' }, 'Sold out')], () => open(i), 'tile', { disabled: i.soldOut })))),
      count > 0 && el('div', { class: 'bar' }, button([el('span', {}, `See your order · ${count} item${count === 1 ? '' : 's'}`), el('span', {}, peso(total()))], toReview, 'main wide'))].filter(Boolean);
  }

  function open(item, at) {
    const line = at === undefined ? null : order[at];
    editing = { item, at, qty: line ? line.qty : 1, picks: new Map(line ? [...line.picks].map(([k, v]) => [k, [...v]]) : []) };
    settle(item, editing.picks);
    message = null;
    show('item');
  }

  function toggle(section, option) {
    const now = editing.picks.get(section.key) || [];
    if (now.includes(option.key)) {
      if (section.min === 1 && section.max === 1) return;
      editing.picks.set(section.key, now.filter(k => k !== option.key));
    } else if (section.max === 1) {
      editing.picks.set(section.key, [option.key]);
    } else if (now.length < section.max) {
      editing.picks.set(section.key, [...now, option.key]);
    } else {
      return;
    }
    settle(editing.item, editing.picks);
    keepPlace();
  }

  function keepPlace() {
    const y = app.querySelector('.scroll')?.scrollTop || 0;
    draw();
    app.querySelector('.scroll')?.scrollTo(0, y);
  }

  function counter(qty, set, min) {
    return el('div', { class: 'count' }, button('−', () => set(qty - 1), '', { disabled: qty <= min, 'aria-label': 'One less' }), el('b', {}, String(qty)),
      button('+', () => set(qty + 1), '', { disabled: qty >= MAX_QTY, 'aria-label': 'One more' }));
  }

  function panel() {
    const { item, picks, qty, at } = editing;
    const need = missing(item, picks);
    const groups = rows(item, picks).map(s => {
      const now = picks.get(s.key) || [];
      const state = now.length < s.min ? el('span', { class: 'need' }, s.min === 1 ? 'Choose one' : `Choose ${s.min}`)
        : s.min === 0 ? el('span', { class: 'quiet' }, s.max > 1 ? `Optional, up to ${s.max}` : 'Optional') : null;
      const cost = o => o.soldOut ? 'Sold out' : o.price === null ? null : s.kind === 'size' ? peso(o.price) : o.price === 0 ? 'Included' : (o.price > 0 ? '+' : '') + peso(o.price);
      return el('section', { class: 'group' }, el('div', {}, el('h2', {}, s.name), state), el('div', { class: 'options' }, s.options.map(o => {
        const on = now.includes(o.key);
        return button([el('span', {}, o.name), cost(o) && el('small', {}, cost(o))], () => toggle(s, o), on ? 'on' : '',
          { disabled: o.soldOut || (!on && s.max > 1 && now.length >= s.max), 'aria-pressed': on ? 'true' : 'false' });
      })));
    });
    const add = () => {
      if (need) return;
      const line = { item, picks, qty };
      if (at === undefined) order.push(line); else order[at] = line;
      requestId = null;
      if (at === undefined) show('menu'); else toReview();
    };
    const full = at === undefined && order.length >= MAX_LINES;
    return [el('div', { class: 'scroll' }, el('div', { class: 'item' }, el('div', { class: 'lead' }, picture(item), el('div', {}, el('h1', {}, item.name))), groups,
        el('section', { class: 'group' }, el('div', {}, el('h2', {}, 'How many')), counter(qty, q => { editing.qty = q; keepPlace(); }, 1)),
        full && el('p', { class: 'wrong' }, 'This order is full. Please order the rest at the counter.'))),
      el('div', { class: 'bar' }, button('Back', () => at === undefined ? show('menu') : toReview()),
        button(need ? `Choose: ${need.name}` : [el('span', {}, at === undefined ? 'Add to order' : 'Save'), el('span', {}, peso(cents(each(item, picks) * qty)))], add,
          need ? 'main wide mid' : 'main wide', { disabled: !!need || full }))];
  }

  // ---- Review and send ----
  const request = () => ({ requestId, orderType: type, name: name.trim() || null, total: quote ?? 0,
    lines: order.map(l => ({ itemId: l.item.id, quantity: l.qty, picks: [...l.picks].flatMap(([section, options]) => options.map(option => ({ section, option }))) })) });

  let quoteRun = 0;
  function toReview() {
    show('review');
    requote();
  }

  /* The till's own price for the order: what the customer sees is what the cashier will ask. */
  async function requote(again) {
    const run = ++quoteRun;
    quote = null;
    if (!order.length) { show('menu'); return; }
    requestId ??= newId();
    const r = await call('price', request());
    if (run !== quoteRun || screen !== 'review') return;
    if (r.ok) quote = r.data.total;
    else if (r.code === 'changed' && !again) { await changed(); return; }
    else message = say(r);
    keepPlace();
  }

  async function changed() {
    await refresh();
    const gone = recheck();
    requestId = null;
    if (!order.length) { show('menu'); message = null; return; }
    message = gone.length ? `No longer available, taken off your order: ${gone.join(', ')}.` : 'The menu just changed. Please check your order.';
    keepPlace();
    await requote(true);
  }

  const say = r => r.code === 'offline' ? online ? 'Your order was not sent. Tap Send order again, or order at the counter.' : phone ? 'Your order was not sent. Check that you are on the store\'s Wi-Fi and tap Send order again.' : 'Your order was not sent. Tap Send order again, or order at the counter.' : r.message || 'Please order at the counter.';

  async function send() {
    if (sending || quote === null) return;
    sending = true;
    message = null;
    keepPlace();
    const r = await call('orders', request());
    sending = false;
    if (r.ok) {
      editing = r.data;
      order = [];
      show('done');
      if (phone) keep({ ...editing, until: Date.now() + editing.minutes * 60000 });
      else doneTimer = setTimeout(restart, DONE_MS);
    } else if (r.code === 'changed') {
      await changed();
    } else {
      message = say(r);
      keepPlace();
    }
  }

  function review() {
    const change = f => () => { f(); requestId = null; message = null; if (order.length) { keepPlace(); requote(); } else show('menu'); };
    const field = el('input', { id: 'who', maxLength: 40, value: name, placeholder: 'For example, Ana', autocomplete: 'off', enterKeyHint: 'done' });
    field.addEventListener('input', () => { name = field.value; requestId = newId(); });
    field.addEventListener('keydown', e => { if (e.key === 'Enter') field.blur(); });
    return [el('div', { class: 'scroll' }, el('div', { class: 'order' }, el('h1', {}, 'Your order'),
        el('p', { class: 'quiet' }, (type === 'DineIn' ? 'Dine-in' : 'Take-out') + ' · nothing is charged yet'),
        el('div', { class: 'lines' }, order.map((l, i) => el('div', { class: 'line' },
          el('div', {}, el('b', {}, `${l.qty} × ${l.item.name}`), el('div', { class: 'quiet' }, words(l.item, l.picks))), el('b', {}, peso(cents(each(l.item, l.picks) * l.qty))),
          el('div', { class: 'acts' }, counter(l.qty, q => change(() => { l.qty = q; })(), 1),
            el('div', {}, l.item.sections.length > 0 && button('Change', () => open(l.item, i)), button('Remove', change(() => { order.splice(i, 1); }))))))),
        el('div', { class: 'sum' }, el('span', {}, 'Total'), el('span', {}, peso(quote ?? total()))),
        message && el('p', { class: 'wrong', role: 'alert' }, message),
        el('label', { htmlFor: 'who' }, 'Name to call (optional)'), field,
        el('p', { class: 'note' }, 'Senior citizen or PWD? Show your ID at the counter before you pay, to get your discount.'))),
      el('div', { class: 'bar' }, button('Add more', () => show('menu'), '', { disabled: sending }),
        button(sending ? 'Sending…' : 'Send order', quote === null && !sending ? () => { message = null; requote(); } : send, 'pay wide mid', { disabled: sending }))];
  }

  function done() {
    return [el('div', { class: 'centre' }, el('p', {}, 'Your order number'), el('div', { class: 'number' }, editing.code), el('h1', {}, 'Please pay at the counter'),
      el('p', {}, `Tell the cashier this number. Total ${peso(editing.total)}.`),
      el('p', { class: 'quiet' }, `Please pay within ${editing.minutes} minutes. We start making your order when it is paid. This is not a receipt.`),
      phone ? button('Order again', () => { keep(null); restart(); }) : button('Done', restart, 'main'))];
  }

  /* A phone may lock or load the page again before its owner reaches the counter: the number must still be there. */
  function keep(order) {
    try { if (order) localStorage.setItem(KEEP, JSON.stringify(order)); else localStorage.removeItem(KEEP); } catch { /* private window: only this page has it */ }
  }
  function kept() {
    try {
      const o = JSON.parse(localStorage.getItem(KEEP));
      return o && o.code && o.until > Date.now() ? o : null;
    } catch { return null; }
  }

  // ---- Nobody there ----
  let idle = 0, countdown = 0;
  function touch() {
    clearTimeout(idle);
    if (!phone && (['menu', 'item', 'review'].includes(screen) || type)) idle = setTimeout(ask, IDLE_MS);
  }
  function ask() {
    if (!['menu', 'item', 'review'].includes(screen) || sending) { touch(); return; }
    let left = ASK_SECONDS;
    const text = el('p', { class: 'quiet' });
    const tell = () => { text.textContent = `Starting over in ${left} second${left === 1 ? '' : 's'}.`; };
    tell();
    $('ask').replaceChildren(el('div', {}, el('h1', {}, 'Are you still there?'), text, button('Yes, continue my order', closeAsk, 'main'), button('Start over', restart)));
    $('ask').hidden = false;
    countdown = setInterval(() => { left--; if (left <= 0) restart(); else tell(); }, 1000);
  }
  function closeAsk() {
    clearInterval(countdown);
    $('ask').hidden = true;
    touch();
  }
  for (const e of ['pointerdown', 'keydown']) addEventListener(e, () => { if ($('ask').hidden) touch(); }, true);

  $('again').addEventListener('click', () => {
    if (!order.length) { restart(); return; }
    $('ask').replaceChildren(el('div', {}, el('h1', {}, 'Start over?'), el('p', { class: 'quiet' }, 'Your order will be cleared.'), button('Keep my order', closeAsk, 'main'), button('Start over', restart)));
    $('ask').hidden = false;
  });

  // ---- Leaving the kiosk: hold the store name; the app then asks for the PIN ----
  let hold = 0;
  const letGo = () => clearTimeout(hold);
  if (!phone) $('store').addEventListener('pointerdown', () => { letGo(); hold = setTimeout(() => fetch('exit', { method: 'POST' }).catch(() => {}), EXIT_HOLD_MS); });
  for (const e of ['pointerup', 'pointercancel', 'pointerleave']) $('store').addEventListener(e, letGo);
  addEventListener('contextmenu', e => e.preventDefault());

  const last = phone && kept();
  if (last) { editing = last; screen = 'done'; }
  draw();
  refresh();
  setInterval(() => { if (!document.hidden && !sending && screen !== 'review') refresh(); }, REFRESH_MS);
})();

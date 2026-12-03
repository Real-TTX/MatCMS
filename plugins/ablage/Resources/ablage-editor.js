// Ablage: the document editor's behaviour (member area and back office alike). The page works without it — a plain text area, "Vorschau" asks the
// server — and this script only adds on top: the formatting bar, keyboard shortcuts, lists that continue on Enter, the view switch (write | side by
// side | preview), the live preview and the question before leaving with unsaved text.
// The preview is ALWAYS drawn by the server (the same Markdown renderer as the file's page and the PDF): a second renderer in the browser would show
// something the document is not. Its answer is the plugin's own encoded HTML, so it may be set as markup.
(function () {
  'use strict';
  var form = document.querySelector('form[data-abe]');
  if (!form || form.getAttribute('data-abe-ready')) return;
  form.setAttribute('data-abe-ready', '1');

  var ta = form.querySelector('textarea[name="text"]');
  var desk = form.querySelector('[data-abe-desk]');
  var show = form.querySelector('[data-abe-show]');
  var showPane = form.querySelector('[data-abe-pane="show"]');
  var status = form.querySelector('[data-abe-status]');
  var counter = form.querySelector('[data-abe-count]');
  var prevNote = form.querySelector('[data-abe-prevnote]');
  if (!ta || !desk || !show) return;

  // the live preview's state (declared first: the view switch below already asks for a preview)
  var timer = 0, busy = false, again = false, shown = ta.value, lastSent = 0, pausedUntil = 0, failedFor = null, failures = 0, sending = false;
  // At most one request every 2.5 s: every Ablage route (saving and uploading too) shares the member area's 120 posts a minute per address, and a
  // club house may put several editors behind one address. A text that failed is never asked again — only a changed one, after a growing pause.
  var GAP = 2500;

  var words = {};
  try { words = JSON.parse(form.getAttribute('data-words') || '{}'); } catch (e) { words = {}; }
  function w(key, fallback) { return words[key] || fallback || key; }

  form.classList.add('abe-js');
  Array.prototype.forEach.call(form.querySelectorAll('[data-abe-js]'), function (el) { el.hidden = false; });
  Array.prototype.forEach.call(form.querySelectorAll('[data-abe-nojs]'), function (el) { el.hidden = true; });

  // ---- changing the text --------------------------------------------------------------------------------------------------

  // Replaces [start, end) with text and selects [selStart, selEnd). execCommand keeps the browser's own undo (Ctrl+Z) working; where it is missing
  // or did something else, the text is set directly.
  function replace(start, end, text, selStart, selEnd) {
    var before = ta.value;
    var expected = before.slice(0, start) + text + before.slice(end);
    ta.focus();
    ta.setSelectionRange(start, end);
    var done = false;
    try { done = text.length > 0 ? document.execCommand('insertText', false, text) : (start === end || document.execCommand('delete', false)); } catch (e) { done = false; }
    if (!done || ta.value !== expected) {
      ta.value = expected;
    }
    ta.setSelectionRange(selStart, selEnd);
    changed();
  }

  function wrappedBy(v, s, e, mark) {
    var m = mark.length;
    if (v.slice(s - m, s) !== mark || v.slice(e, e + m) !== mark) return false;
    if (mark === '*') {                                   // **x** is bold, not italic; ***x*** is both
      var both = v.slice(s - 3, s) === '***' && v.slice(e, e + 3) === '***';
      var bold = v.slice(s - 2, s) === '**' && v.slice(e, e + 2) === '**';
      return both || !bold;
    }
    return true;
  }

  // Bold, italic, code: around the selection (spaces at its edges stay outside — Markdown does not read "** a**"), or off again when it is already.
  function wrap(mark, placeholder) {
    var s = ta.selectionStart, e = ta.selectionEnd, v = ta.value, m = mark.length;
    var inner = v.slice(s, e);
    var nl = inner.indexOf('\n');
    if (nl >= 0) { e = s + nl; inner = inner.slice(0, nl); }  // emphasis does not cross lines: the first line of the selection
    // "**x**" selected and italic asked: that is bold text to make italic too, not an italic wrapped in stars
    var boldOnly = mark === '*' && /^\*\*(?!\*)/.test(inner) && /(^|[^*])\*\*$/.test(inner);
    if (!boldOnly && inner.length >= 2 * m + 1 && inner.slice(0, m) === mark && inner.slice(-m) === mark) {
      var bare = inner.slice(m, inner.length - m);
      replace(s, e, bare, s, s + bare.length);
      return;
    }
    if (wrappedBy(v, s, e, mark)) {
      replace(s - m, e + m, inner, s - m, s - m + inner.length);
      return;
    }
    var lead = inner.match(/^\s*/)[0];
    var trail = inner.slice(lead.length).match(/\s*$/)[0];
    var core = inner.slice(lead.length, inner.length - trail.length) || placeholder;
    var text = lead + mark + core + mark + trail;
    var a = s + lead.length + m;
    replace(s, e, text, a, a + core.length);
  }

  var KIND = {
    h1: /^# /, h2: /^## /, h3: /^### /,
    ul: /^\s*[-*+] (?!\[[ xX]\] )/, ol: /^\s*\d{1,9}[.)] /, task: /^\s*[-*+] \[[ xX]\] /, quote: /^\s*> ?/
  };
  var MARK = { h1: '# ', h2: '## ', h3: '### ', ul: '- ', task: '- [ ] ', quote: '> ' };
  var PREFIX = /^(\s*)(#{1,6}\s+|[-*+]\s+\[[ xX]\]\s+|[-*+]\s+|\d{1,9}[.)]\s+|>\s?)?/;

  // the start of the caret's line (lastIndexOf with -1 would look at index 0 and find a leading newline)
  function lineStart(v, s) { return s > 0 ? v.lastIndexOf('\n', s - 1) + 1 : 0; }

  function lineRange() {
    var v = ta.value, s = ta.selectionStart, e = ta.selectionEnd;
    var a = lineStart(v, s);
    var stop = e > s && v.charAt(e - 1) === '\n' ? e - 1 : e;
    var b = v.indexOf('\n', stop);
    return { a: a, b: b < 0 ? v.length : b };
  }

  // Headings, lists, tasks, quotes: a mark at the start of every selected line — replacing another one there — or off when all lines have it.
  function prefix(kind) {
    var r = lineRange();
    var lines = ta.value.slice(r.a, r.b).split('\n');
    var filled = lines.filter(function (l) { return l.trim() !== ''; });
    var off = filled.length > 0 && filled.every(function (l) { return KIND[kind].test(l); });
    var n = 0;
    var out = lines.map(function (l) {
      if (l.trim() === '' && lines.length > 1) return l;
      var m = l.match(PREFIX), indent = kind.charAt(0) === 'h' ? '' : m[1], rest = l.slice(m[0].length);
      if (off) return indent + rest;
      n++;
      return indent + (kind === 'ol' ? n + '. ' : MARK[kind]) + rest;
    });
    var text = out.join('\n');
    if (lines.length === 1) replace(r.a, r.b, text, r.a + text.length, r.a + text.length);
    else replace(r.a, r.b, text, r.a, r.a + text.length);
  }

  // A block of its own (table, rule): on its own lines with an empty line before and after.
  function block(text, selFrom, selLen) {
    var v = ta.value, e = ta.selectionEnd, s = e;        // after the selection — never over it
    var head = v.slice(0, s);
    var before = head.length === 0 || /\n\n$/.test(head) ? '' : (/\n$/.test(head) ? '\n' : '\n\n');
    var tail = v.slice(e);
    var after = /^\n\n/.test(tail) ? '' : (/^\n/.test(tail) ? '\n' : '\n\n');
    var at = s + before.length;
    replace(s, e, before + text + after, at + selFrom, at + selFrom + selLen);
  }

  function link() {
    var s = ta.selectionStart, e = ta.selectionEnd, chosen = ta.value.slice(s, e);
    if (chosen.indexOf('\n') >= 0) return;
    var url = chosen.trim();
    if (/^(https?:\/\/|mailto:)\S+$/i.test(url)) {
      var label = w('linkText', 'Text');
      replace(s, e, '[' + label + '](' + url + ')', s + 1, s + 1 + label.length);
    } else if (chosen) {
      var at = s + chosen.length + 3;
      replace(s, e, '[' + chosen + '](https://)', at, at + 8);
    } else {
      var text = w('linkText', 'Text');
      replace(s, e, '[' + text + '](https://)', s + 1, s + 1 + text.length);
    }
  }

  function table() {
    var c1 = w('column', 'Spalte') + ' 1', c2 = w('column', 'Spalte') + ' 2';
    block('| ' + c1 + ' | ' + c2 + ' |\n| --- | --- |\n|  |  |', 2, c1.length);
  }

  var COMMANDS = {
    h1: function () { prefix('h1'); }, h2: function () { prefix('h2'); }, h3: function () { prefix('h3'); },
    bold: function () { wrap('**', w('bold', 'fett')); }, italic: function () { wrap('*', w('italic', 'kursiv')); },
    code: function () { wrap('`', w('code', 'Code')); },
    ul: function () { prefix('ul'); }, ol: function () { prefix('ol'); }, task: function () { prefix('task'); }, quote: function () { prefix('quote'); },
    link: link, table: table, rule: function () { block('---', 3, 0); }
  };

  Array.prototype.forEach.call(form.querySelectorAll('[data-abe-cmd]'), function (btn) {
    // keep the text area's selection: a click on the bar must not take the focus first
    btn.addEventListener('mousedown', function (ev) { ev.preventDefault(); });
    btn.addEventListener('click', function () {
      var cmd = COMMANDS[btn.getAttribute('data-abe-cmd')];
      if (!cmd) return;
      if (desk.getAttribute('data-view') === 'preview') setView(narrow() ? 'write' : 'split', false);
      cmd();
    });
  });

  // ---- keys -------------------------------------------------------------------------------------------------------------

  ta.addEventListener('keydown', function (ev) {
    if (ev.isComposing) return;
    var mod = ev.ctrlKey || ev.metaKey;
    if (mod && !ev.altKey && !ev.shiftKey) {
      var k = (ev.key || '').toLowerCase();
      if (k === 'b') { ev.preventDefault(); COMMANDS.bold(); return; }
      if (k === 'i') { ev.preventDefault(); COMMANDS.italic(); return; }
      if (k === 'k') { ev.preventDefault(); COMMANDS.link(); return; }
    }
    if (ev.key === 'Enter' && !mod && !ev.shiftKey && !ev.altKey && ta.selectionStart === ta.selectionEnd) {
      var v = ta.value, s = ta.selectionStart, a = lineStart(v, s);
      var line = v.slice(a, s);
      var m = line.match(/^(\s*)([-*+] \[[ xX]\] |[-*+] |(\d{1,9})([.)]) |> ?)/);
      if (!m) return;
      ev.preventDefault();
      var end = v.indexOf('\n', s);
      if (line.slice(m[0].length).trim() === '' && v.slice(s, end < 0 ? v.length : end).trim() === '') {
        replace(a, s, '', a, a);                          // Enter on an empty item ends the list
        return;
      }
      var next = m[3] ? m[1] + (parseInt(m[3], 10) + 1) + m[4] + ' ' : m[1] + m[2].replace(/\[[xX]\]/, '[ ]');
      replace(s, s, '\n' + next, s + 1 + next.length, s + 1 + next.length);
      return;
    }
    if (ev.key === 'Tab' && !mod && !ev.altKey) {
      // only inside a list: indent / outdent the item; elsewhere Tab keeps leaving the field (keyboard users need that)
      var r = lineRange(), lines = ta.value.slice(r.a, r.b).split('\n');
      var items = lines.filter(function (l) { return l.trim() !== ''; });
      if (items.length === 0 || !items.every(function (l) { return /^\s*([-*+]|\d{1,9}[.)]) /.test(l); })) return;
      ev.preventDefault();
      var out = lines.map(function (l) {
        if (l.trim() === '') return l;
        return ev.shiftKey ? l.replace(/^ {1,2}/, '') : '  ' + l;
      }).join('\n');
      if (lines.length === 1) {
        var caret = ta.selectionStart + (out.length - (r.b - r.a));
        replace(r.a, r.b, out, Math.max(r.a, caret), Math.max(r.a, caret));
      } else replace(r.a, r.b, out, r.a, r.a + out.length);
    }
  });

  var saveBtn = form.querySelector('[data-abe-save]');
  form.addEventListener('keydown', function (ev) {
    if ((ev.ctrlKey || ev.metaKey) && !ev.altKey && (ev.key || '').toLowerCase() === 's') {
      ev.preventDefault();
      if (saveBtn && !sending) saveBtn.click();
    }
  });

  // ---- view: write | side by side | preview ---------------------------------------------------------------------------------

  var media = window.matchMedia ? window.matchMedia('(max-width: 900px)') : null;
  function narrow() { return !!(media && media.matches); }
  var seg = form.querySelectorAll('[data-abe-view]');
  var KEY = 'ablage.editor.view';

  function setView(view, remember) {
    if (view === 'split' && narrow()) view = 'write';
    desk.setAttribute('data-view', view);
    Array.prototype.forEach.call(seg, function (b) { b.setAttribute('aria-pressed', b.getAttribute('data-abe-view') === view ? 'true' : 'false'); });
    if (remember) { try { localStorage.setItem(KEY, view); } catch (e) { /* private mode */ } }
    if (view !== 'write') refresh();
  }
  Array.prototype.forEach.call(seg, function (b) {
    b.addEventListener('click', function () { setView(b.getAttribute('data-abe-view'), true); if (b.getAttribute('data-abe-view') !== 'preview') ta.focus(); });
  });
  var stored = null;
  try { stored = localStorage.getItem(KEY); } catch (e) { stored = null; }
  setView(stored === 'write' || stored === 'split' || stored === 'preview' ? stored : 'split', false);
  if (media) {
    var onMedia = function () { if (narrow() && desk.getAttribute('data-view') === 'split') setView('write', false); };
    if (media.addEventListener) media.addEventListener('change', onMedia); else if (media.addListener) media.addListener(onMedia);
  }

  // the preview follows the text's scroll position (side by side)
  ta.addEventListener('scroll', function () {
    if (!showPane || desk.getAttribute('data-view') !== 'split') return;
    var max = ta.scrollHeight - ta.clientHeight;
    var ratio = max > 0 ? ta.scrollTop / max : 0;
    showPane.scrollTop = ratio * (showPane.scrollHeight - showPane.clientHeight);
  });

  // ---- live preview (the server draws it) -------------------------------------------------------------------------------------

  function note(text) {
    if (!prevNote) return;
    prevNote.textContent = text || '';
    prevNote.hidden = !text;
  }

  function refresh() {
    clearTimeout(timer);
    if (desk.getAttribute('data-view') === 'write' || ta.value === shown || ta.value === failedFor || sending) return;
    if (busy) { again = true; return; }
    var wait = Math.max(0, GAP - (Date.now() - lastSent), pausedUntil - Date.now());
    if (wait > 0) { timer = setTimeout(refresh, wait); return; }
    busy = true;
    lastSent = Date.now();
    var sent = ta.value;
    var data = new FormData(form);
    data.set('action', 'preview');
    data.set('live', '1');
    form.classList.add('is-rendering');
    fetch(form.getAttribute('action') || window.location.href, { method: 'POST', body: data, credentials: 'same-origin', headers: { 'Accept': 'application/json' } })
      .then(function (r) {
        // a signed-out member is sent to the sign-in page, which fetch follows: that is a failure, not a preview
        var json = (r.headers.get('content-type') || '').indexOf('application/json') >= 0;
        if (r.status === 429) pausedUntil = Date.now() + 30000;
        if (!r.ok || r.redirected || !json) throw new Error(String(r.status));
        return r.json();
      })
      .then(function (j) {
        if (!j || typeof j.html !== 'string') throw new Error('shape');
        show.innerHTML = j.html;
        shown = sent; failedFor = null; failures = 0;
        note('');
      })
      .catch(function () {
        failedFor = sent;
        failures++;
        pausedUntil = Math.max(pausedUntil, Date.now() + Math.min(60000, GAP * Math.pow(2, failures)));
        note(w('previewFailed', ''));
      })
      .then(function () {
        busy = false;
        form.classList.remove('is-rendering');
        if (again || ta.value !== shown) { again = false; timer = setTimeout(refresh, 400); }
      });
  }

  // ---- unsaved text, word count -------------------------------------------------------------------------------------------------

  var start = form.hasAttribute('data-abe-dirty') ? null : ta.value;   // after a refused save the text on screen is not the saved one
  var savedText = status ? status.textContent : '';

  function count() {
    if (!counter) return;
    var found = ta.value.match(/[\p{L}\p{N}][\p{L}\p{N}'’\-]*/gu);
    var n = found ? found.length : 0;
    counter.textContent = (n === 1 ? w('word', '{0}') : w('words', '{0}')).replace('{0}', n.toLocaleString(document.documentElement.lang || undefined));
  }

  function changed() {
    var dirty = start === null || ta.value !== start;
    form.classList.toggle('is-dirty', dirty);
    if (status) status.textContent = dirty ? w('unsaved', '') : savedText;
    count();
    clearTimeout(timer);
    timer = setTimeout(refresh, 700);
  }

  ta.addEventListener('input', changed);
  form.addEventListener('submit', function () { sending = true; });
  window.addEventListener('beforeunload', function (ev) {
    if (sending || (start !== null && ta.value === start)) return;
    ev.preventDefault();
    ev.returnValue = '';
  });
  if (start === null) changed(); else count();

  // ---- help -----------------------------------------------------------------------------------------------------------------

  var helpBtn = form.querySelector('[data-abe-help]');
  var helpPanel = form.querySelector('[data-abe-helppanel]');
  if (helpBtn && helpPanel) {
    var bar = form.querySelector('[role="toolbar"]');
    helpPanel.hidden = true;                              // without script it stands open under the editor; here the "?" opens it over the desk
    helpBtn.addEventListener('click', function () {
      var open = helpPanel.hidden;
      if (bar) helpPanel.style.top = (bar.offsetHeight + 8) + 'px';
      helpPanel.hidden = !open;
      helpBtn.setAttribute('aria-expanded', open ? 'true' : 'false');
      helpBtn.classList.toggle('is-active', open);
    });
    form.addEventListener('keydown', function (ev) {
      if (ev.key === 'Escape' && !helpPanel.hidden) { helpPanel.hidden = true; helpBtn.setAttribute('aria-expanded', 'false'); helpBtn.classList.remove('is-active'); }
    });
  }
})();

// Guest Guide: copy buttons (Wi-Fi password, address, code) and the category chips of a list of places. No library, nothing loaded from elsewhere.
(function () {
  'use strict';
  function copyText(text) {
    if (navigator.clipboard && window.isSecureContext) return navigator.clipboard.writeText(text);
    return new Promise(function (resolve, reject) {
      var area = document.createElement('textarea');
      area.value = text;
      area.setAttribute('readonly', '');
      area.style.position = 'fixed';
      area.style.opacity = '0';
      document.body.appendChild(area);
      area.select();
      try { document.execCommand('copy') ? resolve() : reject(); } catch (e) { reject(e); }
      document.body.removeChild(area);
    });
  }
  document.addEventListener('click', function (ev) {
    var btn = ev.target.closest ? ev.target.closest('[data-gg-copy]') : null;
    if (btn) {
      var label = btn.querySelector('span');
      var before = label ? label.textContent : '';
      copyText(btn.getAttribute('data-gg-copy') || '').then(function () {
        btn.classList.add('is-done');
        if (label) label.textContent = btn.getAttribute('data-gg-done') || before;
        setTimeout(function () { btn.classList.remove('is-done'); if (label) label.textContent = before; }, 2200);
      }, function () { /* no clipboard: the text stays on the page to be copied by hand */ });
      return;
    }
    var chip = ev.target.closest ? ev.target.closest('[data-gg-filter] [data-cat]') : null;
    if (!chip) return;
    var bar = chip.closest('[data-gg-filter]');
    var cat = chip.getAttribute('data-cat');
    bar.querySelectorAll('[data-cat]').forEach(function (c) { c.classList.toggle('is-on', c === chip); });
    var list = bar.nextElementSibling;
    if (!list) return;
    list.querySelectorAll('.gg-place').forEach(function (p) { p.hidden = !!cat && p.getAttribute('data-cat') !== cat; });
  });
})();

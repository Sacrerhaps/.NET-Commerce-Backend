/* Commerce panel: picker window (media library and product search). No external library.
   The page draws the window (#p-picker) with _PickerWindow.cshtml; this script fills it:
     window.CommercePicker.open({ type: 'media' | 'product', title, hint, g: 1440, select: function (o) { … } })
   The list comes from the same page's JSON handlers (?handler=Media / ?handler=Product, q = search). The selected item is passed to select(o):
     media: { id, name, alt, small, path, size }   product: { id, name, code } */
(function () {
  'use strict';

  var window = null;
  var status = null;

  function setup() {
    window = document.getElementById('p-picker');
    if (!window) return;
    window.querySelector('[data-picker-search]').addEventListener('submit', function (e) {
      e.preventDefault();
      search(window.querySelector('[data-picker-q]').value.trim());
    });
    window.querySelector('[data-picker-close]').addEventListener('click', function () { window.close(); });
    window.addEventListener('click', function (e) { if (e.target === window) window.close(); });
    window.addEventListener('close', function () { status = null; });
  }

  function open(option) {
    if (!window || typeof window.showModal !== 'function') return;
    status = option;
    window.querySelector('[data-picker-title]').textContent = option.title || 'Select';
    window.querySelector('[data-picker-hint]').textContent = option.hint || '';
    window.querySelector('[data-picker-q]').value = '';
    window.querySelector('[data-picker-list]').innerHTML = '';
    window.querySelector('[data-picker-status]').textContent = '';
    window.showModal();
    search('');
    window.querySelector('[data-picker-q]').focus();
  }

  function search(q) {
    if (!status) return;
    var d = status;
    var list = window.querySelector('[data-picker-list]');
    var info = window.querySelector('[data-picker-status]');
    var address = location.pathname + '?handler=' + (d.type === 'media' ? 'Media' : 'Product') + '&q=' + encodeURIComponent(q) + (d.g ? '&g=' + d.g : '');
    info.textContent = 'Searching…';
    fetch(address, { headers: { Accept: 'application/json' }, credentials: 'same-origin' })
      .then(function (r) { if (!r.ok) throw new Error(r.status); return r.json(); })
      .then(function (result) {
        if (status !== d) return;
        list.innerHTML = '';
        info.textContent = result.length === 0
          ? (q ? 'No result matches the search.' : (d.type === 'media' ? 'There are no images in the media library. Upload one from the Media screen first.' : 'No products.'))
          : result.length + ' result';
        result.forEach(function (o) {
          var li = document.createElement('li');
          var b = document.createElement('button');
          b.type = 'button';
          b.className = 'p-media-select__item';
          if (d.type === 'media') {
            var img = document.createElement('img');
            img.src = o.small;
            img.alt = '';
            img.loading = 'lazy';
            b.appendChild(img);
            var name = document.createElement('span');
            name.textContent = o.name;
            b.appendChild(name);
            b.setAttribute('aria-label', 'Select: ' + o.name);
          } else {
            var name2 = document.createElement('span');
            name2.className = 'p-picker__product';
            name2.textContent = o.name + (o.code ? ' · ' + o.code : '');
            b.appendChild(name2);
          }
          b.addEventListener('click', function () { d.select(o); window.close(); });
          li.appendChild(b);
          list.appendChild(li);
        });
      })
      .catch(function () { info.textContent = 'The list could not be loaded; refresh the page and try again.'; });
  }

  window.CommercePicker = { open: open };
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', setup); else setup();
})();

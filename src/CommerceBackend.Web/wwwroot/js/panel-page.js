/* Commerce panel: page editor (Pages, one page). No external libraries.
   The form is rendered on the server from the schema (Pages/Admin/Page.cshtml); this script only adds the interaction:
     - section list: selection (the form opens on the right), hide, copy, confirmed delete, new section (from the <template> of the type), sorting (panel-sort.js)
     - add and delete rows in list fields (<template data-row-template>), sorting
     - image selection from the media library and product selection (panel-picker.js, the same window, JSON handlers)
     - live summary in the header, unsaved changes warning, Publish confirmation
   The form itself is the record (section ids are the DOM order of the "Order" fields); with scripts off all section forms are open and
   existing values can be edited and saved (adding, deleting and sorting need the script). */
(function () {
  'use strict';

  var form = document.querySelector('[data-page-form]');
  var infoForm = document.getElementById('page-info');
  var root = document;

  /* ---------- shared helpers ---------- */

  function randomHex(n) {
    var s = '';
    try {
      var b = new Uint8Array(Math.ceil(n / 2));
      window.crypto.getRandomValues(b);
      s = Array.prototype.map.call(b, function (x) { return ('0' + x.toString(16)).slice(-2); }).join('');
    } catch (e) {
      s = Math.random().toString(16).slice(2) + Math.random().toString(16).slice(2);
    }
    return s.slice(0, n);
  }

  function html(text) {
    var k = document.createElement('div');
    k.innerHTML = text;
    return k;
  }

  function richSetup(field) {
    var z = window.CommerceRichText;
    if (!z) return;
    Array.prototype.forEach.call(field.querySelectorAll('textarea[data-rich-text]'), function (t) { z.setup(t); });
  }

  function sortSetup(field) {
    if (window.CommerceSort) window.CommerceSort.setup(field);
  }

  /* Confirmation window (the #p-confirmation dialog of panel.js): for operations outside the form. */
  function confirmationRequest(title, summary, done) {
    var p = document.getElementById('p-confirmation');
    if (!p || typeof p.showModal !== 'function') { if (window.confirm(title + '\n' + summary)) done(); return; }
    p.querySelector('#p-confirmation-title').textContent = title;
    p.querySelector('[data-confirmation-summary]').textContent = summary;
    p.querySelector('[data-confirmation-back]').hidden = true;
    p.querySelector('[data-confirmation-write-field]').hidden = true;
    p.querySelector('[data-confirmation-done]').disabled = false;
    p.returnValue = '';
    function finished() {
      p.removeEventListener('close', finished);
      if (p.returnValue === 'done') done();
    }
    p.addEventListener('close', finished);
    p.showModal();
  }

  /* ---------- image fields (editor and page info) ---------- */

  function imageFieldPreview(field) {
    var input = field.querySelector('[data-image-path]');
    var img = field.querySelector('.p-image-field__preview');
    if (!input || !img) return;
    var path = input.value.trim();
    img.hidden = path === '';
    if (path) img.src = path; else img.removeAttribute('src');
  }

  document.addEventListener('click', function (e) {
    var select = e.target.closest ? e.target.closest('[data-media-select]') : null;
    if (select) {
      var field = select.closest('[data-image-field]');
      var input = field.querySelector('[data-image-path]');
      var g = parseInt(field.getAttribute('data-width'), 10) || 1440;
      window.CommercePicker.open({
        type: 'media', g: g, title: 'Choose an image from the media library',
        hint: 'To upload a new image and set its focus point, use the Media screen. The focus point of the selected image is applied on the site automatically.',
        select: function (o) {
          input.value = o.path;
          imageFieldPreview(field);
          input.dispatchEvent(new Event('input', { bubbles: true }));
        },
      });
      return;
    }
    var clear = e.target.closest ? e.target.closest('[data-image-clear]') : null;
    if (clear) {
      var a2 = clear.closest('[data-image-field]');
      var g2 = a2.querySelector('[data-image-path]');
      g2.value = '';
      imageFieldPreview(a2);
      g2.dispatchEvent(new Event('input', { bubbles: true }));
    }
  });

  document.addEventListener('input', function (e) {
    var field = e.target.closest ? e.target.closest('[data-image-field]') : null;
    if (field && e.target.matches('[data-image-path]')) imageFieldPreview(field);
  });

  if (!form) return;

  /* ---------- product list (product storefront › manual selected products) ---------- */

  function productRow(list, o) {
    var name = list.getAttribute('data-name');
    var li = document.createElement('li');
    li.className = 'p-sort__item';
    li.setAttribute('data-sort-item', '');
    li.setAttribute('data-sort-name', o.name);
    li.innerHTML = '<button type="button" class="p-sort__hold" data-sort-handle aria-label="Move">⋮⋮</button>' +
      '<input type="hidden" name="" value="">' +
      '<span class="p-selection-list__name"></span>' +
      '<span class="p-sort__buttons"><button type="button" data-sort-up aria-label="Up move">↑</button>' +
      '<button type="button" data-sort-down aria-label="Down move">↓</button>' +
      '<button type="button" data-product-remove aria-label="Remove">×</button></span>';
    var hidden = li.querySelector('input');
    hidden.name = name;
    hidden.value = String(o.id);
    li.querySelector('.p-selection-list__name').textContent = o.name + (o.code ? ' · ' + o.code : '');
    return li;
  }

  form.addEventListener('click', function (e) {
    var remove = e.target.closest('[data-product-remove]');
    if (remove) {
      remove.closest('li').remove();
      markDirty();
      return;
    }
    var add = e.target.closest('[data-product-select]');
    if (add) {
      var list = add.parentNode.querySelector('[data-product-list]');
      var max = parseInt(list.getAttribute('data-en-many'), 10) || 0;
      window.CommercePicker.open({
        type: 'product', title: 'Choose a product',
        hint: 'Search active products by name, manufacturer code or address. The product you pick is added to the end of the list; you can change the order afterwards.',
        select: function (o) {
          var existing = Array.prototype.some.call(list.querySelectorAll('input[type=hidden]'), function (g) { return g.value === String(o.id); });
          if (existing) return;
          if (max && list.querySelectorAll('li').length >= max) { window.alert('At most ' + max + ' products can be selected.'); return; }
          list.appendChild(productRow(list, o));
          sortSetup(list.parentNode);
          markDirty();
        },
      });
    }
  });

  /* ---------- section list ---------- */

  var list = form.querySelector('[data-section-list]');
  var forms = form.querySelector('[data-section-forms]');
  var plain = form.querySelector('[data-plain]');
  var selectionNone = form.querySelector('[data-selection-none]');
  var emptyHint = form.querySelector('[data-section-empty]');
  var counter = form.querySelector('[data-section-count]');
  var singleSection = form.getAttribute('data-single-section') === '1';
  var dirtyPost = form.querySelector('[data-dirty]');
  var isDirty = false;
  var submitting = false;
  plain.classList.add('is-js');

  function items() { return Array.prototype.slice.call(list.querySelectorAll(':scope > [data-section]')); }
  function sectionForm(id) { return forms.querySelector('[data-section-form="' + id + '"]'); }

  function markDirty() {
    isDirty = true;
    if (dirtyPost) dirtyPost.hidden = false;
  }

  function counterUpdate() {
    var n = items().length;
    if (counter) counter.textContent = String(n);
    if (emptyHint) emptyHint.hidden = n > 0;
    if (selectionNone && !forms.querySelector('.is-open')) selectionNone.hidden = n > 0;
  }

  function select(id, kaydir) {
    items().forEach(function (li) {
      var open = li.getAttribute('data-section') === id;
      li.classList.toggle('is-selected', open);
      var d = li.querySelector('[data-section-select]');
      if (d) { if (open) d.setAttribute('aria-current', 'true'); else d.removeAttribute('aria-current'); }
    });
    Array.prototype.forEach.call(forms.querySelectorAll('[data-section-form]'), function (p) {
      p.classList.toggle('is-open', p.getAttribute('data-section-form') === id);
    });
    if (selectionNone) selectionNone.hidden = !!id || items().length > 0;
    var p = id ? sectionForm(id) : null;
    if (kaydir && p) p.scrollIntoView({ block: 'nearest', behavior: 'smooth' });
  }

  function summaryRefresh(id) {
    var li = list.querySelector('[data-section="' + id + '"]');
    var p = sectionForm(id);
    if (!li || !p) return;
    var target = li.querySelector('[data-section-summary]');
    if (!target) return;
    if (target.getAttribute('data-first') === null) target.setAttribute('data-first', target.textContent);
    var first = '';
    var candidates = p.querySelectorAll('[data-summary]');
    for (var i = 0; i < candidates.length; i++) {
      if (!candidates[i].closest('.p-row') && candidates[i].value.trim()) { first = candidates[i].value.trim(); break; }
    }
    var row = p.querySelectorAll(':scope .p-row').length;
    var parts = [];
    if (first) parts.push(first.length > 40 ? first.slice(0, 40) + '…' : first);
    if (row) parts.push(row + ' item');
    target.textContent = parts.length ? parts.join(' · ') : target.getAttribute('data-first');
  }

  list.addEventListener('click', function (e) {
    var li = e.target.closest('[data-section]');
    if (!li || li.parentNode !== list) return;
    var id = li.getAttribute('data-section');
    if (e.target.closest('[data-section-select]')) { select(id, true); return; }

    if (e.target.closest('[data-section-hide]')) {
      var button = li.querySelector('[data-section-hide]');
      var hidden = li.classList.toggle('is-hidden');
      var input = sectionForm(id) && sectionForm(id).querySelector('[data-hidden-input]');
      if (input) input.value = hidden ? '1' : '';
      button.textContent = hidden ? 'Show' : 'Hide';
      button.setAttribute('aria-pressed', hidden ? 'true' : 'false');
      markDirty();
      return;
    }
    if (e.target.closest('[data-section-copy]')) { copy(li); return; }
    if (e.target.closest('[data-section-delete]')) {
      var name = li.getAttribute('data-sort-name') || 'Section';
      confirmationRequest('Delete this section?', '"' + name + '" will be removed from the draft. It stays in earlier versions and can be brought back with "Restore this version".', function () {
        var next = li.nextElementSibling || li.previousElementSibling;
        var p = sectionForm(id);
        li.remove();
        if (p) p.remove();
        counterUpdate();
        var open = forms.querySelector('.is-open');
        if (!open && next) select(next.getAttribute('data-section'));
        markDirty();
      });
    }
  });

  list.addEventListener('sort:changed', markDirty);

  /* A new id for a copy: the names and ids of the form fields are rewritten for the new section. */
  var NAMES = ['name', 'id', 'for', 'aria-controls', 'aria-labelledby', 'aria-describedby', 'data-section', 'data-section-form'];

  function againRename(root, old, newValue) {
    var nodes = [root].concat(Array.prototype.slice.call(root.querySelectorAll('*')));
    nodes.forEach(function (d) {
      NAMES.forEach(function (a) {
        var v = d.getAttribute(a);
        if (v && v.indexOf(old) !== -1) d.setAttribute(a, v.split(old).join(newValue));
      });
      if (d.tagName === 'TEMPLATE') d.innerHTML = d.innerHTML.split(old).join(newValue);
    });
  }

  function copy(li) {
    if (singleSection) { window.alert('A shared section page has exactly one section.'); return; }
    var old = li.getAttribute('data-section');
    var panel = sectionForm(old);
    if (!panel) return;
    var newValue = 'b' + randomHex(8);
    var liCopy = li.cloneNode(true);
    var panelCopy = panel.cloneNode(true);
    // The box built by the rich text editor is not copied; the editor is set up again.
    Array.prototype.forEach.call(panelCopy.querySelectorAll('.p-zm'), function (z) { z.remove(); });
    Array.prototype.forEach.call(panelCopy.querySelectorAll('textarea[data-rich-text]'), function (t) {
      t.hidden = false;
      delete t.dataset.richSetup;
    });
    againRename(liCopy, old, newValue);
    againRename(panelCopy, old, newValue);
    liCopy.classList.remove('is-selected');
    var orderInput = liCopy.querySelector('input[name="Order"]');
    if (orderInput) orderInput.value = newValue; // the value attribute is not rewritten like name and id
    var name = liCopy.querySelector('[data-section-select] b');
    if (name) name.textContent = name.textContent + ' (copy)';
    liCopy.setAttribute('data-sort-name', (liCopy.getAttribute('data-sort-name') || '') + ' (copy)');
    li.parentNode.insertBefore(liCopy, li.nextSibling);
    panel.parentNode.insertBefore(panelCopy, panel.nextSibling);
    richSetup(panelCopy);
    sortSetup(list);
    sortSetup(panelCopy);
    counterUpdate();
    select(newValue, true);
    markDirty();
  }

  /* New section: the template of the type (the server renders it from the schema). */
  var typePicker = form.querySelector('[data-section-add-type]');
  var addButton = form.querySelector('[data-section-add]');
  if (addButton) addButton.addEventListener('click', function () {
    if (singleSection && items().length >= 1) { window.alert('A shared section page has exactly one section.'); return; }
    var type = typePicker.value;
    var template = form.querySelector('template[data-section-template="' + type + '"]');
    if (!template) return;
    var newValue = 'b' + randomHex(8);
    var k = html(template.innerHTML.split('__ID__').join(newValue));
    var li = k.querySelector('li[data-section]');
    var panel = k.querySelector('[data-section-form]');
    if (!li || !panel) return;
    list.appendChild(li);
    forms.appendChild(panel);
    richSetup(panel);
    sortSetup(list);
    sortSetup(panel);
    counterUpdate();
    select(newValue, true);
    markDirty();
    var firstField = panel.querySelector('input[type=text], textarea, select');
    if (firstField) firstField.focus();
  });

  /* ---------- list fields: add and delete rows ---------- */

  forms.addEventListener('click', function (e) {
    var add = e.target.closest('[data-row-add]');
    if (add) {
      var holder = add.closest('[data-rows]');
      var ol = holder.querySelector(':scope > [data-row-list]');
      var template = holder.querySelector(':scope > template[data-row-template]');
      var max = parseInt(holder.getAttribute('data-en-many'), 10) || 0;
      if (max && ol.querySelectorAll(':scope > [data-row]').length >= max) { window.alert('Bu inlist en many ' + max + ' row olabilir.'); return; }
      var code = 'n' + randomHex(6);
      var k = html(template.innerHTML.split('__K__').join(code));
      var li = k.querySelector('li[data-row]');
      if (!li) return;
      ol.appendChild(li);
      richSetup(li);
      sortSetup(holder);
      var panel = holder.closest('[data-section-form]');
      if (panel) summaryRefresh(panel.getAttribute('data-section-form'));
      markDirty();
      var first = li.querySelector('input[type=text], textarea, select');
      if (first) first.focus();
      return;
    }
    var deleteValue = e.target.closest('[data-row-delete]');
    if (deleteValue) {
      var row = deleteValue.closest('[data-row]');
      var p = row.closest('[data-section-form]');
      row.remove();
      if (p) summaryRefresh(p.getAttribute('data-section-form'));
      markDirty();
    }
  });

  forms.addEventListener('sort:changed', function (e) {
    markDirty();
    var p = e.target.closest ? e.target.closest('[data-section-form]') : null;
    if (p) summaryRefresh(p.getAttribute('data-section-form'));
  });

  /* Live summary and the dirty flag */
  forms.addEventListener('input', function (e) {
    markDirty();
    var p = e.target.closest('[data-section-form]');
    if (p) summaryRefresh(p.getAttribute('data-section-form'));
  });
  forms.addEventListener('change', function () { markDirty(); });
  form.querySelector('#version-note') && form.querySelector('#version-note').addEventListener('input', markDirty);

  /* ---------- submit: Publish confirmation, leave warning ---------- */

  form.addEventListener('submit', function (e) {
    var g = e.submitter;
    if (g && g.hasAttribute('data-confirmation-needed')) {
      form.setAttribute('data-confirmation', '');
      form.setAttribute('data-confirmation-title', g.getAttribute('data-confirmation-title-text') || 'Are you sure?');
      form.setAttribute('data-confirmation-summary', g.getAttribute('data-confirmation-summary-text') || '');
    } else {
      form.removeAttribute('data-confirmation');
    }
    submitting = true;
  });
  // If the confirmation window is cancelled the form was not submitted. When confirmed, panel.js submits the form before this listener
  // runs: if the flag stayed set, the browser would ask "leave this page?" while publishing, and choosing "Stay" would stop the publication.
  document.getElementById('p-confirmation') && document.getElementById('p-confirmation').addEventListener('close', function (e) {
    if (e.target.returnValue !== 'done') submitting = false;
  });

  window.addEventListener('beforeunload', function (e) {
    if (isDirty && !submitting) { e.preventDefault(); e.returnValue = ''; }
  });

  /* ---------- startup ---------- */

  sortSetup(form);
  // With an error the first faulty section opens, otherwise the section in the address, otherwise the first section.
  var faulty = forms.querySelector('[data-section-form] .p-alert--bad');
  var firstId = faulty ? faulty.closest('[data-section-form]').getAttribute('data-section-form') : null;
  if (!firstId && location.hash.indexOf('#section-') === 0) firstId = location.hash.slice('#section-'.length);
  if (!firstId || !sectionForm(firstId)) { var first = items().filter(function (li) { return sectionForm(li.getAttribute('data-section')); })[0]; firstId = first ? first.getAttribute('data-section') : null; }
  if (firstId) select(firstId, false);
  counterUpdate();
  if (faulty) faulty.scrollIntoView({ block: 'center' });
})();

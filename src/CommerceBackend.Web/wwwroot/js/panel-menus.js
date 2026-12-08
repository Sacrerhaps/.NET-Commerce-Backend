/* Commerce panel: Menus. No external libraries.
   The form of each position (data-menu-form) is independent. This script only adds the interaction: add and delete items, sorting
   (panel-sort.js), indent (make sub-item, move to top level), the target field for the chosen type, the product picker (panel-picker.js)
   and the unsaved changes warning. Order and level are hidden form fields (order: the DOM order of the "m:{position}:s" fields; level 1 or 2).
   With scripts off all target fields are visible; the server only reads the target of the selected type. */
(function () {
  'use strict';

  var AUTOMATIC = 'CategoriesAutomatic';
  var GROUP = 'Group';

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

  function items(list) { return Array.prototype.slice.call(list.querySelectorAll(':scope > [data-item]')); }

  function type(item) { return item.querySelector('[data-target-type]').value; }

  /* Only the target field for the chosen type is shown and posted. */
  function targetShow(item) {
    var kind = type(item);
    Array.prototype.forEach.call(item.querySelectorAll('[data-target]'), function (field) {
      var open = field.getAttribute('data-target') === kind;
      field.hidden = !open;
      Array.prototype.forEach.call(field.querySelectorAll('input, select'), function (g) { g.disabled = !open; });
    });
  }

  /* Level rules: the first item is top level; "automatic from categories" and a group title stay top level; nothing goes under an
     automatic item (items can go under a group). */
  function refresh(list) {
    var all = items(list);
    var lastParent = null;
    all.forEach(function (item, i) {
      var input = item.querySelector('[data-level-input]');
      var level = parseInt(input.value, 10) === 2 ? 2 : 1;
      if (level === 2 && (!lastParent || type(lastParent) === AUTOMATIC)) level = 1;
      if (type(item) === AUTOMATIC || type(item) === GROUP) level = 1;
      input.value = String(level);
      item.classList.toggle('is-alt', level === 2);
      var indent = item.querySelector('[data-item-indent]');
      var outdent = item.querySelector('[data-item-outdent]');
      var canIndent = level === 1 && i > 0 && type(item) !== AUTOMATIC && type(item) !== GROUP && !!lastParent && type(lastParent) !== AUTOMATIC;
      indent.hidden = !canIndent;
      outdent.hidden = level === 1;
      if (level === 1) lastParent = item;
    });
    var empty = list.closest('form').querySelector('[data-menu-empty]');
    if (empty) empty.hidden = all.length > 0;
  }

  function setup(form) {
    var list = form.querySelector('[data-menu-list]');
    var template = form.querySelector('template[data-item-template]');
    var dirtyNote = form.querySelector('[data-dirty]');
    var dirty = false;
    var submitting = false;

    function markDirty() {
      dirty = true;
      if (dirtyNote) dirtyNote.hidden = false;
    }

    items(list).forEach(targetShow);
    refresh(list);
    if (window.CommerceSort) window.CommerceSort.setup(list);

    form.querySelector('[data-item-add]').addEventListener('click', function () {
      var code = 'n' + randomHex(6);
      var k = document.createElement('div');
      k.innerHTML = template.innerHTML.split('__K__').join(code);
      var li = k.querySelector('[data-item]');
      if (!li) return;
      if (items(list).length >= 40) { window.alert('A menu can have at most 40 items.'); return; }
      list.appendChild(li);
      targetShow(li);
      if (window.CommerceSort) window.CommerceSort.setup(list);
      refresh(list);
      markDirty();
      var first = li.querySelector('[data-label]');
      if (first) first.focus();
    });

    list.addEventListener('click', function (e) {
      var item = e.target.closest('[data-item]');
      if (!item) return;
      var input = item.querySelector('[data-level-input]');
      if (e.target.closest('[data-item-indent]')) { input.value = '2'; refresh(list); markDirty(); return; }
      if (e.target.closest('[data-item-outdent]')) { input.value = '1'; refresh(list); markDirty(); return; }
      if (e.target.closest('[data-item-delete]')) { item.remove(); refresh(list); markDirty(); return; }
      var select = e.target.closest('[data-product-select]');
      if (select) {
        window.CommercePicker.open({
          type: 'product', title: 'Choose a product',
          hint: 'Search active products by name, manufacturer code or address. If the product is deactivated, this menu item is hidden on the storefront automatically.',
          select: function (o) {
            item.querySelector('[data-product-input]').value = String(o.id);
            item.querySelector('[data-product-name]').textContent = o.name + (o.code ? ' · ' + o.code : '');
            markDirty();
          },
        });
      }
    });

    list.addEventListener('change', function (e) {
      var item = e.target.closest('[data-item]');
      if (item && e.target.matches('[data-target-type]')) { targetShow(item); refresh(list); }
      markDirty();
    });
    list.addEventListener('input', markDirty);
    list.addEventListener('sort:changed', function () { refresh(list); markDirty(); });
    form.addEventListener('input', function (e) { if (!list.contains(e.target)) markDirty(); });
    form.addEventListener('submit', function () { submitting = true; });
    window.addEventListener('beforeunload', function (e) {
      if (dirty && !submitting) { e.preventDefault(); e.returnValue = ''; }
    });
  }

  function allSetup() {
    Array.prototype.forEach.call(document.querySelectorAll('[data-menu-form]'), setup);
  }

  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', allSetup); else allSetup();
})();

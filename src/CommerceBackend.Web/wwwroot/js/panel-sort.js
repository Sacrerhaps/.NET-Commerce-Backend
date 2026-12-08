/* Commerce panel: accessible sorting (drag and drop + up/down buttons + keyboard). No external library.
   Usage:
     <ol class="p-sort" data-sort>
       <li class="p-sort__item" data-sort-item data-sort-name="Image 1">
         <button type="button" class="p-sort__hold" data-sort-handle aria-label="Move: Image 1">⋮⋮</button>
         … <input type="hidden" name="Order" value="12">   (the id; in the form the DOM order is the new order)
         <span data-sort-no></span>                       (optional: the order number is written here)
         <button type="button" data-sort-up aria-label="Up move">↑</button>
         <button type="button" data-sort-down aria-label="Down move">↓</button>
       </li>
     </ol>
   Handle: dragged with a mouse or finger; when focused, ↑/↓ move one step and Home/End move to the start/end.
   After every move a "sort:changed" event is sent to the list and the new position is announced to screen readers. */
(function () {
  'use strict';

  function items(list) {
    return Array.prototype.filter.call(list.children, function (c) { return c.hasAttribute('data-sort-item'); });
  }

  function name(item) {
    return item.getAttribute('data-sort-name') || (item.textContent || '').trim().slice(0, 60);
  }

  function announcement(list) {
    if (!list._announcement) {
      var d = document.createElement('div');
      d.className = 'p-sr';
      d.setAttribute('aria-live', 'polite');
      list.parentNode.insertBefore(d, list.nextSibling);
      list._announcement = d;
    }
    return list._announcement;
  }

  /* Button states and order numbers are refreshed from the DOM order. */
  function refresh(list) {
    var all = items(list);
    all.forEach(function (item, i) {
      var up = item.querySelector('[data-sort-up]');
      var down = item.querySelector('[data-sort-down]');
      if (up) up.disabled = i === 0;
      if (down) down.disabled = i === all.length - 1;
      var no = item.querySelector('[data-sort-no]');
      if (no) no.textContent = String(i + 1);
    });
  }

  function notify(list, item) {
    var all = items(list);
    var order = all.indexOf(item) + 1;
    announcement(list).textContent = name(item) + ': ' + order + '. order (total ' + all.length + ').';
    refresh(list);
    list.dispatchEvent(new CustomEvent('sort:changed', { bubbles: true, detail: { item: item, order: order } }));
  }

  /* Moves the item to the target position (0-based); false if the position did not change. */
  function move(list, item, target) {
    var all = items(list);
    var present = all.indexOf(item);
    target = Math.max(0, Math.min(all.length - 1, target));
    if (target === present) return false;
    var remaining = all.filter(function (x) { return x !== item; });
    var onune = remaining[target] || null;
    list.insertBefore(item, onune ? onune : (remaining.length ? remaining[remaining.length - 1].nextSibling : null));
    return true;
  }

  function step(list, item, difference, focus) {
    var all = items(list);
    if (move(list, item, all.indexOf(item) + difference)) {
      notify(list, item);
      if (focus) {
        // If the button got disabled (reached the start/end) focus moves to the handle.
        (focus.disabled ? item.querySelector('[data-sort-handle]') || focus : focus).focus();
      }
    }
  }

  function surukle(list, item, handle, e) {
    if (e.button !== undefined && e.button !== 0) return;
    e.preventDefault();
    handle.setPointerCapture(e.pointerId);
    item.classList.add('is-dragging');
    list.classList.add('is-sorting');
    var start = items(list).indexOf(item);

    // The item's list is read again on every move: in the category tree an item can move to another sub list while dragging
    // (panel-tree.js changes the parent category with a horizontal drag); vertical sorting happens in the current list.
    function hareket(ev) {
      var l = item.parentNode;
      var y = ev.clientY;
      var others = items(l).filter(function (x) { return x !== item; });
      var target = others.length;
      for (var i = 0; i < others.length; i++) {
        var r = others[i].getBoundingClientRect();
        if (y < r.top + r.height / 2) { target = i; break; }
      }
      move(l, item, target);
    }

    function finish() {
      handle.removeEventListener('pointermove', hareket);
      handle.removeEventListener('pointerup', finish);
      handle.removeEventListener('pointercancel', finish);
      item.classList.remove('is-dragging');
      list.classList.remove('is-sorting');
      var l = item.parentNode;
      if (l !== list || items(l).indexOf(item) !== start) notify(l, item);
      handle.focus();
    }

    handle.addEventListener('pointermove', hareket);
    handle.addEventListener('pointerup', finish);
    handle.addEventListener('pointercancel', finish);
  }

  function setup(list) {
    if (list._sortSetup) return;
    list._sortSetup = true;
    refresh(list);

    list.addEventListener('click', function (e) {
      var item = e.target.closest('[data-sort-item]');
      if (!item || item.parentNode !== list) return;
      var up = e.target.closest('[data-sort-up]');
      var down = e.target.closest('[data-sort-down]');
      if (up) step(list, item, -1, up);
      else if (down) step(list, item, 1, down);
    });

    list.addEventListener('keydown', function (e) {
      var handle = e.target.closest('[data-sort-handle]');
      if (!handle) return;
      var item = handle.closest('[data-sort-item]');
      // With a nested list (category tree) the event bubbles to the outer list too: only the item's own list handles it.
      if (!item || item.parentNode !== list) return;
      var all = items(list);
      var target = null;
      if (e.key === 'ArrowUp') target = all.indexOf(item) - 1;
      else if (e.key === 'ArrowDown') target = all.indexOf(item) + 1;
      else if (e.key === 'Home') target = 0;
      else if (e.key === 'End') target = all.length - 1;
      if (target === null) return;
      e.preventDefault();
      if (move(list, item, target)) notify(list, item);
      handle.focus();
    });

    list.addEventListener('pointerdown', function (e) {
      var handle = e.target.closest('[data-sort-handle]');
      if (!handle) return;
      var item = handle.closest('[data-sort-item]');
      if (item && item.parentNode === list) surukle(list, item, handle, e);
    });
  }

  function allSetup(root) {
    Array.prototype.forEach.call((root || document).querySelectorAll('[data-sort]'), setup);
  }

  // For lists added later: window.CommerceSort.setup(element).
  window.CommerceSort = { setup: function (root) { allSetup(root); } };

  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', function () { allSetup(); });
  else allSetup();
})();
